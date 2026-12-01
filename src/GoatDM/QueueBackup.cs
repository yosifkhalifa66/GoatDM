namespace GoatDM;

internal sealed record QueueBackup(int Version, List<DownloadItem> Items);
