using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;

namespace GoatDM;

public sealed partial class VideoOptionsWindow : Window
{
    private readonly VideoMediaInfo _mediaInfo;
    private readonly List<MediaQualityPreset> _presets;
    private readonly ObservableCollection<MediaSubtitleOptionEntry> _subtitleEntries = [];
    private bool _applyingPreset;

    internal VideoDownloadSelection? Selection { get; private set; }
    internal IReadOnlyList<MediaQualityPreset> QualityPresets => _presets;
    internal string? DefaultQualityPresetName { get; private set; }
    internal bool DefaultPresetWasChanged { get; private set; }

    internal VideoOptionsWindow(
        VideoMediaInfo mediaInfo,
        IReadOnlyList<MediaQualityPreset> presets,
        string? defaultPresetName)
    {
        InitializeComponent();
        _mediaInfo = mediaInfo;
        _presets = presets.ToList();
        PresetBox.ItemsSource = _presets;
        SubtitleList.ItemsSource = _subtitleEntries;
        foreach (var subtitle in mediaInfo.Subtitles)
            _subtitleEntries.Add(new MediaSubtitleOptionEntry(subtitle));
        SubtitlePanel.Visibility = _subtitleEntries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SubtitleList.Visibility = Visibility.Collapsed;
        VideoTitle.Text = mediaInfo.Title;
        VideoSource.Text = mediaInfo.Uploader
            + (mediaInfo.Duration is TimeSpan duration ? $" · {duration:hh\\:mm\\:ss}" : "");

        foreach (var resolution in mediaInfo.Resolutions)
            QualityBox.Items.Add(resolution);
        AudioLanguageBox.Items.Add("(Any language)");
        foreach (var language in mediaInfo.AudioTracks
                     .Select(track => track.LanguageCode)
                     .Where(language => !string.IsNullOrWhiteSpace(language))
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(language => language, StringComparer.OrdinalIgnoreCase))
            AudioLanguageBox.Items.Add(language);
        AudioLanguageBox.SelectedIndex = 0;
        ContainerBox.SelectedIndex = 0;
        if (mediaInfo.Resolutions.Count == 0)
            ModeBox.Items.RemoveAt(0);
        ModeBox.SelectedIndex = 0;

        if (mediaInfo.AudioTracks.Count == 0 && ModeBox.Items.Count > 1)
            ModeBox.Items.RemoveAt(1);

        if (QualityBox.Items.Count > 0)
            QualityBox.SelectedIndex = 0;
        var defaultPreset = _presets.FirstOrDefault(preset =>
            string.Equals(preset.Name, defaultPresetName, StringComparison.OrdinalIgnoreCase));
        PresetBox.SelectedItem = defaultPreset ?? _presets.FirstOrDefault();
        DefaultPresetCheck.IsChecked = defaultPreset is not null;
        RefreshOptions();
        if (defaultPreset is not null)
            ApplyPreset(defaultPreset);
    }

    private void ModeBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshOptions();

    private void PresetBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_applyingPreset && PresetBox.SelectedItem is MediaQualityPreset preset)
            ApplyPreset(preset);
    }

    private void QualityBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (QualityBox.SelectedItem is not MediaResolutionChoice resolution)
            return;

        FrameRateBox.ItemsSource = resolution.FrameRates;
        FrameRateBox.SelectedItem = resolution.FrameRates.FirstOrDefault();
        RefreshAudioOptions();
    }

    private void FrameRateBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshAudioOptions();

    private void AudioLanguageBox_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        RefreshAudioOptions();

    private void DownloadSubtitlesCheck_Changed(object sender, RoutedEventArgs e) =>
        SubtitleList.Visibility = DownloadSubtitlesCheck.IsChecked == true
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void RefreshOptions()
    {
        var audioOnly = IsAudioOnly;
        VideoFields.IsEnabled = !audioOnly && QualityBox.Items.Count > 0;
        AudioLabel.Text = audioOnly ? "AUDIO QUALITY" : "SOUND QUALITY";
        RefreshAudioOptions();
    }

    private void RefreshAudioOptions()
    {
        if (AudioQualityBox is null)
            return;

        var selectedFrame = FrameRateBox.SelectedItem as MediaFrameRateChoice;
        var audioChoices = IsAudioOnly
            ? _mediaInfo.AudioTracks
            : selectedFrame?.HasAudio == true
                ? new[] { new MediaAudioChoice(null, null, selectedFrame.Extension, selectedFrame.FileSize, true) }
                : _mediaInfo.AudioTracks;
        var preferredLanguage = AudioLanguageBox.SelectedItem as string;
        if (preferredLanguage is not null && preferredLanguage != "(Any language)")
        {
            var languageMatches = audioChoices
                .Where(choice => string.Equals(choice.LanguageCode, preferredLanguage, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (languageMatches.Length > 0)
                audioChoices = languageMatches;
        }

        AudioQualityBox.ItemsSource = audioChoices;
        AudioQualityBox.SelectedIndex = audioChoices.Count > 0 ? 0 : -1;
        AudioQualityBox.IsEnabled = audioChoices.Count > 0 && !audioChoices[0].IsEmbedded;
    }

    private void ApplyPreset(MediaQualityPreset preset)
    {
        _applyingPreset = true;
        try
        {
            if (preset.AudioOnly)
            {
                ModeBox.SelectedIndex = ModeBox.Items.Count > 1 ? 1 : 0;
            }
            else
            {
                ModeBox.SelectedIndex = 0;
                var resolutions = _mediaInfo.Resolutions;
                var selectedResolution = preset.MaxHeight is int maxHeight
                    ? resolutions.Where(option => option.Height <= maxHeight)
                        .OrderByDescending(option => option.Height).FirstOrDefault()
                    : null;
                selectedResolution ??= resolutions.FirstOrDefault();
                if (selectedResolution is not null)
                {
                    QualityBox.SelectedItem = selectedResolution;
                    var frames = selectedResolution.FrameRates;
                    var selectedFrame = preset.MaxFrameRate is double maxFrameRate
                        ? frames.Where(frame => frame.FrameRate is null || frame.FrameRate <= maxFrameRate)
                            .OrderByDescending(frame => frame.FrameRate ?? 0).FirstOrDefault()
                        : null;
                    FrameRateBox.SelectedItem = selectedFrame ?? frames.FirstOrDefault();
                }
            }

            var audio = _mediaInfo.AudioTracks;
            var selectedAudio = preset.MaxAudioBitrate is double maxAudioBitrate
                ? audio.Where(track => track.Bitrate is null || track.Bitrate <= maxAudioBitrate)
                    .OrderByDescending(track => track.Bitrate ?? 0).FirstOrDefault()
                : null;
            if (selectedAudio is not null)
                AudioQualityBox.SelectedItem = selectedAudio;
            if (!string.IsNullOrWhiteSpace(preset.AudioLanguage))
                AudioLanguageBox.SelectedItem = preset.AudioLanguage;
            ContainerBox.SelectedItem = ContainerBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(
                    item.Tag as string,
                    preset.OutputContainer,
                    StringComparison.OrdinalIgnoreCase))
                ?? ContainerBox.Items[0];
            DownloadSubtitlesCheck.IsChecked = preset.SubtitleLanguages is { Count: > 0 };
            AutomaticSubtitlesCheck.IsChecked = preset.IncludeAutomaticSubtitles;
            foreach (var subtitleEntry in _subtitleEntries)
                subtitleEntry.IsSelected = preset.SubtitleLanguages?.Contains(
                    subtitleEntry.Choice.LanguageCode,
                    StringComparer.OrdinalIgnoreCase) == true;
            SkipExistingCheck.IsChecked = preset.SkipExisting;
        }
        finally
        {
            _applyingPreset = false;
        }
        RefreshOptions();
    }

    private void SavePreset_Click(object sender, RoutedEventArgs e)
    {
        var name = PresetNameBox.Text.Trim();
        if (name.Length is 0 or > 40)
        {
            MessageBox.Show(this, "Enter a preset name of 1 to 40 characters.",
                "Preset name required", MessageBoxButton.OK, MessageBoxImage.Information);
            PresetNameBox.Focus();
            return;
        }

        var isAudioOnly = IsAudioOnly;
        var preset = new MediaQualityPreset(
            name,
            !isAudioOnly && QualityBox.SelectedItem is MediaResolutionChoice resolution ? resolution.Height : null,
            !isAudioOnly && FrameRateBox.SelectedItem is MediaFrameRateChoice { FrameRate: > 0 } frame
                ? frame.FrameRate
                : null,
            AudioQualityBox.SelectedItem is MediaAudioChoice { Bitrate: > 0 } audio ? audio.Bitrate : null,
            isAudioOnly,
            (ContainerBox.SelectedItem as ComboBoxItem)?.Tag as string,
            AudioLanguageBox.SelectedItem is string language && language != "(Any language)" ? language : null,
            _subtitleEntries.Where(entry => entry.IsSelected).Select(entry => entry.Choice.LanguageCode).ToList(),
            AutomaticSubtitlesCheck.IsChecked == true,
            SkipExistingCheck.IsChecked == true);
        var existingIndex = _presets.FindIndex(existing =>
            string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existingIndex >= 0)
            _presets[existingIndex] = preset;
        else
            _presets.Add(preset);
        PresetBox.ItemsSource = null;
        PresetBox.ItemsSource = _presets;
        PresetBox.SelectedItem = preset;
        PresetNameBox.Clear();
        SetDefaultPreset(preset.Name);
        MessageBox.Show(this, $"“{preset.Name}” is saved and will be used for future media choices.",
            "Quality preset saved", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void SetDefaultPreset(string name)
    {
        DefaultQualityPresetName = name;
        DefaultPresetWasChanged = true;
        DefaultPresetCheck.IsChecked = true;
    }

    private bool IsAudioOnly =>
        ModeBox.SelectedItem is ComboBoxItem { Content: "Audio only" };

    private void Download_Click(object sender, RoutedEventArgs e)
    {
        var subtitles = DownloadSubtitlesCheck.IsChecked == true
            ? _subtitleEntries.Where(entry => entry.IsSelected).Select(entry => entry.Choice).ToList()
            : [];
        if (DownloadSubtitlesCheck.IsChecked == true && subtitles.Count == 0)
        {
            MessageBox.Show(this, "Select at least one subtitle or caption language.",
                "No subtitle languages selected", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var audio = AudioQualityBox.SelectedItem as MediaAudioChoice;
        if (audio is null)
        {
            MessageBox.Show(
                this,
                "No compatible audio format was found for this selection.",
                "Audio format unavailable",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (IsAudioOnly)
        {
            if (string.IsNullOrWhiteSpace(audio.FormatId))
            {
                MessageBox.Show(
                    this,
                    "This link does not provide a separate audio-only format.",
                    "Audio format unavailable",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            Selection = new VideoDownloadSelection(
                audio.FormatId,
                "Audio only",
                "—",
                audio.Label,
                audio.Extension,
                true,
                subtitles,
                (ContainerBox.SelectedItem as ComboBoxItem)?.Tag as string,
                AudioLanguageBox.SelectedItem is string audioLanguage && audioLanguage != "(Any language)" ? audioLanguage : null,
                AutomaticSubtitlesCheck.IsChecked == true,
                SkipExistingCheck.IsChecked == true);
            UpdateDefaultSelection();
            DialogResult = true;
            return;
        }

        if (QualityBox.SelectedItem is not MediaResolutionChoice resolution
            || FrameRateBox.SelectedItem is not MediaFrameRateChoice frameRate)
        {
            MessageBox.Show(
                this,
                "Choose a video quality and frame rate available for this link.",
                "Video format unavailable",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var formatSelector = frameRate.FormatId;
        var audioLabel = audio.Label;
        if (!frameRate.HasAudio)
        {
            if (string.IsNullOrWhiteSpace(audio.FormatId))
            {
                MessageBox.Show(
                    this,
                    "A separate audio track is required for this video format.",
                    "Audio format unavailable",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }
            formatSelector += "+" + audio.FormatId;
        }

        Selection = new VideoDownloadSelection(
            formatSelector,
            resolution.Label,
            frameRate.FrameRate is > 0 ? $"{frameRate.FrameRate:0.#} fps" : "Source frame rate",
            audioLabel,
            frameRate.HasAudio
                ? frameRate.Extension
                : ((ContainerBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "mkv"),
            false,
            subtitles,
            (ContainerBox.SelectedItem as ComboBoxItem)?.Tag as string,
            AudioLanguageBox.SelectedItem is string preferredLanguage && preferredLanguage != "(Any language)" ? preferredLanguage : null,
            AutomaticSubtitlesCheck.IsChecked == true,
            SkipExistingCheck.IsChecked == true);
        UpdateDefaultSelection();
        DialogResult = true;
    }

    private void UpdateDefaultSelection()
    {
        DefaultPresetWasChanged = true;
        DefaultQualityPresetName = DefaultPresetCheck.IsChecked == true
            ? (PresetBox.SelectedItem as MediaQualityPreset)?.Name
            : null;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}

internal sealed class MediaSubtitleOptionEntry : INotifyPropertyChanged
{
    private bool _isSelected;

    public event PropertyChangedEventHandler? PropertyChanged;
    public MediaSubtitleChoice Choice { get; }
    public string Label => Choice.Label;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
                return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public MediaSubtitleOptionEntry(MediaSubtitleChoice choice) => Choice = choice;
}
