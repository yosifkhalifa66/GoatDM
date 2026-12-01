using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace GoatDM;

internal sealed class DownloadItem : INotifyPropertyChanged
{
    private Guid _id = Guid.NewGuid();
    private string _url = "";
    private string _fileName = "download";
    private string _destination = "";
    private string _status = "Queued";
    private long _bytesReceived;
    private long? _totalBytes;
    private string? _error;
    private DateTime _addedAt = DateTime.Now;
    private double _bytesPerSecond;
    private double? _reportedProgressPercent;
    private DateTime? _scheduledAt;

    public event PropertyChangedEventHandler? PropertyChanged;

    public Guid Id { get => _id; set => SetField(ref _id, value); }
    public string Url { get => _url; set => SetField(ref _url, value); }
    public string FileName
    {
        get => _fileName;
        set
        {
            if (SetField(ref _fileName, value))
            {
                OnPropertyChanged(nameof(SourceDisplay));
                OnPropertyChanged(nameof(TypeLabel));
                OnPropertyChanged(nameof(CategoryLabel));
            }
        }
    }
    public string Destination { get => _destination; set => SetField(ref _destination, value); }
    public string Status
    {
        get => _status;
        set
        {
            if (SetField(ref _status, value))
            {
                OnPropertyChanged(nameof(SpeedLabel));
                OnPropertyChanged(nameof(StatusDescription));
                OnPropertyChanged(nameof(ProgressLabel));
                OnPropertyChanged(nameof(IsIndeterminate));
            }
        }
    }
    public long BytesReceived
    {
        get => _bytesReceived;
        set
        {
            if (SetField(ref _bytesReceived, value))
            {
                OnPropertyChanged(nameof(Progress));
                OnPropertyChanged(nameof(ProgressLabel));
                OnPropertyChanged(nameof(SizeLabel));
                OnPropertyChanged(nameof(IsIndeterminate));
            }
        }
    }
    public long? TotalBytes
    {
        get => _totalBytes;
        set
        {
            if (SetField(ref _totalBytes, value))
            {
                OnPropertyChanged(nameof(Progress));
                OnPropertyChanged(nameof(ProgressLabel));
                OnPropertyChanged(nameof(SizeLabel));
                OnPropertyChanged(nameof(IsIndeterminate));
            }
        }
    }
    public string? Error
    {
        get => _error;
        set
        {
            if (SetField(ref _error, value))
                OnPropertyChanged(nameof(StatusDescription));
        }
    }
    public DateTime AddedAt { get => _addedAt; set => SetField(ref _addedAt, value); }
    public DateTime? ScheduledAt
    {
        get => _scheduledAt;
        set
        {
            if (SetField(ref _scheduledAt, value))
                OnPropertyChanged(nameof(StatusDescription));
        }
    }

    [JsonIgnore]
    public double? ReportedProgressPercent
    {
        get => _reportedProgressPercent;
        set
        {
            if (!SetField(ref _reportedProgressPercent, value))
                return;
            OnPropertyChanged(nameof(Progress));
            OnPropertyChanged(nameof(ProgressLabel));
            OnPropertyChanged(nameof(IsIndeterminate));
        }
    }
    public string? MediaFormatSelector { get; set; }
    public string? MediaQualityLabel { get; set; }
    public string? FrameRateLabel { get; set; }
    public string? AudioQualityLabel { get; set; }
    public List<string> SubtitleLanguages { get; set; } = [];
    public bool IncludeAutomaticSubtitles { get; set; }
    public string? OutputContainer { get; set; }
    public bool SkipIfExists { get; set; }
    public string? AudioLanguage { get; set; }
    public List<string> MirrorUrls { get; set; } = [];
    public string? ExpectedSha256 { get; set; }

    [JsonIgnore]
    public double Progress => ReportedProgressPercent is double reported
        ? Math.Clamp(reported, 0, 100)
        : TotalBytes is > 0
            ? Math.Clamp(BytesReceived * 100d / TotalBytes.Value, 0, 100)
            : 0;

    [JsonIgnore]
    public string SourceDisplay => Uri.TryCreate(Url, UriKind.Absolute, out var uri)
        ? uri.Host
        : "Direct link";

    [JsonIgnore]
    public string TypeLabel
    {
        get
        {
            var extension = Path.GetExtension(FileName).TrimStart('.').ToUpperInvariant();
            return extension.Length is > 0 and <= 4 ? extension : "FILE";
        }
    }

    [JsonIgnore]
    public string CategoryLabel => Path.GetExtension(FileName).ToLowerInvariant() switch
    {
        ".mp4" or ".mkv" or ".webm" or ".mov" or ".avi" or ".m4v" => "Video",
        ".mp3" or ".m4a" or ".aac" or ".wav" or ".flac" or ".ogg" => "Audio",
        ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".svg" or ".heic" => "Images",
        ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".txt" or ".csv" => "Documents",
        ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".bz2" or ".tgz" => "Archives",
        ".exe" or ".msi" or ".apk" or ".iso" => "Applications",
        _ => "Other"
    };

    [JsonIgnore]
    public string ProgressLabel => ReportedProgressPercent is not null || TotalBytes is > 0
        ? $"{Progress:0}%"
        : BytesReceived > 0 ? FormatBytes(BytesReceived)
        : Status == "Downloading" ? "Starting…" : StatusDescription;

    [JsonIgnore]
    public bool IsIndeterminate =>
        Status == "Downloading" && TotalBytes is not > 0 && ReportedProgressPercent is null;

    [JsonIgnore]
    public bool IsMediaDownload => !string.IsNullOrWhiteSpace(MediaFormatSelector);

    [JsonIgnore]
    public string RowSubtitle => IsMediaDownload
        ? $"{SourceDisplay} · {MediaQualityLabel} · {FrameRateLabel} · {AudioQualityLabel}"
        : SourceDisplay;

    [JsonIgnore]
    public string SizeLabel => TotalBytes is > 0
        ? $"{FormatBytes(BytesReceived)} of {FormatBytes(TotalBytes.Value)}"
        : BytesReceived > 0 ? FormatBytes(BytesReceived) : "Size pending";

    [JsonIgnore]
    public string SpeedLabel => Status == "Downloading"
        ? _bytesPerSecond > 0 ? $"{FormatBytes(_bytesPerSecond)}/s" : "Connecting…"
        : StatusDescription;

    [JsonIgnore]
    public string StatusDescription => Status switch
    {
        "Queued" => "Waiting in queue",
        "Scheduled" => ScheduledAt is DateTime scheduledAt
            ? $"Starts {scheduledAt.ToString("g")}"
            : "Scheduled to start",
        "Paused" => "Paused · partial file kept",
        "Failed" => Error ?? "Could not finish · try again",
        "Completed" => "Ready on your device",
        _ => ""
    };

    [JsonIgnore]
    public double BytesPerSecond
    {
        get => _bytesPerSecond;
        set
        {
            if (SetField(ref _bytesPerSecond, value))
                OnPropertyChanged(nameof(SpeedLabel));
        }
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private static string FormatBytes(double bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var unit = 0;
        while (bytes >= 1024 && unit < units.Length - 1)
        {
            bytes /= 1024;
            unit++;
        }
        return $"{bytes:0.#} {units[unit]}";
    }
}

internal sealed record DownloadProgress(
    long? BytesReceived,
    long? TotalBytes,
    double BytesPerSecond,
    double? Percent = null);
