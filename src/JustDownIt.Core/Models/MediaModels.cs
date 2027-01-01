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
    string? AudioExtractFormat = null, // "mp3", "flac", "m4a", "opus", "ogg", "wav", or null for video
    bool EmbedSubtitles = false,
    string? SubtitleLanguages = "en,vi",
    string? Cookies = null,
    string? Referer = null,
    string? UserAgent = null,
    string? SuggestedTitle = null,
    bool IsAudioOnly = false);

public sealed record MediaProgressUpdate(
    double Percent,
    long? TotalBytes,
    long? DownloadedBytes,
    double SpeedBytesPerSecond,
    TimeSpan? Eta);

public sealed record MediaProbeSummary(
    string FilePath,
    long FileSizeBytes,
    TimeSpan? Duration,
    string? VideoCodec,
    string? Resolution,
    double? Fps,
    string? AudioCodec,
    int? AudioBitrateKbps,
    int? AudioSampleRateHz,
    bool HasVideo,
    bool HasAudio,
    int? Width = null,
    int? Height = null);

public enum ShrinkPreset
{
    Discord10Mb,
    WhatsApp16Mb,
    Email25Mb,
    Custom
}

public enum ShrinkVerdict
{
    Ready,
    AlreadySmall,
    TooLong,
    InvalidInput
}

public enum ShrinkGrade
{
    None,
    Good,
    Ok,
    Low
}

public sealed record ShrinkPlan(
    ShrinkVerdict Verdict,
    ShrinkGrade Grade,
    bool IsAudioOnly,
    double TargetMegabytes,
    long TargetBytes,
    long EstimatedOutputBytes,
    int VideoBitrateKbps,
    int AudioBitrateKbps,
    int? TargetHeight,
    int? TargetFps,
    string OutputExtension,
    string Summary,
    string? Warning = null);

public sealed record MediaShrinkRequest(
    string InputPath,
    string OutputDirectory,
    double TargetMegabytes,
    bool OverwriteOriginal = false);

public sealed record MediaConvertRequest(
    string InputPath,
    string OutputDirectory,
    string TargetFormat,
    bool OverwriteOriginal = false,
    string VideoCodec = "auto",
    int VideoCrf = 21,
    string EncodingPreset = "veryfast",
    string VideoResolution = "original",
    string VideoFps = "original",
    string AudioBitrate = "192k",
    string AudioSampleRate = "original",
    string AudioChannels = "original");

public sealed record MediaConvertProgress(
    double Percent,
    TimeSpan ProcessedDuration,
    TimeSpan? TotalDuration,
    double? SpeedMultiplier,
    long OutputBytes,
    TimeSpan? EstimatedRemaining,
    string StatusText);

public sealed record MediaConvertResult(
    bool Success,
    string InputPath,
    string? OutputPath,
    long OutputSizeBytes,
    TimeSpan Elapsed,
    string? ErrorMessage = null);
