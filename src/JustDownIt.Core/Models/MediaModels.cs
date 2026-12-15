namespace JustDownIt.Core.Models;

public sealed record MediaFormatOption(
    string FormatId,
    string Extension,
    int? Height,
    int? Width,
    double? Fps,
    string? VideoCodec,
    string? AudioCodec,
    string? DynamicRange,
    long? FileSizeBytes,
    string DisplayLabel);

public sealed record MediaInfo(
    string SourceUrl,
    string Title,
    string? Uploader,
    TimeSpan? Duration,
    string? ThumbnailUrl,
    IReadOnlyList<MediaFormatOption> Formats,
    IReadOnlyList<string> AvailableSubtitles,
    string? ResolvedStreamUrl = null,
    string? ResolvedReferer = null);

public sealed record MediaDownloadRequest(
    string Url,
    string SaveDirectory,
    string? FormatId = null,
    string? AudioExtractFormat = null, // "mp3", "flac", "m4a", or null for video
    bool EmbedSubtitles = false,
    string? SubtitleLanguages = "en,vi",
    string? Cookies = null,
    string? Referer = null,
    string? UserAgent = null,
    string? SuggestedTitle = null);

public sealed record MediaProgressUpdate(
    double Percent,
    long? TotalBytes,
    long? DownloadedBytes,
    double SpeedBytesPerSecond,
    TimeSpan? Eta);
