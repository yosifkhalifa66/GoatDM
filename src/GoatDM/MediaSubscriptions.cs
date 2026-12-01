namespace GoatDM;

internal sealed class MediaSubscription
{
    public string Url { get; set; } = "";
    public string PresetName { get; set; } = "Best available";
    public int IntervalHours { get; set; } = 6;
    public DateTime LastCheckedUtc { get; set; } = DateTime.UtcNow;
    public bool IsEnabled { get; set; } = true;

    public bool IsDue(DateTime nowUtc) =>
        IsEnabled
        && IntervalHours is 1 or 6 or 12 or 24
        && nowUtc - LastCheckedUtc >= TimeSpan.FromHours(IntervalHours);
}
