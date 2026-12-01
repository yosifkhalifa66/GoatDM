using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace GoatDM;

internal sealed class MediaDownloadService
{
    public async Task<VideoMediaInfo> GetVideoInfoAsync(
        string url,
        MediaToolPaths tools,
        CancellationToken cancellationToken)
    {
        var startInfo = CreateStartInfo(tools);
        AddCommonArguments(startInfo, tools);
        startInfo.ArgumentList.Add("--dump-single-json");
        startInfo.ArgumentList.Add("--skip-download");
        startInfo.ArgumentList.Add(url);

        var result = await RunCaptureAsync(startInfo, cancellationToken);
        if (result.ExitCode != 0)
            throw new InvalidOperationException(FormatError(result.StandardError, url, result.ExitCode));

        return VideoMediaInfo.Parse(result.StandardOutput);
    }

    public async Task<PlaylistMediaInfo> GetPlaylistInfoAsync(
        string url,
        MediaToolPaths tools,
        CancellationToken cancellationToken)
    {
        var startInfo = CreateStartInfo(tools);
        AddCommonArguments(startInfo, tools, allowPlaylist: true);
        startInfo.ArgumentList.Add("--flat-playlist");
        startInfo.ArgumentList.Add("--dump-single-json");
        startInfo.ArgumentList.Add("--skip-download");
        startInfo.ArgumentList.Add(url);

        var result = await RunCaptureAsync(startInfo, cancellationToken);
        if (result.ExitCode != 0)
            throw new InvalidOperationException(FormatError(result.StandardError, url, result.ExitCode));

        return PlaylistMediaInfo.Parse(result.StandardOutput);
    }

    public async Task DownloadAsync(
        DownloadItem item,
        MediaToolPaths tools,
        IProgress<DownloadProgress> progress,
        CancellationToken cancellationToken,
        int maxMegabytesPerSecond = 0,
        int globalMaxMegabytesPerSecond = 0,
        int maxConcurrentDownloads = 1)
    {
        if (string.IsNullOrWhiteSpace(item.MediaFormatSelector))
            throw new InvalidOperationException("The selected video format is missing. Remove the item and add its link again.");

        Directory.CreateDirectory(item.Destination);
        var outputStem = Path.GetFileNameWithoutExtension(item.FileName);
        var merged = item.MediaFormatSelector.Contains('+', StringComparison.Ordinal);
        var container = IsSupportedContainer(item.OutputContainer) ? item.OutputContainer! : "mkv";
        var expectedExtension = merged ? container : Path.GetExtension(item.FileName).TrimStart('.');
        var expectedPath = Path.Combine(item.Destination, outputStem + "." + expectedExtension);
        if (item.SkipIfExists && File.Exists(expectedPath))
        {
            var existing = new FileInfo(expectedPath);
            item.FileName = existing.Name;
            item.BytesReceived = existing.Length;
            item.TotalBytes = existing.Length;
            progress.Report(new DownloadProgress(existing.Length, existing.Length, 0));
            return;
        }

        var outputTemplate = Path.Combine(item.Destination, outputStem + ".%(ext)s");
        var startInfo = CreateStartInfo(tools);
        AddCommonArguments(startInfo, tools);
        startInfo.ArgumentList.Add("--newline");
        if (item.SkipIfExists)
            startInfo.ArgumentList.Add("--no-overwrites");
        var effectiveRateLimit = maxMegabytesPerSecond > 0
            ? (decimal)maxMegabytesPerSecond
            : decimal.MaxValue;
        if (globalMaxMegabytesPerSecond > 0)
        {
            var globalShare = (decimal)globalMaxMegabytesPerSecond / Math.Max(1, maxConcurrentDownloads);
            effectiveRateLimit = Math.Min(effectiveRateLimit, globalShare);
        }
        if (effectiveRateLimit < decimal.MaxValue)
        {
            startInfo.ArgumentList.Add("--limit-rate");
            startInfo.ArgumentList.Add(
                effectiveRateLimit.ToString("0.###", CultureInfo.InvariantCulture) + "M");
        }
        if (item.SubtitleLanguages.Count > 0)
        {
            startInfo.ArgumentList.Add("--write-subs");
            if (item.IncludeAutomaticSubtitles)
                startInfo.ArgumentList.Add("--write-auto-subs");
            startInfo.ArgumentList.Add("--sub-langs");
            startInfo.ArgumentList.Add(string.Join(",", item.SubtitleLanguages.Distinct(StringComparer.OrdinalIgnoreCase)));
            startInfo.ArgumentList.Add("--sub-format");
            startInfo.ArgumentList.Add("srt/best");
        }
        startInfo.ArgumentList.Add("--progress-template");
        startInfo.ArgumentList.Add(
            "download:GOATDM_PROGRESS|%(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.total_bytes_estimate)s|%(progress.speed)s|%(progress._percent_str)s");
        startInfo.ArgumentList.Add("--print");
        startInfo.ArgumentList.Add("after_move:GOATDM_FILE|%(filepath)s");
        startInfo.ArgumentList.Add("--format");
        startInfo.ArgumentList.Add(item.MediaFormatSelector);
        if (merged)
        {
            startInfo.ArgumentList.Add("--merge-output-format");
            startInfo.ArgumentList.Add(container);
            startInfo.ArgumentList.Add("--ffmpeg-location");
            startInfo.ArgumentList.Add(tools.DirectoryPath);
        }
        startInfo.ArgumentList.Add("--output");
        startInfo.ArgumentList.Add(outputTemplate);
        startInfo.ArgumentList.Add(item.Url);
        startInfo.WorkingDirectory = item.Destination;

        string? completedPath = null;
        var errors = new ConcurrentQueue<string>();
        var resultCode = await RunStreamingAsync(
            startInfo,
            line =>
            {
                if (line.StartsWith("GOATDM_FILE|", StringComparison.Ordinal))
                {
                    completedPath = line["GOATDM_FILE|".Length..].Trim();
                    return;
                }

                if (TryParseProgress(line, out var report))
                    progress.Report(report);
                else if (line.Contains("ERROR:", StringComparison.OrdinalIgnoreCase))
                    errors.Enqueue(line);
            },
            line =>
            {
                if (line.StartsWith("GOATDM_FILE|", StringComparison.Ordinal))
                {
                    completedPath = line["GOATDM_FILE|".Length..].Trim();
                    return;
                }

                if (TryParseProgress(line, out var report))
                    progress.Report(report);
                else if (!string.IsNullOrWhiteSpace(line))
                    errors.Enqueue(line);
            },
            cancellationToken);

        if (resultCode != 0)
            throw new InvalidOperationException(FormatError(string.Join(Environment.NewLine, errors), item.Url, resultCode));
        if (string.IsNullOrWhiteSpace(completedPath) || !File.Exists(completedPath))
            throw new IOException("The media tool finished without producing the expected download file.");

        var completedFile = new FileInfo(completedPath);
        item.FileName = completedFile.Name;
        item.BytesReceived = completedFile.Length;
        item.TotalBytes = completedFile.Length;
        progress.Report(new DownloadProgress(completedFile.Length, completedFile.Length, 0));
    }

    private static bool IsSupportedContainer(string? container) =>
        container is "mkv" or "mp4" or "webm";

    public static bool HasPartialFile(DownloadItem item)
    {
        if (!Directory.Exists(item.Destination))
            return false;
        var outputStem = Path.GetFileNameWithoutExtension(item.FileName);
        return Directory.EnumerateFiles(item.Destination)
            .Any(path => Path.GetFileName(path).StartsWith(outputStem + ".", StringComparison.OrdinalIgnoreCase)
                && path.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
            || File.Exists(Path.Combine(item.Destination, item.FileName + ".part"));
    }

    private static ProcessStartInfo CreateStartInfo(MediaToolPaths tools) => new(tools.YtDlp)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8
    };

    private static void AddCommonArguments(
        ProcessStartInfo startInfo,
        MediaToolPaths tools,
        bool allowPlaylist = false)
    {
        startInfo.ArgumentList.Add("--ignore-config");
        if (!allowPlaylist)
            startInfo.ArgumentList.Add("--no-playlist");
        startInfo.ArgumentList.Add("--no-warnings");
        startInfo.ArgumentList.Add("--no-color");
        startInfo.ArgumentList.Add("--js-runtimes");
        startInfo.ArgumentList.Add($"deno:{tools.Deno}");
    }

    private static string? ReadString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property)
            && property.ValueKind == JsonValueKind.String
                ? property.GetString()
                : null;

    private static async Task<int> RunStreamingAsync(
        ProcessStartInfo startInfo,
        Action<string> stdoutLine,
        Action<string> stderrLine,
        CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
                throw new InvalidOperationException("Windows could not start the media download engine.");
        }
        catch (Win32Exception exception)
        {
            throw new InvalidOperationException(
                "The video download engine could not be started. Add the video link again to set up media support.",
                exception);
        }

        var stdoutTask = ReadLinesAsync(process.StandardOutput, stdoutLine, cancellationToken);
        var stderrTask = ReadLinesAsync(process.StandardError, stderrLine, cancellationToken);
        using var registration = cancellationToken.Register(() => TryTerminate(process));
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryTerminate(process);
            await process.WaitForExitAsync(CancellationToken.None);
            await Task.WhenAll(stdoutTask, stderrTask);
            throw;
        }

        await Task.WhenAll(stdoutTask, stderrTask);
        return process.ExitCode;
    }

    private static async Task ReadLinesAsync(
        StreamReader reader,
        Action<string> onLine,
        CancellationToken cancellationToken)
    {
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
            onLine(line);
    }

    private static async Task<(int ExitCode, string StandardOutput, string StandardError)> RunCaptureAsync(
        ProcessStartInfo startInfo,
        CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
                throw new InvalidOperationException("Windows could not start the video information reader.");
        }
        catch (Win32Exception exception)
        {
            throw new InvalidOperationException(
                "The video download engine could not be started. Add the video link again to set up media support.",
                exception);
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        using var registration = cancellationToken.Register(() => TryTerminate(process));
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryTerminate(process);
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        return (process.ExitCode, stdout, stderr);
    }

    internal static bool TryParseProgress(string line, out DownloadProgress progress)
    {
        progress = default!;
        var markerIndex = line.IndexOf("GOATDM_PROGRESS|", StringComparison.Ordinal);
        if (markerIndex < 0)
            return TryParseStandardProgress(line, out progress);
        line = line[markerIndex..];

        var columns = line.Split('|');
        if (columns.Length < 6
            || !long.TryParse(columns[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var received))
            return false;

        long? total = ParseByteCount(columns[2]) ?? ParseByteCount(columns[3]);
        var speed = double.TryParse(columns[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedSpeed)
            ? parsedSpeed
            : 0;
        var percentText = columns[5].Trim().TrimEnd('%').Trim();
        double? percent = double.TryParse(percentText, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedPercent)
            ? Math.Clamp(parsedPercent, 0, 100)
            : total is > 0
                ? Math.Clamp(received * 100d / total.Value, 0, 100)
                : null;
        progress = new DownloadProgress(received, total, speed, percent);
        return true;
    }

    private static bool TryParseStandardProgress(string line, out DownloadProgress progress)
    {
        progress = default!;
        var markerIndex = line.IndexOf("[download]", StringComparison.OrdinalIgnoreCase);
        var percentIndex = line.IndexOf('%', markerIndex < 0 ? 0 : markerIndex);
        if (markerIndex < 0 || percentIndex < 0)
            return false;

        var valueStart = markerIndex + "[download]".Length;
        var percentText = line[valueStart..percentIndex].Trim();
        var lastSpace = percentText.LastIndexOf(' ');
        if (lastSpace >= 0)
            percentText = percentText[(lastSpace + 1)..];
        if (!double.TryParse(percentText, NumberStyles.Float, CultureInfo.InvariantCulture, out var percent))
            return false;

        progress = new DownloadProgress(null, null, 0, Math.Clamp(percent, 0, 100));
        return true;
    }

    private static long? ParseByteCount(string value) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            && parsed > 0
                ? parsed
                : null;

    private static string FormatError(string error, string url, int exitCode)
    {
        var lines = error
            .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.Contains("ERROR:", StringComparison.OrdinalIgnoreCase))
            .TakeLast(3)
            .Select(line => line.Replace(url, "the video link", StringComparison.OrdinalIgnoreCase))
            .ToList();
        return lines.Count > 0
            ? string.Join(Environment.NewLine, lines)
            : $"The video download failed (media engine exit code {exitCode}). Check that the link is public and the source is available.";
    }

    private static void TryTerminate(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(true);
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
        }
    }
}
