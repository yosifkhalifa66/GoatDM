using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net;
using System.Xml;
using System.Xml.Linq;

namespace GoatDM;

internal sealed record MetalinkFile(
    string Name,
    long? Size,
    string? Sha256,
    IReadOnlyList<string> Mirrors);

internal static class MetalinkParser
{
    public static IReadOnlyList<MetalinkFile> Parse(string xml, Uri source)
    {
        using var text = new StringReader(xml);
        using var reader = XmlReader.Create(text, CreateReaderSettings());
        return Parse(XDocument.Load(reader), source);
    }

    public static IReadOnlyList<MetalinkFile> Parse(Stream stream, Uri source)
    {
        using var reader = XmlReader.Create(stream, CreateReaderSettings());
        return Parse(XDocument.Load(reader), source);
    }

    private static IReadOnlyList<MetalinkFile> Parse(XDocument document, Uri source)
    {
        if (document.Root?.Name.LocalName != "metalink")
            throw new InvalidDataException("This is not a valid Metalink document.");

        var files = new List<MetalinkFile>();
        foreach (var element in document.Root.Elements().Where(element => element.Name.LocalName == "file"))
        {
            var name = (string?)element.Attribute("name");
            if (string.IsNullOrWhiteSpace(name))
                throw new InvalidDataException("A Metalink file entry is missing its file name.");

            var sizeText = element.Elements().FirstOrDefault(child => child.Name.LocalName == "size")?.Value;
            long? size = long.TryParse(sizeText, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedSize)
                && parsedSize >= 0
                    ? parsedSize
                    : null;

            var hashElement = element.Elements().FirstOrDefault(child =>
                child.Name.LocalName == "hash"
                && string.Equals((string?)child.Attribute("type"), "sha-256", StringComparison.OrdinalIgnoreCase));
            var sha256 = hashElement?.Value.Trim();
            if (sha256 is not null && (sha256.Length != 64 || !sha256.All(Uri.IsHexDigit)))
                throw new InvalidDataException("A Metalink SHA-256 checksum is malformed.");

            var mirrors = element.Elements()
                .Where(child => child.Name.LocalName == "url")
                .Select(child => Uri.TryCreate(source, child.Value.Trim(), out var mirror) ? mirror : null)
                .Where(mirror => mirror is not null
                    && (mirror.Scheme == Uri.UriSchemeHttp || mirror.Scheme == Uri.UriSchemeHttps)
                    && !string.IsNullOrWhiteSpace(mirror.Host))
                .Cast<Uri>()
                .Select(mirror => mirror.AbsoluteUri)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (mirrors.Count == 0)
                throw new InvalidDataException($"The Metalink entry “{name}” has no supported HTTP or HTTPS mirrors.");

            files.Add(new MetalinkFile(
                DownloadFileName.Clean(WebUtility.HtmlDecode(name)),
                size,
                sha256?.ToLowerInvariant(),
                mirrors));
        }

        if (files.Count == 0)
            throw new InvalidDataException("The Metalink document contains no files.");
        return files;
    }

    private static XmlReaderSettings CreateReaderSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = 4 * 1024 * 1024,
        MaxCharactersFromEntities = 0,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true
    };
}

internal static class MetalinkService
{
    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(45)
    };

    public static async Task<IReadOnlyList<MetalinkFile>> GetFilesAsync(
        Uri source,
        CancellationToken cancellationToken)
    {
        using var response = await Client.GetAsync(
            source,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return MetalinkParser.Parse(stream, source);
    }
}
