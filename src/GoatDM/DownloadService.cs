using System.Net.Http.Headers;
using System.Net;
using System.Net.Http;
using System.IO;
using System.Text.Json;
using System.Security.Cryptography;

namespace GoatDM;

internal sealed class DownloadService : IDisposable
{
    private const long SegmentedTransferMinimumBytes = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions ManifestJsonOptions = new() { WriteIndented = true };
    private readonly HttpClient _client = new(new HttpClientHandler { AllowAutoRedirect = true })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    public DownloadService()
    {
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("GoatDM/1.0");
    }

    public async Task DownloadAsync(
        DownloadItem item,
        IProgress<DownloadProgress> progress,
        CancellationToken cancellationToken,
        int maxConnections = 1,
        int maxMegabytesPerSecond = 0,
        DownloadRateLimiter? globalRateLimiter = null,
        Action<string>? retryStatus = null)
    {
        const int maxRetries = 3;
        if (item.ExpectedSha256 is { } expectedHash
            && (expectedHash.Length != 64 || !expectedHash.All(Uri.IsHexDigit)))
            throw new InvalidDataException("The saved Metalink SHA-256 checksum is invalid.");

        var existingPath = Path.Combine(item.Destination, item.FileName);
        if (item.SkipIfExists && File.Exists(existingPath))
        {
            var existing = new FileInfo(existingPath);
            item.BytesReceived = existing.Length;
            item.TotalBytes = existing.Length;
            progress.Report(new DownloadProgress(existing.Length, existing.Length, 0));
            return;
        }

        var requestedFileName = item.FileName;
        var candidates = new[] { item.Url }
            .Concat(item.MirrorUrls ?? [])
            .Where(url => !string.IsNullOrWhiteSpace(url))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        HttpRequestException? lastFailure = null;
        for (var mirrorIndex = 0; mirrorIndex < candidates.Count; mirrorIndex++)
        {
            if (mirrorIndex > 0)
                item.FileName = requestedFileName;
            var sourceUrl = candidates[mirrorIndex];
            if (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out var sourceUri)
                || sourceUri.Scheme is not ("http" or "https")
                || string.IsNullOrWhiteSpace(sourceUri.Host))
                throw new InvalidOperationException("Only HTTP and HTTPS Metalink mirrors are supported.");

            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    await DownloadOnceAsync(
                        item,
                        sourceUri.AbsoluteUri,
                        progress,
                        cancellationToken,
                        maxConnections,
                        maxMegabytesPerSecond,
                        globalRateLimiter);
                    if (!await VerifyChecksumAsync(item, cancellationToken))
                    {
                        if (mirrorIndex + 1 < candidates.Count)
                        {
                            retryStatus?.Invoke("The downloaded file failed its checksum; switching to the next Metalink mirror…");
                            item.FileName = requestedFileName;
                            break;
                        }
                        throw new InvalidDataException(
                            "The downloaded file did not match its Metalink SHA-256 checksum and was removed.");
                    }
                    return;
                }
                catch (HttpRequestException exception) when (IsTransient(exception))
                {
                    lastFailure = exception;
                    if (attempt < maxRetries)
                    {
                        var delay = TimeSpan.FromSeconds(1 << attempt);
                        retryStatus?.Invoke($"Connection interrupted; retrying in {delay.TotalSeconds:0} seconds…");
                        await Task.Delay(delay, cancellationToken);
                        continue;
                    }

                    if (mirrorIndex + 1 < candidates.Count)
                    {
                        retryStatus?.Invoke("Switching to the next Metalink mirror…");
                        ClearPartialTransferState(item);
                        break;
                    }

                    throw;
                }
                catch (HttpRequestException exception) when (mirrorIndex + 1 < candidates.Count)
                {
                    lastFailure = exception;
                    retryStatus?.Invoke("The current Metalink mirror is unavailable; switching mirrors…");
                    ClearPartialTransferState(item);
                    break;
                }
            }
        }

        throw lastFailure ?? new HttpRequestException("All Metalink mirrors failed.");
    }

    private async Task DownloadOnceAsync(
        DownloadItem item,
        string sourceUrl,
        IProgress<DownloadProgress> progress,
        CancellationToken cancellationToken,
        int maxConnections,
        int maxMegabytesPerSecond,
        DownloadRateLimiter? globalRateLimiter)
    {
        var uri = new Uri(sourceUrl);
        if (uri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("Only HTTP and HTTPS links are supported in GoatDM 1.0.");

        Directory.CreateDirectory(item.Destination);
        var partialPath = Path.Combine(item.Destination, item.FileName + ".part");
        var manifestPath = GetSegmentManifestPath(partialPath);
        var existingLength = File.Exists(partialPath) ? new FileInfo(partialPath).Length : 0L;
        var hasPartial = existingLength > 0;
        var resumeMetadataPath = GetResumeMetadataPath(partialPath);
        DownloadResumeMetadata? resumeMetadata = null;
        if (hasPartial && File.Exists(resumeMetadataPath))
        {
            try
            {
                resumeMetadata = JsonSerializer.Deserialize<DownloadResumeMetadata>(
                    await File.ReadAllTextAsync(resumeMetadataPath, cancellationToken));
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException("The saved resume metadata is invalid; the partial file was kept.", exception);
            }

            if (resumeMetadata is not null
                && !string.Equals(resumeMetadata.SourceUrl, uri.AbsoluteUri, StringComparison.Ordinal))
                throw new InvalidDataException("The saved partial file belongs to a different URL and was kept.");
        }

        if (File.Exists(manifestPath))
        {
            var rangeInfo = await ProbeRangeSupportAsync(uri, cancellationToken);
            if (rangeInfo is null)
                throw new HttpRequestException("This server no longer supports byte ranges; the segmented partial file was kept.");
            await DownloadSegmentedAsync(
                item,
                uri,
                partialPath,
                manifestPath,
                rangeInfo,
                Math.Clamp(maxConnections, 1, 8),
                progress,
                cancellationToken,
                maxMegabytesPerSecond,
                globalRateLimiter);
            return;
        }

        if (!hasPartial && maxConnections > 1)
        {
            var rangeInfo = await ProbeRangeSupportAsync(uri, cancellationToken);
            if (rangeInfo is not null && rangeInfo.TotalLength >= SegmentedTransferMinimumBytes)
            {
                var manifest = CreateSegmentManifest(uri, rangeInfo, Math.Clamp(maxConnections, 2, 8));
                await SaveSegmentManifestAsync(manifestPath, manifest);
                await DownloadSegmentedAsync(
                    item,
                    uri,
                    partialPath,
                    manifestPath,
                    rangeInfo,
                    Math.Clamp(maxConnections, 2, 8),
                    progress,
                    cancellationToken,
                    maxMegabytesPerSecond,
                    globalRateLimiter);
                return;
            }
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (hasPartial)
        {
            request.Headers.Range = new RangeHeaderValue(existingLength, null);
            if (resumeMetadata is not null)
                SetIfRange(request, new RangeSupportInfo(
                    resumeMetadata.TotalLength ?? 0,
                    resumeMetadata.ETag,
                    resumeMetadata.LastModified));
        }

        using var response = await _client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        response.EnsureSuccessStatusCode();
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is "text/html" or "application/xhtml+xml")
            throw new InvalidOperationException(
                "The server returned a web page, not a direct file. Add a supported video page to inspect its available formats.");

        var append = existingLength > 0 && response.StatusCode == HttpStatusCode.PartialContent;
        if (append && response.Content.Headers.ContentRange?.From != existingLength)
            throw new HttpRequestException("The server returned an invalid byte range; the partial file was kept.");
        if (append && resumeMetadata is not null
            && HasResumeValidatorChanged(resumeMetadata, response.Headers.ETag?.ToString(), response.Content.Headers.LastModified))
        {
            File.Delete(partialPath);
            File.Delete(resumeMetadataPath);
            response.Dispose();
            await DownloadOnceAsync(
                item,
                sourceUrl,
                progress,
                cancellationToken,
                maxConnections,
                maxMegabytesPerSecond,
                globalRateLimiter);
            return;
        }
        if (!append)
            existingLength = 0;

        if (!hasPartial)
        {
            var suggested = response.Content.Headers.ContentDisposition?.FileNameStar
                ?? response.Content.Headers.ContentDisposition?.FileName;
            if (!string.IsNullOrWhiteSpace(suggested))
                item.FileName = DownloadFileName.FromResponse(suggested, uri);
        }
        partialPath = Path.Combine(item.Destination, item.FileName + ".part");
        resumeMetadataPath = GetResumeMetadataPath(partialPath);

        item.TotalBytes = response.Content.Headers.ContentRange?.Length
            ?? (response.Content.Headers.ContentLength is long length ? length + existingLength : null);
        if (item.TotalBytes is long totalBytes)
            EnsureAvailableSpace(item.Destination, Math.Max(0, totalBytes - existingLength));
        var currentMetadata = new DownloadResumeMetadata
        {
            SourceUrl = uri.AbsoluteUri,
            ETag = response.Headers.ETag?.ToString(),
            LastModified = response.Content.Headers.LastModified,
            TotalLength = item.TotalBytes
        };
        await File.WriteAllTextAsync(
            resumeMetadataPath,
            JsonSerializer.Serialize(currentMetadata, ManifestJsonOptions),
            cancellationToken);

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[128 * 1024];
        var limiter = new DownloadRateLimiter(maxMegabytesPerSecond);
        var total = existingLength;
        var speedWindowBytes = 0L;
        var speedWindowStart = DateTime.UtcNow;
        await using (var destination = new FileStream(
            partialPath,
            append ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.Read,
            128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            while (true)
            {
                var read = await source.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                    break;

                if (item.TotalBytes is long expectedTotal)
                    EnsureAvailableSpace(item.Destination, Math.Max(0, expectedTotal - total));
                else
                    EnsureAvailableSpace(item.Destination, read);
                if (globalRateLimiter is not null)
                    await globalRateLimiter.WaitAsync(read, cancellationToken);
                await limiter.WaitAsync(read, cancellationToken);
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                total += read;
                speedWindowBytes += read;
                var elapsed = DateTime.UtcNow - speedWindowStart;
                if (elapsed.TotalMilliseconds >= 350)
                {
                    progress.Report(new DownloadProgress(
                        total,
                        item.TotalBytes,
                        speedWindowBytes / Math.Max(elapsed.TotalSeconds, 0.001)));
                    speedWindowBytes = 0;
                    speedWindowStart = DateTime.UtcNow;
                }
            }

            await destination.FlushAsync(cancellationToken);
        }

        progress.Report(new DownloadProgress(total, item.TotalBytes, 0));
        item.BytesReceived = total;
        if (item.TotalBytes is long expectedLength && total < expectedLength)
            throw new HttpRequestException("The server ended the response early; retry to resume the partial file.");

        var finalPath = ResolveFinalPath(item.Destination, item.FileName);
        File.Move(partialPath, finalPath);
        File.Delete(resumeMetadataPath);
        item.FileName = Path.GetFileName(finalPath);
        item.BytesReceived = total;
        item.TotalBytes = total;
    }

    private async Task<RangeSupportInfo?> ProbeRangeSupportAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Range = new RangeHeaderValue(0, 0);
        using var response = await _client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        if (response.StatusCode != HttpStatusCode.PartialContent)
        {
            response.EnsureSuccessStatusCode();
            return null;
        }

        var range = response.Content.Headers.ContentRange;
        if (range?.Unit != "bytes"
            || range.From != 0
            || range.To != 0
            || range.Length is not long totalLength
            || totalLength <= 0)
            return null;

        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is "text/html" or "application/xhtml+xml")
            throw new InvalidOperationException(
                "The server returned a web page, not a direct file. Add a supported video page to inspect its available formats.");
        return new RangeSupportInfo(
            totalLength,
            response.Headers.ETag?.ToString(),
            response.Content.Headers.LastModified);
    }

    private async Task DownloadSegmentedAsync(
        DownloadItem item,
        Uri uri,
        string partialPath,
        string manifestPath,
        RangeSupportInfo rangeInfo,
        int maxConnections,
        IProgress<DownloadProgress> progress,
        CancellationToken cancellationToken,
        int maxMegabytesPerSecond,
        DownloadRateLimiter? globalRateLimiter)
    {
        var totalLength = rangeInfo.TotalLength;
        DownloadSegmentManifest manifest;
        if (File.Exists(manifestPath))
        {
            try
            {
                manifest = JsonSerializer.Deserialize<DownloadSegmentManifest>(
                    await File.ReadAllTextAsync(manifestPath, cancellationToken))
                    ?? throw new InvalidDataException("The saved segmented-download state is empty.");
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException("The saved segmented-download state is invalid; the partial file was kept.", exception);
            }

            ValidateSegmentManifest(manifest, totalLength);
            if (manifest.SourceUrl is not null
                && !string.Equals(manifest.SourceUrl, uri.AbsoluteUri, StringComparison.Ordinal))
                throw new InvalidDataException("The saved partial file belongs to a different URL and was kept.");

            var sourceChanged = manifest.SourceUrl is null
                || HasRemoteValidatorChanged(manifest, rangeInfo);
            if (sourceChanged)
            {
                if (File.Exists(partialPath))
                    File.Delete(partialPath);
                File.Delete(manifestPath);
                manifest = CreateSegmentManifest(uri, rangeInfo, maxConnections);
                await SaveSegmentManifestAsync(manifestPath, manifest);
            }
            else
            {
                manifest.ETag ??= rangeInfo.ETag;
                manifest.LastModified ??= rangeInfo.LastModified;
            }

            if (manifest.CompletedFileName is { Length: > 0 } completedName
                && !File.Exists(partialPath))
            {
                var completedPath = Path.Combine(item.Destination, Path.GetFileName(completedName));
                if (File.Exists(completedPath) && new FileInfo(completedPath).Length == totalLength)
                {
                    item.FileName = Path.GetFileName(completedPath);
                    item.BytesReceived = totalLength;
                    item.TotalBytes = totalLength;
                    progress.Report(new DownloadProgress(totalLength, totalLength, 0));
                    File.Delete(manifestPath);
                    return;
                }
            }
            if (!File.Exists(partialPath))
            {
                manifest.CompletedFileName = null;
                foreach (var segment in manifest.Segments)
                    segment.Completed = false;
                await SaveSegmentManifestAsync(manifestPath, manifest);
            }
        }
        else
        {
            manifest = CreateSegmentManifest(uri, rangeInfo, maxConnections);
            await SaveSegmentManifestAsync(manifestPath, manifest);
        }

        if (manifest.TotalLength != totalLength)
            throw new HttpRequestException("The remote file size changed since the partial download was started; its partial data was kept.");

        var completedBytes = manifest.Segments
            .Where(segment => segment.Completed)
            .Sum(segment => segment.Length);
        EnsureAvailableSpace(item.Destination, Math.Max(0, totalLength - completedBytes));
        await using var output = new FileStream(
            partialPath,
            FileMode.OpenOrCreate,
            FileAccess.Write,
            FileShare.ReadWrite,
            128 * 1024,
            FileOptions.Asynchronous | FileOptions.RandomAccess);
        if (output.Length == 0)
            output.SetLength(totalLength);
        else if (output.Length != totalLength)
            throw new InvalidDataException("The segmented partial file has an unexpected length and was kept.");

        item.TotalBytes = totalLength;
        item.BytesReceived = completedBytes;
        progress.Report(new DownloadProgress(completedBytes, totalLength, 0));

        using var segmentSlots = new SemaphoreSlim(Math.Clamp(maxConnections, 1, 8));
        using var manifestLock = new SemaphoreSlim(1, 1);
        var limiter = new DownloadRateLimiter(maxMegabytesPerSecond);
        long downloadedThisRun = 0;
        long speedWindowBytes = 0;
        var speedWindowStart = DateTime.UtcNow;
        var speedLock = new object();
        var segmentTasks = manifest.Segments
            .Where(segment => !segment.Completed)
            .Select(async segment =>
            {
                await segmentSlots.WaitAsync(cancellationToken);
                try
                {
                    await DownloadSegmentAsync(
                        uri,
                        output.SafeFileHandle,
                        segment,
                        rangeInfo,
                        limiter,
                        globalRateLimiter,
                        read =>
                        {
                            Interlocked.Add(ref downloadedThisRun, read);
                            Interlocked.Add(ref speedWindowBytes, read);
                            lock (speedLock)
                            {
                                var elapsed = DateTime.UtcNow - speedWindowStart;
                                if (elapsed.TotalMilliseconds >= 350)
                                {
                                    progress.Report(new DownloadProgress(
                                        completedBytes + Interlocked.Read(ref downloadedThisRun),
                                        totalLength,
                                        Interlocked.Read(ref speedWindowBytes) / Math.Max(elapsed.TotalSeconds, 0.001)));
                                    Interlocked.Exchange(ref speedWindowBytes, 0);
                                    speedWindowStart = DateTime.UtcNow;
                                }
                            }
                        },
                        cancellationToken);

                    await manifestLock.WaitAsync(cancellationToken);
                    try
                    {
                        segment.Completed = true;
                        await SaveSegmentManifestAsync(manifestPath, manifest);
                        Interlocked.Add(ref completedBytes, segment.Length);
                    }
                    finally
                    {
                        manifestLock.Release();
                    }
                }
                finally
                {
                    segmentSlots.Release();
                }
            })
            .ToList();
        await Task.WhenAll(segmentTasks);
        await output.FlushAsync(cancellationToken);

        if (manifest.Segments.Any(segment => !segment.Completed))
            throw new IOException("The segmented download did not complete every byte range.");

        await output.DisposeAsync();
        progress.Report(new DownloadProgress(totalLength, totalLength, 0));
        item.BytesReceived = totalLength;
        item.TotalBytes = totalLength;

        while (true)
        {
            var finalPath = ResolveFinalPath(item.Destination, item.FileName);
            manifest.CompletedFileName = Path.GetFileName(finalPath);
            await SaveSegmentManifestAsync(manifestPath, manifest);
            try
            {
                File.Move(partialPath, finalPath);
                item.FileName = Path.GetFileName(finalPath);
                break;
            }
            catch (IOException) when (File.Exists(finalPath))
            {
                manifest.CompletedFileName = null;
            }
        }

        File.Delete(manifestPath);
    }

    private async Task DownloadSegmentAsync(
        Uri uri,
        Microsoft.Win32.SafeHandles.SafeFileHandle outputHandle,
        DownloadSegmentRange segment,
        RangeSupportInfo rangeInfo,
        DownloadRateLimiter limiter,
        DownloadRateLimiter? globalRateLimiter,
        Action<int> onBytesRead,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Range = new RangeHeaderValue(segment.Start, segment.End);
        SetIfRange(request, rangeInfo);
        using var response = await _client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        var totalLength = rangeInfo.TotalLength;
        if (response.StatusCode != HttpStatusCode.PartialContent
            || response.Content.Headers.ContentRange is not { } range
            || range.From != segment.Start
            || range.To != segment.End
            || range.Length != totalLength)
            throw new HttpRequestException("The server returned an invalid byte range; the segmented partial file was kept.");
        if (rangeInfo.ETag is not null
            && !string.Equals(response.Headers.ETag?.ToString(), rangeInfo.ETag, StringComparison.Ordinal))
            throw new HttpRequestException("The remote file changed during download; retry to restart with the new version.");
        if (rangeInfo.LastModified is DateTimeOffset lastModified
            && response.Content.Headers.LastModified != lastModified)
            throw new HttpRequestException("The remote file changed during download; retry to restart with the new version.");

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[128 * 1024];
        var offset = segment.Start;
        var expectedLength = segment.Length;
        long received = 0;
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken);
            if (read == 0)
                break;
            if (received + read > expectedLength)
                throw new HttpRequestException("The server sent more data than the requested byte range.");

            if (globalRateLimiter is not null)
                await globalRateLimiter.WaitAsync(read, cancellationToken);
            await limiter.WaitAsync(read, cancellationToken);
            await RandomAccess.WriteAsync(outputHandle, buffer.AsMemory(0, read), offset, cancellationToken);
            offset += read;
            received += read;
            onBytesRead(read);
        }

        if (received != expectedLength)
            throw new HttpRequestException("The server ended a segmented response early; retry to resume the incomplete ranges.");
    }

    private static DownloadSegmentManifest CreateSegmentManifest(
        Uri uri,
        RangeSupportInfo rangeInfo,
        int requestedSegments)
    {
        var totalLength = rangeInfo.TotalLength;
        var segmentCount = Math.Clamp(requestedSegments, 1, (int)Math.Min(totalLength, 8));
        var segmentLength = (totalLength + segmentCount - 1) / segmentCount;
        var segments = new List<DownloadSegmentRange>();
        for (long start = 0; start < totalLength; start += segmentLength)
        {
            segments.Add(new DownloadSegmentRange
            {
                Start = start,
                End = Math.Min(totalLength - 1, start + segmentLength - 1)
            });
        }
        return new DownloadSegmentManifest
        {
            TotalLength = totalLength,
            Segments = segments,
            SourceUrl = uri.AbsoluteUri,
            ETag = rangeInfo.ETag,
            LastModified = rangeInfo.LastModified
        };
    }

    private static void ValidateSegmentManifest(DownloadSegmentManifest manifest, long expectedLength)
    {
        if (manifest.Version != 1
            || manifest.TotalLength != expectedLength
            || manifest.Segments is null
            || manifest.Segments.Count == 0
            || (manifest.SourceUrl is not null
                && !Uri.TryCreate(manifest.SourceUrl, UriKind.Absolute, out _))
            || (manifest.CompletedFileName is { Length: > 0 } name
                && !string.Equals(name, Path.GetFileName(name), StringComparison.Ordinal)))
            throw new InvalidDataException("The saved segmented-download state does not match the remote file.");

        long nextExpectedByte = 0;
        foreach (var segment in manifest.Segments.OrderBy(segment => segment.Start))
        {
            if (segment.Start != nextExpectedByte
                || segment.End < segment.Start
                || segment.End >= expectedLength)
                throw new InvalidDataException("The saved segmented-download ranges are invalid.");
            nextExpectedByte = segment.End + 1;
        }
        if (nextExpectedByte != expectedLength)
            throw new InvalidDataException("The saved segmented-download ranges do not cover the remote file.");
    }

    private static bool HasRemoteValidatorChanged(
        DownloadSegmentManifest manifest,
        RangeSupportInfo current)
    {
        if (manifest.ETag is not null)
            return !string.Equals(manifest.ETag, current.ETag, StringComparison.Ordinal);
        if (manifest.LastModified is DateTimeOffset lastModified)
            return current.LastModified != lastModified;
        return false;
    }

    internal static bool HasResumeValidatorChanged(
        DownloadResumeMetadata saved,
        string? currentETag,
        DateTimeOffset? currentLastModified)
    {
        if (saved.ETag is not null)
            return !string.Equals(saved.ETag, currentETag, StringComparison.Ordinal);
        if (saved.LastModified is DateTimeOffset lastModified)
            return currentLastModified != lastModified;
        return false;
    }

    private static void SetIfRange(HttpRequestMessage request, RangeSupportInfo rangeInfo)
    {
        if (rangeInfo.ETag is not null
            && EntityTagHeaderValue.TryParse(rangeInfo.ETag, out var entityTag)
            && entityTag is { IsWeak: false })
        {
            request.Headers.IfRange = new RangeConditionHeaderValue(entityTag);
        }
        else if (rangeInfo.LastModified is DateTimeOffset lastModified)
        {
            request.Headers.IfRange = new RangeConditionHeaderValue(lastModified);
        }
    }

    private static bool IsTransient(HttpRequestException exception)
    {
        if (exception.StatusCode is HttpStatusCode.RequestTimeout
            or HttpStatusCode.TooManyRequests
            || exception.StatusCode is HttpStatusCode status && (int)status >= 500)
            return true;

        return exception.StatusCode is null
            && (exception.HttpRequestError is HttpRequestError.ConnectionError
                or HttpRequestError.NameResolutionError
                or HttpRequestError.SecureConnectionError);
    }

    internal static void EnsureAvailableSpace(string directory, long requiredBytes)
    {
        if (requiredBytes <= 0)
            return;

        var root = Path.GetPathRoot(Path.GetFullPath(directory))
            ?? throw new IOException("GoatDM could not determine the destination drive.");
        var available = new DriveInfo(root).AvailableFreeSpace;
        if (available < requiredBytes)
            throw new IOException(
                $"Not enough free space to finish this download. Need {FormatBytes(requiredBytes)}; " +
                $"{FormatBytes(available)} is available.");
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var size = (double)bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return $"{size:0.#} {units[unit]}";
    }

    private static async Task SaveSegmentManifestAsync(string manifestPath, DownloadSegmentManifest manifest)
    {
        var temporaryPath = manifestPath + ".tmp";
        await File.WriteAllTextAsync(
            temporaryPath,
            JsonSerializer.Serialize(manifest, ManifestJsonOptions));
        File.Move(temporaryPath, manifestPath, true);
    }

    private static string GetSegmentManifestPath(string partialPath) => partialPath + ".segments.json";

    private static string GetResumeMetadataPath(string partialPath) => partialPath + ".resume.json";

    private static async Task<bool> VerifyChecksumAsync(DownloadItem item, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(item.ExpectedSha256))
            return true;
        if (item.ExpectedSha256.Length != 64 || !item.ExpectedSha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("The saved Metalink SHA-256 checksum is invalid.");

        var path = Path.Combine(item.Destination, item.FileName);
        byte[] actual;
        await using (var stream = File.OpenRead(path))
            actual = await SHA256.HashDataAsync(stream, cancellationToken);

        if (Convert.ToHexString(actual).Equals(item.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            return true;

        File.Delete(path);
        item.BytesReceived = 0;
        item.TotalBytes = null;
        return false;
    }

    private static void ClearPartialTransferState(DownloadItem item)
    {
        var partialPath = Path.Combine(item.Destination, item.FileName + ".part");
        foreach (var path in new[]
                 {
                     partialPath,
                     GetResumeMetadataPath(partialPath),
                     GetSegmentManifestPath(partialPath)
                 })
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    private static string ResolveFinalPath(string destination, string fileName)
    {
        var candidate = Path.Combine(destination, fileName);
        if (!File.Exists(candidate))
            return candidate;

        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var index = 2; ; index++)
        {
            candidate = Path.Combine(destination, $"{baseName} ({index}){extension}");
            if (!File.Exists(candidate))
                return candidate;
        }
    }

    public void Dispose() => _client.Dispose();
}

internal sealed record RangeSupportInfo(
    long TotalLength,
    string? ETag = null,
    DateTimeOffset? LastModified = null);

internal sealed class DownloadResumeMetadata
{
    public string SourceUrl { get; set; } = "";
    public string? ETag { get; set; }
    public DateTimeOffset? LastModified { get; set; }
    public long? TotalLength { get; set; }
}

internal sealed class DownloadSegmentManifest
{
    public int Version { get; set; } = 1;
    public long TotalLength { get; set; }
    public List<DownloadSegmentRange> Segments { get; set; } = [];
    public string? CompletedFileName { get; set; }
    public string? SourceUrl { get; set; }
    public string? ETag { get; set; }
    public DateTimeOffset? LastModified { get; set; }

    public DownloadSegmentManifest()
    {
    }
}

internal sealed class DownloadSegmentRange
{
    public long Start { get; set; }
    public long End { get; set; }
    public bool Completed { get; set; }
    public long Length => End - Start + 1;

    public DownloadSegmentRange()
    {
    }
}

internal static class DownloadFileName
{
    public static string FromUrl(Uri uri)
    {
        var segment = uri.Segments.LastOrDefault()?.Trim('/');
        return Clean(Uri.UnescapeDataString(string.IsNullOrWhiteSpace(segment) ? "download" : segment));
    }

    public static string FromResponse(string? suggested, Uri uri)
    {
        var name = string.IsNullOrWhiteSpace(suggested)
            ? FromUrl(uri)
            : suggested.Trim().Trim('"');
        return Clean(name);
    }

    internal static string Clean(string name)
    {
        foreach (var invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid, '_');
        name = name.Trim().TrimEnd('.');
        return string.IsNullOrWhiteSpace(name) ? "download" : name;
    }
}
