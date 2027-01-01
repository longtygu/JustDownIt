namespace JustDownIt.Core.Models;

public sealed class DownloadLogEntry
{
    public long Id { get; set; }
    public string DownloadId { get; set; } = string.Empty;
    public DateTimeOffset Timestamp { get; set; }
    public string Level { get; set; } = "Info";
    public string Message { get; set; } = string.Empty;
}

[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Domain entity representing a download queue.")]
public sealed class DownloadQueue
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int MaxConcurrent { get; set; } = 4;
    public bool ScheduleEnabled { get; set; }
    public string? StartTime { get; set; }
    public string? StopTime { get; set; }
    public int DaysMask { get; set; } = 127;
    public PostCompletionAction PostAction { get; set; }
    public bool IsDefault { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class CategoryRule
{
    public string Id { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public string TargetDirectory { get; set; } = string.Empty;
    public int Priority { get; set; } = 100;
    public CategoryRuleType RuleType { get; set; }
    public string Pattern { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
}

public sealed record ByteRange(long StartOffset, long EndOffset)
{
    public long Length => EndOffset >= StartOffset ? (EndOffset - StartOffset) + 1 : 0;
}

public enum PostProcessActionType
{
    ConvertMedia,
    MoveToDirectory,
    ExtractArchive,
    RunCommand
}

public sealed class CustomPostProcessRule
{
    public string Id { get; set; } = "pp-" + Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public string DomainPattern { get; set; } = string.Empty;
    public string SourceExtensions { get; set; } = "*";
    public PostProcessActionType ActionType { get; set; } = PostProcessActionType.ConvertMedia;
    public string TargetFormat { get; set; } = "mp4";
    public bool OverwriteOriginal { get; set; }
    public string TargetDirectory { get; set; } = string.Empty;
    public string CommandTemplate { get; set; } = string.Empty;

    public bool HasDomainFilter =>
        !string.IsNullOrWhiteSpace(DomainPattern) &&
        !string.Equals(DomainPattern.Trim(), "*", StringComparison.Ordinal);

    public string DomainBadgeText => HasDomainFilter ? DomainPattern.Trim() : string.Empty;

    public string SummaryText
    {
        get
        {
            var domainPrefix = HasDomainFilter ? $"[{DomainPattern.Trim()}] " : string.Empty;
            return ActionType switch
            {
                PostProcessActionType.ConvertMedia =>
                    $"{domainPrefix}{SourceExtensions} → .{TargetFormat.TrimStart('.')} ({(OverwriteOriginal ? "Lưu đè" : "Bản sao")})",
                PostProcessActionType.MoveToDirectory =>
                    $"{domainPrefix}{SourceExtensions} → Di chuyển tới: {TargetDirectory}",
                PostProcessActionType.ExtractArchive =>
                    $"{domainPrefix}{SourceExtensions} → Giải nén tới: {(string.IsNullOrWhiteSpace(TargetDirectory) ? "Thư mục cùng cấp" : TargetDirectory)}",
                PostProcessActionType.RunCommand =>
                    $"{domainPrefix}{SourceExtensions} → Lệnh: {CommandTemplate}",
                _ => $"{domainPrefix}{SourceExtensions}"
            };
        }
    }
}

public sealed class SiteRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DomainPattern { get; set; } = string.Empty;
    public int? MaxConnections { get; set; }
    public long? SpeedLimitBps { get; set; }
    public string? SaveDirectory { get; set; }
    public ProxyConfig? Proxy { get; set; }
    public Dictionary<string, string>? CustomHeaders { get; set; }
    public bool SequentialMode { get; set; }
    public bool UseTlsImpersonation { get; set; }
    public bool IsEnabled { get; set; } = true;
}

public sealed record HashVerificationResult(
    bool IsMatch,
    HashAlgorithmType Algorithm,
    string ExpectedHash,
    string ActualHash);

public sealed record ChunkSnapshot(
    int ChunkIndex,
    long StartOffset,
    long EndOffset,
    long CurrentOffset,
    ChunkState State);

public sealed record DownloadProgressSnapshot(
    string DownloadId,
    string Filename,
    DownloadStatus Status,
    long TotalBytes,
    long DownloadedBytes,
    double SpeedBytesPerSecond,
    TimeSpan? EstimatedRemaining,
    int ActiveConnections,
    int WorkStealCount,
    IReadOnlyList<ChunkSnapshot> Chunks,
    string? ErrorMessage = null);

public sealed record EngineSnapshot(
    int ActiveDownloadCount,
    double AggregateSpeedBytesPerSecond,
    IReadOnlyList<DownloadProgressSnapshot> Items);

public sealed class PortableSettings
{
    public string DefaultDownloadDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Downloads",
        "JustDownIt");

    // Per-file-type default destination folders (optional toggle)
    public bool EnablePerTypeDefaultFolders { get; set; }
    public string DefaultVideoFolder { get; set; } = string.Empty;
    public string DefaultAudioFolder { get; set; } = string.Empty;
    public string DefaultDocumentsFolder { get; set; } = string.Empty;
    public string DefaultArchivesFolder { get; set; } = string.Empty;
    public string DefaultProgramsFolder { get; set; } = string.Empty;
    public string DefaultOtherFolder { get; set; } = string.Empty;

    public int DefaultMaxConnections { get; set; } = 16;
    public long GlobalSpeedLimitBps { get; set; }
    public int BufferFlushSizeAcBytes { get; set; } = 2_097_152;
    public int BufferFlushSizeDcBytes { get; set; } = 4_194_304;
    public int MaxRetries { get; set; } = 5;
    public int BaseRetryDelayMs { get; set; } = 400;
    public int ChunkCheckpointIntervalMs { get; set; } = 1500;
    public int ReadTimeoutSeconds { get; set; } = 20;
    public bool AutoReconnectOnNetworkDrop { get; set; } = true;
    public bool LowImpactPerformanceMode { get; set; }
    public bool EnableTurboAutoScaling { get; set; } = true;
    public DownloadPerformanceMode PerformanceMode { get; set; } = DownloadPerformanceMode.Auto;
    public int MaxConcurrentDownloads { get; set; } = 3;
    public bool PreventSleepWhileDownloading { get; set; } = true;
    public long MinimumFreeDiskSpaceMb { get; set; } = 512;

    public void ApplyPerformanceMode(DownloadPerformanceMode mode)
    {
        PerformanceMode = mode;
        switch (mode)
        {
            case DownloadPerformanceMode.Eco:
                EnableTurboAutoScaling = false;
                LowImpactPerformanceMode = true;
                break;

            case DownloadPerformanceMode.Balance:
                EnableTurboAutoScaling = false;
                LowImpactPerformanceMode = false;
                break;

            case DownloadPerformanceMode.Turbo:
                EnableTurboAutoScaling = true;
                LowImpactPerformanceMode = false;
                break;

            case DownloadPerformanceMode.Heavy24x7:
                EnableTurboAutoScaling = false;
                LowImpactPerformanceMode = true;
                AutoReconnectOnNetworkDrop = true;
                PreventSleepWhileDownloading = true;
                break;

            case DownloadPerformanceMode.Auto:
                EnableTurboAutoScaling = true;
                LowImpactPerformanceMode = false;
                AutoReconnectOnNetworkDrop = true;
                break;
        }
    }

    // UI, Appearance & Localization preferences
    public string Language { get; set; } = "system";
    public string Theme { get; set; } = "Dark";
    public string ThemePreset { get; set; } = "Default";
    public string AccentColorHex { get; set; } = "#2563EB";
    public string CustomSurfaceColorHex { get; set; } = string.Empty;
    public string CustomCardColorHex { get; set; } = string.Empty;
    public string CustomProgressColorHex { get; set; } = string.Empty;
    public string FontFamilyName { get; set; } = "Segoe UI";
    public double ButtonCornerRadius { get; set; } = 8.0;
    public bool UseSystemAccent { get; set; }
    public string WindowBackdrop { get; set; } = "None";
    public int BackdropBlurStrength { get; set; } = 60;
    public string UiDensity { get; set; } = "Comfortable";
    public string TextSize { get; set; } = "Normal";
    public double BaseFontSize { get; set; } = 13.5;
    public double CardMaxWidth { get; set; } = 980.0;
    public double CardCornerRadius { get; set; } = 10.0;
    public double CardPadding { get; set; } = 14.0;
    public double SidebarWidth { get; set; } = 236.0;
    public double WindowOpacity { get; set; } = 1.0;
    public double CardOpacity { get; set; } = 1.0;
    public double CardTintStrength { get; set; } = 0.08;
    public bool EnableAnimations { get; set; } = true;
    public bool ShowSpeedGraphInInspector { get; set; } = true;
    public string ChartStyle { get; set; } = "SmoothWave";
    public bool LegalNoticeAccepted { get; set; }

    // Per-zone Gradient Color Studio (Window Background, Tab/Sidebar Rail, Title Bar, Cards)
    public bool EnableGradientStudio { get; set; }
    public string GradientPreset { get; set; } = "None";
    public double GradientAngle { get; set; } = 135.0;
    public string WindowGradientStartHex { get; set; } = string.Empty;
    public string WindowGradientEndHex { get; set; } = string.Empty;
    public string TabAreaGradientStartHex { get; set; } = string.Empty;
    public string TabAreaGradientEndHex { get; set; } = string.Empty;
    public string TitleBarGradientStartHex { get; set; } = string.Empty;
    public string TitleBarGradientEndHex { get; set; } = string.Empty;
    public string CardGradientStartHex { get; set; } = string.Empty;
    public string CardGradientEndHex { get; set; } = string.Empty;
    public bool EnableMiniWidget { get; set; } = true;
    public bool EnableDropZone { get; set; }
    public bool EnableClipboardMonitor { get; set; } = true;
    public bool PromptOnBrowserDownload { get; set; } = true;
    public int ExtensionInterceptMinSizeMb { get; set; } = 5;
    public string ExtensionIgnoredDomains { get; set; } = "localhost, 127.0.0.1";
    public string ExtensionMonitoredExtensions { get; set; } =
        ".zip, .rar, .7z, .tar, .gz, .iso, .exe, .msi, .mp4, .mkv, .webm, .mp3, .flac, .m4a, .pdf";
    public bool EnableToastNotifications { get; set; } = true;
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public bool AutoCheckForUpdates { get; set; } = true;
    public bool CompactSegmentView { get; set; }

    // Post-processing preferences
    public bool AutoExtractArchives { get; set; }
    public bool ScanWithWindowsDefender { get; set; }
    public string? AutoMoveCompletedDirectory { get; set; }
    public bool AutoConvertMedia { get; set; }
    public string AutoConvertVideoFormat { get; set; } = "mp4";
    public string AutoConvertAudioFormat { get; set; } = "mp3";
    public bool AutoConvertOverwriteOriginal { get; set; }
    public List<CustomPostProcessRule> CustomPostProcessRules { get; set; } = [];

    // Diagnostics & detailed activity logging
    public bool EnableDetailedActivityLog { get; set; }

    // Optional LAN Remote Web UI (disabled by default)
    public bool RemoteWebApiEnabled { get; set; }
    public string RemoteWebApiBindAddress { get; set; } = "0.0.0.0";
    public int RemoteWebApiPort { get; set; } = 17890;
    public string RemoteWebApiKey { get; set; } = string.Empty;

    // Group A: Engine reliability, slow-disk backpressure, host resolvers & per-site rules
    public int MaxWriteBufferRamMb { get; set; } = 128;
    public bool EnableResumeOverlapVerification { get; set; } = true;
    public bool EnableHostResolvers { get; set; } = true;
    public List<SiteRule> SiteRules { get; set; } = [];

    // Group B: HTTP sequential streaming preview & multi-mirror
    public bool EnableHttpSequentialPreview { get; set; } = true;

    // Group C: Opt-in TLS impersonation fallback, Debrid, Aria2 JSON-RPC, and MCP Server
    public bool EnableTlsImpersonationFallback { get; set; }
    public string CurlImpersonatePath { get; set; } = string.Empty;
    public string TlsImpersonationProfile { get; set; } = "chrome131";
    public bool EnableDebrid { get; set; }
    public string DebridProvider { get; set; } = "RealDebrid";
    public string DebridApiKey { get; set; } = string.Empty;
    public bool EnableAria2Rpc { get; set; }
    public bool EnableMcpServer { get; set; }
}
