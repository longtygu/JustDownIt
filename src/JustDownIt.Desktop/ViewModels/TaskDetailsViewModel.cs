using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustDownIt.Core.Abstractions;
using JustDownIt.Core.Automation;
using JustDownIt.Core.Models;

namespace JustDownIt.Desktop.ViewModels;

public sealed partial class TaskDetailsViewModel : ObservableObject
{
    private const int MaxTextPreviewBytes = 32 * 1024;
    private const long MaxImagePreviewBytes = 25L * 1024 * 1024;

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".ico", ".tif", ".tiff"
    };

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".json", ".xml", ".yaml", ".yml", ".csv", ".tsv",
        ".log", ".ini", ".cfg", ".conf", ".nfo", ".srt", ".vtt", ".ass",
        ".cs", ".js", ".ts", ".jsx", ".tsx", ".py", ".rs", ".go", ".java", ".cpp", ".c", ".h",
        ".html", ".htm", ".css", ".scss", ".sql", ".ps1", ".bat", ".cmd", ".sh"
    };

    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".webm", ".mov", ".avi", ".flv", ".ts", ".m4v", ".wmv",
        ".mp3", ".m4a", ".flac", ".wav", ".opus", ".ogg", ".aac", ".wma", ".aiff"
    };

    private readonly IDownloadEngine _engine;
    private readonly IDownloadRepository _repository;
    private readonly IMediaConverterService? _mediaConverter;

    [ObservableProperty]
    private string _downloadId = string.Empty;

    [ObservableProperty]
    private string _filename = string.Empty;

    [ObservableProperty]
    private string _url = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLocalFile))]
    private string _finalPath = string.Empty;

    [ObservableProperty]
    private DownloadStatus _status;

    [ObservableProperty]
    private string _sizeDisplay = "—";

    [ObservableProperty]
    private string _hashDisplay = "Not verified";

    [ObservableProperty]
    private string _refreshedUrlInput = string.Empty;

    [ObservableProperty]
    private string? _statusFeedback;

    // On-Demand Windows Defender Scan state
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanScanDefender))]
    private bool _isScanningDefender;

    [ObservableProperty]
    private string? _defenderScanStatusText;

    [ObservableProperty]
    private string _defenderScanColorHex = "#38BDF8";

    // Live Preview Tab state (non-locking image / UTF-8 text / FFmpeg media metadata / binary summary)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsImagePreview))]
    [NotifyPropertyChangedFor(nameof(IsTextPreview))]
    [NotifyPropertyChangedFor(nameof(IsMediaPreview))]
    [NotifyPropertyChangedFor(nameof(IsBinaryPreview))]
    private string _previewKind = "Binary";

    [ObservableProperty]
    private BitmapImage? _previewImage;

    [ObservableProperty]
    private string _previewText = string.Empty;

    [ObservableProperty]
    private string _previewHeadline = string.Empty;

    [ObservableProperty]
    private string _previewMetaDetails = string.Empty;

    public bool HasLocalFile => !string.IsNullOrWhiteSpace(FinalPath) && File.Exists(FinalPath);
    public bool CanScanDefender => HasLocalFile && !IsScanningDefender;
    public bool IsImagePreview => string.Equals(PreviewKind, "Image", StringComparison.Ordinal);
    public bool IsTextPreview => string.Equals(PreviewKind, "Text", StringComparison.Ordinal);
    public bool IsMediaPreview => string.Equals(PreviewKind, "Media", StringComparison.Ordinal);
    public bool IsBinaryPreview => string.Equals(PreviewKind, "Binary", StringComparison.Ordinal);

    public TaskDetailsViewModel(
        IDownloadEngine engine,
        IDownloadRepository repository,
        IMediaConverterService? mediaConverter = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _mediaConverter = mediaConverter;
    }

    public ObservableCollection<ChunkBarViewModel> Chunks { get; } = [];
    public ObservableCollection<DownloadLogEntry> Logs { get; } = [];

    public async Task LoadAsync(string downloadId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadId);
        DownloadId = downloadId;

        var item = await _repository.GetByIdAsync(downloadId, ct);
        if (item is null)
        {
            return;
        }

        Filename = item.Filename;
        Url = item.Url;
        RefreshedUrlInput = item.Url;
        FinalPath = item.FinalPath;
        Status = item.Status;
        SizeDisplay = item.TotalBytes > 0
            ? $"{DownloadRowViewModel.FormatBytes(item.DownloadedBytes)} / {DownloadRowViewModel.FormatBytes(item.TotalBytes)}"
            : DownloadRowViewModel.FormatBytes(item.DownloadedBytes);

        HashDisplay = item.HashVerified switch
        {
            true => $"Verified ({item.ExpectedHashAlgo}): {item.ActualHashValue}",
            false => $"Mismatch ({item.ExpectedHashAlgo}): {item.ActualHashValue}",
            _ => "None"
        };

        var chunks = await _repository.GetChunksAsync(downloadId, ct);
        Chunks.Clear();
        foreach (var c in chunks)
        {
            var bar = new ChunkBarViewModel();
            bar.UpdateFrom(new ChunkSnapshot(c.ChunkIndex, c.StartOffset, c.EndOffset, c.CurrentOffset, c.State));
            Chunks.Add(bar);
        }

        var logs = await _repository.GetLogsAsync(downloadId, 200, ct);
        Logs.Clear();
        foreach (var log in logs)
        {
            Logs.Add(log);
        }

        OnPropertyChanged(nameof(HasLocalFile));
        OnPropertyChanged(nameof(CanScanDefender));
        await LoadPreviewAsync(item.FinalPath, ct);
    }

    public async Task LoadPreviewAsync(string? filePath, CancellationToken ct = default)
    {
        PreviewImage = null;
        PreviewText = string.Empty;

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            PreviewKind = "Binary";
            PreviewHeadline = "Tệp chưa có trên ổ đĩa";
            PreviewMetaDetails = string.IsNullOrWhiteSpace(filePath)
                ? "Chưa có đường dẫn lưu tệp."
                : $"Đường dẫn: {filePath}\nTệp có thể đang tải dở, đã bị di chuyển hoặc đã bị xóa.";
            return;
        }

        var info = new FileInfo(filePath);
        var ext = info.Extension.ToLowerInvariant();
        var baseSummary = $"Tệp: {info.Name}\n" +
                          $"Định dạng: {(string.IsNullOrWhiteSpace(ext) ? "(không đuôi)" : ext.ToUpperInvariant())}\n" +
                          $"Dung lượng: {DownloadRowViewModel.FormatBytes(info.Length)} ({info.Length:N0} bytes)\n" +
                          $"Cập nhật lúc: {info.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}\n" +
                          $"Đường dẫn: {info.FullName}";

        if (ImageExtensions.Contains(ext) && info.Length is > 0 and <= MaxImagePreviewBytes)
        {
            try
            {
                var bytes = await File.ReadAllBytesAsync(filePath, ct);
                using var ms = new MemoryStream(bytes);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 960;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();

                PreviewImage = bmp;
                PreviewKind = "Image";
                PreviewHeadline = $"{info.Name} ({bmp.PixelWidth} × {bmp.PixelHeight})";
                PreviewMetaDetails = $"{DownloadRowViewModel.FormatBytes(info.Length)} · {ext.TrimStart('.').ToUpperInvariant()}";
                return;
            }
            catch
            {
                // Fall back to binary summary if image header is malformed or unsupported.
            }
        }

        if (TextExtensions.Contains(ext))
        {
            try
            {
                var (snippet, truncated) = await ReadSafeTextSnippetAsync(filePath, MaxTextPreviewBytes, ct);
                if (snippet is not null)
                {
                    PreviewKind = "Text";
                    PreviewHeadline = truncated
                        ? $"{info.Name} — hiển thị 32 KB đầu tiên / {DownloadRowViewModel.FormatBytes(info.Length)}"
                        : $"{info.Name} — {DownloadRowViewModel.FormatBytes(info.Length)}";
                    PreviewText = snippet;
                    PreviewMetaDetails = baseSummary;
                    return;
                }
            }
            catch
            {
                // Fall back to binary summary if unreadable.
            }
        }

        if (MediaExtensions.Contains(ext) && _mediaConverter is not null && _mediaConverter.IsFfmpegAvailable)
        {
            try
            {
                var probe = await _mediaConverter.ProbeFileAsync(filePath, ct);
                var lines = new List<string>
                {
                    $"Tệp: {info.Name}",
                    $"Dung lượng: {DownloadRowViewModel.FormatBytes(probe.FileSizeBytes)}"
                };
                if (probe.Duration is { TotalSeconds: > 0 })
                {
                    var d = probe.Duration.Value;
                    var durStr = d.TotalHours >= 1
                        ? d.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)
                        : d.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
                    lines.Add($"Thời lượng: {durStr}");
                }

                if (probe.HasVideo)
                {
                    lines.Add($"Video: {probe.VideoCodec?.ToUpperInvariant() ?? "Unknown"} · {probe.Resolution ?? "—"} · {(probe.Fps is > 0 ? $"{probe.Fps.Value:0.#} fps" : "—")}");
                }

                if (probe.HasAudio)
                {
                    var rate = probe.AudioSampleRateHz is > 0 ? $"{probe.AudioSampleRateHz.Value / 1000.0:0.#} kHz" : "—";
                    var br = probe.AudioBitrateKbps is > 0 ? $"{probe.AudioBitrateKbps} kbps" : "—";
                    lines.Add($"Âm thanh: {probe.AudioCodec?.ToUpperInvariant() ?? "Unknown"} · {br} · {rate}");
                }

                lines.Add($"Đường dẫn: {info.FullName}");

                PreviewKind = "Media";
                PreviewHeadline = probe.HasVideo ? "Thông tin Video (FFmpeg)" : "Thông tin Âm thanh (FFmpeg)";
                PreviewMetaDetails = string.Join(Environment.NewLine, lines);
                return;
            }
            catch
            {
                // Fall back to binary summary if FFmpeg probe fails.
            }
        }

        PreviewKind = "Binary";
        PreviewHeadline = $"Tóm tắt tệp ({(string.IsNullOrWhiteSpace(ext) ? "FILE" : ext.TrimStart('.').ToUpperInvariant())})";
        PreviewMetaDetails = baseSummary;
    }

    private static async Task<(string? Text, bool Truncated)> ReadSafeTextSnippetAsync(
        string filePath,
        int maxBytes,
        CancellationToken ct)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var toRead = (int)Math.Min(fs.Length, maxBytes);
        var buffer = new byte[toRead];
        var read = 0;
        while (read < toRead)
        {
            var n = await fs.ReadAsync(buffer.AsMemory(read, toRead - read), ct);
            if (n == 0)
            {
                break;
            }

            read += n;
        }

        // Reject binary content containing NUL bytes
        for (var i = 0; i < read; i++)
        {
            if (buffer[i] == 0)
            {
                return (null, false);
            }
        }

        var text = Encoding.UTF8.GetString(buffer, 0, read);
        var truncated = fs.Length > maxBytes;
        if (truncated)
        {
            text += "\n\n... [Đã cắt bớt ở giới hạn xem trước 32 KB] ...";
        }

        return (text, truncated);
    }

    [RelayCommand]
    private void OpenFile()
    {
        if (!HasLocalFile)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(FinalPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusFeedback = $"Không thể mở tệp: {ex.Message}";
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (string.IsNullOrWhiteSpace(FinalPath))
        {
            return;
        }

        try
        {
            if (File.Exists(FinalPath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{FinalPath}\"") { UseShellExecute = true });
            }
            else
            {
                var dir = Path.GetDirectoryName(FinalPath);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
                }
            }
        }
        catch (Exception ex)
        {
            StatusFeedback = $"Không thể mở thư mục: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ScanWithDefenderAsync()
    {
        if (!CanScanDefender)
        {
            return;
        }

        IsScanningDefender = true;
        DefenderScanColorHex = "#38BDF8";
        DefenderScanStatusText = "Đang quét bằng Windows Defender...";
        try
        {
            var result = await PostProcessor.ScanFileOnDemandAsync(FinalPath);
            DefenderScanStatusText = result.Message;
            DefenderScanColorHex = result.Outcome switch
            {
                DefenderScanOutcome.Clean => "#22C55E",
                DefenderScanOutcome.ThreatDetected => "#EF4444",
                DefenderScanOutcome.Skipped => "#F59E0B",
                _ => "#FB7185"
            };
        }
        finally
        {
            IsScanningDefender = false;
        }
    }

    [RelayCommand]
    private async Task RefreshLinkAsync()
    {
        if (string.IsNullOrWhiteSpace(DownloadId) || string.IsNullOrWhiteSpace(RefreshedUrlInput))
        {
            return;
        }

        await _engine.RefreshDownloadUrlAsync(DownloadId, RefreshedUrlInput.Trim());
        StatusFeedback = "Download URL refreshed and resumed.";
        await LoadAsync(DownloadId);
    }
}
