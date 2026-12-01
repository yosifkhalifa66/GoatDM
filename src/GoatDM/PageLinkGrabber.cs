using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace GoatDM;

internal sealed record GrabbedLink(string Name, string Url);

internal static class PageLinkGrabber
{
    private const int MaximumPageBytes = 4 * 1024 * 1024;
    private const int MaximumResults = 500;
    private static readonly Regex HrefPattern = new(
        """\bhref\s*=\s*(?:"(?<url>[^"]*)"|'(?<url>[^']*)'|(?<url>[^\s>]+))""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly HashSet<string> DownloadExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".7z", ".aac", ".apk", ".avi", ".bin", ".bz2", ".csv", ".doc", ".docx", ".epub",
        ".exe", ".flac", ".gif", ".gz", ".heic", ".jpeg", ".jpg", ".m4a", ".m4v", ".mkv",
        ".mov", ".mp3", ".mp4", ".msi", ".ods", ".odt", ".ogg", ".pdf", ".png", ".ppt",
        ".pptx", ".rar", ".rtf", ".tar", ".tgz", ".txt", ".wav", ".webm", ".webp", ".xls",
        ".xlsx", ".zip"
    };

    public static async Task<IReadOnlyList<GrabbedLink>> FetchAsync(
        string pageUrl,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(pageUrl, UriKind.Absolute, out var pageUri)
            || !(pageUri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
                || pageUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Enter a valid HTTP or HTTPS page URL.");

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("GoatDM/1.0");
        using var response = await client.GetAsync(
            pageUri,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        var contentType = response.Content.Headers.ContentType?.MediaType;
        if (contentType is not ("text/html" or "application/xhtml+xml"))
            throw new InvalidOperationException("That URL did not return an HTML page.");
        if (response.Content.Headers.ContentLength is > MaximumPageBytes)
            throw new InvalidDataException("The page is larger than the 4 MB link-scan limit.");

        await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var page = new MemoryStream();
        var buffer = new byte[32 * 1024];
        while (true)
        {
            var read = await responseStream.ReadAsync(buffer, cancellationToken);
            if (read == 0)
                break;
            if (page.Length + read > MaximumPageBytes)
                throw new InvalidDataException("The page is larger than the 4 MB link-scan limit.");
            await page.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        var charset = response.Content.Headers.ContentType?.CharSet;
        var encoding = string.IsNullOrWhiteSpace(charset)
            ? Encoding.UTF8
            : Encoding.GetEncoding(charset);
        return Extract(encoding.GetString(page.ToArray()), pageUri);
    }

    internal static IReadOnlyList<GrabbedLink> Extract(string html, Uri pageUri)
    {
        var found = new Dictionary<string, GrabbedLink>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in HrefPattern.Matches(html))
        {
            var value = WebUtility.HtmlDecode(match.Groups["url"].Value).Trim();
            if (value.Length == 0
                || !Uri.TryCreate(pageUri, value, out var uri)
                || !(uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
                    || uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
                || string.IsNullOrWhiteSpace(uri.Host))
                continue;

            var normalized = new UriBuilder(uri) { Fragment = "" }.Uri;
            if (normalized == pageUri || !DownloadExtensions.Contains(Path.GetExtension(normalized.AbsolutePath)))
                continue;

            var name = Uri.UnescapeDataString(Path.GetFileName(normalized.AbsolutePath));
            if (string.IsNullOrWhiteSpace(name))
                name = normalized.Host;
            found.TryAdd(normalized.AbsoluteUri, new GrabbedLink(DownloadFileName.Clean(name), normalized.AbsoluteUri));
            if (found.Count >= MaximumResults)
                break;
        }
        return found.Values.ToList();
    }
}
