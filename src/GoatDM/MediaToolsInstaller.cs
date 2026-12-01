using System.IO.Compression;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace GoatDM;

internal sealed record MediaToolPaths(string YtDlp, string Deno, string Ffmpeg)
{
    public string DirectoryPath => Path.GetDirectoryName(YtDlp)!;
}

internal sealed class MediaToolsInstaller
{
    private const string YtDlpUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
    private const string YtDlpChecksumsUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/SHA2-256SUMS";
    private const string DenoApiUrl = "https://api.github.com/repos/denoland/deno/releases/latest";
    private const string FfmpegArchiveUrl = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";
    private const string FfmpegChecksumUrl = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip.sha256";
    private static readonly HttpClient Client = CreateClient();
    private readonly string _bundledToolsDirectory = Path.Combine(AppContext.BaseDirectory, "tools");
    private readonly string _toolsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GoatDM",
        "tools");

    public MediaToolPaths? FindInstalled() =>
        FindInstalledIn(_bundledToolsDirectory) ?? FindInstalledIn(_toolsDirectory);

    internal static MediaToolPaths? FindInstalledIn(string directory)
    {
        var tools = new MediaToolPaths(
            Path.Combine(directory, "yt-dlp.exe"),
            Path.Combine(directory, "deno.exe"),
            Path.Combine(directory, "ffmpeg.exe"));
        return File.Exists(tools.YtDlp) && File.Exists(tools.Deno) && File.Exists(tools.Ffmpeg)
            ? tools
            : null;
    }

    public async Task<MediaToolPaths> InstallAsync(
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_toolsDirectory);
        var staging = Path.Combine(_toolsDirectory, ".setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            progress.Report("Checking official media-tool releases…");
            var denoAsset = await GetDenoAssetAsync(cancellationToken);
            var ytDlpChecksumText = await Client.GetStringAsync(YtDlpChecksumsUrl, cancellationToken);
            var ffmpegChecksumText = await Client.GetStringAsync(FfmpegChecksumUrl, cancellationToken);

            var ytDlpArchive = Path.Combine(staging, "yt-dlp.exe");
            progress.Report("Downloading yt-dlp…");
            await DownloadAsync(YtDlpUrl, ytDlpArchive, "yt-dlp", progress, cancellationToken);
            await VerifyHashAsync(ytDlpArchive, GetChecksum(ytDlpChecksumText, "yt-dlp.exe"), cancellationToken);

            var denoArchive = Path.Combine(staging, "deno.zip");
            progress.Report("Downloading the Deno runtime…");
            await DownloadAsync(denoAsset.DownloadUrl, denoArchive, "Deno", progress, cancellationToken);
            await VerifyHashAsync(denoArchive, denoAsset.Sha256, cancellationToken);

            var ffmpegArchive = Path.Combine(staging, "ffmpeg.zip");
            progress.Report("Downloading FFmpeg for high-quality audio/video merging…");
            await DownloadAsync(FfmpegArchiveUrl, ffmpegArchive, "FFmpeg", progress, cancellationToken);
            await VerifyHashAsync(ffmpegArchive, GetChecksum(ffmpegChecksumText), cancellationToken);

            progress.Report("Installing verified media tools…");
            ExtractExecutable(denoArchive, staging, "deno.exe", cancellationToken);
            ExtractExecutable(ffmpegArchive, staging, "ffmpeg.exe", cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(ytDlpArchive, Path.Combine(_toolsDirectory, "yt-dlp.exe"), true);
            File.Move(Path.Combine(staging, "deno.exe"), Path.Combine(_toolsDirectory, "deno.exe"), true);
            File.Move(Path.Combine(staging, "ffmpeg.exe"), Path.Combine(_toolsDirectory, "ffmpeg.exe"), true);
            progress.Report("Media support is ready.");
            return FindInstalled()
                ?? throw new IOException("GoatDM could not verify the installed media tools.");
        }
        finally
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, true);
        }
    }

    private static async Task<(string DownloadUrl, string Sha256)> GetDenoAssetAsync(
        CancellationToken cancellationToken)
    {
        using var response = await Client.GetAsync(DenoApiUrl, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (!document.RootElement.TryGetProperty("assets", out var assetList)
            || assetList.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("The latest Deno release did not contain an asset list.");

        var assets = assetList.EnumerateArray().ToList();
        var archive = assets.FirstOrDefault(asset =>
            ReadAssetName(asset) == "deno-x86_64-pc-windows-msvc.zip");
        var checksum = assets.FirstOrDefault(asset =>
            ReadAssetName(asset) == "deno-x86_64-pc-windows-msvc.zip.sha256sum");
        if (archive.ValueKind == JsonValueKind.Undefined || checksum.ValueKind == JsonValueKind.Undefined)
            throw new InvalidDataException("The latest Deno release did not contain the expected Windows archive and checksum.");

        var archiveUrl = ReadAssetDownloadUrl(archive)
            ?? throw new InvalidDataException("The Deno release did not provide an archive URL.");
        var checksumUrl = ReadAssetDownloadUrl(checksum)
            ?? throw new InvalidDataException("The Deno release did not provide a checksum URL.");
        var checksumText = await Client.GetStringAsync(checksumUrl, cancellationToken);
        return (archiveUrl, GetChecksum(checksumText));
    }

    private static string? ReadAssetName(JsonElement asset) =>
        asset.TryGetProperty("name", out var name) ? name.GetString() : null;

    private static string? ReadAssetDownloadUrl(JsonElement asset) =>
        asset.TryGetProperty("browser_download_url", out var url) ? url.GetString() : null;

    private static async Task DownloadAsync(
        string url,
        string destination,
        string label,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        using var response = await Client.GetAsync(
            url,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        var totalBytes = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var target = new FileStream(
            destination,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var buffer = new byte[128 * 1024];
        long received = 0;
        long lastUpdate = 0;
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken);
            if (read == 0)
                break;
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            received += read;
            if (received - lastUpdate < 4 * 1024 * 1024 && received != totalBytes)
                continue;
            lastUpdate = received;
            progress.Report(totalBytes is > 0
                ? $"Downloading {label}… {received * 100 / totalBytes.Value}%"
                : $"Downloading {label}… {FormatBytes(received)}");
        }

        await target.FlushAsync(cancellationToken);
        if (received == 0 || totalBytes is > 0 && received != totalBytes.Value)
            throw new IOException($"The {label} download was incomplete.");
    }

    private static async Task VerifyHashAsync(
        string path,
        string expectedHash,
        CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
        if (!actualHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"The SHA-256 verification failed for {Path.GetFileName(path)}.");
    }

    internal static string GetChecksum(string text, string? fileName = null)
    {
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var columns = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var hash = columns.FirstOrDefault(column =>
                column.Length == 64 && column.All(Uri.IsHexDigit));
            if (hash is null)
                continue;
            if (fileName is null || line.Contains(fileName, StringComparison.OrdinalIgnoreCase))
                return hash;
        }

        throw new InvalidDataException($"The official checksum file did not contain a SHA-256 hash for {fileName ?? "the archive"}.");
    }

    private static void ExtractExecutable(
        string archivePath,
        string destinationDirectory,
        string fileName,
        CancellationToken cancellationToken)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        var entry = archive.Entries.FirstOrDefault(candidate =>
            candidate.FullName.Replace('\\', '/').EndsWith("/" + fileName, StringComparison.OrdinalIgnoreCase)
            || candidate.FullName.Equals(fileName, StringComparison.OrdinalIgnoreCase));
        if (entry is null || entry.Length == 0)
            throw new InvalidDataException($"The media-tool archive did not contain {fileName}.");

        cancellationToken.ThrowIfCancellationRequested();
        using var source = entry.Open();
        using var destination = new FileStream(
            Path.Combine(destinationDirectory, fileName),
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None);
        source.CopyTo(destination);
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("GoatDM/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private static string FormatBytes(long bytes)
    {
        var size = bytes / 1024d / 1024d;
        return $"{size:0.#} MB";
    }
}
