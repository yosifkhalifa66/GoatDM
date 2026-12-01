namespace GoatDM;

internal enum YouTubeLinkKind
{
    Unsupported,
    Video,
    Playlist
}

internal static class YouTubeLinkClassifier
{
    public static YouTubeLinkKind Classify(Uri uri)
    {
        if (!IsYouTubeHost(uri.IdnHost))
            return YouTubeLinkKind.Unsupported;

        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        if (!string.IsNullOrWhiteSpace(query.Get("list")))
            return YouTubeLinkKind.Playlist;

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (uri.IdnHost.Equals("youtu.be", StringComparison.OrdinalIgnoreCase))
            return segments.Length > 0 ? YouTubeLinkKind.Video : YouTubeLinkKind.Unsupported;
        if (segments.Length == 0)
            return YouTubeLinkKind.Unsupported;

        if (segments[0].Equals("watch", StringComparison.OrdinalIgnoreCase))
            return string.IsNullOrWhiteSpace(query.Get("v"))
                ? YouTubeLinkKind.Unsupported
                : YouTubeLinkKind.Video;

        var videoPaths = uri.IdnHost.EndsWith("youtube-nocookie.com", StringComparison.OrdinalIgnoreCase)
            ? new[] { "embed" }
            : new[] { "shorts", "live", "embed", "v" };
        return videoPaths.Contains(segments[0], StringComparer.OrdinalIgnoreCase)
            && segments.Length > 1
                ? YouTubeLinkKind.Video
                : YouTubeLinkKind.Unsupported;
    }

    private static bool IsYouTubeHost(string host) =>
        host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase)
        || host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase)
        || host.Equals("youtube-nocookie.com", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".youtube-nocookie.com", StringComparison.OrdinalIgnoreCase);
}
