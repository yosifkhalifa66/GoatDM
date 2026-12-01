using System.IO;
using System.Text.Json;

namespace GoatDM;

internal sealed record MediaFormat(
    string FormatId,
    bool HasVideo,
    bool HasAudio,
    int? Height,
    double? FrameRate,
    double? AudioBitrate,
    double? TotalBitrate,
    string Extension,
    long? FileSize,
    string? LanguageCode);

internal sealed record MediaFrameRateChoice(
    string FormatId,
    double? FrameRate,
    bool HasAudio,
    string Extension,
    long? FileSize,
    double? TotalBitrate)
{
    public string Label => FrameRate is > 0
        ? $"{FrameRate:0.#} fps · {Extension.ToUpperInvariant()}"
        : $"Source frame rate · {Extension.ToUpperInvariant()}";
}

internal sealed record MediaResolutionChoice(int Height, IReadOnlyList<MediaFrameRateChoice> FrameRates)
{
    public string Label => Height switch
    {
        >= 4320 => $"{Height}p · 8K",
        >= 2160 => $"{Height}p · 4K",
        >= 1440 => $"{Height}p · QHD",
        >= 1080 => $"{Height}p · Full HD",
        >= 720 => $"{Height}p · HD",
        _ => $"{Height}p"
    };
}

internal sealed record MediaAudioChoice(
    string? FormatId,
    double? Bitrate,
    string Extension,
    long? FileSize,
    bool IsEmbedded,
    string? LanguageCode = null)
{
    public string Label => IsEmbedded
        ? "Included source audio"
        : (Bitrate is > 0
            ? $"{Bitrate:0} kbps · {Extension.ToUpperInvariant()}"
            : $"Best available · {Extension.ToUpperInvariant()}")
            + (string.IsNullOrWhiteSpace(LanguageCode) ? "" : $" · {LanguageName(LanguageCode)}");

    private static string LanguageName(string code)
    {
        try
        {
            return System.Globalization.CultureInfo.GetCultureInfo(code.Replace('_', '-')).EnglishName;
        }
        catch (System.Globalization.CultureNotFoundException)
        {
            return code;
        }
    }
}

internal sealed record MediaSubtitleChoice(string LanguageCode, string Label, bool IsAutomatic);

internal sealed record VideoMediaInfo(
    string Id,
    string Title,
    string Uploader,
    TimeSpan? Duration,
    IReadOnlyList<MediaResolutionChoice> Resolutions,
    IReadOnlyList<MediaAudioChoice> AudioTracks,
    IReadOnlyList<MediaSubtitleChoice> Subtitles)
{
    public static VideoMediaInfo Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var id = ReadString(root, "id") ?? throw new InvalidDataException("The media source did not return a video ID.");
        var title = ReadString(root, "title") ?? $"Video {id}";
        var uploader = ReadString(root, "uploader") ?? ReadString(root, "channel") ?? "Video source";
        var durationSeconds = ReadNumber(root, "duration");
        TimeSpan? duration = durationSeconds is >= 0
            ? TimeSpan.FromSeconds(durationSeconds.Value)
            : null;

        if (!root.TryGetProperty("formats", out var formatArray) || formatArray.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("The media source did not provide a format list.");

        var formats = formatArray.EnumerateArray()
            .Select(ParseFormat)
            .Where(format => format is not null)
            .Cast<MediaFormat>()
            .ToList();

        var resolutions = formats
            .Where(format => format.HasVideo && format.Height is > 0)
            .GroupBy(format => format.Height!.Value)
            .OrderByDescending(group => group.Key)
            .Select(group => new MediaResolutionChoice(
                group.Key,
                group.GroupBy(format => format.FrameRate is > 0
                    ? Math.Round(format.FrameRate.Value, 1)
                    : 0)
                    .Select(frameGroup =>
                    {
                        var best = frameGroup
                            .OrderByDescending(format => !format.HasAudio)
                            .ThenByDescending(format => format.TotalBitrate ?? 0)
                            .ThenByDescending(format => format.Extension.Equals("mp4", StringComparison.OrdinalIgnoreCase))
                            .First();
                        return new MediaFrameRateChoice(
                            best.FormatId,
                            frameGroup.Key > 0 ? frameGroup.Key : null,
                            best.HasAudio,
                            best.Extension,
                            best.FileSize,
                            best.TotalBitrate);
                    })
                    .OrderByDescending(choice => choice.FrameRate ?? 0)
                    .ToList()))
            .ToList();

        var audioTracks = formats
            .Where(format => format.HasAudio && !format.HasVideo)
            .GroupBy(format => (
                Language: format.LanguageCode ?? "",
                Bitrate: format.AudioBitrate is > 0 ? Math.Round(format.AudioBitrate.Value) : 0))
            .Select(group => group
                .OrderByDescending(format => format.TotalBitrate ?? format.AudioBitrate ?? 0)
                .ThenByDescending(format => format.Extension.Equals("m4a", StringComparison.OrdinalIgnoreCase))
                .First())
            .OrderByDescending(format => format.AudioBitrate ?? 0)
            .Select(format => new MediaAudioChoice(
                format.FormatId,
                format.AudioBitrate,
                format.Extension,
                format.FileSize,
                false,
                string.IsNullOrWhiteSpace(format.LanguageCode) ? null : format.LanguageCode))
            .ToList();

        if (resolutions.Count == 0 && audioTracks.Count == 0)
            throw new InvalidDataException("The media source did not provide downloadable audio or video formats.");

        return new VideoMediaInfo(
            id,
            title,
            uploader,
            duration,
            resolutions,
            audioTracks,
            ParseSubtitles(root));
    }

    private static IReadOnlyList<MediaSubtitleChoice> ParseSubtitles(JsonElement root)
    {
        var manual = ReadSubtitleLanguages(root, "subtitles");
        var automatic = ReadSubtitleLanguages(root, "automatic_captions");
        return manual
            .Select(language => new MediaSubtitleChoice(language, GetLanguageLabel(language), false))
            .Concat(automatic
                .Except(manual, StringComparer.OrdinalIgnoreCase)
                .Select(language => new MediaSubtitleChoice(language, GetLanguageLabel(language) + " · auto", true)))
            .OrderBy(choice => choice.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static IReadOnlyList<string> ReadSubtitleLanguages(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var languages)
            || languages.ValueKind != JsonValueKind.Object)
            return [];

        return languages.EnumerateObject()
            .Where(language => language.Value.ValueKind == JsonValueKind.Array
                && language.Value.GetArrayLength() > 0)
            .Select(language => language.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string GetLanguageLabel(string code)
    {
        try
        {
            var language = System.Globalization.CultureInfo.GetCultureInfo(code.Replace('_', '-')).EnglishName;
            return $"{language} · {code}";
        }
        catch (System.Globalization.CultureNotFoundException)
        {
            return code;
        }
    }

    private static MediaFormat? ParseFormat(JsonElement element)
    {
        var formatId = ReadString(element, "format_id");
        if (string.IsNullOrWhiteSpace(formatId))
            return null;

        var videoCodec = ReadString(element, "vcodec");
        var audioCodec = ReadString(element, "acodec");
        return new MediaFormat(
            formatId,
            !string.IsNullOrWhiteSpace(videoCodec) && videoCodec != "none",
            !string.IsNullOrWhiteSpace(audioCodec) && audioCodec != "none",
            ReadInt(element, "height"),
            ReadNumber(element, "fps"),
            ReadNumber(element, "abr"),
            ReadNumber(element, "tbr"),
            ReadString(element, "ext") ?? "media",
            ReadLong(element, "filesize") ?? ReadLong(element, "filesize_approx"),
            ReadString(element, "language"));
    }

    private static string? ReadString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property)
            && property.ValueKind == JsonValueKind.String
                ? property.GetString()
                : null;

    private static double? ReadNumber(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property))
            return null;
        if (property.ValueKind == JsonValueKind.Number && property.TryGetDouble(out var number))
            return number;
        return property.ValueKind == JsonValueKind.String
            && double.TryParse(property.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out number)
                ? number
                : null;
    }

    private static int? ReadInt(JsonElement element, string propertyName)
    {
        var value = ReadNumber(element, propertyName);
        return value is >= int.MinValue and <= int.MaxValue ? (int)value.Value : null;
    }

    private static long? ReadLong(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property))
            return null;
        return property.ValueKind == JsonValueKind.Number && property.TryGetInt64(out var number)
            ? number
            : null;
    }
}

internal sealed record VideoDownloadSelection(
    string FormatSelector,
    string VideoQuality,
    string FrameRate,
    string AudioQuality,
    string OutputExtension,
    bool IsAudioOnly,
    IReadOnlyList<MediaSubtitleChoice> Subtitles,
    string? OutputContainer,
    string? AudioLanguage,
    bool IncludeAutomaticSubtitles,
    bool SkipExisting);

internal sealed record MediaQualityPreset(
    string Name,
    int? MaxHeight,
    double? MaxFrameRate,
    double? MaxAudioBitrate,
    bool AudioOnly,
    string? OutputContainer = null,
    string? AudioLanguage = null,
    List<string>? SubtitleLanguages = null,
    bool IncludeAutomaticSubtitles = false,
    bool SkipExisting = true)
{
    public string EffectiveOutputContainer =>
        OutputContainer is "mkv" or "mp4" or "webm" ? OutputContainer : "mkv";

    public string CreateFormatSelector()
    {
        var audioFilter = MaxAudioBitrate is > 0
            ? $"[abr<={MaxAudioBitrate.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}]"
            : "";
        var languageFilter = IsValidLanguage(AudioLanguage)
            ? $"[language={AudioLanguage}]"
            : "";
        if (AudioOnly)
        {
            if (audioFilter.Length == 0 && languageFilter.Length == 0)
                return "bestaudio/bestaudio";

            var selectors = new List<string> { $"bestaudio{audioFilter}{languageFilter}" };
            if (languageFilter.Length > 0 && audioFilter.Length > 0)
                selectors.Add($"bestaudio{audioFilter}");
            selectors.Add("bestaudio");
            return string.Join("/", selectors.Distinct(StringComparer.Ordinal));
        }

        var videoFilters = (MaxHeight is > 0 ? $"[height<={MaxHeight.Value}]" : "")
            + (MaxFrameRate is > 0
                ? $"[fps<={MaxFrameRate.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}]"
                : "");
        return $"bestvideo{videoFilters}+bestaudio{audioFilter}{languageFilter}/best{videoFilters}";
    }

    private static bool IsValidLanguage(string? language) =>
        !string.IsNullOrWhiteSpace(language)
        && language.Length <= 15
        && language.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');

    public static IReadOnlyList<MediaQualityPreset> Defaults { get; } =
    [
        new("Best available", null, null, null, false),
        new("1080p", 1080, null, null, false),
        new("720p", 720, null, null, false),
        new("Audio only", null, null, null, true)
    ];
}

internal sealed record PlaylistEntry(string Id, string Title, string Url);

internal sealed record PlaylistMediaInfo(string Title, IReadOnlyList<PlaylistEntry> Entries)
{
    public static PlaylistMediaInfo Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var title = root.TryGetProperty("title", out var titleElement)
            && titleElement.ValueKind == JsonValueKind.String
                ? titleElement.GetString() ?? "YouTube playlist"
                : "YouTube playlist";
        if (!root.TryGetProperty("entries", out var entriesElement)
            || entriesElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("The source did not return a playlist entry list.");

        var entries = entriesElement.EnumerateArray()
            .Select(entry =>
            {
                var id = entry.TryGetProperty("id", out var idElement)
                    && idElement.ValueKind == JsonValueKind.String
                        ? idElement.GetString()
                        : null;
                if (string.IsNullOrWhiteSpace(id))
                    return null;
                var entryTitle = entry.TryGetProperty("title", out var entryTitleElement)
                    && entryTitleElement.ValueKind == JsonValueKind.String
                        ? entryTitleElement.GetString() ?? $"Video {id}"
                        : $"Video {id}";
                return new PlaylistEntry(
                    id,
                    entryTitle,
                    $"https://www.youtube.com/watch?v={Uri.EscapeDataString(id)}");
            })
            .Where(entry => entry is not null)
            .Cast<PlaylistEntry>()
            .DistinctBy(entry => entry.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (entries.Count == 0)
            throw new InvalidDataException("The playlist did not contain any downloadable video entries.");
        return new PlaylistMediaInfo(title, entries);
    }
}
