using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using GoatDM;

var workingDirectory = Path.Combine(Path.GetTempPath(), "GoatDM-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(workingDirectory);

try
{
    await VerifyDirectDownloadAndSuggestedName(workingDirectory);
    await VerifyExistingDirectDownloadIsSkipped(workingDirectory);
    await VerifyMetalinkMirrorFallbackAndChecksum(workingDirectory);
    await VerifyByteRangeResume(workingDirectory);
    await VerifySegmentedRangeDownload(workingDirectory);
    await VerifySegmentedRangeResume(workingDirectory);
    await VerifySegmentedResumeRestartsWhenEntityChanges(workingDirectory);
    await VerifySegmentedFallback(workingDirectory);
    await VerifyDirectResumeRestartsWhenEntityChanges(workingDirectory);
    await VerifyTransientHttpRetry(workingDirectory);
    await VerifyShortRangeResponseIsNotMarkedComplete(workingDirectory);
    await VerifyWebPageIsNotSavedAsADownload(workingDirectory);
    await VerifyUnsupportedProtocolsAreRejected(workingDirectory);
    VerifyMediaFormatCatalogParsing();
    VerifyMediaDownloadProgressParsing();
    VerifyYouTubeLinkClassification();
    VerifyPlaylistParsing();
    VerifyPlaylistSubscriptionSchedule();
    VerifyMetalinkParsing();
    VerifyQualityPresets();
    await VerifyExistingMediaDownloadIsSkipped(workingDirectory);
    VerifyPageLinkExtraction();
    VerifyBrowserHandoffValidation();
    VerifyMediaToolChecksumParsing();
    VerifyBundledMediaToolsDiscovery(workingDirectory);
    VerifyResumeValidatorComparison();
    VerifyLowDiskSpaceIsRejected(workingDirectory);
    VerifyDownloadHistorySerialization();
    Console.WriteLine("Passed 28 GoatDM download smoke tests.");
}
finally
{
    if (Directory.Exists(workingDirectory))
        Directory.Delete(workingDirectory, true);
}

static async Task VerifyDirectDownloadAndSuggestedName(string directory)
{
    var payload = Encoding.UTF8.GetBytes("direct-download");
    var server = await StartServer(
        payload,
        HttpStatusCode.OK,
        null,
        "attachment; filename=\"server-name.bin\"",
        "application/json");
    var item = new DownloadItem
    {
        Url = server.Url,
        FileName = "fallback.bin",
        Destination = directory
    };

    using var service = new DownloadService();
    await service.DownloadAsync(item, new Progress<DownloadProgress>(), CancellationToken.None);
    await server.Completion;

    var saved = await File.ReadAllBytesAsync(Path.Combine(directory, "server-name.bin"));
    Assert(payload.SequenceEqual(saved), "Direct response body was not saved intact.");
}

static async Task VerifyExistingDirectDownloadIsSkipped(string directory)
{
    var existingPath = Path.Combine(directory, "existing.bin");
    await File.WriteAllTextAsync(existingPath, "keep existing");
    var item = new DownloadItem
    {
        Url = "https://example.com/not-requested",
        FileName = "existing.bin",
        Destination = directory,
        SkipIfExists = true
    };
    using var service = new DownloadService();
    await service.DownloadAsync(item, new Progress<DownloadProgress>(), CancellationToken.None);
    Assert(item.BytesReceived == new FileInfo(existingPath).Length,
        "Skip-existing did not recognize the existing direct download.");
}

static async Task VerifyMetalinkMirrorFallbackAndChecksum(string directory)
{
    var payload = Encoding.UTF8.GetBytes("mirror-fallback");
    var badMirror = await StartServer(Encoding.UTF8.GetBytes("wrong content"), HttpStatusCode.OK, null, null);
    var workingMirror = await StartServer(payload, HttpStatusCode.OK, null, null);
    var item = new DownloadItem
    {
        Url = badMirror.Url,
        MirrorUrls = [workingMirror.Url],
        FileName = "metalink.bin",
        Destination = directory,
        ExpectedSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)).ToLowerInvariant()
    };

    using var service = new DownloadService();
    await service.DownloadAsync(item, new Progress<DownloadProgress>(), CancellationToken.None);
    await badMirror.Completion;
    await workingMirror.Completion;
    var downloaded = await File.ReadAllBytesAsync(Path.Combine(directory, "metalink.bin"));
    Assert(downloaded.SequenceEqual(payload),
        "The Metalink backup mirror was not used to complete and validate the file.");
}

static async Task VerifyByteRangeResume(string directory)
{
    var fullPayload = Encoding.UTF8.GetBytes("12345678");
    var partPath = Path.Combine(directory, "resumed.bin.part");
    await File.WriteAllBytesAsync(partPath, fullPayload[..4]);
    var server = await StartServer(
        fullPayload[4..],
        HttpStatusCode.PartialContent,
        "bytes 4-7/8",
        null);
    var item = new DownloadItem
    {
        Url = server.Url,
        FileName = "resumed.bin",
        Destination = directory
    };

    using var service = new DownloadService();
    await service.DownloadAsync(item, new Progress<DownloadProgress>(), CancellationToken.None);
    var receivedRange = await server.Completion;

    Assert(receivedRange == "bytes=4-", "The resume request did not send the expected Range header.");
    var saved = await File.ReadAllBytesAsync(Path.Combine(directory, "resumed.bin"));
    Assert(fullPayload.SequenceEqual(saved), "The resumed file does not match the complete payload.");
    Assert(!File.Exists(partPath), "The partial file was not renamed after completion.");
}

static async Task VerifySegmentedRangeDownload(string directory)
{
    var payload = Enumerable.Range(0, 3 * 1024 * 1024 + 19)
        .Select(index => (byte)(index % 251))
        .ToArray();
    var server = await StartRangeServer(payload, expectedRequests: 5);
    var item = new DownloadItem
    {
        Url = server.Url,
        FileName = "segmented.bin",
        Destination = directory
    };

    using var service = new DownloadService();
    await service.DownloadAsync(item, new Progress<DownloadProgress>(), CancellationToken.None, 4);
    var ranges = await server.Completion;
    Assert(ranges.Length == 5, "A four-way segmented download should probe and request four ranges.");
    var saved = await File.ReadAllBytesAsync(Path.Combine(directory, "segmented.bin"));
    Assert(payload.SequenceEqual(saved), "The assembled segmented download differs from the original payload.");
}

static async Task VerifySegmentedRangeResume(string directory)
{
    var payload = Enumerable.Range(0, 3 * 1024 * 1024 + 37)
        .Select(index => (byte)((index * 7) % 253))
        .ToArray();
    var segmentLength = (payload.Length + 3L) / 4;
    var partialPath = Path.Combine(directory, "resume-segmented.bin.part");
    var partial = new byte[payload.Length];
    payload.AsSpan(0, (int)segmentLength).CopyTo(partial);
    await File.WriteAllBytesAsync(partialPath, partial);

    var segments = new List<DownloadSegmentRange>();
    for (long start = 0; start < payload.Length; start += segmentLength)
    {
        var end = Math.Min(payload.Length - 1, start + segmentLength - 1);
        segments.Add(new DownloadSegmentRange { Start = start, End = end, Completed = start == 0 });
    }
    var server = await StartRangeServer(payload, expectedRequests: 4);
    var manifest = new DownloadSegmentManifest
    {
        TotalLength = payload.Length,
        Segments = segments,
        SourceUrl = server.Url
    };
    await File.WriteAllTextAsync(
        partialPath + ".segments.json",
        JsonSerializer.Serialize(manifest));

    var item = new DownloadItem
    {
        Url = server.Url,
        FileName = "resume-segmented.bin",
        Destination = directory
    };
    using var service = new DownloadService();
    await service.DownloadAsync(item, new Progress<DownloadProgress>(), CancellationToken.None, 4);
    var ranges = await server.Completion;
    Assert(ranges.Length == 4, "A resumed segmented download should only request unfinished ranges plus the probe.");
    var saved = await File.ReadAllBytesAsync(Path.Combine(directory, "resume-segmented.bin"));
    Assert(payload.SequenceEqual(saved), "The resumed segmented download differs from the original payload.");
}

static async Task VerifySegmentedResumeRestartsWhenEntityChanges(string directory)
{
    var payload = Enumerable.Range(0, 3 * 1024 * 1024 + 41)
        .Select(index => (byte)((index * 11) % 251))
        .ToArray();
    var server = await StartRangeServer(payload, expectedRequests: 5, etag: "\"v2\"");
    var partialPath = Path.Combine(directory, "changed-version.bin.part");
    await File.WriteAllBytesAsync(partialPath, new byte[payload.Length]);
    var segmentLength = (payload.Length + 3L) / 4;
    var manifest = new DownloadSegmentManifest
    {
        TotalLength = payload.Length,
        SourceUrl = server.Url,
        ETag = "\"v1\"",
        Segments = Enumerable.Range(0, 4)
            .Select(index =>
            {
                var start = index * segmentLength;
                return new DownloadSegmentRange
                {
                    Start = start,
                    End = Math.Min(payload.Length - 1, start + segmentLength - 1),
                    Completed = index == 0
                };
            })
            .ToList()
    };
    await File.WriteAllTextAsync(
        partialPath + ".segments.json",
        JsonSerializer.Serialize(manifest));

    var item = new DownloadItem
    {
        Url = server.Url,
        FileName = "changed-version.bin",
        Destination = directory
    };
    using var service = new DownloadService();
    await service.DownloadAsync(item, new Progress<DownloadProgress>(), CancellationToken.None, 4);
    var ranges = await server.Completion;
    var saved = await File.ReadAllBytesAsync(Path.Combine(directory, item.FileName));
    Assert(ranges.Length == 5, "A changed entity should discard stale ranges and request all segments again.");
    Assert(payload.SequenceEqual(saved),
        "The restarted segmented download retained bytes from the previous entity.");
}

static async Task VerifySegmentedFallback(string directory)
{
    var payload = Enumerable.Range(0, 3 * 1024 * 1024 + 11)
        .Select(index => (byte)(index % 239))
        .ToArray();
    var server = await StartNonRangeServer(payload);
    var item = new DownloadItem
    {
        Url = server.Url,
        FileName = "fallback.bin",
        Destination = directory
    };

    using var service = new DownloadService();
    await service.DownloadAsync(item, new Progress<DownloadProgress>(), CancellationToken.None, 4);
    var ranges = await server.Completion;
    Assert(ranges.Length == 2 && ranges[0] == "bytes=0-0" && ranges[1] is null,
        "A server without byte-range support should receive one probe and then a regular single-connection request.");
    var saved = await File.ReadAllBytesAsync(Path.Combine(directory, "fallback.bin"));
    Assert(payload.SequenceEqual(saved), "Single-connection fallback did not save the full response.");
}

static async Task VerifyDirectResumeRestartsWhenEntityChanges(string directory)
{
    var payload = Encoding.UTF8.GetBytes("new-content");
    var server = await StartChangedEntityResumeServer(payload);
    var partialPath = Path.Combine(directory, "changed-direct.bin.part");
    await File.WriteAllBytesAsync(partialPath, Encoding.UTF8.GetBytes("old-"));
    await File.WriteAllTextAsync(
        partialPath + ".resume.json",
        JsonSerializer.Serialize(new DownloadResumeMetadata
        {
            SourceUrl = server.Url,
            ETag = "\"old\"",
            TotalLength = 9
        }));
    var item = new DownloadItem
    {
        Url = server.Url,
        FileName = "changed-direct.bin",
        Destination = directory
    };

    using var service = new DownloadService();
    await service.DownloadAsync(item, new Progress<DownloadProgress>(), CancellationToken.None);
    var ifRange = await server.Completion;
    var saved = await File.ReadAllBytesAsync(Path.Combine(directory, item.FileName));
    Assert(ifRange == "\"old\"", "A resumed request did not send the saved If-Range validator.");
    Assert(payload.SequenceEqual(saved),
        "A changed entity was appended to stale partial bytes.");
}

static async Task VerifyTransientHttpRetry(string directory)
{
    var payload = Encoding.UTF8.GetBytes("retry-success");
    var server = await StartRetryServer(payload);
    var item = new DownloadItem
    {
        Url = server.Url,
        FileName = "retry.bin",
        Destination = directory
    };
    var retryReported = false;
    using var service = new DownloadService();
    await service.DownloadAsync(
        item,
        new Progress<DownloadProgress>(),
        CancellationToken.None,
        retryStatus: _ => retryReported = true);
    await server.Completion;
    var saved = await File.ReadAllBytesAsync(Path.Combine(directory, item.FileName));
    Assert(retryReported, "Transient server errors did not announce the automatic retry.");
    Assert(payload.SequenceEqual(saved),
        "The automatic retry did not save the successful response.");
}

static async Task VerifyUnsupportedProtocolsAreRejected(string directory)
{
    using var service = new DownloadService();
    var item = new DownloadItem
    {
        Url = "ftp://example.com/file.bin",
        FileName = "file.bin",
        Destination = directory
    };

    try
    {
        await service.DownloadAsync(item, new Progress<DownloadProgress>(), CancellationToken.None);
    }
    catch (InvalidOperationException exception) when (exception.Message.Contains("HTTP and HTTPS", StringComparison.Ordinal))
    {
        return;
    }

    throw new InvalidOperationException("Unsupported protocols must be rejected explicitly.");
}

static async Task VerifyWebPageIsNotSavedAsADownload(string directory)
{
    var payload = Encoding.UTF8.GetBytes("<html>not a direct file</html>");
    var server = await StartServer(payload, HttpStatusCode.OK, null, null, "text/html; charset=utf-8");
    var item = new DownloadItem
    {
        Url = server.Url,
        FileName = "watch",
        Destination = directory
    };

    using var service = new DownloadService();
    try
    {
        await service.DownloadAsync(item, new Progress<DownloadProgress>(), CancellationToken.None);
    }
    catch (InvalidOperationException exception) when (exception.Message.Contains("web page", StringComparison.Ordinal))
    {
        await server.Completion;
        Assert(!File.Exists(Path.Combine(directory, "watch")), "A webpage was saved as a completed download.");
        return;
    }

    throw new InvalidOperationException("HTML pages must be rejected instead of saved as files.");
}

static void VerifyMediaFormatCatalogParsing()
{
    const string metadata = """
        {
          "id": "sample",
          "title": "Sample video",
          "uploader": "GoatDM tests",
          "duration": 12,
          "formats": [
            {"format_id":"137","height":1080,"fps":60,"vcodec":"avc1","acodec":"none","ext":"mp4","tbr":5000},
            {"format_id":"135","height":1080,"fps":30,"vcodec":"avc1","acodec":"none","ext":"mp4","tbr":2500},
            {"format_id":"18","height":360,"fps":30,"vcodec":"avc1","acodec":"mp4a","ext":"mp4","tbr":500},
            {"format_id":"140","vcodec":"none","acodec":"mp4a","abr":128,"ext":"m4a","filesize":128000,"language":"en"},
            {"format_id":"141","vcodec":"none","acodec":"mp4a","abr":128,"ext":"m4a","language":"es"}
          ],
          "subtitles":{"en":[{"ext":"vtt"}]},
          "automatic_captions":{"en":[{"ext":"json3"}],"es":[{"ext":"json3"}]}
        }
        """;

    var info = VideoMediaInfo.Parse(metadata);
    Assert(info.Resolutions[0].Height == 1080, "The highest available video resolution was not discovered.");
    Assert(info.Resolutions[0].FrameRates.Any(choice => choice.FrameRate == 60), "The available 60 fps option was not discovered.");
    Assert(info.AudioTracks.Count == 2, "Audio tracks in different languages should remain separately selectable.");
    Assert(info.AudioTracks.Any(track => track.LanguageCode == "es"), "The Spanish audio track was not discovered.");
    Assert(info.Subtitles.Count == 2, "Manual and auto-generated subtitle languages were not parsed correctly.");
    Assert(info.Subtitles.Single(choice => choice.LanguageCode == "es").IsAutomatic,
        "Auto-generated captions should be marked as such.");
}

static void VerifyMediaDownloadProgressParsing()
{
    Assert(MediaDownloadService.TryParseProgress(
            "[download] GOATDM_PROGRESS|1250|NA|5000|1024|25.0%",
            out var progress),
        "The yt-dlp progress template was not recognized.");
    Assert(progress.BytesReceived == 1250
        && progress.TotalBytes == 5000
        && progress.Percent == 25
        && progress.BytesPerSecond == 1024,
        "The yt-dlp progress values were not parsed correctly.");
    Assert(MediaDownloadService.TryParseProgress(
            "[download] 37.5% of ~12.34MiB at 2.00MiB/s ETA 00:04",
            out var standardProgress)
        && standardProgress.BytesReceived is null
        && standardProgress.Percent == 37.5,
        "Standard yt-dlp percentage output was not recognized.");

    var item = new DownloadItem { Status = "Downloading" };
    var indeterminateNotified = false;
    item.PropertyChanged += (_, args) =>
        indeterminateNotified |= args.PropertyName == nameof(DownloadItem.IsIndeterminate);
    item.TotalBytes = 5000;
    Assert(indeterminateNotified, "The progress animation did not refresh when a total became available.");
    item.TotalBytes = null;
    item.BytesReceived = progress.BytesReceived ?? 0;
    item.ReportedProgressPercent = progress.Percent;
    Assert(!item.IsIndeterminate && item.Progress == 25 && item.ProgressLabel == "25%",
        "A reported media percentage was not reflected in the live progress display.");
}

static void VerifyYouTubeLinkClassification()
{
    Assert(YouTubeLinkClassifier.Classify(new Uri("https://www.youtube.com/watch?v=video123")) == YouTubeLinkKind.Video,
        "A YouTube watch URL was not detected as a video.");
    Assert(YouTubeLinkClassifier.Classify(new Uri("https://youtu.be/video123")) == YouTubeLinkKind.Video,
        "A short YouTube URL was not detected as a video.");
    Assert(YouTubeLinkClassifier.Classify(new Uri("https://www.youtube.com/shorts/video123")) == YouTubeLinkKind.Video,
        "A YouTube Shorts URL was not detected as a video.");
    Assert(YouTubeLinkClassifier.Classify(new Uri("https://www.youtube.com/playlist?list=PL123")) == YouTubeLinkKind.Playlist,
        "A playlist URL was not detected as a playlist.");
    Assert(YouTubeLinkClassifier.Classify(new Uri("https://www.youtube.com/@channel/videos")) == YouTubeLinkKind.Unsupported,
        "A channel page was incorrectly treated as a video URL.");
}

static void VerifyPlaylistParsing()
{
    const string json = """
        {
          "title": "Field trip",
          "entries": [
            {"id":"video-a","title":"First video"},
            {"id":"video-a","title":"Duplicate"},
            {"id":"video-b"},
            {"title":"Unavailable"}
          ]
        }
        """;
    var playlist = PlaylistMediaInfo.Parse(json);
    Assert(playlist.Title == "Field trip", "Playlist title was not parsed.");
    Assert(playlist.Entries.Count == 2, "Playlist entries should omit unavailable and duplicate videos.");
    Assert(playlist.Entries[0].Url == "https://www.youtube.com/watch?v=video-a", "Playlist entry URL was not normalized.");
}

static void VerifyPlaylistSubscriptionSchedule()
{
    var now = DateTime.UtcNow;
    var subscription = new MediaSubscription
    {
        Url = "https://www.youtube.com/playlist?list=PL123",
        IntervalHours = 6,
        LastCheckedUtc = now.AddHours(-6)
    };
    Assert(subscription.IsDue(now), "A subscription was not due after its configured interval.");
    Assert(!subscription.IsDue(now.AddHours(-1)), "A subscription was polled before its configured interval.");
    subscription.IsEnabled = false;
    Assert(!subscription.IsDue(now.AddDays(1)), "A disabled subscription was still considered due.");
}

static void VerifyMetalinkParsing()
{
    const string checksum = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    const string xml = """
        <metalink xmlns="urn:ietf:params:xml:ns:metalink">
          <file name="archive.bin">
            <size>42</size>
            <hash type="sha-256">0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef</hash>
            <url priority="1">https://mirror.example/archive.bin</url>
            <url>https://backup.example/archive.bin</url>
          </file>
        </metalink>
        """;
    var files = MetalinkParser.Parse(xml, new Uri("https://meta.example/download.meta4"));
    Assert(files.Count == 1 && files[0].Name == "archive.bin" && files[0].Size == 42,
        "Metalink file metadata was not parsed.");
    Assert(files[0].Sha256 == checksum && files[0].Mirrors.Count == 2,
        "Metalink checksum or mirror URLs were not retained.");
}

static void VerifyQualityPresets()
{
    var preset = new MediaQualityPreset("Mobile", 720, 30, 160, false);
    var selector = preset.CreateFormatSelector();
    Assert(selector.Contains("[height<=720]", StringComparison.Ordinal), "Preset resolution cap was not applied.");
    Assert(selector.Contains("[fps<=30]", StringComparison.Ordinal), "Preset frame-rate cap was not applied.");
    Assert(selector.Contains("[abr<=160]", StringComparison.Ordinal), "Preset audio bitrate cap was not applied.");
    var localized = new MediaQualityPreset("French", 1080, null, null, false, "mp4", "fr");
    Assert(localized.CreateFormatSelector().Contains("[language=fr]", StringComparison.Ordinal),
        "Preset audio language was not applied to playlist format selection.");

    var audioOnly = new MediaQualityPreset("Audio", null, null, null, true);
    Assert(audioOnly.CreateFormatSelector() == "bestaudio/bestaudio", "Audio-only preset should select an available audio stream.");
    var localizedAudio = new MediaQualityPreset("French audio", null, null, null, true, AudioLanguage: "fr");
    Assert(localizedAudio.CreateFormatSelector().Contains("/bestaudio", StringComparison.Ordinal),
        "A preferred audio language must retain an unfiltered format fallback.");
    var restored = JsonSerializer.Deserialize<MediaQualityPreset>(JsonSerializer.Serialize(preset));
    Assert(restored == preset, "A named quality preset did not survive settings serialization.");
    var legacy = JsonSerializer.Deserialize<MediaQualityPreset>(
        """{"Name":"Legacy","MaxHeight":1080,"MaxFrameRate":null,"MaxAudioBitrate":null,"AudioOnly":false}""");
    Assert(legacy?.EffectiveOutputContainer == "mkv" && legacy.SkipExisting,
        "A legacy media preset did not receive safe defaults for the new options.");
}

static async Task VerifyExistingMediaDownloadIsSkipped(string directory)
{
    var existingPath = Path.Combine(directory, "already-downloaded.mkv");
    await File.WriteAllTextAsync(existingPath, "existing media");
    var item = new DownloadItem
    {
        Url = "https://example.com/video",
        FileName = "already-downloaded.mkv",
        Destination = directory,
        MediaFormatSelector = "video+audio",
        OutputContainer = "mkv",
        SkipIfExists = true
    };
    var tools = new MediaToolPaths("unused-yt-dlp", "unused-deno", "unused-ffmpeg");
    await new MediaDownloadService().DownloadAsync(
        item,
        tools,
        new Progress<DownloadProgress>(),
        CancellationToken.None);
    Assert(item.BytesReceived == new FileInfo(existingPath).Length,
        "An existing media file was not recognized as a completed skip.");
}

static void VerifyPageLinkExtraction()
{
    const string html = """
        <a href="/files/lesson.pdf">Lesson</a>
        <a href='https://cdn.example.net/audio/track.mp3?token=abc#download'>Audio</a>
        <a href="https://cdn.example.net/audio/track.mp3?token=abc">Duplicate</a>
        <a href="//cdn.example.net/archive.zip">Archive</a>
        <a href="https://example.net/watch">Web page</a>
        <a href="javascript:alert(1)">Not a link</a>
        """;
    var links = PageLinkGrabber.Extract(html, new Uri("https://example.net/library/index.html"));
    Assert(links.Count == 3, "The page grabber should keep unique likely downloads and omit non-files.");
    Assert(links.Any(link => link.Url == "https://example.net/files/lesson.pdf"),
        "Relative page links were not resolved against the page address.");
}

static void VerifyBrowserHandoffValidation()
{
    var accepted = BrowserHandoff.GetUrlArgument(
        ["--url", "goatdm://add?url=https%3A%2F%2Fexample.com%2Fclip.mp4"]);
    Assert(accepted == "https://example.com/clip.mp4", "Valid browser handoff URL was not extracted.");

    var rejected = BrowserHandoff.GetUrlArgument(
        ["--url", "goatdm://add?url=file%3A%2F%2F%2FC%3A%2FWindows%2Fwin.ini"]);
    Assert(rejected is null, "Browser handoff must reject local-file URLs.");
}

static void VerifyMediaToolChecksumParsing()
{
    const string ytDlpChecksums = "e8665ed64d6b9172773e812f891fb707a0cb1ee8d9ef4fc1acb00cabee4c5256  yt-dlp\n622ed48023cac1daa52a3bf3a6ac38f03514de214b5f0fa069389fd0f6d17e5c  yt-dlp.exe";
    const string denoChecksum = "Algorithm : SHA256\nHash : CBA84B26E0DF5AE7F74FC66B86A95B866872A86292EBD84FA1E959927EDD93BF\nPath : C:\\a\\deno\\deno\\target\\release\\deno-x86_64-pc-windows-msvc.zip";
    Assert(
        MediaToolsInstaller.GetChecksum(ytDlpChecksums, "yt-dlp.exe")
            == "622ed48023cac1daa52a3bf3a6ac38f03514de214b5f0fa069389fd0f6d17e5c",
        "The yt-dlp checksum was not matched to its executable.");
    Assert(
        MediaToolsInstaller.GetChecksum(denoChecksum)
            == "CBA84B26E0DF5AE7F74FC66B86A95B866872A86292EBD84FA1E959927EDD93BF",
        "The Deno release checksum format was not parsed.");
}

static void VerifyResumeValidatorComparison()
{
    var etagMetadata = new DownloadResumeMetadata { ETag = "\"v1\"" };
    Assert(!DownloadService.HasResumeValidatorChanged(etagMetadata, "\"v1\"", null),
        "An unchanged ETag was treated as a different remote file.");
    Assert(DownloadService.HasResumeValidatorChanged(etagMetadata, "\"v2\"", null),
        "A changed ETag was not detected before appending resumed bytes.");

    var modifiedMetadata = new DownloadResumeMetadata
    {
        LastModified = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
    };
    Assert(DownloadService.HasResumeValidatorChanged(
            modifiedMetadata,
            null,
            modifiedMetadata.LastModified.Value.AddDays(1)),
        "An unavailable ETag bypassed a changed Last-Modified validator.");
}

static void VerifyLowDiskSpaceIsRejected(string directory)
{
    try
    {
        DownloadService.EnsureAvailableSpace(directory, long.MaxValue);
    }
    catch (IOException exception) when (exception.Message.Contains("Not enough free space", StringComparison.Ordinal))
    {
        return;
    }
    throw new InvalidOperationException("Downloads larger than available disk capacity must fail before writing.");
}

static void VerifyBundledMediaToolsDiscovery(string directory)
{
    var bundledDirectory = Path.Combine(directory, "tools");
    Directory.CreateDirectory(bundledDirectory);
    Assert(
        MediaToolsInstaller.FindInstalledIn(bundledDirectory) is null,
        "An incomplete bundled tool folder was treated as ready.");

    foreach (var fileName in new[] { "yt-dlp.exe", "deno.exe", "ffmpeg.exe" })
        File.WriteAllBytes(Path.Combine(bundledDirectory, fileName), [1]);

    var tools = MediaToolsInstaller.FindInstalledIn(bundledDirectory);
    Assert(
        tools is not null && tools.DirectoryPath == bundledDirectory,
        "The bundled media tools were not discovered beside the application.");
}

static void VerifyDownloadHistorySerialization()
{
    Assert(new DownloadItem { FileName = "recording.MP4" }.CategoryLabel == "Video",
        "Video files should be assigned to the video category.");
    Assert(new DownloadItem { FileName = "report.pdf" }.CategoryLabel == "Documents",
        "Documents should be assigned to the documents category.");

    var expected = new DownloadItem
    {
        Url = "https://media.example.org/field-trip.mp4",
        FileName = "field-trip.mp4",
        Destination = @"C:\Downloads\GoatDM",
        Status = "Paused",
        BytesReceived = 150,
        TotalBytes = 300,
        ScheduledAt = DateTime.Now.AddHours(1),
        SubtitleLanguages = ["en", "es"],
        IncludeAutomaticSubtitles = true
    };

    var serialized = JsonSerializer.Serialize(new[] { expected });
    var restored = JsonSerializer.Deserialize<List<DownloadItem>>(serialized);
    if (restored is not { Count: 1 })
        throw new InvalidOperationException("The download queue was not restored from JSON.");
    Assert(restored[0].FileName == expected.FileName, "The restored download name changed.");
    Assert(restored[0].Status == expected.Status, "The restored download state changed.");
    Assert(restored[0].Progress == 50, "The restored download progress changed.");
    Assert(restored[0].ProgressLabel == "50%", "The percentage label was not surfaced for a sized download.");
    Assert(restored[0].ScheduledAt == expected.ScheduledAt, "The scheduled queue time was not persisted.");
    Assert(restored[0].SubtitleLanguages.SequenceEqual(expected.SubtitleLanguages),
        "Subtitle language choices were not persisted.");
    Assert(restored[0].IncludeAutomaticSubtitles, "Automatic caption selection was not persisted.");
    var backup = JsonSerializer.Deserialize<QueueBackup>(
        JsonSerializer.Serialize(new QueueBackup(1, new List<DownloadItem> { expected })));
    Assert(backup is { Version: 1, Items.Count: 1 }, "A queue backup could not be serialized and restored.");

    var unknownSize = new DownloadItem { Status = "Downloading", BytesReceived = 1024 };
    Assert(unknownSize.IsIndeterminate, "Unknown-size downloads should show an indeterminate activity state.");
    Assert(unknownSize.ProgressLabel == "1 KB", "Unknown-size downloads should show transferred bytes.");
    unknownSize.TotalBytes = 2048;
    Assert(!unknownSize.IsIndeterminate && unknownSize.ProgressLabel == "50%", "Progress state did not update when the total size became known.");
}

static async Task VerifyShortRangeResponseIsNotMarkedComplete(string directory)
{
    var partPath = Path.Combine(directory, "short.bin.part");
    await File.WriteAllBytesAsync(partPath, Encoding.UTF8.GetBytes("123456"));
    var server = await StartServer(
        Encoding.UTF8.GetBytes("78"),
        HttpStatusCode.PartialContent,
        "bytes 6-7/10",
        null);
    var item = new DownloadItem
    {
        Url = server.Url,
        FileName = "short.bin",
        Destination = directory
    };

    using var service = new DownloadService();
    try
    {
        await service.DownloadAsync(item, new Progress<DownloadProgress>(), CancellationToken.None);
    }
    catch (HttpRequestException exception) when (exception.Message.Contains("ended the response early", StringComparison.Ordinal))
    {
        await server.Completion;
        var partial = await File.ReadAllBytesAsync(partPath);
        Assert(Encoding.UTF8.GetString(partial) == "12345678", "The incomplete response was not retained for retry.");
        Assert(!File.Exists(Path.Combine(directory, "short.bin")), "An incomplete transfer was incorrectly marked complete.");
        return;
    }

    throw new InvalidOperationException("An incomplete range response must not be marked complete.");
}

static async Task<(string Url, Task<string?> Completion)> StartServer(
    byte[] body,
    HttpStatusCode status,
    string? contentRange,
    string? contentDisposition,
    string? contentType = null)
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    var completion = Task.Run(async () =>
    {
        using (listener)
        using (var client = await listener.AcceptTcpClientAsync())
        using (var stream = client.GetStream())
        using (var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true))
        {
            string? range = null;
            string? line;
            while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync()))
            {
                if (line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
                    range = line["Range:".Length..].Trim();
            }

            var headers = new StringBuilder()
                .Append($"HTTP/1.1 {(int)status} {status}\r\n")
                .Append($"Content-Length: {body.Length}\r\n")
                .Append("Connection: close\r\n");
            if (contentRange is not null)
                headers.Append($"Content-Range: {contentRange}\r\n");
            if (contentDisposition is not null)
                headers.Append($"Content-Disposition: {contentDisposition}\r\n");
            if (contentType is not null)
                headers.Append($"Content-Type: {contentType}\r\n");
            headers.Append("\r\n");

            await stream.WriteAsync(Encoding.ASCII.GetBytes(headers.ToString()));
            await stream.WriteAsync(body);
            await stream.FlushAsync();
            return range;
        }
    });

    return ($"http://127.0.0.1:{port}/download", completion);
}

static async Task<(string Url, Task<string[]> Completion)> StartRangeServer(
    byte[] payload,
    int expectedRequests,
    string? etag = null)
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    var completion = Task.Run(async () =>
    {
        using (listener)
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
        {
            var requests = new List<Task<string>>();
            for (var index = 0; index < expectedRequests; index++)
            {
                var client = await listener.AcceptTcpClientAsync(timeout.Token);
                requests.Add(ServeRangeRequestAsync(client, payload, timeout.Token, etag));
            }
            return await Task.WhenAll(requests);
        }
    });

    return ($"http://127.0.0.1:{port}/segmented.bin", completion);
}

static async Task<string> ServeRangeRequestAsync(
    TcpClient client,
    byte[] payload,
    CancellationToken cancellationToken,
    string? etag)
{
    using (client)
    using (var stream = client.GetStream())
    using (var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true))
    {
        string? rangeHeader = null;
        string? line;
        while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(cancellationToken)))
        {
            if (line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
                rangeHeader = line["Range:".Length..].Trim();
        }

        if (rangeHeader is null || !rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The segmented downloader did not send a byte range.");
        var range = rangeHeader["bytes=".Length..].Split('-', 2);
        var start = long.Parse(range[0]);
        var end = long.Parse(range[1]);
        var body = payload[(int)start..((int)end + 1)];
        var headers = new StringBuilder()
            .Append("HTTP/1.1 206 Partial Content\r\n")
            .Append($"Content-Length: {body.Length}\r\n")
            .Append($"Content-Range: bytes {start}-{end}/{payload.Length}\r\n")
            .Append(etag is null ? "" : $"ETag: {etag}\r\n")
            .Append("Accept-Ranges: bytes\r\n")
            .Append("Content-Type: application/octet-stream\r\n")
            .Append("Connection: close\r\n\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(headers.ToString()), cancellationToken);
        await stream.WriteAsync(body, cancellationToken);
        await stream.FlushAsync(cancellationToken);
        return rangeHeader;
    }
}

static async Task<(string Url, Task<string?[]> Completion)> StartNonRangeServer(byte[] payload)
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    var completion = Task.Run(async () =>
    {
        using (listener)
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
        {
            var requests = new string?[2];
            for (var index = 0; index < requests.Length; index++)
            {
                using var client = await listener.AcceptTcpClientAsync(timeout.Token);
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                string? range = null;
                string? line;
                while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(timeout.Token)))
                {
                    if (line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
                        range = line["Range:".Length..].Trim();
                }
                requests[index] = range;
                var header = new StringBuilder()
                    .Append("HTTP/1.1 200 OK\r\n")
                    .Append($"Content-Length: {(index == 0 ? 0 : payload.Length)}\r\n")
                    .Append("Content-Type: application/octet-stream\r\n")
                    .Append("Connection: close\r\n\r\n");
                await stream.WriteAsync(Encoding.ASCII.GetBytes(header.ToString()), timeout.Token);
                if (index == 1)
                    await stream.WriteAsync(payload, timeout.Token);
                await stream.FlushAsync(timeout.Token);
            }
            return requests;
        }
    });
    return ($"http://127.0.0.1:{port}/fallback.bin", completion);
}

static async Task<(string Url, Task<string?> Completion)> StartChangedEntityResumeServer(byte[] payload)
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    var completion = Task.Run(async () =>
    {
        using (listener)
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
        using (var client = await listener.AcceptTcpClientAsync(timeout.Token))
        using (var stream = client.GetStream())
        using (var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true))
        {
            string? ifRange = null;
            string? line;
            while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(timeout.Token)))
            {
                if (line.StartsWith("If-Range:", StringComparison.OrdinalIgnoreCase))
                    ifRange = line["If-Range:".Length..].Trim();
            }

            var headers = new StringBuilder()
                .Append("HTTP/1.1 200 OK\r\n")
                .Append($"Content-Length: {payload.Length}\r\n")
                .Append("ETag: \"new\"\r\n")
                .Append("Content-Type: application/octet-stream\r\n")
                .Append("Connection: close\r\n\r\n");
            await stream.WriteAsync(Encoding.ASCII.GetBytes(headers.ToString()), timeout.Token);
            await stream.WriteAsync(payload, timeout.Token);
            await stream.FlushAsync(timeout.Token);
            return ifRange;
        }
    });
    return ($"http://127.0.0.1:{port}/changed.bin", completion);
}

static async Task<(string Url, Task Completion)> StartRetryServer(byte[] payload)
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    var completion = Task.Run(async () =>
    {
        using (listener)
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
        {
            for (var index = 0; index < 2; index++)
            {
                using var client = await listener.AcceptTcpClientAsync(timeout.Token);
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync(timeout.Token)))
                {
                }

                byte[] responseBody = index == 0 ? Array.Empty<byte>() : payload;
                var headers = new StringBuilder()
                    .Append(index == 0
                        ? "HTTP/1.1 503 Service Unavailable\r\n"
                        : "HTTP/1.1 200 OK\r\n")
                    .Append($"Content-Length: {responseBody.Length}\r\n")
                    .Append("Connection: close\r\n\r\n");
                await stream.WriteAsync(Encoding.ASCII.GetBytes(headers.ToString()), timeout.Token);
                if (responseBody.Length > 0)
                    await stream.WriteAsync(responseBody, timeout.Token);
                await stream.FlushAsync(timeout.Token);
            }
        }
    });
    return ($"http://127.0.0.1:{port}/retry.bin", completion);
}

static void Assert(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}
