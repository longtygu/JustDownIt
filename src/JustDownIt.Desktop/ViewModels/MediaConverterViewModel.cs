using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustDownIt.Core.Abstractions;
using JustDownIt.Core.Media;
using JustDownIt.Core.Models;

namespace JustDownIt.Desktop.ViewModels;

public sealed record ConvertOptionItem(string Value, string Label);

public sealed partial class ConvertQueueFileItem : ObservableObject
{
    public ConvertQueueFileItem(string filePath)
    {
        FilePath = Path.GetFullPath(filePath);
        FileName = Path.GetFileName(FilePath);
        ExtensionUpper = Path.GetExtension(FilePath).TrimStart('.').ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(ExtensionUpper))
        {
            ExtensionUpper = "FILE";
        }

        SizeBytes = File.Exists(FilePath) ? new FileInfo(FilePath).Length : 0;
        SizeDisplay = SizeBytes > 0 ? DownloadRowViewModel.FormatBytes(SizeBytes) : "—";
    }

    public string FilePath { get; }
    public string FileName { get; }
    public string ExtensionUpper { get; }
    public long SizeBytes { get; }
    public string SizeDisplay { get; }

    [ObservableProperty]
    private string _statusBadge = "Sẵn sàng";

    [ObservableProperty]
    private string _statusColorHex = "#38BDF8";

    [ObservableProperty]
    private string? _outputPath;
}

public sealed partial class MediaConverterViewModel : ObservableObject, IDisposable
{
    private readonly IMediaConverterService _converter;
    private readonly IMediaToolUpdater? _mediaToolUpdater;
    private readonly PortableSettings _settings;
    private CancellationTokenSource? _cts;
    private MediaProbeSummary? _selectedProbeSummary;
    private bool _disposed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConvertMode))]
    [NotifyPropertyChangedFor(nameof(ConvertButtonLabel))]
    private bool _isShrinkMode;

    [ObservableProperty]
    private double _shrinkTargetMb = 10.0;

    [ObservableProperty]
    private string _shrinkTargetMbInput = "10";

    [ObservableProperty]
    private ShrinkPlan? _currentShrinkPlan;

    [ObservableProperty]
    private string _shrinkPlanHeadline = "Chọn tệp video/âm thanh để xem ước lượng chất lượng nén 2-Pass.";

    [ObservableProperty]
    private string _shrinkPlanDetail = string.Empty;

    [ObservableProperty]
    private string _shrinkPlanColorHex = "#38BDF8";

    public bool IsConvertMode => !IsShrinkMode;

    partial void OnShrinkTargetMbChanged(double value)
    {
        var clamped = Math.Clamp(value, 0.5, 4096.0);
        if (Math.Abs(clamped - value) > 0.001)
        {
            ShrinkTargetMb = clamped;
            return;
        }

        ShrinkTargetMbInput = clamped.ToString("0.##", CultureInfo.InvariantCulture);
        RecomputeShrinkPlan();
    }

    partial void OnShrinkTargetMbInputChanged(string value)
    {
        if (double.TryParse(value?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var mb) &&
            mb is >= 0.5 and <= 4096.0 &&
            Math.Abs(mb - ShrinkTargetMb) > 0.01)
        {
            ShrinkTargetMb = mb;
        }
    }

    [RelayCommand]
    private void SetWorkspaceMode(string? mode)
    {
        IsShrinkMode = string.Equals(mode, "shrink", StringComparison.OrdinalIgnoreCase);
        RecomputeShrinkPlan();
    }

    [RelayCommand]
    private void SelectShrinkPreset(string? mbText)
    {
        if (double.TryParse(mbText, NumberStyles.Float, CultureInfo.InvariantCulture, out var mb))
        {
            ShrinkTargetMb = Math.Clamp(mb, 0.5, 4096.0);
            StatusMessage = $"Đã chọn mục tiêu nén: {ShrinkTargetMb:0.##} MB (FFmpeg 2-Pass).";
        }
    }

    private void RecomputeShrinkPlan()
    {
        if (_selectedProbeSummary is null)
        {
            CurrentShrinkPlan = null;
            ShrinkPlanHeadline = "Chọn tệp video/âm thanh để xem dự đoán chất lượng nén 2-Pass.";
            ShrinkPlanDetail = string.Empty;
            ShrinkPlanColorHex = "#38BDF8";
            return;
        }

        var plan = _converter.PlanShrink(_selectedProbeSummary, ShrinkTargetMb);
        CurrentShrinkPlan = plan;
        ShrinkPlanHeadline = plan.Verdict switch
        {
            ShrinkVerdict.AlreadySmall => "✓ Tệp đã đạt dung lượng mục tiêu",
            ShrinkVerdict.TooLong => "⚠ Tệp quá dài cho dung lượng mục tiêu",
            ShrinkVerdict.InvalidInput => "✕ Không thể phân tích thời lượng tệp",
            _ => plan.Grade switch
            {
                ShrinkGrade.Good => "★ Chất lượng TỐT (Khuyên dùng)",
                ShrinkGrade.Ok => "● Chất lượng KHÁ (Cân bằng)",
                _ => "▲ Chất lượng THẤP (Nén mạnh)"
            }
        };
        ShrinkPlanDetail = string.IsNullOrWhiteSpace(plan.Warning)
            ? plan.Summary
            : $"{plan.Summary} — {plan.Warning}";
        ShrinkPlanColorHex = plan.Verdict switch
        {
            ShrinkVerdict.AlreadySmall => "#22C55E",
            ShrinkVerdict.TooLong or ShrinkVerdict.InvalidInput => "#EF4444",
            _ => plan.Grade switch
            {
                ShrinkGrade.Good => "#22C55E",
                ShrinkGrade.Ok => "#F59E0B",
                _ => "#FB7185"
            }
        };
    }

    [ObservableProperty]
    private ConvertQueueFileItem? _selectedFile;

    [ObservableProperty]
    private string _probeSummaryText = "Chọn hoặc kéo thả tệp video / âm thanh để xem thông tin chi tiết.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAudioTarget))]
    [NotifyPropertyChangedFor(nameof(IsVideoTarget))]
    [NotifyPropertyChangedFor(nameof(IsGifTarget))]
    [NotifyPropertyChangedFor(nameof(ShowAudioQualityOptions))]
    private string _selectedTargetFormat = "mp4";

    [ObservableProperty]
    private string _selectedVideoCodec = "auto";

    [ObservableProperty]
    private int _selectedVideoCrf = 21;

    [ObservableProperty]
    private string _selectedEncodingPreset = "veryfast";

    [ObservableProperty]
    private string _selectedResolution = "original";

    [ObservableProperty]
    private string _selectedFps = "original";

    [ObservableProperty]
    private string _selectedAudioBitrate = "192k";

    [ObservableProperty]
    private string _selectedAudioSampleRate = "original";

    [ObservableProperty]
    private string _selectedAudioChannels = "original";

    [ObservableProperty]
    private string _outputDirectory = string.Empty;

    [ObservableProperty]
    private bool _useSourceFolder = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveAsCopy))]
    private bool _overwriteOriginal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartConvert))]
    [NotifyPropertyChangedFor(nameof(ConvertButtonLabel))]
    private bool _isConverting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartConvert))]
    private bool _isInstallingFfmpeg;

    [ObservableProperty]
    private bool _isFfmpegMissing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressPercentText))]
    private double _progressPercent;

    [ObservableProperty]
    private bool _isProgressIndeterminate;

    [ObservableProperty]
    private string _speedDisplay = "—";

    [ObservableProperty]
    private string _etaDisplay = "--:--";

    [ObservableProperty]
    private string _outputSizeDisplay = "—";

    [ObservableProperty]
    private string _batchProgressLabel = "0 / 0";

    [ObservableProperty]
    private string _statusMessage = "Sẵn sàng chuyển đổi định dạng tệp đa phương tiện bằng FFmpeg.";

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCompletedOutput))]
    private string? _lastOutputPath;

    public MediaConverterViewModel(
        IMediaConverterService converter,
        PortableSettings settings,
        IMediaToolUpdater? mediaToolUpdater = null)
    {
        _converter = converter ?? throw new ArgumentNullException(nameof(converter));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _mediaToolUpdater = mediaToolUpdater;
        _outputDirectory = _settings.DefaultDownloadDirectory;
        RefreshFfmpegAvailability();
    }

    public ObservableCollection<ConvertQueueFileItem> InputFiles { get; } = [];

    public IReadOnlyList<ConvertOptionItem> TargetFormatOptions { get; } =
    [
        new("mp4", "MP4 — Video chuẩn tương thích cao"),
        new("mkv", "MKV — Video Matroska đa luồng"),
        new("webm", "WebM — Video tối ưu web (VP9/Opus)"),
        new("mov", "MOV — Apple QuickTime"),
        new("avi", "AVI — Video cổ điển"),
        new("gif", "GIF — Ảnh động chất lượng cao"),
        new("mp3", "MP3 — Âm thanh phổ biến nhất"),
        new("m4a", "M4A — Âm thanh AAC sắc nét"),
        new("flac", "FLAC — Âm thanh Lossless không nén mất dữ liệu"),
        new("wav", "WAV — Âm thanh PCM gốc (Studio)"),
        new("opus", "OPUS — Âm thanh dung lượng siêu gọn"),
        new("ogg", "OGG — Vorbis mã nguồn mở"),
        new("aac", "AAC — Âm thanh thô AAC")
    ];

    public IReadOnlyList<ConvertOptionItem> VideoCodecOptions { get; } =
    [
        new("auto", "Tự động theo định dạng (Khuyên dùng)"),
        new("libx264", "H.264 / AVC (libx264 — tương thích mọi thiết bị)"),
        new("libx265", "H.265 / HEVC (libx265 — nén dung lượng nhỏ hơn)"),
        new("libvpx-vp9", "VP9 (libvpx-vp9 — tối ưu WebM)"),
        new("copy", "Stream Copy (Không mã hóa lại — siêu nhanh)")
    ];

    public IReadOnlyList<ConvertOptionItem> VideoQualityOptions { get; } =
    [
        new("16", "Cực cao / Gần gốc (CRF 16)"),
        new("20", "Chất lượng cao (CRF 20)"),
        new("21", "Cân bằng tối ưu (CRF 21 — Khuyên dùng)"),
        new("24", "Tiết kiệm dung lượng (CRF 24)"),
        new("28", "Nhẹ gọn chia sẻ nhanh (CRF 28)"),
        new("32", "Siêu nhẹ (CRF 32)")
    ];

    public IReadOnlyList<ConvertOptionItem> EncodingPresetOptions { get; } =
    [
        new("ultrafast", "Siêu nhanh (ultrafast)"),
        new("veryfast", "Rất nhanh (veryfast — Khuyên dùng)"),
        new("fast", "Nhanh (fast)"),
        new("medium", "Cân bằng nén (medium)"),
        new("slow", "Nén sâu chất lượng cao (slow)")
    ];

    public IReadOnlyList<ConvertOptionItem> ResolutionOptions { get; } =
    [
        new("original", "Giữ nguyên độ phân giải gốc"),
        new("2160", "4K UHD (2160p)"),
        new("1440", "2K QHD (1440p)"),
        new("1080", "Full HD (1080p)"),
        new("720", "HD (720p)"),
        new("480", "SD (480p)"),
        new("360", "Nhẹ (360p)")
    ];

    public IReadOnlyList<ConvertOptionItem> FpsOptions { get; } =
    [
        new("original", "Giữ nguyên FPS gốc"),
        new("60", "60 fps (Mượt)"),
        new("30", "30 fps (Chuẩn)"),
        new("24", "24 fps (Điện ảnh)")
    ];

    public IReadOnlyList<ConvertOptionItem> AudioBitrateOptions { get; } =
    [
        new("320k", "320 kbps — Cao nhất (Studio)"),
        new("256k", "256 kbps — Rất cao"),
        new("192k", "192 kbps — Chuẩn cân bằng"),
        new("160k", "160 kbps — Tối ưu"),
        new("128k", "128 kbps — Nhẹ gọn"),
        new("96k", "96 kbps — Giọng nói / Podcast"),
        new("lossless", "Lossless / VBR gốc")
    ];

    public IReadOnlyList<ConvertOptionItem> AudioSampleRateOptions { get; } =
    [
        new("original", "Giữ nguyên tần số mẫu gốc"),
        new("48000", "48,000 Hz (Video / Studio)"),
        new("44100", "44,100 Hz (Chuẩn CD / MP3)"),
        new("96000", "96,000 Hz (Hi-Res)")
    ];

    public IReadOnlyList<ConvertOptionItem> AudioChannelOptions { get; } =
    [
        new("original", "Giữ nguyên số kênh gốc"),
        new("stereo", "Stereo (2.0)"),
        new("mono", "Mono (1.0)")
    ];

    public bool IsAudioTarget => MediaConverterService.IsAudioOutputFormat(SelectedTargetFormat);
    public bool IsVideoTarget => MediaConverterService.IsVideoOutputFormat(SelectedTargetFormat);
    public bool IsGifTarget => string.Equals(SelectedTargetFormat, "gif", StringComparison.OrdinalIgnoreCase);
    public bool ShowAudioQualityOptions => !IsGifTarget;
    public bool SaveAsCopy
    {
        get => !OverwriteOriginal;
        set
        {
            if (value == OverwriteOriginal)
            {
                OverwriteOriginal = !value;
            }
        }
    }

    public string SelectedVideoCrfString
    {
        get => SelectedVideoCrf.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var crf))
            {
                SelectedVideoCrf = Math.Clamp(crf, 14, 36);
                OnPropertyChanged();
            }
        }
    }

    public bool CanStartConvert => !IsConverting && !IsInstallingFfmpeg && InputFiles.Count > 0;
    public bool HasCompletedOutput => !string.IsNullOrWhiteSpace(LastOutputPath) && File.Exists(LastOutputPath);
    public string ProgressPercentText => $"{ProgressPercent:0.0}%";
    public string ConvertButtonLabel => IsConverting
        ? (IsShrinkMode ? "Đang nén 2-Pass..." : "Đang chuyển đổi...")
        : (IsShrinkMode ? $"Nén xuống {ShrinkTargetMb:0.##} MB" : "Bắt đầu chuyển đổi");

    public void RefreshFfmpegAvailability()
    {
        IsFfmpegMissing = !_converter.IsFfmpegAvailable;
    }

    public void AddFiles(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ConvertQueueFileItem? firstAdded = null;
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw) || !File.Exists(raw))
            {
                continue;
            }

            var full = Path.GetFullPath(raw);
            if (InputFiles.Any(f => string.Equals(f.FilePath, full, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var item = new ConvertQueueFileItem(full);
            InputFiles.Add(item);
            firstAdded ??= item;
        }

        if (firstAdded is not null)
        {
            SelectedFile = firstAdded;
            AutoSuggestTargetFormat(firstAdded.FilePath);
        }

        BatchProgressLabel = $"0 / {InputFiles.Count}";
        OnPropertyChanged(nameof(CanStartConvert));
    }

    private void AutoSuggestTargetFormat(string filePath)
    {
        var ext = Path.GetExtension(filePath).TrimStart('.').ToLowerInvariant();
        if (ext is "m4a" or "opus" or "ogg" or "wav" or "flac" or "aac")
        {
            SelectedTargetFormat = ext == "mp3" ? "flac" : "mp3";
        }
        else if (ext == "mp3")
        {
            SelectedTargetFormat = "flac";
        }
        else if (ext is "mkv" or "webm" or "avi" or "mov" or "flv" or "ts")
        {
            SelectedTargetFormat = "mp4";
        }
        else if (ext == "mp4")
        {
            SelectedTargetFormat = "mp3";
        }
    }

    partial void OnSelectedFileChanged(ConvertQueueFileItem? value)
    {
        if (value is null)
        {
            _selectedProbeSummary = null;
            RecomputeShrinkPlan();
            ProbeSummaryText = "Chọn hoặc kéo thả tệp video / âm thanh để xem thông tin chi tiết.";
            return;
        }

        _ = ProbeSelectedFileAsync(value);
    }

    private async Task ProbeSelectedFileAsync(ConvertQueueFileItem item)
    {
        try
        {
            ProbeSummaryText = $"Đang phân tích {item.FileName}...";
            var summary = await _converter.ProbeFileAsync(item.FilePath);
            if (_disposed || !ReferenceEquals(SelectedFile, item))
            {
                return;
            }

            var parts = new List<string> { item.SizeDisplay };
            if (summary.Duration is { TotalSeconds: > 0 })
            {
                parts.Add($"Thời lượng {FormatTimeSpan(summary.Duration.Value)}");
            }

            if (summary.HasVideo)
            {
                var vInfo = string.Join(" ", new[] { summary.VideoCodec?.ToUpperInvariant(), summary.Resolution, summary.Fps is > 0 ? $"{summary.Fps.Value:0.#}fps" : null }
                    .Where(static s => !string.IsNullOrWhiteSpace(s)));
                if (!string.IsNullOrWhiteSpace(vInfo))
                {
                    parts.Add($"Video: {vInfo}");
                }
            }

            if (summary.HasAudio)
            {
                var aInfo = string.Join(" ", new[]
                {
                    summary.AudioCodec?.ToUpperInvariant(),
                    summary.AudioBitrateKbps is > 0 ? $"{summary.AudioBitrateKbps} kbps" : null,
                    summary.AudioSampleRateHz is > 0 ? $"{summary.AudioSampleRateHz / 1000.0:0.#} kHz" : null
                }.Where(static s => !string.IsNullOrWhiteSpace(s)));
                if (!string.IsNullOrWhiteSpace(aInfo))
                {
                    parts.Add($"Audio: {aInfo}");
                }
            }

            ProbeSummaryText = string.Join("  ·  ", parts);
            _selectedProbeSummary = summary;
            RecomputeShrinkPlan();
        }
        catch (Exception ex)
        {
            ProbeSummaryText = $"Không thể đọc metadata: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ApplyQuickPreset(string? presetKey)
    {
        switch (presetKey)
        {
            case "mp4_std":
                SelectedTargetFormat = "mp4";
                SelectedVideoCodec = "libx264";
                SelectedVideoCrfString = "21";
                SelectedEncodingPreset = "veryfast";
                SelectedResolution = "original";
                SelectedFps = "original";
                SelectedAudioBitrate = "192k";
                StatusMessage = "Đã chọn cấu hình nhanh: MP4 H.264 Chuẩn (CRF 21 · AAC 192k).";
                break;

            case "mp3_320":
                SelectedTargetFormat = "mp3";
                SelectedAudioBitrate = "320k";
                SelectedAudioSampleRate = "48000";
                SelectedAudioChannels = "stereo";
                StatusMessage = "Đã chọn cấu hình nhanh: MP3 320 kbps chất lượng cao.";
                break;

            case "flac_lossless":
                SelectedTargetFormat = "flac";
                SelectedAudioBitrate = "lossless";
                SelectedAudioSampleRate = "original";
                SelectedAudioChannels = "original";
                StatusMessage = "Đã chọn cấu hình nhanh: FLAC Lossless nguyên bản.";
                break;

            case "m4a_aac":
                SelectedTargetFormat = "m4a";
                SelectedAudioBitrate = "256k";
                SelectedAudioSampleRate = "48000";
                SelectedAudioChannels = "stereo";
                StatusMessage = "Đã chọn cấu hình nhanh: M4A AAC 256 kbps.";
                break;

            case "remux_copy":
                SelectedTargetFormat = "mp4";
                SelectedVideoCodec = "copy";
                SelectedResolution = "original";
                SelectedFps = "original";
                SelectedAudioBitrate = "192k";
                StatusMessage = "Đã chọn cấu hình nhanh: Remux Stream Copy sang MP4 (siêu tốc, không giảm chất lượng).";
                break;

            case "webm_compact":
                SelectedTargetFormat = "webm";
                SelectedVideoCodec = "libvpx-vp9";
                SelectedVideoCrfString = "28";
                SelectedResolution = "720";
                SelectedAudioBitrate = "128k";
                StatusMessage = "Đã chọn cấu hình nhanh: WebM 720p gọn nhẹ tối ưu chia sẻ.";
                break;
        }
    }

    [RelayCommand]
    private void RemoveFile(ConvertQueueFileItem? item)
    {
        if (IsConverting || item is null)
        {
            return;
        }

        InputFiles.Remove(item);
        if (ReferenceEquals(SelectedFile, item))
        {
            SelectedFile = InputFiles.FirstOrDefault();
        }

        BatchProgressLabel = $"0 / {InputFiles.Count}";
        OnPropertyChanged(nameof(CanStartConvert));
    }

    [RelayCommand]
    private void ClearFiles()
    {
        if (IsConverting)
        {
            return;
        }

        InputFiles.Clear();
        SelectedFile = null;
        BatchProgressLabel = "0 / 0";
        OnPropertyChanged(nameof(CanStartConvert));
    }

    [RelayCommand]
    private async Task InstallFfmpegAsync()
    {
        if (_mediaToolUpdater is null || IsInstallingFfmpeg || IsConverting)
        {
            return;
        }

        IsInstallingFfmpeg = true;
        IsProgressIndeterminate = true;
        ErrorMessage = null;
        StatusMessage = "Đang tải và cài đặt FFmpeg vào bin/...";
        try
        {
            var res = await _mediaToolUpdater.UpdateFfmpegAsync();
            RefreshFfmpegAvailability();
            if (!res.Success || IsFfmpegMissing)
            {
                ErrorMessage = $"Cài FFmpeg thất bại: {res.Message}";
                StatusMessage = "Không thể cài đặt FFmpeg.";
            }
            else
            {
                StatusMessage = res.Message;
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = "Cài FFmpeg thất bại.";
        }
        finally
        {
            IsInstallingFfmpeg = false;
            IsProgressIndeterminate = false;
        }
    }

    [RelayCommand]
    private async Task StartConvertAsync()
    {
        if (!CanStartConvert)
        {
            return;
        }

        RefreshFfmpegAvailability();
        if (IsFfmpegMissing)
        {
            if (_mediaToolUpdater is not null)
            {
                await InstallFfmpegAsync();
                if (IsFfmpegMissing)
                {
                    return;
                }
            }
            else
            {
                ErrorMessage = "Chưa cài đặt FFmpeg. Vui lòng cài FFmpeg trong Cài đặt > Engine & Tùy chỉnh.";
                return;
            }
        }

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        IsConverting = true;
        ErrorMessage = null;
        ProgressPercent = 0;
        SpeedDisplay = "—";
        EtaDisplay = "--:--";
        OutputSizeDisplay = "—";

        var total = InputFiles.Count;
        var succeeded = 0;
        var failed = 0;

        try
        {
            for (var i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                var item = InputFiles[i];
                var fileIndex = i;
                BatchProgressLabel = $"{i + 1} / {total}";
                item.StatusBadge = "Đang chuyển...";
                item.StatusColorHex = "#F59E0B";

                var destDir = UseSourceFolder || string.IsNullOrWhiteSpace(OutputDirectory)
                    ? (Path.GetDirectoryName(item.FilePath) ?? _settings.DefaultDownloadDirectory)
                    : OutputDirectory.Trim();

                var progress = new Progress<MediaConvertProgress>(p =>
                {
                    if (_disposed)
                    {
                        return;
                    }

                    var overallPct = ((fileIndex * 100.0) + Math.Clamp(p.Percent, 0, 100)) / total;
                    ProgressPercent = Math.Clamp(overallPct, 0, 100);
                    IsProgressIndeterminate = p.TotalDuration is null && p.Percent < 100;
                    SpeedDisplay = p.SpeedMultiplier is > 0 ? $"{p.SpeedMultiplier.Value:0.0}x" : "—";
                    EtaDisplay = p.EstimatedRemaining.HasValue ? FormatTimeSpan(p.EstimatedRemaining.Value) : "--:--";
                    OutputSizeDisplay = p.OutputBytes > 0 ? DownloadRowViewModel.FormatBytes(p.OutputBytes) : OutputSizeDisplay;
                    StatusMessage = $"[{fileIndex + 1}/{total}] {item.FileName} — {p.StatusText}";
                });

                MediaConvertResult result;
                if (IsShrinkMode)
                {
                    var shrinkReq = new MediaShrinkRequest(
                        InputPath: item.FilePath,
                        OutputDirectory: destDir,
                        TargetMegabytes: ShrinkTargetMb,
                        OverwriteOriginal: OverwriteOriginal);
                    result = await _converter.ShrinkAsync(shrinkReq, progress, ct);
                }
                else
                {
                    var req = new MediaConvertRequest(
                        InputPath: item.FilePath,
                        OutputDirectory: destDir,
                        TargetFormat: SelectedTargetFormat,
                        OverwriteOriginal: OverwriteOriginal,
                        VideoCodec: SelectedVideoCodec,
                        VideoCrf: SelectedVideoCrf,
                        EncodingPreset: SelectedEncodingPreset,
                        VideoResolution: SelectedResolution,
                        VideoFps: SelectedFps,
                        AudioBitrate: SelectedAudioBitrate,
                        AudioSampleRate: SelectedAudioSampleRate,
                        AudioChannels: SelectedAudioChannels);
                    result = await _converter.ConvertAsync(req, progress, ct);
                }
                if (result.Success && !string.IsNullOrWhiteSpace(result.OutputPath))
                {
                    succeeded++;
                    item.OutputPath = result.OutputPath;
                    item.StatusBadge = $"Xong ({DownloadRowViewModel.FormatBytes(result.OutputSizeBytes)})";
                    item.StatusColorHex = "#22C55E";
                    LastOutputPath = result.OutputPath;
                    OutputSizeDisplay = DownloadRowViewModel.FormatBytes(result.OutputSizeBytes);
                }
                else
                {
                    failed++;
                    item.StatusBadge = "Lỗi";
                    item.StatusColorHex = "#EF4444";
                    ErrorMessage = $"{item.FileName}: {result.ErrorMessage ?? "Chuyển đổi thất bại."}";
                }
            }

            ProgressPercent = failed == 0 ? 100 : ProgressPercent;
            IsProgressIndeterminate = false;
            StatusMessage = failed == 0
                ? (IsShrinkMode
                    ? $"Hoàn tất nén 2-Pass {succeeded}/{total} tệp xuống ≤ {ShrinkTargetMb:0.##} MB!"
                    : $"Hoàn tất chuyển đổi {succeeded}/{total} tệp sang .{SelectedTargetFormat.ToUpperInvariant()}!")
                : $"Hoàn tất: {succeeded} thành công, {failed} thất bại.";
        }
        catch (OperationCanceledException)
        {
            IsProgressIndeterminate = false;
            StatusMessage = "Đã hủy tiến trình chuyển đổi.";
            foreach (var f in InputFiles.Where(static x => x.StatusBadge == "Đang chuyển..."))
            {
                f.StatusBadge = "Đã hủy";
                f.StatusColorHex = "#94A3B8";
            }
        }
        finally
        {
            IsConverting = false;
            IsProgressIndeterminate = false;
            OnPropertyChanged(nameof(CanStartConvert));
        }
    }

    [RelayCommand]
    private void CancelConversion()
    {
        if (IsConverting)
        {
            _cts?.Cancel();
            StatusMessage = "Đang dừng FFmpeg...";
        }
    }

    [RelayCommand]
    private void OpenOutputFolder()
    {
        var target = LastOutputPath;
        try
        {
            if (!string.IsNullOrWhiteSpace(target) && File.Exists(target))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{target}\"") { UseShellExecute = true });
                return;
            }

            var folder = !UseSourceFolder && !string.IsNullOrWhiteSpace(OutputDirectory)
                ? OutputDirectory
                : (SelectedFile is not null ? Path.GetDirectoryName(SelectedFile.FilePath) : _settings.DefaultDownloadDirectory);
            if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            }
        }
        catch
        {
            // Ignore shell launch errors.
        }
    }

    private static string FormatTimeSpan(TimeSpan ts) =>
        ts.TotalHours >= 1
            ? ts.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)
            : ts.ToString(@"mm\:ss", CultureInfo.InvariantCulture);

    public void Dispose()
    {
        _disposed = true;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }
}
