using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustDownIt.Core.Abstractions;
using JustDownIt.Core.Media;
using JustDownIt.Core.Models;
using JustDownIt.Desktop.Controls;
using JustDownIt.Desktop.Services;

namespace JustDownIt.Desktop.ViewModels;

public sealed class MediaFormatRowViewModel
{
    public MediaFormatRowViewModel(MediaFormatOption option, string? thumbnailUrl)
    {
        Option = option ?? throw new ArgumentNullException(nameof(option));
        ThumbnailUrl = thumbnailUrl;
        var hasVideoTrack = (option.Height is > 0 || option.Width is > 0) ||
                            (!string.IsNullOrWhiteSpace(option.VideoCodec) &&
                             !string.Equals(option.VideoCodec, "none", StringComparison.OrdinalIgnoreCase));
        IsAudioOnly = !hasVideoTrack;
        QualityDisplay = BuildQualityDisplay(option, IsAudioOnly);
        SizeDisplay = option.FileSizeBytes is > 0
            ? DownloadRowViewModel.FormatBytes(option.FileSizeBytes.Value)
            : "—";
        ExtensionUpper = string.IsNullOrWhiteSpace(option.Extension)
            ? "—"
            : option.Extension.Trim().TrimStart('.').ToUpperInvariant();
        IconSymbol = IsAudioOnly ? "MusicNote224" : "Video24";
        IconColorHex = IsAudioOnly ? "#C084FC" : "#38BDF8";
        HasThumbnail = !IsAudioOnly && !string.IsNullOrWhiteSpace(thumbnailUrl);
    }

    public MediaFormatOption Option { get; }
    public string FormatId => Option.FormatId;
    public string Extension => Option.Extension;
    public string ExtensionUpper { get; }
    public string QualityDisplay { get; }
    public string SizeDisplay { get; }
    public bool IsAudioOnly { get; }
    public string IconSymbol { get; }
    public string IconColorHex { get; }
    public string? ThumbnailUrl { get; }
    public bool HasThumbnail { get; }

    internal static string BuildQualityDisplay(MediaFormatOption opt, bool isAudioOnly)
    {
        var parts = new List<string>();
        if (isAudioOnly)
        {
            parts.Add("Audio");
        }
        else if (opt.Height is > 0)
        {
            var res = opt.Fps is >= 48
                ? $"{opt.Height}p{(int)Math.Round(opt.Fps.Value)}"
                : $"{opt.Height}p";
            parts.Add(res);
        }
        else
        {
            parts.Add("Video");
        }

        if (!string.IsNullOrWhiteSpace(opt.DynamicRange) &&
            !string.Equals(opt.DynamicRange, "SDR", StringComparison.OrdinalIgnoreCase))
        {
            parts.Add(opt.DynamicRange.Trim());
        }

        var codecs = new List<string>();
        if (!isAudioOnly && !string.IsNullOrWhiteSpace(opt.VideoCodec))
        {
            codecs.Add(ShortCodec(opt.VideoCodec));
        }

        if (!string.IsNullOrWhiteSpace(opt.AudioCodec) &&
            !string.Equals(opt.AudioCodec, "none", StringComparison.OrdinalIgnoreCase))
        {
            codecs.Add(ShortCodec(opt.AudioCodec));
        }
        else if (!isAudioOnly &&
                 string.Equals(opt.AudioCodec, "none", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(opt.VideoCodec, "hls", StringComparison.OrdinalIgnoreCase))
        {
            codecs.Add("video-only");
        }

        if (codecs.Count > 0)
        {
            parts.Add(string.Join(" / ", codecs));
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : opt.DisplayLabel;
    }

    private static string ShortCodec(string codec)
    {
        var dot = codec.IndexOf('.', StringComparison.Ordinal);
        return dot > 0 ? codec[..dot] : codec;
    }
}

public sealed partial class MediaDownloadViewModel : ObservableObject, IDisposable
{
    private readonly IMediaEngine _mediaEngine;
    private readonly PortableSettings _settings;
    private readonly IMediaToolUpdater? _mediaToolUpdater;
    private readonly Action<string> _clipboardSetter;
    private string? _browserCookies;
    private string? _browserReferer;
    private string? _browserUserAgent;
    private string? _preferredPreset;
    private string? _resolvedStreamUrl;
    private string? _resolvedReferer;
    private const int MaxGraphSamples = 40;
    private readonly List<double> _speedSamples = [];
    private double _peakSpeedBytesPerSecond;
    private bool _detachedToBackground;
    private bool _isDisposed;
    private CancellationTokenSource? _probeCts;
    private CancellationTokenSource? _downloadCts;

    [ObservableProperty]
    private string _url = string.Empty;

    [ObservableProperty]
    private string _mediaTitle = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMediaThumbnail))]
    private string? _mediaThumbnailUrl;

    [ObservableProperty]
    private string _saveDirectory = string.Empty;

    [ObservableProperty]
    private MediaFormatRowViewModel? _selectedFormat;

    [ObservableProperty]
    private string _selectedAudioExtract = "None";

    [ObservableProperty]
    private bool _embedSubtitles;

    [ObservableProperty]
    private string _subtitleLanguages = "en,vi";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowProgressBar))]
    [NotifyPropertyChangedFor(nameof(CanDownload))]
    [NotifyPropertyChangedFor(nameof(DownloadButtonText))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowProgressBar))]
    [NotifyPropertyChangedFor(nameof(ShowLiveTelemetryPanel))]
    [NotifyPropertyChangedFor(nameof(CanDownload))]
    [NotifyPropertyChangedFor(nameof(DownloadButtonText))]
    private bool _isDownloading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowProgressBar))]
    [NotifyPropertyChangedFor(nameof(ShowLiveTelemetryPanel))]
    [NotifyPropertyChangedFor(nameof(CanDownload))]
    [NotifyPropertyChangedFor(nameof(DownloadButtonText))]
    private bool _isInstallingTools;

    [ObservableProperty]
    private bool _isYtDlpMissing;

    [ObservableProperty]
    private bool _isFfmpegMissing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLiveTelemetryPanel))]
    [NotifyPropertyChangedFor(nameof(ProgressPercentDisplay))]
    private double _downloadProgressPercent;

    [ObservableProperty]
    private bool _isProgressIndeterminate;

    [ObservableProperty]
    private string _currentSpeedDisplay = "0 B/s";

    [ObservableProperty]
    private string _peakSpeedDisplay = "0 B/s";

    [ObservableProperty]
    private string _downloadedSizeDisplay = "0 B";

    [ObservableProperty]
    private string _etaDisplay = "--:--";

    [ObservableProperty]
    private PointCollection _speedGraphPoints = [];

    [ObservableProperty]
    private PointCollection _speedGraphAreaPoints = [];

    [ObservableProperty]
    private IReadOnlyList<double> _speedSamplesSnapshot = Array.Empty<double>();

    [ObservableProperty]
    private SpeedChartStyle _activeChartStyle = SpeedChartStyle.SmoothWave;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CopyErrorButtonText))]
    private bool _errorCopied;

    public MediaDownloadViewModel(
        IMediaEngine mediaEngine,
        PortableSettings settings,
        IMediaToolUpdater? mediaToolUpdater = null,
        Action<string>? clipboardSetter = null)
    {
        _mediaEngine = mediaEngine ?? throw new ArgumentNullException(nameof(mediaEngine));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _mediaToolUpdater = mediaToolUpdater;
        _clipboardSetter = clipboardSetter ?? Clipboard.SetText;
        _saveDirectory = _settings.DefaultDownloadDirectory;
        _activeChartStyle = SpeedChartStyleExtensions.Parse(_settings.ChartStyle);
        ThemeManagerService.GlobalAppearanceChanged += OnGlobalAppearanceChanged;
        RefreshToolAvailability();
    }

    private void OnGlobalAppearanceChanged(object? sender, EventArgs e)
    {
        ActiveChartStyle = SpeedChartStyleExtensions.Parse(_settings.ChartStyle);
    }

    public ObservableCollection<MediaFormatRowViewModel> Formats { get; } = [];
    public IReadOnlyList<string> AudioExtractOptions { get; } = ["None", "mp3", "m4a", "flac", "opus", "ogg", "wav"];

    public bool HasMediaThumbnail => !string.IsNullOrWhiteSpace(MediaThumbnailUrl);
    public bool ShowProgressBar => IsBusy || IsDownloading || IsInstallingTools;
    public bool ShowLiveTelemetryPanel => IsDownloading || IsInstallingTools || DownloadProgressPercent > 0;
    public bool CanDownload => !IsDownloading && !IsInstallingTools;
    public string ProgressPercentDisplay => $"{DownloadProgressPercent.ToString("0.0", CultureInfo.InvariantCulture)}%";
    public string CopyErrorButtonText => ErrorCopied ? "Đã chép ✓" : "Sao chép lỗi";
    public string DownloadButtonText => IsInstallingTools
        ? "Đang cài công cụ..."
        : (IsDownloading ? "Đang tải..." : "Tải xuống");
    public bool IsDetachedToBackground => _detachedToBackground;

    partial void OnErrorMessageChanged(string? value)
    {
        ErrorCopied = false;
    }

    partial void OnUrlChanged(string value)
    {
        _resolvedStreamUrl = null;
        _resolvedReferer = null;
        if (string.IsNullOrWhiteSpace(MediaThumbnailUrl))
        {
            MediaThumbnailUrl = DownloadRowViewModel.TryExtractYouTubeThumbnailUrl(value);
        }
    }

    [RelayCommand]
    private void CopyError()
    {
        if (string.IsNullOrWhiteSpace(ErrorMessage))
        {
            return;
        }

        try
        {
            _clipboardSetter(ErrorMessage);
            ErrorCopied = true;
        }
        catch
        {
            // Clipboard temporarily locked by another Windows process.
        }
    }

    public event EventHandler<bool>? CloseRequested;
    public event EventHandler? MinimizeToMainRequested;
    public event EventHandler? DownloadsListChanged;

    public void RefreshToolAvailability()
    {
        IsYtDlpMissing = !_mediaEngine.IsYtDlpAvailable;
        IsFfmpegMissing = !_mediaEngine.IsFfmpegAvailable;
    }

    public void InitializeFromBrowser(BrowserMediaDownloadRequestedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        Url = args.Url;
        if (!string.IsNullOrWhiteSpace(args.Title))
        {
            MediaTitle = args.Title;
        }

        _browserCookies = args.Cookies;
        _browserReferer = args.Referer;
        _browserUserAgent = args.UserAgent;
        _preferredPreset = args.FormatPreset?.Trim().ToLowerInvariant();

        if (_preferredPreset is "mp3" or "m4a" or "flac" or "opus" or "ogg" or "wav")
        {
            SelectedAudioExtract = _preferredPreset;
        }
        else if ((string.Equals(args.StreamType, "audio", StringComparison.OrdinalIgnoreCase) ||
                  YtDlpMediaEngine.IsAudioPlatformOrFileUrl(args.Url)) &&
                 _preferredPreset is not ("1080p" or "720p"))
        {
            SelectedAudioExtract = "mp3";
        }

        RefreshToolAvailability();
    }

    private async Task<bool> EnsureYtDlpReadyAsync(CancellationToken ct)
    {
        RefreshToolAvailability();
        if (!IsYtDlpMissing)
        {
            return true;
        }

        if (_mediaToolUpdater is null)
        {
            ErrorMessage = "Chưa có yt-dlp.exe. Vui lòng vào Cài đặt > Công cụ Media để cài đặt yt-dlp.";
            StatusMessage = "Thiếu yt-dlp.exe.";
            return false;
        }

        IsInstallingTools = true;
        IsProgressIndeterminate = true;
        ErrorMessage = null;
        StatusMessage = "Chưa có yt-dlp.exe — đang tự động tải xuống lần đầu (~15 MB)...";
        try
        {
            var result = await _mediaToolUpdater.UpdateYtDlpAsync(ct);
            RefreshToolAvailability();
            if (!result.Success || IsYtDlpMissing)
            {
                ErrorMessage = $"Không thể tự động tải yt-dlp.exe: {result.Message}";
                StatusMessage = "Cài đặt yt-dlp thất bại.";
                return false;
            }

            StatusMessage = result.Message;
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Đã hủy cài đặt yt-dlp.";
            return false;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Lỗi khi tải yt-dlp.exe: {ex.Message}";
            StatusMessage = "Cài đặt yt-dlp thất bại.";
            return false;
        }
        finally
        {
            IsInstallingTools = false;
            IsProgressIndeterminate = false;
        }
    }

    private async Task<bool> EnsureFfmpegReadyForAudioAsync(string audioFmt, CancellationToken ct)
    {
        RefreshToolAvailability();
        if (!IsFfmpegMissing)
        {
            return true;
        }

        if (_mediaToolUpdater is null)
        {
            ErrorMessage = $"Tách âm thanh ({audioFmt}) yêu cầu FFmpeg. Vui lòng cài FFmpeg trong Cài đặt > Công cụ Media.";
            return false;
        }

        IsInstallingTools = true;
        IsProgressIndeterminate = true;
        ErrorMessage = null;
        StatusMessage = $"Tách âm thanh ({audioFmt}) cần FFmpeg — đang tự động tải FFmpeg...";
        try
        {
            var result = await _mediaToolUpdater.UpdateFfmpegAsync(ct);
            RefreshToolAvailability();
            if (!result.Success || IsFfmpegMissing)
            {
                ErrorMessage = $"Không thể tự động tải FFmpeg: {result.Message}";
                return false;
            }

            StatusMessage = result.Message;
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Đã hủy cài đặt FFmpeg.";
            return false;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Lỗi khi tải FFmpeg: {ex.Message}";
            return false;
        }
        finally
        {
            IsInstallingTools = false;
            IsProgressIndeterminate = false;
        }
    }

    [RelayCommand]
    private async Task InstallYtDlpAsync()
    {
        if (IsInstallingTools || IsDownloading)
        {
            return;
        }

        using var cts = new CancellationTokenSource();
        var ok = await EnsureYtDlpReadyAsync(cts.Token);
        if (ok && !string.IsNullOrWhiteSpace(Url))
        {
            await ProbeAsync();
        }
    }

    [RelayCommand]
    private async Task ProbeAsync()
    {
        if (string.IsNullOrWhiteSpace(Url))
        {
            ErrorMessage = "Vui lòng nhập đường dẫn video/audio hợp lệ.";
            StatusMessage = "Chưa có URL.";
            return;
        }

        _probeCts?.Cancel();
        _probeCts?.Dispose();
        _probeCts = new CancellationTokenSource();
        var ct = _probeCts.Token;

        ErrorMessage = null;
        if (!await EnsureYtDlpReadyAsync(ct))
        {
            return;
        }

        IsBusy = true;
        IsProgressIndeterminate = true;
        StatusMessage = "Đang quét danh sách chất lượng bằng yt-dlp...";
        try
        {
            var info = await _mediaEngine.ProbeFormatsAsync(
                Url.Trim(),
                _browserCookies,
                _browserReferer,
                _browserUserAgent,
                ct);

            _resolvedStreamUrl = info.ResolvedStreamUrl;
            _resolvedReferer = info.ResolvedReferer;
            if (!EmbeddedMediaStreamResolver.IsGenericStreamTitle(info.Title) || string.IsNullOrWhiteSpace(MediaTitle))
            {
                MediaTitle = info.Title;
            }

            var resolvedThumb = !string.IsNullOrWhiteSpace(info.ThumbnailUrl)
                ? info.ThumbnailUrl
                : DownloadRowViewModel.TryExtractYouTubeThumbnailUrl(Url);
            MediaThumbnailUrl = resolvedThumb;

            Formats.Clear();
            foreach (var f in info.Formats)
            {
                Formats.Add(new MediaFormatRowViewModel(f, resolvedThumb));
            }

            SelectedFormat = PickInitialFormat(Formats, _preferredPreset);
            var isAudioOnlyMedia = (Formats.Count > 0 && Formats.All(static f => f.IsAudioOnly)) ||
                                   YtDlpMediaEngine.IsAudioPlatformOrFileUrl(Url);
            if (isAudioOnlyMedia &&
                string.Equals(SelectedAudioExtract, "None", StringComparison.OrdinalIgnoreCase) &&
                !IsFfmpegMissing)
            {
                SelectedAudioExtract = "mp3";
            }

            StatusMessage = Formats.Count > 0
                ? $"Đã tìm thấy {Formats.Count} định dạng."
                : "Sẵn sàng tải (chế độ tự động chọn chất lượng tốt nhất).";
        }
        catch (OperationCanceledException)
        {
            // Replaced by a new probe or immediate download click.
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = "Quét định dạng thất bại — bạn vẫn có thể bấm Tải xuống để thử trực tiếp.";
        }
        finally
        {
            IsBusy = false;
            IsProgressIndeterminate = false;
        }
    }

    private static MediaFormatRowViewModel? PickInitialFormat(ObservableCollection<MediaFormatRowViewModel> formats, string? preset)
    {
        if (formats.Count == 0)
        {
            return null;
        }

        if (preset == "1080p")
        {
            return formats.FirstOrDefault(static f => f.Option.Height is > 0 and <= 1080) ?? formats[0];
        }

        if (preset == "720p")
        {
            return formats.FirstOrDefault(static f => f.Option.Height is > 0 and <= 720) ?? formats[0];
        }

        // For audio-only tracks (e.g. SoundCloud), prefer native audio containers (mp3/m4a/flac/opus) over mp4 HLS wrappers.
        if (formats.All(static f => f.IsAudioOnly))
        {
            return formats.FirstOrDefault(static f =>
                       f.Extension.Equals("mp3", StringComparison.OrdinalIgnoreCase) ||
                       f.Extension.Equals("flac", StringComparison.OrdinalIgnoreCase) ||
                       f.Extension.Equals("m4a", StringComparison.OrdinalIgnoreCase) ||
                       f.Extension.Equals("opus", StringComparison.OrdinalIgnoreCase))
                   ?? formats[0];
        }

        return formats[0];
    }

    [RelayCommand]
    private async Task DownloadAsync()
    {
        if (IsDownloading || IsInstallingTools)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(Url))
        {
            ErrorMessage = "Vui lòng nhập đường dẫn video/audio hợp lệ.";
            return;
        }

        // Cancel any slow background probe immediately so the Download button responds instantly!
        _probeCts?.Cancel();

        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        var ownCts = new CancellationTokenSource();
        _downloadCts = ownCts;
        _detachedToBackground = false;
        var ct = ownCts.Token;

        ErrorMessage = null;
        if (!await EnsureYtDlpReadyAsync(ct))
        {
            return;
        }

        var audioFmt = string.Equals(SelectedAudioExtract, "None", StringComparison.OrdinalIgnoreCase)
            ? null
            : SelectedAudioExtract;

        if (!string.IsNullOrWhiteSpace(audioFmt) && !await EnsureFfmpegReadyForAudioAsync(audioFmt, ct))
        {
            return;
        }

        _speedSamples.Clear();
        _peakSpeedBytesPerSecond = 0;
        SpeedGraphPoints = [];
        SpeedGraphAreaPoints = [];
        CurrentSpeedDisplay = "0 B/s";
        PeakSpeedDisplay = "0 B/s";
        DownloadedSizeDisplay = "0 B";
        EtaDisplay = "--:--";

        IsDownloading = true;
        IsBusy = true;
        DownloadProgressPercent = 0;
        IsProgressIndeterminate = true;
        StatusMessage = "Đang khởi chạy yt-dlp để tải xuống...";

        var notifiedStarted = false;
        var progress = new Progress<MediaProgressUpdate>(update =>
        {
            if (_isDisposed)
            {
                return;
            }

            IsProgressIndeterminate = false;
            DownloadProgressPercent = Math.Clamp(update.Percent, 0, 100);
            var speedText = update.SpeedBytesPerSecond > 0
                ? DownloadRowViewModel.FormatSpeed(update.SpeedBytesPerSecond)
                : "0 B/s";
            if (update.SpeedBytesPerSecond > _peakSpeedBytesPerSecond)
            {
                _peakSpeedBytesPerSecond = update.SpeedBytesPerSecond;
            }

            CurrentSpeedDisplay = speedText;
            PeakSpeedDisplay = DownloadRowViewModel.FormatSpeed(_peakSpeedBytesPerSecond);

            if (update.TotalBytes is > 0 && update.DownloadedBytes is >= 0)
            {
                DownloadedSizeDisplay = $"{DownloadRowViewModel.FormatBytes(update.DownloadedBytes.Value)} / {DownloadRowViewModel.FormatBytes(update.TotalBytes.Value)}";
            }
            else if (update.DownloadedBytes is > 0)
            {
                DownloadedSizeDisplay = DownloadRowViewModel.FormatBytes(update.DownloadedBytes.Value);
            }

            var etaText = update.Eta.HasValue
                ? (update.Eta.Value.TotalHours >= 1
                    ? update.Eta.Value.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)
                    : update.Eta.Value.ToString(@"mm\:ss", CultureInfo.InvariantCulture))
                : "--:--";
            EtaDisplay = etaText;
            StatusMessage = $"Đang tải: {update.Percent:0.0}% · {speedText} · ETA {etaText}";
            AppendSpeedGraphSample(update.SpeedBytesPerSecond);

            if (!notifiedStarted)
            {
                notifiedStarted = true;
                DownloadsListChanged?.Invoke(this, EventArgs.Empty);
            }
        });

        try
        {
            var isAudioOnlySelection = SelectedFormat?.IsAudioOnly == true ||
                                       (Formats.Count > 0 && Formats.All(static f => f.IsAudioOnly)) ||
                                       YtDlpMediaEngine.IsAudioPlatformOrFileUrl(Url);
            var effectiveFormatId = audioFmt is null
                ? (SelectedFormat?.FormatId ?? (_preferredPreset is "best" or "1080p" or "720p" ? _preferredPreset : null))
                : (SelectedFormat?.IsAudioOnly == true ? SelectedFormat.FormatId : null);

            var effectiveUrl = !string.IsNullOrWhiteSpace(_resolvedStreamUrl)
                ? _resolvedStreamUrl
                : Url.Trim();
            var effectiveReferer = !string.IsNullOrWhiteSpace(_resolvedReferer)
                ? _resolvedReferer
                : _browserReferer;
            var suggestedTitle = !string.IsNullOrWhiteSpace(MediaTitle) &&
                                 !EmbeddedMediaStreamResolver.IsGenericStreamTitle(MediaTitle)
                ? MediaTitle
                : null;

            var result = await _mediaEngine.DownloadMediaAsync(
                new MediaDownloadRequest(
                    Url: effectiveUrl,
                    SaveDirectory: string.IsNullOrWhiteSpace(SaveDirectory) ? _settings.DefaultDownloadDirectory : SaveDirectory.Trim(),
                    FormatId: effectiveFormatId,
                    AudioExtractFormat: audioFmt,
                    EmbedSubtitles: EmbedSubtitles,
                    SubtitleLanguages: SubtitleLanguages,
                    Cookies: _resolvedStreamUrl is null ? _browserCookies : null,
                    Referer: effectiveReferer,
                    UserAgent: _browserUserAgent,
                    SuggestedTitle: suggestedTitle,
                    IsAudioOnly: isAudioOnlySelection),
                progress,
                ct);

            DownloadsListChanged?.Invoke(this, EventArgs.Empty);

            if (_isDisposed)
            {
                return;
            }

            if (result.Status == DownloadStatus.Completed)
            {
                DownloadProgressPercent = 100;
                CurrentSpeedDisplay = "0 B/s";
                EtaDisplay = "00:00";
                if (result.TotalBytes > 0)
                {
                    DownloadedSizeDisplay = $"{DownloadRowViewModel.FormatBytes(result.TotalBytes)} / {DownloadRowViewModel.FormatBytes(result.TotalBytes)}";
                }

                StatusMessage = $"Hoàn tất: {result.Filename}";
                CloseRequested?.Invoke(this, true);
                return;
            }

            if (result.Status == DownloadStatus.Canceled)
            {
                StatusMessage = "Đã hủy tải xuống.";
                return;
            }

            // Never silently close on failure — show the exact error returned by yt-dlp!
            ErrorMessage = string.IsNullOrWhiteSpace(result.ErrorMessage)
                ? "Tải media thất bại (yt-dlp trả về mã lỗi)."
                : result.ErrorMessage;
            StatusMessage = "Tải thất bại. Kiểm tra thông báo lỗi phía trên.";
        }
        catch (OperationCanceledException)
        {
            if (!_isDisposed)
            {
                StatusMessage = "Đã hủy tải xuống.";
            }
        }
        catch (Exception ex)
        {
            if (!_isDisposed)
            {
                ErrorMessage = ex.Message;
                StatusMessage = "Tải thất bại.";
            }
        }
        finally
        {
            if (!_isDisposed)
            {
                IsDownloading = false;
                IsBusy = false;
                IsProgressIndeterminate = false;
            }

            if (ReferenceEquals(_downloadCts, ownCts))
            {
                _downloadCts = null;
            }

            ownCts.Dispose();
        }
    }

    private void AppendSpeedGraphSample(double speedBytesPerSecond)
    {
        _speedSamples.Add(Math.Max(0, speedBytesPerSecond));
        if (_speedSamples.Count > MaxGraphSamples)
        {
            _speedSamples.RemoveAt(0);
        }

        var maxSpeed = Math.Max(1024.0, _speedSamples.Max());
        const double width = 300.0;
        const double height = 56.0;

        var points = new PointCollection(_speedSamples.Count);
        var areaPoints = new PointCollection(_speedSamples.Count + 2)
        {
            new(0, height)
        };
        var stepX = _speedSamples.Count > 1 ? width / (_speedSamples.Count - 1) : width;

        for (var i = 0; i < _speedSamples.Count; i++)
        {
            var x = i * stepX;
            var y = height - Math.Clamp((_speedSamples[i] / maxSpeed) * (height - 6.0), 0.0, height - 6.0) - 3.0;
            var pt = new Point(x, y);
            points.Add(pt);
            areaPoints.Add(pt);
        }

        if (points.Count > 0)
        {
            areaPoints.Add(new Point(points[^1].X, height));
        }

        points.Freeze();
        areaPoints.Freeze();
        SpeedGraphPoints = points;
        SpeedGraphAreaPoints = areaPoints;
        SpeedSamplesSnapshot = _speedSamples.ToArray();
    }

    [RelayCommand]
    private void MinimizeToMain()
    {
        _detachedToBackground = true;
        MinimizeToMainRequested?.Invoke(this, EventArgs.Empty);
        CloseRequested?.Invoke(this, false);
    }

    public void DetachActiveDownloadOnClose()
    {
        if (IsDownloading || IsInstallingTools)
        {
            _detachedToBackground = true;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        _detachedToBackground = false;
        _probeCts?.Cancel();
        _downloadCts?.Cancel();
        CloseRequested?.Invoke(this, false);
    }

    public void Dispose()
    {
        _isDisposed = true;
        ThemeManagerService.GlobalAppearanceChanged -= OnGlobalAppearanceChanged;
        _probeCts?.Cancel();
        _probeCts?.Dispose();
        _probeCts = null;

        // If minimized/closed to main window while downloading, let yt-dlp keep running cleanly in background.
        if (!_detachedToBackground)
        {
            _downloadCts?.Cancel();
            _downloadCts?.Dispose();
        }

        _downloadCts = null;
    }
}
