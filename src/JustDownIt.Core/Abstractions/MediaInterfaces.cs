using JustDownIt.Core.Models;

namespace JustDownIt.Core.Abstractions;

public interface IMediaEngine
{
    bool IsYtDlpAvailable { get; }
    bool IsFfmpegAvailable { get; }
    event EventHandler<DownloadProgressSnapshot>? MediaProgressUpdated { add { } remove { } }
    IReadOnlyList<DownloadProgressSnapshot> GetActiveMediaDownloads() => [];
    bool CancelActiveMediaDownload(string downloadId) => false;
    void CancelAllActiveMediaDownloads() { }
    Task<MediaInfo> ProbeFormatsAsync(string url, CancellationToken ct = default);
    Task<MediaInfo> ProbeFormatsAsync(
        string url,
        string? cookies,
        string? referer,
        string? userAgent,
        CancellationToken ct = default) => ProbeFormatsAsync(url, ct);
    string BuildDownloadArguments(MediaDownloadRequest request, string? ffmpegDirectory = null);
    Task<DownloadItem> DownloadMediaAsync(
        MediaDownloadRequest request,
        IProgress<MediaProgressUpdate>? progress = null,
        CancellationToken ct = default);
}

public interface IMediaConverterService
{
    bool IsFfmpegAvailable { get; }
    string? ResolveFfmpegPath();
    Task<MediaProbeSummary> ProbeFileAsync(string inputPath, CancellationToken ct = default);
    string BuildFfmpegArguments(MediaConvertRequest request, string outputPath);
    Task<MediaConvertResult> ConvertAsync(
        MediaConvertRequest request,
        IProgress<MediaConvertProgress>? progress = null,
        CancellationToken ct = default);
    ShrinkPlan PlanShrink(MediaProbeSummary probe, double targetMegabytes);
    Task<MediaConvertResult> ShrinkAsync(
        MediaShrinkRequest request,
        IProgress<MediaConvertProgress>? progress = null,
        CancellationToken ct = default);
}
