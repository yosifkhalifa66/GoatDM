using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Controls.Primitives;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Media;
using System.Windows.Threading;

namespace GoatDM;

public sealed partial class MainWindow : Window
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _dataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GoatDM");
    private readonly string _historyPath;
    private readonly string _settingsPath;
    private readonly DownloadService _downloadService = new();
    private readonly MediaDownloadService _mediaDownloadService = new();
    private readonly MediaToolsInstaller _mediaToolsInstaller = new();
    private readonly SemaphoreSlim _slots = new(3, 3);
    private readonly SemaphoreSlim _mediaLinkGate = new(1, 1);
    private readonly DownloadRateLimiter _globalRateLimiter = new(0);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<Guid, CancellationTokenSource> _active = new();
    private readonly ObservableCollection<DownloadItem> _items = new();
    private readonly List<MediaSubscription> _subscriptions = [];
    private readonly DispatcherTimer _subscriptionTimer = new();
    private readonly object _slotLock = new();
    private ICollectionView? _downloadsView;
    private readonly string? _startupUrl;
    private List<MediaQualityPreset> _qualityPresets = MediaQualityPreset.Defaults.ToList();
    private string _downloadDirectory;
    private string? _defaultQualityPresetName = "Best available";
    private bool _smartModeEnabled;
    private string _categoryFilter = "All";
    private string _sortMode = "Newest";
    private string _filter = "All";
    private bool _closing;
    private bool _allowClose;
    private int _pendingMediaOperations;
    private int _maxConcurrentDownloads = 3;
    private int _connectionsPerDownload = 4;
    private int _maxMegabytesPerSecond;
    private int _globalMaxMegabytesPerSecond;
    private int _activeDownloadCount;
    private int _pendingSubscriptionPolls;
    private bool _subscriptionPollRunning;

    public MainWindow(string? startupUrl = null)
    {
        InitializeComponent();
        _startupUrl = startupUrl;
        _historyPath = Path.Combine(_dataDirectory, "downloads.json");
        _settingsPath = Path.Combine(_dataDirectory, "settings.json");
        _subscriptionTimer.Interval = TimeSpan.FromMinutes(5);
        _subscriptionTimer.Tick += async (_, _) => await PollSubscriptionsAsync();
        _downloadDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads",
            "GoatDM");

        LoadState();
        UpdateSmartModeToggle();
        _downloadsView = CollectionViewSource.GetDefaultView(_items);
        _downloadsView.Filter = MatchesCurrentFilter;
        DownloadList.ItemsSource = _downloadsView;
        CategoryFilterBox.SelectedIndex = 0;
        SortFilterBox.SelectedIndex = 0;
        UpdateView();
        Closing += Window_Closing;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        foreach (var scheduled in _items.Where(item => item.Status == "Scheduled"))
            StartItem(scheduled);
        if (!string.IsNullOrWhiteSpace(_startupUrl))
            AddUrls(_startupUrl);
        UpdateSubscriptionTimer();

        if (!SystemParameters.ClientAreaAnimation)
        {
            AppBody.Opacity = 1;
            if (AppBody.RenderTransform is TranslateTransform still)
                still.Y = 0;
            return;
        }

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        AppBody.BeginAnimation(OpacityProperty, fade);

        if (AppBody.RenderTransform is TranslateTransform slide)
        {
            slide.BeginAnimation(
                TranslateTransform.YProperty,
                new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(260))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
        }
    }

    private void LoadState()
    {
        Directory.CreateDirectory(_dataDirectory);
        if (File.Exists(_settingsPath))
        {
            try
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_settingsPath));
                if (!string.IsNullOrWhiteSpace(settings?.DownloadDirectory))
                    _downloadDirectory = settings.DownloadDirectory;
                if (settings?.MaxConcurrentDownloads is >= 1 and <= 3)
                    _maxConcurrentDownloads = settings.MaxConcurrentDownloads;
                if (settings?.ConnectionsPerDownload is 1 or 2 or 4 or 8)
                    _connectionsPerDownload = settings.ConnectionsPerDownload;
                if (settings?.MaxMegabytesPerSecond is 0 or 1 or 2 or 5 or 10)
                    _maxMegabytesPerSecond = settings.MaxMegabytesPerSecond;
                if (settings?.GlobalMaxMegabytesPerSecond is 0 or 1 or 2 or 5 or 10 or 20 or 50)
                    _globalMaxMegabytesPerSecond = settings.GlobalMaxMegabytesPerSecond;
                _globalRateLimiter.SetLimit(_globalMaxMegabytesPerSecond);
                if (settings?.QualityPresets is { Count: > 0 })
                    _qualityPresets = settings.QualityPresets
                        .Where(preset => !string.IsNullOrWhiteSpace(preset.Name))
                        .ToList();
                if (!string.IsNullOrWhiteSpace(settings?.DefaultQualityPresetName))
                    _defaultQualityPresetName = settings.DefaultQualityPresetName;
                _smartModeEnabled = settings?.SmartModeEnabled ?? false;
                if (settings?.Subscriptions is { Count: > 0 })
                    _subscriptions.AddRange(settings.Subscriptions
                        .Where(subscription => Uri.TryCreate(subscription.Url, UriKind.Absolute, out var uri)
                            && IsYouTubePage(uri)
                            && IsYouTubePlaylist(uri)
                            && subscription.IntervalHours is 1 or 6 or 12 or 24)
                        .GroupBy(subscription => subscription.Url, StringComparer.OrdinalIgnoreCase)
                        .Select(group => group.First()));
            }
            catch (JsonException exception)
            {
                MessageBox.Show(
                    this,
                    $"GoatDM could not read its preferences and will use the default download folder.\n\n{exception.Message}",
                    "Preferences could not be loaded",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            catch (IOException exception)
            {
                MessageBox.Show(
                    this,
                    $"GoatDM could not read its preferences and will use the default download folder.\n\n{exception.Message}",
                    "Preferences could not be loaded",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        if (!File.Exists(_historyPath))
            return;

        try
        {
            var stored = JsonSerializer.Deserialize<List<DownloadItem>>(File.ReadAllText(_historyPath));
            if (stored is null)
                return;

            foreach (var item in stored)
            {
                if (item.Status == "Downloading")
                    item.Status = (item.IsMediaDownload
                        ? MediaDownloadService.HasPartialFile(item)
                        : File.Exists(GetPartialPath(item)))
                        ? "Paused"
                        : "Queued";
                WatchItem(item);
                _items.Add(item);
            }
        }
        catch (JsonException exception)
        {
            MessageBox.Show(
                this,
                $"GoatDM could not read download history. The unreadable file was left untouched.\n\n{exception.Message}",
                "Download history could not be loaded",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch (IOException exception)
        {
            MessageBox.Show(
                this,
                $"GoatDM could not read download history. The file was left untouched.\n\n{exception.Message}",
                "Download history could not be loaded",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void WatchItem(DownloadItem item) => item.PropertyChanged += DownloadItem_PropertyChanged;

    private void DownloadItem_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DownloadItem.Status)
            || (e.PropertyName == nameof(DownloadItem.BytesReceived) && _sortMode == "Size"))
        {
            _downloadsView?.Refresh();
            UpdateView();
        }
        else
            UpdateSummary();
    }

    private void AddDownload_Click(object sender, RoutedEventArgs e) => AddUrls(UrlInput.Text);

    private void UrlInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddUrls(UrlInput.Text);
            e.Handled = true;
        }
    }

    private void Paste_Click(object sender, RoutedEventArgs e)
    {
        if (Clipboard.ContainsText())
            AddUrls(Clipboard.GetText());
        else
            SetFooter("There is no text link on the clipboard.");
    }

    private void BatchImport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new BatchLinksWindow { Owner = this };
        if (dialog.ShowDialog() == true)
            AddUrls(dialog.Links);
    }

    private void GrabPageLinks_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new LinkGrabberWindow { Owner = this };
        if (dialog.ShowDialog() == true)
            AddUrls(string.Join(Environment.NewLine, dialog.SelectedLinks));
    }

    private void ExportQueue_Click(object sender, RoutedEventArgs e)
    {
        var activeItems = _items
            .Where(item => item.Status != "Completed")
            .Select(item => new DownloadItem
            {
                Url = item.Url,
                FileName = item.FileName,
                Destination = _downloadDirectory,
                Status = "Paused",
                MediaFormatSelector = item.MediaFormatSelector,
                MediaQualityLabel = item.MediaQualityLabel,
                FrameRateLabel = item.FrameRateLabel,
                AudioQualityLabel = item.AudioQualityLabel,
                SubtitleLanguages = item.SubtitleLanguages?.ToList() ?? [],
                IncludeAutomaticSubtitles = item.IncludeAutomaticSubtitles,
                OutputContainer = item.OutputContainer,
                SkipIfExists = item.SkipIfExists,
                AudioLanguage = item.AudioLanguage,
                MirrorUrls = item.MirrorUrls?.ToList() ?? [],
                ExpectedSha256 = item.ExpectedSha256,
                AddedAt = item.AddedAt
            })
            .ToList();
        if (activeItems.Count == 0)
        {
            SetFooter("There are no unfinished downloads to export.");
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export unfinished GoatDM downloads",
            Filter = "GoatDM queue backup (*.json)|*.json",
            DefaultExt = ".json",
            AddExtension = true,
            FileName = "GoatDM-queue.json"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(new QueueBackup(1, activeItems), JsonOptions));
            SetFooter($"Exported {activeItems.Count} unfinished downloads.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"The queue backup could not be written.\n\n{exception.Message}",
                "Queue export failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ImportQueue_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import a GoatDM queue backup",
            Filter = "GoatDM queue backup (*.json)|*.json|JSON files (*.json)|*.json",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            var file = new FileInfo(dialog.FileName);
            if (file.Length > 20 * 1024 * 1024)
                throw new InvalidDataException("The selected queue backup is larger than 20 MB.");
            var backup = JsonSerializer.Deserialize<QueueBackup>(File.ReadAllText(dialog.FileName));
            if (backup is not { Version: 1 } || backup.Items is null || backup.Items.Count > 5000)
                throw new InvalidDataException("This queue backup is invalid or contains more than 5,000 entries.");

            var existingUrls = _items.Select(item => item.Url)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var added = 0;
            var skipped = 0;
            foreach (var imported in backup.Items)
            {
                if (!TryValidateImportedItem(imported, out var item)
                    || item is null
                    || !existingUrls.Add(item.Url))
                {
                    skipped++;
                    continue;
                }
                WatchItem(item);
                _items.Insert(0, item);
                added++;
            }

            SaveState();
            UpdateView();
            SetFooter($"Imported {added} paused download{(added == 1 ? "" : "s")}; skipped {skipped} invalid or duplicate entries.");
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or JsonException)
        {
            MessageBox.Show(this, $"The queue backup could not be imported.\n\n{exception.Message}",
                "Queue import failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private bool TryValidateImportedItem(DownloadItem imported, out DownloadItem? item)
    {
        item = null;
        if (string.IsNullOrWhiteSpace(imported.Url)
            || imported.Url.Length > 4096
            || !Uri.TryCreate(imported.Url, UriKind.Absolute, out var uri)
            || !(uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
                || uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
            || string.IsNullOrWhiteSpace(uri.Host))
            return false;

        var formatSelector = imported.MediaFormatSelector;
        if (formatSelector is { Length: > 512 }
            || (formatSelector is not null && formatSelector.IndexOfAny(['\r', '\n', '\0']) >= 0)
            || (!string.IsNullOrWhiteSpace(formatSelector) && !IsYouTubePage(uri)))
            return false;

        var fileName = string.IsNullOrWhiteSpace(imported.FileName)
            ? "download"
            : Path.GetFileName(imported.FileName);
        item = new DownloadItem
        {
            Id = Guid.NewGuid(),
            Url = uri.AbsoluteUri,
            FileName = DownloadFileName.Clean(fileName),
            Destination = _downloadDirectory,
            Status = "Paused",
            MediaFormatSelector = formatSelector,
            MediaQualityLabel = imported.MediaQualityLabel,
            FrameRateLabel = imported.FrameRateLabel,
            AudioQualityLabel = imported.AudioQualityLabel,
            SubtitleLanguages = imported.SubtitleLanguages?.Where(language =>
                !string.IsNullOrWhiteSpace(language) && language.Length <= 35).Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? [],
            IncludeAutomaticSubtitles = imported.IncludeAutomaticSubtitles,
            OutputContainer = imported.OutputContainer,
            SkipIfExists = imported.SkipIfExists,
            AudioLanguage = imported.AudioLanguage,
            MirrorUrls = imported.MirrorUrls?.Where(value =>
                Uri.TryCreate(value, UriKind.Absolute, out var mirror)
                && mirror.Scheme is "http" or "https"
                && !string.IsNullOrWhiteSpace(mirror.Host))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList() ?? [],
            ExpectedSha256 = imported.ExpectedSha256 is { Length: 64 } hash
                && hash.All(Uri.IsHexDigit)
                    ? hash.ToLowerInvariant()
                    : null,
            AddedAt = imported.AddedAt
        };
        return true;
    }

    private async void AddUrls(string text)
    {
        if (_closing)
            return;

        var urls = text.Split(
            new[] { '\r', '\n', ' ', '\t' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var added = 0;
        var rejected = new List<string>();
        var mediaUrls = new List<Uri>();
        var metalinkUrls = new List<Uri>();
        foreach (var value in urls)
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https")
                || string.IsNullOrWhiteSpace(uri.Host))
            {
                rejected.Add(value);
                continue;
            }

            if (IsYouTubePage(uri))
            {
                if (YouTubeLinkClassifier.Classify(uri) == YouTubeLinkKind.Unsupported)
                {
                    rejected.Add(value);
                    continue;
                }
                if (!_items.Any(item => string.Equals(item.Url, uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase))
                    && !mediaUrls.Any(existing => string.Equals(existing.AbsoluteUri, uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))
                    mediaUrls.Add(uri);
                continue;
            }

            var extension = Path.GetExtension(uri.AbsolutePath);
            if (extension.Equals(".meta4", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".metalink", StringComparison.OrdinalIgnoreCase))
            {
                if (!metalinkUrls.Any(existing => string.Equals(existing.AbsoluteUri, uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))
                    metalinkUrls.Add(uri);
                continue;
            }

            if (_items.Any(item => string.Equals(item.Url, uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))
                continue;

            var item = new DownloadItem
            {
                Url = uri.AbsoluteUri,
                FileName = DownloadFileName.FromUrl(uri),
                Destination = _downloadDirectory
            };
            WatchItem(item);
            _items.Insert(0, item);
            added++;
        }

        if (added > 0)
        {
            UrlInput.Clear();
            SaveState();
            UpdateView();
            SetFooter(added == 1 ? "Added 1 link to your queue." : $"Added {added} links to your queue.");
            if (_items.Count == added && added == 1)
                StartItem(_items[0]);
        }

        if (rejected.Count > 0)
        {
            MessageBox.Show(
                this,
                $"Only direct HTTP/HTTPS file links, Metalink files, and supported YouTube video pages are accepted. These entries were skipped:\n\n{string.Join("\n", rejected.Take(8))}",
                "Some links were not added",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        else if (added == 0 && mediaUrls.Count == 0 && metalinkUrls.Count == 0)
        {
            SetFooter(urls.Length == 0 ? "Paste a direct link to add a download." : "That link is already in your queue.");
        }

        if (mediaUrls.Count > 0 || metalinkUrls.Count > 0)
            UrlInput.Clear();
        foreach (var mediaUrl in mediaUrls)
            await AddYouTubeSourceAsync(mediaUrl);
        foreach (var metalinkUrl in metalinkUrls)
            await AddMetalinkAsync(metalinkUrl);
    }

    private async Task AddMetalinkAsync(Uri source)
    {
        try
        {
            SetFooter("Reading Metalink metadata and validating available mirrors…");
            var files = await MetalinkService.GetFilesAsync(source, _lifetime.Token);
            var added = 0;
            foreach (var file in files)
            {
                if (_items.Any(item => item.MirrorUrls
                    .Append(item.Url)
                    .Any(url => file.Mirrors.Contains(url, StringComparer.OrdinalIgnoreCase))))
                    continue;

                var item = new DownloadItem
                {
                    Url = file.Mirrors[0],
                    MirrorUrls = file.Mirrors.Skip(1).ToList(),
                    ExpectedSha256 = file.Sha256,
                    FileName = file.Name,
                    Destination = _downloadDirectory,
                    TotalBytes = file.Size,
                    SkipIfExists = true
                };
                WatchItem(item);
                _items.Insert(0, item);
                added++;
            }

            SaveState();
            UpdateView();
            SetFooter(added == 0
                ? "All files in that Metalink document are already in your queue."
                : $"Added {added} Metalink file{(added == 1 ? "" : "s")} to the queue.");
            if (_items.Count == added && added == 1)
                StartItem(_items[0]);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is HttpRequestException
            or IOException
            or InvalidDataException
            or UnauthorizedAccessException
            or System.Xml.XmlException)
        {
            SetFooter($"Could not read that Metalink file: {exception.Message}");
            MessageBox.Show(
                this,
                $"GoatDM could not read this Metalink file.\n\n{exception.Message}",
                "Metalink could not be prepared",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private async Task AddYouTubeSourceAsync(Uri mediaUrl)
    {
        Interlocked.Increment(ref _pendingMediaOperations);
        var gateAcquired = false;
        try
        {
            await _mediaLinkGate.WaitAsync(_lifetime.Token);
            gateAcquired = true;
            if (_closing)
                return;

            var tools = _mediaToolsInstaller.FindInstalled();
            if (tools is null)
            {
                var answer = MessageBox.Show(
                    this,
                    "YouTube support needs yt-dlp, Deno, and FFmpeg. GoatDM will download and verify these open-source tools from their official release sources (about 200 MB) into your local app data. This happens only after you add a YouTube link. Continue?",
                    "Set up YouTube support",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);
                if (answer != MessageBoxResult.Yes)
                {
                    SetFooter("YouTube support setup was cancelled.");
                    return;
                }

                tools = await _mediaToolsInstaller.InstallAsync(
                    new Progress<string>(message => SetFooter(message)),
                    _lifetime.Token);
            }

            var linkKind = YouTubeLinkClassifier.Classify(mediaUrl);
            if (linkKind == YouTubeLinkKind.Unsupported)
            {
                SetFooter("That YouTube page is not a recognized video or playlist link.");
                return;
            }

            if (linkKind == YouTubeLinkKind.Playlist)
            {
                SetFooter("Reading playlist entries for review…");
                var playlist = await _mediaDownloadService.GetPlaylistInfoAsync(
                    mediaUrl.AbsoluteUri,
                    tools,
                    _lifetime.Token);
                var review = new PlaylistReviewWindow(
                    playlist,
                    _qualityPresets,
                    _defaultQualityPresetName,
                    _subscriptions.Any(subscription => string.Equals(
                        subscription.Url,
                        mediaUrl.AbsoluteUri,
                        StringComparison.OrdinalIgnoreCase))) { Owner = this };
                if (review.ShowDialog() != true || review.SelectedPreset is not MediaQualityPreset preset)
                    return;

                AddPlaylistEntries(review.SelectedEntries, preset);
                if (review.SubscribeToPlaylist)
                    SaveSubscription(mediaUrl, preset, review.SubscriptionIntervalHours);
                return;
            }

            SetFooter(_smartModeEnabled
                ? "Detecting video formats and applying your Smart Mode preset…"
                : "Checking available video, frame-rate, and audio formats…");
            var mediaInfo = await _mediaDownloadService.GetVideoInfoAsync(
                mediaUrl.AbsoluteUri,
                tools,
                _lifetime.Token);
            if (_smartModeEnabled)
            {
                AddSmartModeVideo(mediaUrl, mediaInfo);
                return;
            }

            var dialog = new VideoOptionsWindow(
                mediaInfo,
                _qualityPresets,
                _defaultQualityPresetName) { Owner = this };
            var dialogResult = dialog.ShowDialog();
            _qualityPresets = dialog.QualityPresets.ToList();
            if (dialog.DefaultPresetWasChanged || dialogResult == true)
                _defaultQualityPresetName = dialog.DefaultQualityPresetName;
            SaveState();
            if (dialogResult != true || dialog.Selection is not VideoDownloadSelection selection)
                return;

            var title = DownloadFileName.Clean(mediaInfo.Title);
            var item = new DownloadItem
            {
                Url = mediaUrl.AbsoluteUri,
                FileName = $"{title} [{mediaInfo.Id}].{selection.OutputExtension}",
                Destination = _downloadDirectory,
                MediaFormatSelector = selection.FormatSelector,
                MediaQualityLabel = selection.VideoQuality,
                FrameRateLabel = selection.FrameRate,
                AudioQualityLabel = selection.AudioQuality,
                SubtitleLanguages = selection.Subtitles.Select(subtitle => subtitle.LanguageCode).ToList(),
                IncludeAutomaticSubtitles = selection.IncludeAutomaticSubtitles,
                OutputContainer = selection.OutputContainer,
                AudioLanguage = selection.AudioLanguage,
                SkipIfExists = selection.SkipExisting
            };
            QueueMediaItem(item, $"Added {item.FileName} with the selected media quality.");
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is HttpRequestException
            or IOException
            or InvalidDataException
            or InvalidOperationException
            or JsonException
            or Win32Exception
            or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            SetFooter($"Could not prepare that YouTube link: {exception.Message}");
            MessageBox.Show(
                this,
                $"GoatDM could not prepare this YouTube download.\n\n{exception.Message}",
                "YouTube support could not be prepared",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            if (gateAcquired)
                _mediaLinkGate.Release();
            Interlocked.Decrement(ref _pendingMediaOperations);
        }
    }

    private static bool IsYouTubePage(Uri uri)
    {
        var host = uri.IdnHost;
        return host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase)
            || host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("youtube-nocookie.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".youtube-nocookie.com", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsYouTubePlaylist(Uri uri) =>
        YouTubeLinkClassifier.Classify(uri) == YouTubeLinkKind.Playlist;

    private void AddSmartModeVideo(Uri mediaUrl, VideoMediaInfo mediaInfo)
    {
        var preset = _qualityPresets.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, _defaultQualityPresetName, StringComparison.OrdinalIgnoreCase))
            ?? _qualityPresets.FirstOrDefault()
            ?? MediaQualityPreset.Defaults[0];
        if (!preset.AudioOnly && mediaInfo.Resolutions.Count == 0)
            throw new InvalidDataException(
                "The saved Smart Mode preset requests video, but this source only exposes audio. Choose an Audio only preset.");

        var audioOnlyTrack = preset.AudioOnly
            ? mediaInfo.AudioTracks
                .Where(track => preset.MaxAudioBitrate is not double cap || track.Bitrate is null || track.Bitrate <= cap)
                .Where(track => string.IsNullOrWhiteSpace(preset.AudioLanguage)
                    || string.Equals(track.LanguageCode, preset.AudioLanguage, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(track => track.Bitrate ?? 0)
                .FirstOrDefault()
                ?? mediaInfo.AudioTracks.OrderByDescending(track => track.Bitrate ?? 0).FirstOrDefault()
            : null;
        if (preset.AudioOnly && audioOnlyTrack is null)
            throw new InvalidDataException("This video does not expose a compatible audio-only format.");

        var item = new DownloadItem
        {
            Url = mediaUrl.AbsoluteUri,
            FileName = $"{DownloadFileName.Clean(mediaInfo.Title)} [{mediaInfo.Id}].{(preset.AudioOnly ? audioOnlyTrack!.Extension : preset.EffectiveOutputContainer)}",
            Destination = _downloadDirectory,
            MediaFormatSelector = preset.AudioOnly && !string.IsNullOrWhiteSpace(audioOnlyTrack!.FormatId)
                ? audioOnlyTrack.FormatId
                : preset.CreateFormatSelector(),
            MediaQualityLabel = preset.AudioOnly
                ? "Audio only"
                : preset.MaxHeight is int height ? $"Up to {height}p" : "Best available",
            FrameRateLabel = preset.MaxFrameRate is double frameRate
                ? $"Up to {frameRate:0.#} fps"
                : "Best available frame rate",
            AudioQualityLabel = audioOnlyTrack?.Label
                ?? (preset.MaxAudioBitrate is double bitrate ? $"Up to {bitrate:0} kbps" : "Best available audio"),
            OutputContainer = preset.EffectiveOutputContainer,
            AudioLanguage = preset.AudioLanguage,
            SubtitleLanguages = preset.SubtitleLanguages?.ToList() ?? [],
            IncludeAutomaticSubtitles = preset.IncludeAutomaticSubtitles,
            SkipIfExists = preset.SkipExisting
        };
        QueueMediaItem(item, $"Smart Mode applied “{preset.Name}” and queued {item.FileName}.");
    }

    private void QueueMediaItem(DownloadItem item, string footer)
    {
        WatchItem(item);
        _items.Insert(0, item);
        SaveState();
        UpdateView();
        SetFooter(footer);
        StartItem(item);
    }

    private void SmartModeToggle_Click(object sender, RoutedEventArgs e)
    {
        _smartModeEnabled = SmartModeToggle.IsChecked == true;
        UpdateSmartModeToggle();
        SaveState();
        SetFooter(_smartModeEnabled
            ? $"Smart Mode is on; recognized videos use “{_defaultQualityPresetName ?? "Best available"}”. Playlists still open for review."
            : "Smart Mode is off; video links open the format selection dialog.");
    }

    private void UpdateSmartModeToggle()
    {
        if (SmartModeToggle is null)
            return;
        SmartModeToggle.IsChecked = _smartModeEnabled;
        SmartModeToggle.Content = _smartModeEnabled ? "Smart Mode · On" : "Smart Mode";
        SmartModeToggle.ToolTip = _smartModeEnabled
            ? $"Use “{_defaultQualityPresetName ?? "Best available"}” automatically for recognized videos. Playlists still open for review."
            : "Apply the saved media preset automatically to recognized videos. Playlists still open for review.";
    }

    private void AddPlaylistEntries(IReadOnlyList<PlaylistEntry> entries, MediaQualityPreset preset)
    {
        var added = 0;
        foreach (var entry in entries)
        {
            if (_items.Any(item => string.Equals(item.Url, entry.Url, StringComparison.OrdinalIgnoreCase)))
                continue;

            var item = new DownloadItem
            {
                Url = entry.Url,
                FileName = $"{DownloadFileName.Clean(entry.Title)} [{entry.Id}].{(preset.AudioOnly ? "m4a" : preset.EffectiveOutputContainer)}",
                Destination = _downloadDirectory,
                MediaFormatSelector = preset.CreateFormatSelector(),
                MediaQualityLabel = preset.AudioOnly ? "Audio only" : preset.MaxHeight is int height ? $"Up to {height}p" : "Best available",
                FrameRateLabel = preset.MaxFrameRate is double frameRate ? $"Up to {frameRate:0.#} fps" : "Best available frame rate",
                AudioQualityLabel = preset.MaxAudioBitrate is double bitrate ? $"Up to {bitrate:0} kbps" : "Best available audio",
                OutputContainer = preset.EffectiveOutputContainer,
                AudioLanguage = preset.AudioLanguage,
                SubtitleLanguages = preset.SubtitleLanguages?.ToList() ?? [],
                IncludeAutomaticSubtitles = preset.IncludeAutomaticSubtitles,
                SkipIfExists = preset.SkipExisting
            };
            WatchItem(item);
            _items.Insert(0, item);
            added++;
        }

        SaveState();
        UpdateView();
        SetFooter(added == 0
            ? "All selected playlist videos are already in your queue."
            : $"Added {added} playlist video{(added == 1 ? "" : "s")} to the queue.");
    }

    private void SaveSubscription(Uri url, MediaQualityPreset preset, int intervalHours)
    {
        var subscription = _subscriptions.FirstOrDefault(existing =>
            string.Equals(existing.Url, url.AbsoluteUri, StringComparison.OrdinalIgnoreCase));
        if (subscription is null)
        {
            subscription = new MediaSubscription { Url = url.AbsoluteUri };
            _subscriptions.Add(subscription);
        }

        subscription.PresetName = preset.Name;
        subscription.IntervalHours = intervalHours is 1 or 6 or 12 or 24 ? intervalHours : 6;
        subscription.LastCheckedUtc = DateTime.UtcNow;
        subscription.IsEnabled = true;
        SaveState();
        UpdateSubscriptionTimer();
        SetFooter($"Subscribed to “{preset.Name}”; GoatDM will check this public playlist every {subscription.IntervalHours} hours while open.");
    }

    private void UpdateSubscriptionTimer()
    {
        if (_subscriptions.Any(subscription => subscription.IsEnabled))
            _subscriptionTimer.Start();
        else
            _subscriptionTimer.Stop();
    }

    private async Task PollSubscriptionsAsync()
    {
        if (_closing || _subscriptionPollRunning)
            return;

        var dueSubscriptions = _subscriptions
            .Where(subscription => subscription.IsDue(DateTime.UtcNow))
            .ToList();
        if (dueSubscriptions.Count == 0)
            return;

        _subscriptionPollRunning = true;
        Interlocked.Increment(ref _pendingSubscriptionPolls);
        try
        {
            var tools = _mediaToolsInstaller.FindInstalled();
            if (tools is null)
            {
                SetFooter("Playlist subscriptions need the media tools installed; add a video link to set them up.");
                return;
            }

            foreach (var subscription in dueSubscriptions)
            {
                var gateAcquired = false;
                try
                {
                    await _mediaLinkGate.WaitAsync(_lifetime.Token);
                    gateAcquired = true;
                    if (_closing)
                        return;

                    var playlist = await _mediaDownloadService.GetPlaylistInfoAsync(
                        subscription.Url,
                        tools,
                        _lifetime.Token);
                    var preset = _qualityPresets.FirstOrDefault(candidate =>
                        string.Equals(candidate.Name, subscription.PresetName, StringComparison.OrdinalIgnoreCase))
                        ?? _qualityPresets.FirstOrDefault()
                        ?? MediaQualityPreset.Defaults[0];
                    AddPlaylistEntries(playlist.Entries, preset);
                    subscription.LastCheckedUtc = DateTime.UtcNow;
                    SaveState();
                }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception) when (exception is HttpRequestException
                    or IOException
                    or InvalidOperationException
                    or JsonException)
                {
                    SetFooter($"Could not check a playlist subscription: {exception.Message}");
                }
                finally
                {
                    if (gateAcquired)
                        _mediaLinkGate.Release();
                }
            }
        }
        finally
        {
            _subscriptionPollRunning = false;
            Interlocked.Decrement(ref _pendingSubscriptionPolls);
        }
    }

    private void ManageSubscriptions_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new PlaylistSubscriptionsWindow(_subscriptions) { Owner = this };
        if (dialog.ShowDialog() != true)
            return;

        _subscriptions.Clear();
        _subscriptions.AddRange(dialog.Subscriptions);
        SaveState();
        UpdateSubscriptionTimer();
        SetFooter(_subscriptions.Count == 0
            ? "Playlist subscriptions removed."
            : $"Saved {_subscriptions.Count} playlist subscription{(_subscriptions.Count == 1 ? "" : "s")}.");
    }

    private void Filter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton button || button.Tag is not string filter)
            return;

        _filter = filter;
        AllFilter.IsChecked = filter == "All";
        ActiveFilter.IsChecked = filter == "Active";
        CompletedFilter.IsChecked = filter == "Completed";
        FailedFilter.IsChecked = filter == "Failed";
        DownloadsNav.IsChecked = filter != "Completed";
        HistoryNav.IsChecked = filter == "Completed";
        RefreshVisibleItems();
    }

    private void DownloadsNav_Click(object sender, RoutedEventArgs e)
    {
        AllFilter.IsChecked = true;
        ActiveFilter.IsChecked = false;
        CompletedFilter.IsChecked = false;
        FailedFilter.IsChecked = false;
        DownloadsNav.IsChecked = true;
        HistoryNav.IsChecked = false;
        _filter = "All";
        RefreshVisibleItems();
    }

    private void HistoryNav_Click(object sender, RoutedEventArgs e)
    {
        AllFilter.IsChecked = false;
        ActiveFilter.IsChecked = false;
        CompletedFilter.IsChecked = true;
        FailedFilter.IsChecked = false;
        DownloadsNav.IsChecked = false;
        HistoryNav.IsChecked = true;
        _filter = "Completed";
        RefreshVisibleItems();
    }

    private bool MatchesCurrentFilter(object value)
    {
        if (value is not DownloadItem item)
            return false;

        var matchesFilter = _filter switch
        {
            "Active" => item.Status is "Downloading" or "Queued" or "Paused" or "Scheduled",
            "Completed" => item.Status == "Completed",
            "Failed" => item.Status == "Failed",
            _ => true
        };
        if (!matchesFilter)
            return false;
        if (_categoryFilter != "All"
            && !item.CategoryLabel.Equals(_categoryFilter, StringComparison.OrdinalIgnoreCase))
            return false;

        var query = SearchInput?.Text?.Trim();
        return string.IsNullOrEmpty(query)
            || item.FileName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.SourceDisplay.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.Url.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void SearchInput_TextChanged(object sender, TextChangedEventArgs e) => RefreshVisibleItems();

    private void CategoryFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CategoryFilterBox.SelectedItem is ComboBoxItem { Tag: string category })
        {
            _categoryFilter = category;
            RefreshVisibleItems();
        }
    }

    private void SortFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_downloadsView is null
            || SortFilterBox.SelectedItem is not ComboBoxItem { Tag: string sortMode })
            return;

        _sortMode = sortMode;
        _downloadsView.SortDescriptions.Clear();
        switch (sortMode)
        {
            case "Oldest":
                _downloadsView.SortDescriptions.Add(
                    new System.ComponentModel.SortDescription(nameof(DownloadItem.AddedAt), ListSortDirection.Ascending));
                break;
            case "Name":
                _downloadsView.SortDescriptions.Add(
                    new System.ComponentModel.SortDescription(nameof(DownloadItem.FileName), ListSortDirection.Ascending));
                break;
            case "Size":
                _downloadsView.SortDescriptions.Add(
                    new System.ComponentModel.SortDescription(nameof(DownloadItem.BytesReceived), ListSortDirection.Descending));
                break;
            default:
                _downloadsView.SortDescriptions.Add(
                    new System.ComponentModel.SortDescription(nameof(DownloadItem.AddedAt), ListSortDirection.Descending));
                break;
        }
        RefreshVisibleItems();
    }

    private void RefreshVisibleItems()
    {
        _downloadsView?.Refresh();
        UpdateView();
    }

    private void UpdateView()
    {
        UpdateSummary();
        if (_downloadsView is null)
            return;

        var hasVisibleItems = _downloadsView.Cast<object>().Any();
        EmptyState.Visibility = hasVisibleItems ? Visibility.Collapsed : Visibility.Visible;
        EmptyTitle.Text = _items.Count == 0
            ? "Your queue is clear."
            : "Nothing to see here.";
        EmptySubtitle.Text = _items.Count == 0
            ? "Paste a direct file URL or YouTube link above and GoatDM will take it from here."
            : "Try another filter or search for a different download.";
    }

    private void UpdateSummary()
    {
        if (QueueSummary is null)
            return;

        var active = _items.Count(item => item.Status == "Downloading");
        QueueSummary.Text = active == 0
            ? $"{_items.Count} download{(_items.Count == 1 ? "" : "s")}"
            : $"{_items.Count} downloads · {active} active";
        AllCount.Text = _items.Count.ToString();
        NavCountText.Text = _items.Count.ToString();
    }

    private void StartQueue_Click(object sender, RoutedEventArgs e) => StartQueue();

    private void StartQueue()
    {
        foreach (var item in _items.Where(item => item.Status is "Queued" or "Paused" or "Failed" or "Scheduled").ToList())
        {
            item.ScheduledAt = null;
            item.Status = "Queued";
            StartItem(item);
        }
        SetFooter($"Queue started · up to {_maxConcurrentDownloads} download{(_maxConcurrentDownloads == 1 ? "" : "s")} at once.");
    }

    private void ScheduleQueue_Click(object sender, RoutedEventArgs e)
    {
        var candidates = _items.Where(item => item.Status is "Queued" or "Paused" or "Failed" or "Scheduled").ToList();
        if (candidates.Count == 0)
        {
            SetFooter("There are no queued downloads to schedule.");
            return;
        }

        var dialog = new QueueScheduleWindow { Owner = this };
        if (dialog.ShowDialog() != true)
            return;

        foreach (var item in candidates)
        {
            item.ScheduledAt = dialog.ScheduledAt;
            item.Status = "Scheduled";
            StartItem(item);
        }
        SaveState();
        UpdateView();
        SetFooter($"{candidates.Count} download{(candidates.Count == 1 ? "" : "s")} scheduled for {dialog.ScheduledAt:g}.");
    }

    private async void StartItem(DownloadItem item)
    {
        if (_closing || _active.ContainsKey(item.Id))
            return;

        var cancellation = new CancellationTokenSource();
        _active[item.Id] = cancellation;
        var slotAcquired = false;
        try
        {
            if (item.ScheduledAt is DateTime)
            {
                item.Status = "Scheduled";
                while (item.ScheduledAt is DateTime scheduledAt && DateTime.Now < scheduledAt)
                {
                    var remaining = scheduledAt - DateTime.Now;
                    await Task.Delay(remaining > TimeSpan.FromMinutes(1)
                        ? TimeSpan.FromMinutes(1)
                        : remaining, cancellation.Token);
                }
            }
            item.ScheduledAt = null;
            item.Status = "Downloading";
            item.Error = null;
            item.BytesPerSecond = 0;
            SaveState();

            await AcquireQueueSlotAsync(cancellation.Token);
            slotAcquired = true;
            var progress = new Progress<DownloadProgress>(report =>
            {
                if (_closing)
                    return;
                if (report.BytesReceived is long bytesReceived)
                    item.BytesReceived = bytesReceived;
                if (report.TotalBytes is > 0 || item.TotalBytes is null)
                    item.TotalBytes = report.TotalBytes;
                item.ReportedProgressPercent = report.Percent;
                item.BytesPerSecond = report.BytesPerSecond;
            });
            if (item.IsMediaDownload)
            {
                var tools = _mediaToolsInstaller.FindInstalled()
                    ?? throw new InvalidOperationException(
                        "The verified media tools are missing. Add the video link again to repair YouTube support.");
                await _mediaDownloadService.DownloadAsync(
                    item,
                    tools,
                    progress,
                    cancellation.Token,
                    _maxMegabytesPerSecond,
                    _globalMaxMegabytesPerSecond,
                    _maxConcurrentDownloads);
            }
            else
            {
                await _downloadService.DownloadAsync(
                    item,
                    progress,
                    cancellation.Token,
                    _connectionsPerDownload,
                    _maxMegabytesPerSecond,
                    _globalRateLimiter,
                    message =>
                    {
                        if (!_closing)
                            SetFooter($"{item.FileName}: {message}");
                    });
            }
            item.Status = "Completed";
            item.Error = null;
            SetFooter($"Saved {item.FileName} to your download folder.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            item.Status = "Paused";
            item.ScheduledAt = null;
            item.BytesPerSecond = 0;
            SetFooter($"Paused {item.FileName}. Your partial file is safe.");
        }
        catch (HttpRequestException exception)
        {
            item.Status = "Failed";
            item.Error = exception.Message;
            SetFooter(exception.Message);
        }
        catch (IOException exception)
        {
            item.Status = "Failed";
            item.Error = exception.Message;
            SetFooter($"Could not write the file: {exception.Message}");
        }
        catch (UnauthorizedAccessException exception)
        {
            item.Status = "Failed";
            item.Error = exception.Message;
            SetFooter($"Access was denied while saving {item.FileName}: {exception.Message}");
        }
        catch (InvalidOperationException exception)
        {
            item.Status = "Failed";
            item.Error = exception.Message;
            SetFooter(exception.Message);
        }
        catch (Win32Exception exception)
        {
            item.Status = "Failed";
            item.Error = exception.Message;
            SetFooter($"The download engine could not start: {exception.Message}");
        }
        catch (System.Security.SecurityException exception)
        {
            item.Status = "Failed";
            item.Error = exception.Message;
            SetFooter($"Windows blocked the download operation: {exception.Message}");
        }
        finally
        {
            if (slotAcquired)
                ReleaseQueueSlot();
            _active.Remove(item.Id);
            cancellation.Dispose();
            SaveState();
            UpdateView();
        }
    }

    private async Task AcquireQueueSlotAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            await _slots.WaitAsync(cancellationToken);
            lock (_slotLock)
            {
                if (_activeDownloadCount < _maxConcurrentDownloads)
                {
                    _activeDownloadCount++;
                    return;
                }
            }
            _slots.Release();
            await Task.Delay(100, cancellationToken);
        }
    }

    private void ReleaseQueueSlot()
    {
        lock (_slotLock)
            _activeDownloadCount--;
        _slots.Release();
    }

    private void PauseRow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DownloadItem item)
            PauseItem(item);
    }

    private void PauseItem(DownloadItem item)
    {
        if (_active.TryGetValue(item.Id, out var cancellation))
        {
            cancellation.Cancel();
            return;
        }

        if (item.Status is "Queued" or "Failed" or "Scheduled")
        {
            item.ScheduledAt = null;
            item.Status = "Paused";
            SaveState();
        }
    }

    private void ResumeRow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DownloadItem item)
            ResumeItem(item);
    }

    private void ResumeItem(DownloadItem item)
    {
        if (item.Status == "Completed")
        {
            SetFooter("That download is already complete.");
            return;
        }
        item.ScheduledAt = null;
        item.Status = "Queued";
        StartItem(item);
    }

    private void RemoveRow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DownloadItem item)
            RemoveItem(item);
    }

    private void RemoveItem(DownloadItem item)
    {
        if (_active.TryGetValue(item.Id, out var cancellation))
        {
            cancellation.Cancel();
            _ = RemoveAfterPauseAsync(item);
            return;
        }

        _items.Remove(item);
        item.PropertyChanged -= DownloadItem_PropertyChanged;
        SaveState();
        UpdateView();
        SetFooter("Removed from the list. Any partial file was kept.");
    }

    private async Task RemoveAfterPauseAsync(DownloadItem item)
    {
        while (_active.ContainsKey(item.Id))
            await Task.Delay(40);
        if (_closing)
            return;
        RemoveItem(item);
    }

    private void OpenRow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DownloadItem item)
            OpenItem(item);
    }

    private static void OpenItem(DownloadItem item)
    {
        var path = Path.Combine(item.Destination, item.FileName);
        if (item.Status == "Completed" && File.Exists(path))
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return;
        }
        if (Directory.Exists(item.Destination))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => OpenDownloadFolder();

    private void OpenDownloadFolder()
    {
        Directory.CreateDirectory(_downloadDirectory);
        Process.Start(new ProcessStartInfo(_downloadDirectory) { UseShellExecute = true });
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new PreferencesWindow(
            _downloadDirectory,
            _maxConcurrentDownloads,
            _connectionsPerDownload,
            _maxMegabytesPerSecond,
            _globalMaxMegabytesPerSecond,
            _qualityPresets,
            _defaultQualityPresetName) { Owner = this };
        if (dialog.ShowDialog() != true)
            return;

        _downloadDirectory = dialog.DownloadDirectory;
        _maxConcurrentDownloads = dialog.MaxConcurrentDownloads;
        _connectionsPerDownload = dialog.ConnectionsPerDownload;
        _maxMegabytesPerSecond = dialog.MaxMegabytesPerSecond;
        _globalMaxMegabytesPerSecond = dialog.GlobalMaxMegabytesPerSecond;
        _globalRateLimiter.SetLimit(_globalMaxMegabytesPerSecond);
        _defaultQualityPresetName = dialog.DefaultQualityPresetName;
        UpdateSmartModeToggle();
        SaveState();
        SetFooter("Your download folder, queue limit, and quality preference were saved.");
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
        UpdateWindowStateGlyph();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void MainWindow_StateChanged(object? sender, EventArgs e) => UpdateWindowStateGlyph();

    private void UpdateWindowStateGlyph()
    {
        var maximized = WindowState == WindowState.Maximized;
        MaximizeGlyph.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
        RestoreGlyph.Visibility = maximized ? Visibility.Visible : Visibility.Collapsed;
        MaximizeButton.ToolTip = maximized ? "Restore" : "Maximize";
    }

    private void DownloadList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DownloadList.SelectedItem is DownloadItem item && !string.IsNullOrWhiteSpace(item.Error))
            SetFooter(item.Error);
    }

    private List<DownloadItem> GetSelectedItems() =>
        DownloadList.SelectedItems.Cast<DownloadItem>().ToList();

    private void PauseSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedItems();
        foreach (var item in selected)
            PauseItem(item);
        SetFooter($"Paused {selected.Count} selected download{(selected.Count == 1 ? "" : "s")}.");
    }

    private void ResumeSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedItems();
        foreach (var item in selected.Where(item => item.Status is not "Completed"))
            ResumeItem(item);
        SetFooter($"Resumed {selected.Count(item => item.Status != "Completed")} selected download{(selected.Count == 1 ? "" : "s")}.");
    }

    private void RemoveSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedItems();
        foreach (var item in selected)
            RemoveItem(item);
        SetFooter($"Removed {selected.Count} selected download{(selected.Count == 1 ? "" : "s")} from the list.");
    }

    private void MoveSelectedUp_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedItems().ToHashSet();
        foreach (var index in Enumerable.Range(0, _items.Count)
                     .Where(index => selected.Contains(_items[index]))
                     .ToList())
        {
            if (index > 0 && !selected.Contains(_items[index - 1]))
                _items.Move(index, index - 1);
        }
        SaveState();
    }

    private void MoveSelectedDown_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedItems().ToHashSet();
        foreach (var index in Enumerable.Range(0, _items.Count)
                     .Where(index => selected.Contains(_items[index]))
                     .Reverse()
                     .ToList())
        {
            if (index < _items.Count - 1 && !selected.Contains(_items[index + 1]))
                _items.Move(index, index + 1);
        }
        SaveState();
    }

    private void MoveSelectedToTop_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedItems().ToHashSet();
        if (selected.Count == 0)
            return;

        var orderedSelection = _items.Where(selected.Contains).ToList();
        foreach (var item in orderedSelection)
            _items.Remove(item);
        for (var index = 0; index < orderedSelection.Count; index++)
            _items.Insert(index, orderedSelection[index]);
        SaveState();
    }

    private void SetFooter(string message)
    {
        if (!_closing && FooterText is not null)
            FooterText.Text = message;
    }

    private void SaveState()
    {
        try
        {
            Directory.CreateDirectory(_dataDirectory);
            var historyTemp = _historyPath + ".tmp";
            File.WriteAllText(historyTemp, JsonSerializer.Serialize(_items.ToList(), JsonOptions));
            File.Move(historyTemp, _historyPath, true);

            var settingsTemp = _settingsPath + ".tmp";
            File.WriteAllText(
                settingsTemp,
                JsonSerializer.Serialize(new AppSettings(
                    _downloadDirectory,
                    _maxConcurrentDownloads,
                    _connectionsPerDownload,
                    _maxMegabytesPerSecond,
                    _globalMaxMegabytesPerSecond,
                    _qualityPresets,
                    _defaultQualityPresetName,
                    _subscriptions,
                    _smartModeEnabled), JsonOptions));
            File.Move(settingsTemp, _settingsPath, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SetFooter($"Could not save GoatDM data: {exception.Message}");
        }
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
            return;

        e.Cancel = true;
        if (_closing)
            return;
        _closing = true;
        _subscriptionTimer.Stop();
        _lifetime.Cancel();
        foreach (var cancellation in _active.Values)
            cancellation.Cancel();

        try
        {
            while (_active.Count > 0
                || Volatile.Read(ref _pendingMediaOperations) > 0
                || Volatile.Read(ref _pendingSubscriptionPolls) > 0)
                await Task.Delay(50);
        }
        finally
        {
            SaveState();
            _downloadService.Dispose();
            _slots.Dispose();
            _mediaLinkGate.Dispose();
            _lifetime.Dispose();
            _allowClose = true;
            Close();
        }
    }

    private static string GetPartialPath(DownloadItem item) =>
        Path.Combine(item.Destination, item.FileName + ".part");

    private sealed record AppSettings(
        string DownloadDirectory,
        int MaxConcurrentDownloads = 3,
        int ConnectionsPerDownload = 4,
        int MaxMegabytesPerSecond = 0,
        int GlobalMaxMegabytesPerSecond = 0,
        List<MediaQualityPreset>? QualityPresets = null,
        string? DefaultQualityPresetName = "Best available",
        List<MediaSubscription>? Subscriptions = null,
        bool SmartModeEnabled = false);
}
