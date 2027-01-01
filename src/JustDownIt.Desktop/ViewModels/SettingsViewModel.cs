using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustDownIt.Core.Abstractions;
using JustDownIt.Core.Engine;
using JustDownIt.Core.Media;
using JustDownIt.Core.Models;
using JustDownIt.Core.Protocols;
using JustDownIt.Core.Updates;
using JustDownIt.Desktop.Controls;
using JustDownIt.Desktop.Interop;
using JustDownIt.Desktop.Localization;
using JustDownIt.Desktop.Services;

namespace JustDownIt.Desktop.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly PortableSettings _settings;
    private readonly PortableSettingsStore _settingsStore;
    private readonly IBandwidthLimiter _bandwidthLimiter;
    private readonly ThemeManagerService _themeManager;
    private readonly IStartupRegistryService _startupRegistry;
    private readonly IClipboardMonitorService _clipboardMonitor;
    private readonly INativeMessagingInstaller? _nativeMessagingInstaller;
    private readonly IRemoteWebHostService? _remoteWebHost;
    private readonly ILocalizationService _localization;
    private readonly IWindowNavigator? _windowNavigator;
    private readonly IEcoPowerService? _ecoPowerService;
    private readonly IMediaToolUpdater? _mediaToolUpdater;
    private readonly IAppUpdater? _appUpdater;
    private readonly IDebridService? _debridService;
    private readonly ITlsImpersonationService? _tlsImpersonationService;
    private readonly DiskBackpressureController? _diskBackpressure;
    private readonly IDiagnosticsService? _diagnosticsService;
    private readonly IDownloadEngine? _downloadEngine;
    private AppUpdateInfo? _pendingUpdateInfo;
    private CancellationTokenSource? _mediaToolCts;
    private int _appUpdateRunningGate;
    private readonly List<double> _appUpdateSpeedBuffer = [];
    private readonly List<double> _mediaToolSpeedBuffer = [];
    private long _lastAppUpdateBytes;
    private long _lastAppUpdateTick;
    private AppTelemetrySampler? _telemetrySampler;
    private System.Windows.Threading.DispatcherTimer? _telemetryTimer;
    private SystemHardwareInfo? _hardwareInfo;
    private readonly List<double> _cpuAppBuffer = [];
    private readonly List<double> _cpuSysBuffer = [];
    private readonly List<double> _ramBuffer = [];
    private readonly List<double> _diskReadBuffer = [];
    private readonly List<double> _diskWriteBuffer = [];
    private readonly List<double> _netBuffer = [];
    private bool _isLoading;
    private bool _syncingPercent;
    private int _disposed;

    [ObservableProperty]
    private int _selectedTabIndex = 1;

    partial void OnSelectedTabIndexChanged(int value)
    {
        if (value == 6)
        {
            StartTelemetrySampling();
        }
        else
        {
            StopTelemetrySampling();
        }
    }

    [ObservableProperty]
    private string _defaultDownloadDirectory = string.Empty;

    [ObservableProperty]
    private bool _enablePerTypeDefaultFolders;

    [ObservableProperty]
    private string _defaultVideoFolder = string.Empty;

    [ObservableProperty]
    private string _defaultAudioFolder = string.Empty;

    [ObservableProperty]
    private string _defaultDocumentsFolder = string.Empty;

    [ObservableProperty]
    private string _defaultArchivesFolder = string.Empty;

    [ObservableProperty]
    private string _defaultProgramsFolder = string.Empty;

    [ObservableProperty]
    private string _defaultOtherFolder = string.Empty;

    [ObservableProperty]
    private int _defaultMaxConnections = 16;

    [ObservableProperty]
    private long _globalSpeedLimitKbps;

    [ObservableProperty]
    private int _readTimeoutSeconds = 20;

    [ObservableProperty]
    private bool _autoReconnectOnNetworkDrop = true;

    [ObservableProperty]
    private bool _lowImpactPerformanceMode;

    [ObservableProperty]
    private bool _enableTurboAutoScaling = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEcoMode))]
    [NotifyPropertyChangedFor(nameof(IsBalanceMode))]
    [NotifyPropertyChangedFor(nameof(IsTurboMode))]
    [NotifyPropertyChangedFor(nameof(IsHeavy24x7Mode))]
    [NotifyPropertyChangedFor(nameof(IsAutoMode))]
    [NotifyPropertyChangedFor(nameof(PerformanceModeDescription))]
    private DownloadPerformanceMode _selectedPerformanceMode = DownloadPerformanceMode.Auto;

    [ObservableProperty]
    private bool _preventSleepWhileDownloading = true;

    [ObservableProperty]
    private long _minimumFreeDiskSpaceMb = 512;

    public bool IsEcoMode => SelectedPerformanceMode == DownloadPerformanceMode.Eco;
    public bool IsBalanceMode => SelectedPerformanceMode == DownloadPerformanceMode.Balance;
    public bool IsTurboMode => SelectedPerformanceMode == DownloadPerformanceMode.Turbo;
    public bool IsHeavy24x7Mode => SelectedPerformanceMode == DownloadPerformanceMode.Heavy24x7;
    public bool IsAutoMode => SelectedPerformanceMode == DownloadPerformanceMode.Auto;

    public string PerformanceModeDescription => SelectedPerformanceMode switch
    {
        DownloadPerformanceMode.Eco => _localization.Get("Mode_Eco_Desc"),
        DownloadPerformanceMode.Balance => _localization.Get("Mode_Balance_Desc"),
        DownloadPerformanceMode.Turbo => _localization.Get("Mode_Turbo_Desc"),
        DownloadPerformanceMode.Heavy24x7 => _localization.Get("Mode_Heavy24x7_Desc"),
        DownloadPerformanceMode.Auto => _localization.Get("Mode_Auto_Desc"),
        _ => _localization.Get("Mode_Balance_Desc")
    };

    [RelayCommand]
    private void SelectPerformanceMode(string? modeName)
    {
        if (string.IsNullOrWhiteSpace(modeName) ||
            !Enum.TryParse<DownloadPerformanceMode>(modeName, ignoreCase: true, out var mode))
        {
            return;
        }

        SelectedPerformanceMode = mode;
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

    [ObservableProperty]
    private string _selectedLanguage = "system";

    [ObservableProperty]
    private string _selectedTheme = "Dark";

    [ObservableProperty]
    private string _selectedThemePreset = "Default";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActivePreviewChartStyle))]
    private string _selectedChartStyle = "SmoothWave";

    public SpeedChartStyle ActivePreviewChartStyle => SpeedChartStyleExtensions.Parse(SelectedChartStyle);

    public IReadOnlyList<double> SampleChartValues { get; } =
    [
        1.2, 2.4, 3.8, 3.1, 5.4, 7.2, 6.8, 8.9, 10.4, 9.2, 11.5, 13.8, 12.6, 14.1,
        13.2, 15.6, 16.2, 14.8, 12.9, 13.7, 15.1, 17.4, 16.9, 15.3, 14.0, 15.8, 16.5, 16.0
    ];

    partial void OnSelectedChartStyleChanged(string value) => PreviewAppearanceIfReady();

    [ObservableProperty]
    private string _selectedThemeCategoryFilter = "All";

    [ObservableProperty]
    private ThemePreviewSnapshot? _liveThemePreview;

    public ObservableCollection<ThemePresetDefinition> FilteredThemePresets { get; } = [];

    [ObservableProperty]
    private string _accentColorHex = "#2563EB";

    [ObservableProperty]
    private string _customSurfaceColorHex = string.Empty;

    [ObservableProperty]
    private string _customCardColorHex = string.Empty;

    [ObservableProperty]
    private string _customProgressColorHex = string.Empty;

    // Per-Zone Gradient Color Studio
    [ObservableProperty]
    private bool _enableGradientStudio;

    [ObservableProperty]
    private string _selectedGradientPreset = "None";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowGradientPreviewBrush))]
    [NotifyPropertyChangedFor(nameof(TabAreaGradientPreviewBrush))]
    [NotifyPropertyChangedFor(nameof(TitleBarGradientPreviewBrush))]
    [NotifyPropertyChangedFor(nameof(CardGradientPreviewBrush))]
    private double _gradientAngle = 135.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowGradientPreviewBrush))]
    private string _windowGradientStartHex = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowGradientPreviewBrush))]
    private string _windowGradientEndHex = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabAreaGradientPreviewBrush))]
    private string _tabAreaGradientStartHex = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabAreaGradientPreviewBrush))]
    private string _tabAreaGradientEndHex = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TitleBarGradientPreviewBrush))]
    private string _titleBarGradientStartHex = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TitleBarGradientPreviewBrush))]
    private string _titleBarGradientEndHex = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardGradientPreviewBrush))]
    private string _cardGradientStartHex = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardGradientPreviewBrush))]
    private string _cardGradientEndHex = string.Empty;

    public IReadOnlyList<GradientPresetDefinition> GradientPresets => GradientBrushBuilder.BuiltInPresets;

    public System.Windows.Media.Brush WindowGradientPreviewBrush =>
        (System.Windows.Media.Brush?)GradientBrushBuilder.CreateLinearBrush(WindowGradientStartHex, WindowGradientEndHex, GradientAngle)
        ?? System.Windows.Media.Brushes.Transparent;

    public System.Windows.Media.Brush TabAreaGradientPreviewBrush =>
        (System.Windows.Media.Brush?)GradientBrushBuilder.CreateLinearBrush(TabAreaGradientStartHex, TabAreaGradientEndHex, GradientAngle)
        ?? System.Windows.Media.Brushes.Transparent;

    public System.Windows.Media.Brush TitleBarGradientPreviewBrush =>
        (System.Windows.Media.Brush?)GradientBrushBuilder.CreateLinearBrush(TitleBarGradientStartHex, TitleBarGradientEndHex, GradientAngle)
        ?? System.Windows.Media.Brushes.Transparent;

    public System.Windows.Media.Brush CardGradientPreviewBrush =>
        (System.Windows.Media.Brush?)GradientBrushBuilder.CreateLinearBrush(CardGradientStartHex, CardGradientEndHex, GradientAngle)
        ?? System.Windows.Media.Brushes.Transparent;

    partial void OnEnableGradientStudioChanged(bool value)
    {
        if (_isLoading)
        {
            return;
        }

        if (value &&
            string.IsNullOrWhiteSpace(WindowGradientStartHex) &&
            string.IsNullOrWhiteSpace(TabAreaGradientStartHex) &&
            string.IsNullOrWhiteSpace(TitleBarGradientStartHex) &&
            string.IsNullOrWhiteSpace(CardGradientStartHex))
        {
            var isDark = ThemeManagerService.ResolveIsDark(SelectedTheme);
            ApplyGradientPreset(isDark ? "OceanDepth" : "DaylightSky");
            return;
        }

        PreviewAppearanceIfReady();
    }

    partial void OnGradientAngleChanged(double value) => PreviewAppearanceIfReady();
    partial void OnWindowGradientStartHexChanged(string value) => PreviewAppearanceIfReady();
    partial void OnWindowGradientEndHexChanged(string value) => PreviewAppearanceIfReady();
    partial void OnTabAreaGradientStartHexChanged(string value) => PreviewAppearanceIfReady();
    partial void OnTabAreaGradientEndHexChanged(string value) => PreviewAppearanceIfReady();
    partial void OnTitleBarGradientStartHexChanged(string value) => PreviewAppearanceIfReady();
    partial void OnTitleBarGradientEndHexChanged(string value) => PreviewAppearanceIfReady();
    partial void OnCardGradientStartHexChanged(string value) => PreviewAppearanceIfReady();
    partial void OnCardGradientEndHexChanged(string value) => PreviewAppearanceIfReady();

    [RelayCommand]
    private void ApplyGradientPreset(string? presetId)
    {
        var preset = GradientBrushBuilder.FindPreset(presetId);
        if (preset is null)
        {
            return;
        }

        _isLoading = true;
        try
        {
            EnableGradientStudio = true;
            SelectedGradientPreset = preset.Id;
            SelectedTheme = preset.RecommendedMode;
            GradientAngle = preset.Angle;
            WindowGradientStartHex = preset.WindowStartHex;
            WindowGradientEndHex = preset.WindowEndHex;
            TabAreaGradientStartHex = preset.TabStartHex;
            TabAreaGradientEndHex = preset.TabEndHex;
            TitleBarGradientStartHex = preset.TitleStartHex;
            TitleBarGradientEndHex = preset.TitleEndHex;
            CardGradientStartHex = preset.CardStartHex;
            CardGradientEndHex = preset.CardEndHex;
        }
        finally
        {
            _isLoading = false;
        }

        PreviewAppearanceIfReady();
        AppearanceStatusMessage = $"Gradient '{preset.DisplayName}' applied.";
    }

    [RelayCommand]
    private void SetGradientAnglePreset(string? angleText)
    {
        if (double.TryParse(angleText, NumberStyles.Float, CultureInfo.InvariantCulture, out var deg))
        {
            GradientAngle = Math.Round(Math.Clamp(deg, 0.0, 360.0), 0);
        }
    }

    [RelayCommand]
    private void SwapZoneGradient(string? zone)
    {
        if (string.IsNullOrWhiteSpace(zone))
        {
            return;
        }

        _isLoading = true;
        try
        {
            switch (zone.Trim().ToLowerInvariant())
            {
                case "window":
                    (WindowGradientStartHex, WindowGradientEndHex) = (WindowGradientEndHex, WindowGradientStartHex);
                    break;
                case "tab":
                    (TabAreaGradientStartHex, TabAreaGradientEndHex) = (TabAreaGradientEndHex, TabAreaGradientStartHex);
                    break;
                case "title":
                    (TitleBarGradientStartHex, TitleBarGradientEndHex) = (TitleBarGradientEndHex, TitleBarGradientStartHex);
                    break;
                case "card":
                    (CardGradientStartHex, CardGradientEndHex) = (CardGradientEndHex, CardGradientStartHex);
                    break;
            }

            SelectedGradientPreset = "Custom";
        }
        finally
        {
            _isLoading = false;
        }

        PreviewAppearanceIfReady();
    }

    [RelayCommand]
    private void ResetGradientStudio()
    {
        _isLoading = true;
        try
        {
            EnableGradientStudio = false;
            SelectedGradientPreset = "None";
            GradientAngle = 135.0;
            WindowGradientStartHex = string.Empty;
            WindowGradientEndHex = string.Empty;
            TabAreaGradientStartHex = string.Empty;
            TabAreaGradientEndHex = string.Empty;
            TitleBarGradientStartHex = string.Empty;
            TitleBarGradientEndHex = string.Empty;
            CardGradientStartHex = string.Empty;
            CardGradientEndHex = string.Empty;
        }
        finally
        {
            _isLoading = false;
        }

        PreviewAppearanceIfReady();
    }

    [ObservableProperty]
    private string _selectedFontFamily = "Segoe UI";

    [ObservableProperty]
    private double _buttonCornerRadius = 8.0;

    [ObservableProperty]
    private bool _useSystemAccent;

    [ObservableProperty]
    private string _selectedBackdrop = "None";

    [ObservableProperty]
    private int _backdropBlurStrength = 60;

    [ObservableProperty]
    private string _selectedDensity = "Comfortable";

    [ObservableProperty]
    private string _selectedTextSize = "Normal";

    [ObservableProperty]
    private double _baseFontSize = 13.5;

    [ObservableProperty]
    private double _cardMaxWidth = 980.0;

    [ObservableProperty]
    private double _cardCornerRadius = 10.0;

    [ObservableProperty]
    private double _cardPadding = 14.0;

    [ObservableProperty]
    private double _sidebarWidth = 236.0;

    [ObservableProperty]
    private double _windowOpacity = 1.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowOpacityPercent))]
    private int _windowTransparencyPercent;

    [ObservableProperty]
    private string _windowTransparencyInput = "0";

    [ObservableProperty]
    private double _cardOpacity = 1.0;

    [ObservableProperty]
    private int _cardTransparencyPercent;

    [ObservableProperty]
    private double _cardTintStrength = 0.08;

    [ObservableProperty]
    private string _appearanceStatusMessage = string.Empty;

    [ObservableProperty]
    private bool _enableAnimations = true;

    [ObservableProperty]
    private bool _showSpeedGraphInInspector = true;

    [ObservableProperty]
    private bool _enableMiniWidget = true;

    [ObservableProperty]
    private bool _enableDropZone;

    [ObservableProperty]
    private bool _enableClipboardMonitor = true;

    [ObservableProperty]
    private bool _promptOnBrowserDownload = true;

    [ObservableProperty]
    private bool _enableToastNotifications = true;

    [ObservableProperty]
    private bool _minimizeToTrayOnClose = true;

    [ObservableProperty]
    private bool _startWithWindows;

    [ObservableProperty]
    private bool _autoExtractArchives;

    [ObservableProperty]
    private bool _scanWithWindowsDefender;

    [ObservableProperty]
    private string _autoMoveCompletedDirectory = string.Empty;

    // Post-processing: Auto Convert (FFmpeg)
    [ObservableProperty]
    private bool _autoConvertMedia;

    [ObservableProperty]
    private string _autoConvertVideoFormat = "mp4";

    [ObservableProperty]
    private string _autoConvertAudioFormat = "mp3";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoConvertSaveAsCopy))]
    private bool _autoConvertOverwriteOriginal;

    public bool AutoConvertSaveAsCopy
    {
        get => !AutoConvertOverwriteOriginal;
        set
        {
            if (value == AutoConvertOverwriteOriginal)
            {
                AutoConvertOverwriteOriginal = !value;
            }
        }
    }

    public IReadOnlyList<string> AutoConvertVideoFormats { get; } = ["None", "mp4", "mkv", "webm", "mov", "avi"];
    public IReadOnlyList<string> AutoConvertAudioFormats { get; } = ["None", "mp3", "m4a", "flac", "wav", "opus", "ogg"];
    public IReadOnlyList<string> CustomPostConvertFormats { get; } = ["mp4", "mkv", "webm", "mov", "avi", "mp3", "m4a", "flac", "wav", "opus", "ogg"];
    public IReadOnlyList<PostProcessActionType> CustomPostActionTypes { get; } = Enum.GetValues<PostProcessActionType>();

    // Multi-rule Custom Post-Processing
    public ObservableCollection<CustomPostProcessRule> CustomPostProcessRules { get; } = [];

    [ObservableProperty]
    private CustomPostProcessRule? _selectedCustomPostRule;

    [ObservableProperty]
    private string _editPostRuleId = string.Empty;

    [ObservableProperty]
    private string _editPostRuleName = string.Empty;

    [ObservableProperty]
    private string _editPostRuleDomains = string.Empty;

    [ObservableProperty]
    private string _editPostRuleExtensions = ".mkv, .webm";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomPostConvert))]
    [NotifyPropertyChangedFor(nameof(IsCustomPostDirectory))]
    [NotifyPropertyChangedFor(nameof(IsCustomPostCommand))]
    private PostProcessActionType _editPostRuleAction = PostProcessActionType.ConvertMedia;

    [ObservableProperty]
    private string _editPostRuleTargetFormat = "mp4";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditPostRuleSaveAsCopy))]
    private bool _editPostRuleOverwriteOriginal;

    public bool EditPostRuleSaveAsCopy
    {
        get => !EditPostRuleOverwriteOriginal;
        set
        {
            if (value == EditPostRuleOverwriteOriginal)
            {
                EditPostRuleOverwriteOriginal = !value;
            }
        }
    }

    [ObservableProperty]
    private string _editPostRuleTargetDir = string.Empty;

    [ObservableProperty]
    private string _editPostRuleCommand = string.Empty;

    [ObservableProperty]
    private bool _editPostRuleEnabled = true;

    [ObservableProperty]
    private string _customPostRuleStatus = string.Empty;

    public bool IsCustomPostConvert => EditPostRuleAction == PostProcessActionType.ConvertMedia;
    public bool IsCustomPostDirectory => EditPostRuleAction is PostProcessActionType.MoveToDirectory or PostProcessActionType.ExtractArchive;
    public bool IsCustomPostCommand => EditPostRuleAction == PostProcessActionType.RunCommand;

    // Unified Detailed Activity Logging & Repair / Bug Report
    [ObservableProperty]
    private bool _enableDetailedActivityLog;

    [ObservableProperty]
    private string _activityLogPreview = string.Empty;

    [ObservableProperty]
    private string _diagnosticReportText = string.Empty;

    [ObservableProperty]
    private string _diagnosticsStatusMessage = string.Empty;

    [ObservableProperty]
    private string _bugReportDescription = string.Empty;

    [ObservableProperty]
    private bool _isRunningDiagnostics;

    [ObservableProperty]
    private string _browserExtensionId = string.Empty;

    [ObservableProperty]
    private string? _browserIntegrationStatus;

    [ObservableProperty]
    private int _extensionInterceptMinSizeMb = 5;

    [ObservableProperty]
    private string _extensionIgnoredDomains = "localhost, 127.0.0.1";

    [ObservableProperty]
    private string _extensionMonitoredExtensions =
        ".zip, .rar, .7z, .tar, .gz, .iso, .exe, .msi, .mp4, .mkv, .webm, .mp3, .flac, .m4a, .pdf";

    [ObservableProperty]
    private string _ytDlpStatusText = "-";

    [ObservableProperty]
    private string _ffmpegStatusText = "-";

    [ObservableProperty]
    private string? _ytDlpVersionBadge;

    [ObservableProperty]
    private string? _ffmpegVersionBadge;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(YtDlpButtonLabel))]
    private bool _isYtDlpInstalled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FfmpegButtonLabel))]
    private bool _isFfmpegInstalled;

    [ObservableProperty]
    private double _mediaToolDownloadProgress;

    [ObservableProperty]
    private bool _isMediaToolProgressIndeterminate;

    [ObservableProperty]
    private string _mediaToolSpeedDisplay = string.Empty;

    [ObservableProperty]
    private string _mediaToolPercentDisplay = string.Empty;

    [ObservableProperty]
    private string? _mediaToolsFeedback;

    [ObservableProperty]
    private bool _isUpdatingMediaTools;

    [ObservableProperty]
    private IReadOnlyList<double> _mediaToolSpeedSamples = Array.Empty<double>();

    public string YtDlpButtonLabel => IsYtDlpInstalled
        ? _localization.Get("Settings_MediaToolsUpdateYtDlp")
        : _localization.Get("Settings_MediaToolsDownloadYtDlp");

    public string FfmpegButtonLabel => IsFfmpegInstalled
        ? _localization.Get("Settings_MediaToolsUpdateFfmpeg")
        : _localization.Get("Settings_MediaToolsDownloadFfmpeg");

    [ObservableProperty]
    private bool _remoteWebApiEnabled;

    [ObservableProperty]
    private int _remoteWebApiPort = 17890;

    [ObservableProperty]
    private string _remoteWebApiKey = string.Empty;

    [ObservableProperty]
    private string? _remoteWebApiStatus;

    // Group A/B/C Advanced Engine & Ecosystem Settings
    [ObservableProperty]
    private int _maxWriteBufferRamMb = 128;

    [ObservableProperty]
    private bool _enableResumeOverlapVerification = true;

    [ObservableProperty]
    private bool _enableHostResolvers = true;

    [ObservableProperty]
    private bool _enableHttpSequentialPreview = true;

    [ObservableProperty]
    private bool _enableAria2Rpc;

    [ObservableProperty]
    private bool _enableMcpServer;

    [ObservableProperty]
    private bool _enableTlsImpersonationFallback;

    [ObservableProperty]
    private string _curlImpersonatePath = string.Empty;

    [ObservableProperty]
    private string _tlsImpersonationProfile = "chrome131";

    [ObservableProperty]
    private string _tlsImpersonationStatus = "Chưa phát hiện curl-impersonate";

    [ObservableProperty]
    private bool _enableDebrid;

    [ObservableProperty]
    private string _selectedDebridProvider = "RealDebrid";

    [ObservableProperty]
    private string _debridApiKey = string.Empty;

    [ObservableProperty]
    private string _debridStatusMessage = string.Empty;

    [ObservableProperty]
    private string _newSiteRuleDomain = string.Empty;

    [ObservableProperty]
    private int _newSiteRuleMaxConnections = 4;

    [ObservableProperty]
    private bool _newSiteRuleSequential;

    [ObservableProperty]
    private bool _newSiteRuleUseTls;

    public ObservableCollection<SiteRule> SiteRules { get; } = [];
    public IReadOnlyList<string> DebridProviders { get; } = DebridService.SupportedProviders;
    public IReadOnlyList<string> TlsProfiles { get; } = ["chrome131", "chrome116", "firefox117", "safari17_0"];

    [ObservableProperty]
    private bool _autoCheckForUpdates = true;

    [ObservableProperty]
    private string _currentAppVersion = "0.0.1";

    [ObservableProperty]
    private string _latestAppVersion = "—";

    [ObservableProperty]
    private string _updateRepositoryUrl = GitHubAppUpdater.DefaultRepositoryUrl;

    [ObservableProperty]
    private string _updateStatusMessage = string.Empty;

    [ObservableProperty]
    private string _updateReleaseNotes = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstallAppUpdate))]
    private bool _isUpdateAvailable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstallAppUpdate))]
    private bool _isCheckingOrUpdatingApp;

    [ObservableProperty]
    private double _updateDownloadProgressPercent;

    [ObservableProperty]
    private IReadOnlyList<double> _appUpdateSpeedSamples = Array.Empty<double>();

    [ObservableProperty]
    private string _appUpdateSpeedDisplay = string.Empty;

    public bool CanInstallAppUpdate => IsUpdateAvailable && !IsCheckingOrUpdatingApp;

    // 2x2 Task Manager Live Resource Telemetry (Diagnostics Tab 6 — zero overhead when inactive)
    [ObservableProperty]
    private string _hardwareSpecsSummary = string.Empty;

    [ObservableProperty]
    private string _telemetryProcessMeta = string.Empty;

    [ObservableProperty]
    private string _cpuAppText = "0.0%";

    [ObservableProperty]
    private string _cpuSystemText = "0.0%";

    [ObservableProperty]
    private string _ramAppText = "0 MB";

    [ObservableProperty]
    private string _ramSystemText = "0%";

    [ObservableProperty]
    private string _diskReadText = "0 B/s";

    [ObservableProperty]
    private string _diskWriteText = "0 B/s";

    [ObservableProperty]
    private string _networkSpeedText = "0 B/s";

    [ObservableProperty]
    private IReadOnlyList<double> _cpuAppHistory = Array.Empty<double>();

    [ObservableProperty]
    private IReadOnlyList<double> _cpuSystemHistory = Array.Empty<double>();

    [ObservableProperty]
    private IReadOnlyList<double> _ramHistory = Array.Empty<double>();

    [ObservableProperty]
    private IReadOnlyList<double> _diskReadHistory = Array.Empty<double>();

    [ObservableProperty]
    private IReadOnlyList<double> _diskWriteHistory = Array.Empty<double>();

    [ObservableProperty]
    private IReadOnlyList<double> _networkHistory = Array.Empty<double>();

    // Legal Documents Viewer (About Tab 7)
    [ObservableProperty]
    private string _selectedLegalDocumentKey = LegalDocumentsProvider.DisclaimerKey;

    [ObservableProperty]
    private string _selectedLegalDocumentTitle = "Disclaimer";

    [ObservableProperty]
    private string _selectedLegalDocumentContent = string.Empty;

    public SettingsViewModel(
        PortableSettings settings,
        PortableSettingsStore settingsStore,
        IBandwidthLimiter bandwidthLimiter,
        ThemeManagerService themeManager,
        IStartupRegistryService startupRegistry,
        IClipboardMonitorService clipboardMonitor,
        INativeMessagingInstaller? nativeMessagingInstaller = null,
        IRemoteWebHostService? remoteWebHost = null,
        ILocalizationService? localizationService = null,
        IWindowNavigator? windowNavigator = null,
        IEcoPowerService? ecoPowerService = null,
        IMediaToolUpdater? mediaToolUpdater = null,
        IAppUpdater? appUpdater = null,
        IDebridService? debridService = null,
        ITlsImpersonationService? tlsImpersonationService = null,
        DiskBackpressureController? diskBackpressure = null,
        IDiagnosticsService? diagnosticsService = null,
        IDownloadEngine? downloadEngine = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _bandwidthLimiter = bandwidthLimiter ?? throw new ArgumentNullException(nameof(bandwidthLimiter));
        _themeManager = themeManager ?? throw new ArgumentNullException(nameof(themeManager));
        _startupRegistry = startupRegistry ?? throw new ArgumentNullException(nameof(startupRegistry));
        _clipboardMonitor = clipboardMonitor ?? throw new ArgumentNullException(nameof(clipboardMonitor));
        _nativeMessagingInstaller = nativeMessagingInstaller;
        _remoteWebHost = remoteWebHost;
        _localization = localizationService ?? LocalizationManager.Instance;
        _windowNavigator = windowNavigator;
        _ecoPowerService = ecoPowerService;
        _mediaToolUpdater = mediaToolUpdater;
        _appUpdater = appUpdater;
        _debridService = debridService;
        _tlsImpersonationService = tlsImpersonationService;
        _diskBackpressure = diskBackpressure;
        _diagnosticsService = diagnosticsService;
        _downloadEngine = downloadEngine;
        _currentAppVersion = _appUpdater?.CurrentVersion ?? "0.0.1";
        _updateRepositoryUrl = _appUpdater?.RepositoryUrl ?? GitHubAppUpdater.DefaultRepositoryUrl;
        _updateStatusMessage = _localization.Get("Settings_UpdateReadyHint");

        LanguageOptions =
        [
            new("system", "Settings_Lang_System", _localization.Get("Settings_Lang_System")),
            new("en", "Settings_Lang_En", _localization.Get("Settings_Lang_En")),
            new("vi", "Settings_Lang_Vi", _localization.Get("Settings_Lang_Vi")),
            new("ru", "Settings_Lang_Ru", _localization.Get("Settings_Lang_Ru")),
            new("ja", "Settings_Lang_Ja", _localization.Get("Settings_Lang_Ja")),
            new("ko", "Settings_Lang_Ko", _localization.Get("Settings_Lang_Ko")),
            new("th", "Settings_Lang_Th", _localization.Get("Settings_Lang_Th")),
            new("de", "Settings_Lang_De", _localization.Get("Settings_Lang_De"))
        ];

        ThemeOptions =
        [
            new("System", "Settings_Theme_System", _localization.Get("Settings_Theme_System")),
            new("Dark", "Settings_Theme_Dark", _localization.Get("Settings_Theme_Dark")),
            new("Light", "Settings_Theme_Light", _localization.Get("Settings_Theme_Light"))
        ];

        BackdropOptions =
        [
            new("None", "Settings_Backdrop_None", _localization.Get("Settings_Backdrop_None")),
            new("Blur", "Settings_Backdrop_Blur", _localization.Get("Settings_Backdrop_Blur")),
            new("Acrylic", "Settings_Backdrop_Acrylic", _localization.Get("Settings_Backdrop_Acrylic")),
            new("Mica", "Settings_Backdrop_Mica", _localization.Get("Settings_Backdrop_Mica")),
            new("Tabbed", "Settings_Backdrop_Tabbed", _localization.Get("Settings_Backdrop_Tabbed"))
        ];

        DensityOptions =
        [
            new("Compact", "Settings_Density_Compact", _localization.Get("Settings_Density_Compact")),
            new("Comfortable", "Settings_Density_Comfortable", _localization.Get("Settings_Density_Comfortable")),
            new("Spacious", "Settings_Density_Spacious", _localization.Get("Settings_Density_Spacious"))
        ];

        TextSizeOptions =
        [
            new("Small", "Settings_TextSize_Small", _localization.Get("Settings_TextSize_Small")),
            new("Normal", "Settings_TextSize_Normal", _localization.Get("Settings_TextSize_Normal")),
            new("Large", "Settings_TextSize_Large", _localization.Get("Settings_TextSize_Large"))
        ];

        ChartStyleOptions =
        [
            new("SmoothWave", "ChartStyle_SmoothWave", _localization.Get("ChartStyle_SmoothWave")),
            new("TaskManager", "ChartStyle_TaskManager", _localization.Get("ChartStyle_TaskManager")),
            new("BarHistogram", "ChartStyle_BarHistogram", _localization.Get("ChartStyle_BarHistogram")),
            new("MinimalLine", "ChartStyle_MinimalLine", _localization.Get("ChartStyle_MinimalLine")),
            new("Oscilloscope", "ChartStyle_Oscilloscope", _localization.Get("ChartStyle_Oscilloscope"))
        ];

        _localization.LanguageChanged += OnLanguageChanged;
        SelectLegalDocument(LegalDocumentsProvider.DisclaimerKey);
        LoadFromSettings();
    }

    public int WindowOpacityPercent => 100 - WindowTransparencyPercent;
    public bool IsWindows11 => Win32WindowHelper.IsWindows11;
    public IReadOnlyList<string> AvailableThemes { get; } = ["System", "Dark", "Light"];
    public IReadOnlyList<AccentPreset> AccentPresets => ThemeManagerService.AccentPresets;
    public IReadOnlyList<ThemePresetDefinition> ThemePresets => ThemeManagerService.ThemePresets;
    public IReadOnlyList<string> AvailableFontFamilies => ThemeManagerService.AvailableFontFamilies;
    public ObservableCollection<LocalizedOptionItem> LanguageOptions { get; }
    public ObservableCollection<LocalizedOptionItem> ThemeOptions { get; }
    public ObservableCollection<LocalizedOptionItem> BackdropOptions { get; }
    public ObservableCollection<LocalizedOptionItem> DensityOptions { get; }
    public ObservableCollection<LocalizedOptionItem> TextSizeOptions { get; }
    public ObservableCollection<LocalizedOptionItem> ChartStyleOptions { get; }
    public ObservableCollection<DetectedBrowserInfo> DetectedBrowsers { get; } = [];

    [ObservableProperty]
    private string _extensionDirectoryPath = string.Empty;

    public event EventHandler<bool>? CloseRequested;

    public void LoadFromSettings()
    {
        _isLoading = true;
        _syncingPercent = true;
        try
        {
            var normalized = ThemeManagerService.NormalizeAppearance(_settings);
            DefaultDownloadDirectory = _settings.DefaultDownloadDirectory;
            EnablePerTypeDefaultFolders = _settings.EnablePerTypeDefaultFolders;
            DefaultVideoFolder = _settings.DefaultVideoFolder ?? string.Empty;
            DefaultAudioFolder = _settings.DefaultAudioFolder ?? string.Empty;
            DefaultDocumentsFolder = _settings.DefaultDocumentsFolder ?? string.Empty;
            DefaultArchivesFolder = _settings.DefaultArchivesFolder ?? string.Empty;
            DefaultProgramsFolder = _settings.DefaultProgramsFolder ?? string.Empty;
            DefaultOtherFolder = _settings.DefaultOtherFolder ?? string.Empty;
            DefaultMaxConnections = _settings.DefaultMaxConnections;
            GlobalSpeedLimitKbps = _settings.GlobalSpeedLimitBps / 1024L;
            ReadTimeoutSeconds = _settings.ReadTimeoutSeconds;
            AutoReconnectOnNetworkDrop = _settings.AutoReconnectOnNetworkDrop;
            LowImpactPerformanceMode = _settings.LowImpactPerformanceMode;
            EnableTurboAutoScaling = _settings.EnableTurboAutoScaling;
            SelectedPerformanceMode = _settings.PerformanceMode;
            PreventSleepWhileDownloading = _settings.PreventSleepWhileDownloading;
            MinimumFreeDiskSpaceMb = Math.Clamp(_settings.MinimumFreeDiskSpaceMb, 0, 102_400);

            SelectedLanguage = LocalizationManager.NormalizeCode(_settings.Language);
            SelectedTheme = normalized.Theme;
            SelectedThemePreset = normalized.ThemePreset;
            SelectedChartStyle = normalized.ChartStyle;
            AccentColorHex = normalized.AccentColorHex;
            CustomSurfaceColorHex = normalized.CustomSurfaceColorHex;
            CustomCardColorHex = normalized.CustomCardColorHex;
            CustomProgressColorHex = normalized.CustomProgressColorHex;
            EnableGradientStudio = normalized.EnableGradientStudio;
            SelectedGradientPreset = normalized.GradientPreset;
            GradientAngle = normalized.GradientAngle;
            WindowGradientStartHex = normalized.WindowGradientStartHex;
            WindowGradientEndHex = normalized.WindowGradientEndHex;
            TabAreaGradientStartHex = normalized.TabAreaGradientStartHex;
            TabAreaGradientEndHex = normalized.TabAreaGradientEndHex;
            TitleBarGradientStartHex = normalized.TitleBarGradientStartHex;
            TitleBarGradientEndHex = normalized.TitleBarGradientEndHex;
            CardGradientStartHex = normalized.CardGradientStartHex;
            CardGradientEndHex = normalized.CardGradientEndHex;
            SelectedFontFamily = normalized.FontFamilyName;
            ButtonCornerRadius = normalized.ButtonCornerRadius;
            UseSystemAccent = normalized.UseSystemAccent;
            SelectedBackdrop = normalized.WindowBackdrop;
            BackdropBlurStrength = normalized.BackdropBlurStrength;
            SelectedDensity = normalized.UiDensity;
            SelectedTextSize = normalized.TextSize;

            BaseFontSize = normalized.BaseFontSize;
            CardMaxWidth = normalized.CardMaxWidth;
            CardCornerRadius = normalized.CardCornerRadius;
            CardPadding = normalized.CardPadding;
            SidebarWidth = normalized.SidebarWidth;
            WindowOpacity = normalized.WindowOpacity;
            var winPct = Math.Clamp((int)Math.Round((1.0 - normalized.WindowOpacity) * 100.0), 0, 70);
            WindowTransparencyPercent = winPct;
            WindowTransparencyInput = winPct.ToString(CultureInfo.InvariantCulture);
            CardOpacity = normalized.CardOpacity;
            CardTransparencyPercent = Math.Clamp((int)Math.Round((1.0 - normalized.CardOpacity) * 100.0), 0, 60);
            CardTintStrength = normalized.CardTintStrength;

            EnableAnimations = _settings.EnableAnimations;
            ShowSpeedGraphInInspector = _settings.ShowSpeedGraphInInspector;
            EnableMiniWidget = _settings.EnableMiniWidget;
            EnableDropZone = _settings.EnableDropZone;
            EnableClipboardMonitor = _settings.EnableClipboardMonitor;
            PromptOnBrowserDownload = _settings.PromptOnBrowserDownload;
            ExtensionInterceptMinSizeMb = Math.Clamp(_settings.ExtensionInterceptMinSizeMb, 0, 1024);
            ExtensionIgnoredDomains = _settings.ExtensionIgnoredDomains ?? string.Empty;
            ExtensionMonitoredExtensions = _settings.ExtensionMonitoredExtensions ?? string.Empty;
            EnableToastNotifications = _settings.EnableToastNotifications;
            MinimizeToTrayOnClose = _settings.MinimizeToTrayOnClose;
            StartWithWindows = _settings.StartWithWindows;
            AutoCheckForUpdates = _settings.AutoCheckForUpdates;
            AutoExtractArchives = _settings.AutoExtractArchives;
            ScanWithWindowsDefender = _settings.ScanWithWindowsDefender;
            AutoMoveCompletedDirectory = _settings.AutoMoveCompletedDirectory ?? string.Empty;
            AutoConvertMedia = _settings.AutoConvertMedia;
            AutoConvertVideoFormat = string.IsNullOrWhiteSpace(_settings.AutoConvertVideoFormat)
                ? "mp4"
                : _settings.AutoConvertVideoFormat;
            AutoConvertAudioFormat = string.IsNullOrWhiteSpace(_settings.AutoConvertAudioFormat)
                ? "mp3"
                : _settings.AutoConvertAudioFormat;
            AutoConvertOverwriteOriginal = _settings.AutoConvertOverwriteOriginal;
            CustomPostProcessRules.Clear();
            foreach (var r in _settings.CustomPostProcessRules)
            {
                CustomPostProcessRules.Add(new CustomPostProcessRule
                {
                    Id = r.Id,
                    Name = r.Name,
                    IsEnabled = r.IsEnabled,
                    DomainPattern = r.DomainPattern,
                    SourceExtensions = r.SourceExtensions,
                    ActionType = r.ActionType,
                    TargetFormat = r.TargetFormat,
                    OverwriteOriginal = r.OverwriteOriginal,
                    TargetDirectory = r.TargetDirectory,
                    CommandTemplate = r.CommandTemplate
                });
            }

            EnableDetailedActivityLog = _settings.EnableDetailedActivityLog;
            RefreshActivityLogPreview();
            RemoteWebApiEnabled = _settings.RemoteWebApiEnabled;
            RemoteWebApiPort = _settings.RemoteWebApiPort;
            RemoteWebApiKey = string.IsNullOrWhiteSpace(_settings.RemoteWebApiKey)
                ? (_remoteWebHost?.GenerateApiKey() ?? string.Empty)
                : _settings.RemoteWebApiKey;
            RemoteWebApiStatus = _remoteWebHost?.IsRunning == true
                ? $"Running on {_remoteWebHost.ListeningUrl}"
                : "Stopped (Disabled by default)";

            MaxWriteBufferRamMb = Math.Clamp(_settings.MaxWriteBufferRamMb, 16, 1024);
            EnableResumeOverlapVerification = _settings.EnableResumeOverlapVerification;
            EnableHostResolvers = _settings.EnableHostResolvers;
            EnableHttpSequentialPreview = _settings.EnableHttpSequentialPreview;
            EnableAria2Rpc = _settings.EnableAria2Rpc;
            EnableMcpServer = _settings.EnableMcpServer;
            EnableTlsImpersonationFallback = _settings.EnableTlsImpersonationFallback;
            CurlImpersonatePath = _settings.CurlImpersonatePath ?? string.Empty;
            TlsImpersonationProfile = string.IsNullOrWhiteSpace(_settings.TlsImpersonationProfile)
                ? "chrome131"
                : _settings.TlsImpersonationProfile;
            var detectedCurl = _tlsImpersonationService?.ResolveExecutablePath();
            TlsImpersonationStatus = !string.IsNullOrWhiteSpace(detectedCurl)
                ? $"Sẵn sàng: {detectedCurl}"
                : "Chưa tìm thấy curl-impersonate.exe (đặt trong tools/curl-impersonate/ hoặc chọn đường dẫn)";

            EnableDebrid = _settings.EnableDebrid;
            SelectedDebridProvider = string.IsNullOrWhiteSpace(_settings.DebridProvider)
                ? "RealDebrid"
                : _settings.DebridProvider;
            DebridApiKey = _settings.DebridApiKey ?? string.Empty;
            DebridStatusMessage = string.Empty;

            SiteRules.Clear();
            foreach (var r in _settings.SiteRules)
            {
                SiteRules.Add(r);
            }
            if (string.IsNullOrWhiteSpace(BrowserExtensionId))
            {
                BrowserExtensionId = NativeMessagingInstaller.DefaultDeterministicExtensionId;
            }

            AppearanceStatusMessage = string.IsNullOrWhiteSpace(_themeManager.LastEffectiveMaterial)
                ? string.Empty
                : _localization.Format("Settings_LiveAppliedStatus", _themeManager.LastEffectiveMaterial);

            RefreshFilteredThemePresets();
        }
        finally
        {
            _syncingPercent = false;
            _isLoading = false;
        }

        UpdateLiveThemePreview();
    }

    partial void OnSelectedLanguageChanged(string value)
    {
        if (!_isLoading)
        {
            _localization.SetLanguage(value);
        }
    }

    partial void OnSelectedThemeChanged(string value) => PreviewAppearanceIfReady();

    partial void OnSelectedThemePresetChanged(string value)
    {
        if (!_isLoading && !string.IsNullOrWhiteSpace(value))
        {
            ApplyThemePreset(value);
        }
    }

    partial void OnSelectedThemeCategoryFilterChanged(string value) => RefreshFilteredThemePresets();

    partial void OnCustomSurfaceColorHexChanged(string value) => UpdateLiveThemePreview();
    partial void OnCustomCardColorHexChanged(string value) => UpdateLiveThemePreview();
    partial void OnCustomProgressColorHexChanged(string value) => UpdateLiveThemePreview();
    partial void OnAccentColorHexChanged(string value) => UpdateLiveThemePreview();

    [RelayCommand]
    private void SetThemeCategoryFilter(string? category)
    {
        SelectedThemeCategoryFilter = string.IsNullOrWhiteSpace(category) ? "All" : category.Trim();
    }

    private void RefreshFilteredThemePresets()
    {
        var prevSelected = SelectedThemePreset;
        FilteredThemePresets.Clear();
        foreach (var preset in ThemePresets)
        {
            if (string.Equals(SelectedThemeCategoryFilter, "All", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(preset.Category, SelectedThemeCategoryFilter, StringComparison.OrdinalIgnoreCase))
            {
                FilteredThemePresets.Add(preset);
            }
        }

        if (!string.IsNullOrWhiteSpace(prevSelected) &&
            !FilteredThemePresets.Any(p => string.Equals(p.Id, prevSelected, StringComparison.OrdinalIgnoreCase)))
        {
            var current = AppearancePaletteBuilder.ResolvePreset(prevSelected);
            FilteredThemePresets.Insert(0, current);
        }
    }
    partial void OnSelectedFontFamilyChanged(string value) => PreviewAppearanceIfReady();
    partial void OnButtonCornerRadiusChanged(double value) => PreviewAppearanceIfReady();
    partial void OnUseSystemAccentChanged(bool value) => PreviewAppearanceIfReady();
    partial void OnSelectedBackdropChanged(string value) => PreviewAppearanceIfReady();
    partial void OnBackdropBlurStrengthChanged(int value)
    {
        if (_syncingPercent)
        {
            return;
        }

        var clamped = Math.Clamp(value, 0, 100);
        if (clamped != value)
        {
            _syncingPercent = true;
            BackdropBlurStrength = clamped;
            _syncingPercent = false;
        }

        if (!_isLoading && clamped > 0)
        {
            if (string.Equals(SelectedBackdrop, "None", StringComparison.OrdinalIgnoreCase))
            {
                SelectedBackdrop = "Acrylic";
            }

            if (WindowTransparencyPercent == 0)
            {
                WindowTransparencyPercent = 20;
            }
        }

        PreviewAppearanceIfReady();
    }

    partial void OnSelectedDensityChanged(string value) => PreviewAppearanceIfReady();
    partial void OnSelectedTextSizeChanged(string value) => PreviewAppearanceIfReady();
    partial void OnBaseFontSizeChanged(double value) => PreviewAppearanceIfReady();
    partial void OnCardMaxWidthChanged(double value) => PreviewAppearanceIfReady();
    partial void OnCardCornerRadiusChanged(double value) => PreviewAppearanceIfReady();
    partial void OnCardPaddingChanged(double value) => PreviewAppearanceIfReady();
    partial void OnSidebarWidthChanged(double value) => PreviewAppearanceIfReady();
    partial void OnCardTintStrengthChanged(double value) => PreviewAppearanceIfReady();

    partial void OnWindowOpacityChanged(double value)
    {
        if (!_syncingPercent)
        {
            _syncingPercent = true;
            var pct = Math.Clamp((int)Math.Round((1.0 - value) * 100.0), 0, 70);
            WindowTransparencyPercent = pct;
            WindowTransparencyInput = pct.ToString(CultureInfo.InvariantCulture);
            _syncingPercent = false;
        }

        PreviewAppearanceIfReady();
    }

    partial void OnWindowTransparencyPercentChanged(int value)
    {
        if (_syncingPercent)
        {
            return;
        }

        _syncingPercent = true;
        var clamped = Math.Clamp(value, 0, 70);
        if (clamped != value)
        {
            WindowTransparencyPercent = clamped;
        }

        WindowTransparencyInput = clamped.ToString(CultureInfo.InvariantCulture);
        WindowOpacity = Math.Round(1.0 - (clamped / 100.0), 2);
        _syncingPercent = false;
        PreviewAppearanceIfReady();
    }

    partial void OnCardOpacityChanged(double value)
    {
        if (!_syncingPercent)
        {
            _syncingPercent = true;
            CardTransparencyPercent = Math.Clamp((int)Math.Round((1.0 - value) * 100.0), 0, 60);
            _syncingPercent = false;
        }

        PreviewAppearanceIfReady();
    }

    partial void OnCardTransparencyPercentChanged(int value)
    {
        if (_syncingPercent)
        {
            return;
        }

        _syncingPercent = true;
        var clamped = Math.Clamp(value, 0, 60);
        if (clamped != value)
        {
            CardTransparencyPercent = clamped;
        }

        CardOpacity = Math.Round(1.0 - (clamped / 100.0), 2);
        _syncingPercent = false;
        PreviewAppearanceIfReady();
    }

    private void PreviewAppearanceIfReady()
    {
        if (_isLoading)
        {
            return;
        }

        var previewSettings = new PortableSettings
        {
            Language = SelectedLanguage,
            Theme = SelectedTheme,
            ThemePreset = SelectedThemePreset,
            ChartStyle = SelectedChartStyle,
            AccentColorHex = string.IsNullOrWhiteSpace(AccentColorHex) ? "#2563EB" : AccentColorHex.Trim(),
            CustomSurfaceColorHex = CustomSurfaceColorHex?.Trim() ?? string.Empty,
            CustomCardColorHex = CustomCardColorHex?.Trim() ?? string.Empty,
            CustomProgressColorHex = CustomProgressColorHex?.Trim() ?? string.Empty,
            EnableGradientStudio = EnableGradientStudio,
            GradientPreset = SelectedGradientPreset,
            GradientAngle = GradientAngle,
            WindowGradientStartHex = WindowGradientStartHex?.Trim() ?? string.Empty,
            WindowGradientEndHex = WindowGradientEndHex?.Trim() ?? string.Empty,
            TabAreaGradientStartHex = TabAreaGradientStartHex?.Trim() ?? string.Empty,
            TabAreaGradientEndHex = TabAreaGradientEndHex?.Trim() ?? string.Empty,
            TitleBarGradientStartHex = TitleBarGradientStartHex?.Trim() ?? string.Empty,
            TitleBarGradientEndHex = TitleBarGradientEndHex?.Trim() ?? string.Empty,
            CardGradientStartHex = CardGradientStartHex?.Trim() ?? string.Empty,
            CardGradientEndHex = CardGradientEndHex?.Trim() ?? string.Empty,
            FontFamilyName = SelectedFontFamily,
            ButtonCornerRadius = ButtonCornerRadius,
            UseSystemAccent = UseSystemAccent,
            WindowBackdrop = SelectedBackdrop,
            BackdropBlurStrength = BackdropBlurStrength,
            UiDensity = SelectedDensity,
            TextSize = SelectedTextSize,
            BaseFontSize = BaseFontSize,
            CardMaxWidth = CardMaxWidth,
            CardCornerRadius = CardCornerRadius,
            CardPadding = CardPadding,
            SidebarWidth = SidebarWidth,
            WindowOpacity = WindowOpacity,
            CardOpacity = CardOpacity,
            CardTintStrength = CardTintStrength,
            EnableAnimations = EnableAnimations,
            ShowSpeedGraphInInspector = ShowSpeedGraphInInspector
        };

        _themeManager.ApplyAppearance(previewSettings);
        UpdateLiveThemePreview();
        AppearanceStatusMessage = _localization.Format("Settings_LiveAppliedStatus", _themeManager.LastEffectiveMaterial);
    }

    private void UpdateLiveThemePreview()
    {
        var isDark = ThemeManagerService.ResolveIsDark(SelectedTheme);
        var preset = AppearancePaletteBuilder.ResolvePreset(SelectedThemePreset);
        var palette = AppearancePaletteBuilder.Build(
            isDark: isDark,
            accentHex: string.IsNullOrWhiteSpace(AccentColorHex) ? preset.AccentHex : AccentColorHex.Trim(),
            windowOpacity: 1.0,
            backdropType: SelectedBackdrop,
            cardOpacity: 1.0,
            cardTintStrength: CardTintStrength,
            useSystemAccent: UseSystemAccent,
            backdropBlurStrength: BackdropBlurStrength,
            themePreset: preset.Id,
            customSurfaceHex: CustomSurfaceColorHex?.Trim(),
            customCardHex: CustomCardColorHex?.Trim(),
            customProgressHex: CustomProgressColorHex?.Trim());

        System.Windows.Media.Brush? winGrad = null;
        System.Windows.Media.Brush? tabGrad = null;
        System.Windows.Media.Brush? titleGrad = null;
        System.Windows.Media.Brush? cardGrad = null;
        System.Windows.Media.Color? titleTextOverride = null;
        if (EnableGradientStudio)
        {
            winGrad = GradientBrushBuilder.CreateLinearBrush(WindowGradientStartHex, WindowGradientEndHex, GradientAngle);
            tabGrad = GradientBrushBuilder.CreateLinearBrush(TabAreaGradientStartHex, TabAreaGradientEndHex, GradientAngle);
            titleGrad = GradientBrushBuilder.CreateLinearBrush(TitleBarGradientStartHex, TitleBarGradientEndHex, GradientAngle);
            cardGrad = GradientBrushBuilder.CreateLinearBrush(CardGradientStartHex, CardGradientEndHex, GradientAngle);
            if (titleGrad is not null)
            {
                var avgTitle = GradientBrushBuilder.ComputeBlendMidpointColor(
                    TitleBarGradientStartHex,
                    TitleBarGradientEndHex,
                    palette.EffectiveTitleBarStart);
                titleTextOverride = ThemeManagerService.GetContrastForegroundColor(avgTitle);
            }
        }

        LiveThemePreview = new ThemePreviewSnapshot(
            DisplayName: preset.DisplayName,
            Description: preset.Description,
            ChromeBadgeLabel: preset.ChromeBadgeLabel,
            ModeLabel: isDark ? "Tối / Dark" : "Sáng / Light",
            FontFamilyName: string.IsNullOrWhiteSpace(SelectedFontFamily) ? preset.RecommendedFont : SelectedFontFamily,
            CardCornerRadius: CardCornerRadius,
            ButtonCornerRadius: ButtonCornerRadius,
            IsDark: isDark,
            Palette: palette,
            WindowBgOverride: winGrad,
            TabAreaBgOverride: tabGrad,
            TitleBarBgOverride: titleGrad,
            CardBgOverride: cardGrad,
            TitleBarTextOverride: titleTextOverride);
    }

    public void RevertPreview()
    {
        _localization.SetLanguage(_settings.Language);
        _themeManager.ApplyAppearance(_settings);
    }

    [RelayCommand]
    private void ApplyThemePreset(string? presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId))
        {
            return;
        }

        var preset = AppearancePaletteBuilder.ResolvePreset(presetId);
        _isLoading = true;
        _syncingPercent = true;
        try
        {
            SelectedThemePreset = preset.Id;
            SelectedTheme = preset.RecommendedMode;
            UseSystemAccent = false;
            AccentColorHex = preset.AccentHex;
            SelectedFontFamily = preset.RecommendedFont;
            CustomSurfaceColorHex = string.Empty;
            CustomCardColorHex = string.Empty;
            CustomProgressColorHex = string.Empty;
            EnableGradientStudio = false;
            SelectedGradientPreset = "None";
            GradientAngle = 135.0;
            WindowGradientStartHex = string.Empty;
            WindowGradientEndHex = string.Empty;
            TabAreaGradientStartHex = string.Empty;
            TabAreaGradientEndHex = string.Empty;
            TitleBarGradientStartHex = string.Empty;
            TitleBarGradientEndHex = string.Empty;
            CardGradientStartHex = string.Empty;
            CardGradientEndHex = string.Empty;
            CardCornerRadius = preset.CardCornerRadius;
            ButtonCornerRadius = preset.ButtonCornerRadius;
            if (preset.ChromeStyle == OsChromeStyle.AppleLiquidGlass)
            {
                SelectedBackdrop = "Acrylic";
                BackdropBlurStrength = 75;
                WindowTransparencyPercent = 22;
                WindowTransparencyInput = "22";
                WindowOpacity = 0.78;
                CardTransparencyPercent = 24;
                CardOpacity = 0.76;
                CardTintStrength = 0.10;
            }
            else if (string.Equals(preset.RecommendedBackdrop, "Acrylic", StringComparison.OrdinalIgnoreCase))
            {
                SelectedBackdrop = "Acrylic";
                if (WindowTransparencyPercent == 0)
                {
                    WindowTransparencyPercent = 18;
                    WindowTransparencyInput = "18";
                    WindowOpacity = 0.82;
                }
            }
            else
            {
                SelectedBackdrop = "None";
                WindowTransparencyPercent = 0;
                WindowTransparencyInput = "0";
                WindowOpacity = 1.0;
                CardTransparencyPercent = 0;
                CardOpacity = 1.0;
            }
        }
        finally
        {
            _syncingPercent = false;
            _isLoading = false;
        }

        PreviewAppearanceIfReady();
        AppearanceStatusMessage = $"Theme '{preset.DisplayName}' applied.";
    }

    [RelayCommand]
    private void ClearCustomColors()
    {
        CustomSurfaceColorHex = string.Empty;
        CustomCardColorHex = string.Empty;
        CustomProgressColorHex = string.Empty;
        EnableGradientStudio = false;
        SelectedGradientPreset = "None";
        WindowGradientStartHex = string.Empty;
        WindowGradientEndHex = string.Empty;
        TabAreaGradientStartHex = string.Empty;
        TabAreaGradientEndHex = string.Empty;
        TitleBarGradientStartHex = string.Empty;
        TitleBarGradientEndHex = string.Empty;
        CardGradientStartHex = string.Empty;
        CardGradientEndHex = string.Empty;
        PreviewAppearanceIfReady();
        AppearanceStatusMessage = "Cleared custom surface/card/progress/gradient color overrides.";
    }

    private static readonly System.Text.Json.JsonSerializerOptions IndentedThemeJsonOptions = new() { WriteIndented = true };

    [RelayCommand]
    private void ExportThemeJson()
    {
        try
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Export JustDownIt Theme",
                Filter = "JustDownIt Theme (*.json)|*.json",
                FileName = $"justdownit-theme-{SelectedThemePreset.ToLowerInvariant()}.json"
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            var payload = new
            {
                Theme = SelectedTheme,
                ThemePreset = SelectedThemePreset,
                AccentColorHex,
                CustomSurfaceColorHex,
                CustomCardColorHex,
                CustomProgressColorHex,
                EnableGradientStudio,
                GradientPreset = SelectedGradientPreset,
                GradientAngle,
                WindowGradientStartHex,
                WindowGradientEndHex,
                TabAreaGradientStartHex,
                TabAreaGradientEndHex,
                TitleBarGradientStartHex,
                TitleBarGradientEndHex,
                CardGradientStartHex,
                CardGradientEndHex,
                FontFamilyName = SelectedFontFamily,
                BaseFontSize,
                CardCornerRadius,
                ButtonCornerRadius,
                CardPadding,
                WindowBackdrop = SelectedBackdrop,
                BackdropBlurStrength,
                WindowOpacity,
                CardOpacity,
                CardTintStrength,
                UiDensity = SelectedDensity
            };
            var json = System.Text.Json.JsonSerializer.Serialize(payload, IndentedThemeJsonOptions);
            System.IO.File.WriteAllText(dialog.FileName, json);
            AppearanceStatusMessage = $"Exported theme to {System.IO.Path.GetFileName(dialog.FileName)}.";
        }
        catch (Exception ex)
        {
            AppearanceStatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void ImportThemeJson()
    {
        try
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Import Theme (JustDownIt JSON / Base16 YAML / pywal colors.json)",
                Filter = "All Supported Themes (*.json;*.yaml;*.yml)|*.json;*.yaml;*.yml|JustDownIt / pywal JSON (*.json)|*.json|Base16 YAML (*.yaml;*.yml)|*.yaml;*.yml"
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            var content = System.IO.File.ReadAllText(dialog.FileName);
            var imported = ExternalThemeImporter.ParseFileContent(dialog.FileName, content);
            _isLoading = true;
            _syncingPercent = true;
            try
            {
                SelectedTheme = imported.ThemeMode;
                if (!string.IsNullOrWhiteSpace(imported.ThemePreset)) SelectedThemePreset = imported.ThemePreset;
                if (!string.IsNullOrWhiteSpace(imported.AccentColorHex)) AccentColorHex = imported.AccentColorHex;
                CustomSurfaceColorHex = imported.CustomSurfaceColorHex ?? string.Empty;
                CustomCardColorHex = imported.CustomCardColorHex ?? string.Empty;
                CustomProgressColorHex = imported.CustomProgressColorHex ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(imported.FontFamilyName)) SelectedFontFamily = imported.FontFamilyName;
                if (imported.BaseFontSize is { } d1) BaseFontSize = d1;
                if (imported.CardCornerRadius is { } d2) CardCornerRadius = d2;
                if (imported.ButtonCornerRadius is { } d3) ButtonCornerRadius = d3;
                if (imported.CardPadding is { } d4) CardPadding = d4;
                if (!string.IsNullOrWhiteSpace(imported.WindowBackdrop)) SelectedBackdrop = imported.WindowBackdrop;
                if (imported.BackdropBlurStrength is { } i1) BackdropBlurStrength = i1;
                if (imported.WindowOpacity is { } d5)
                {
                    WindowOpacity = d5;
                    var pct = Math.Clamp((int)Math.Round((1.0 - d5) * 100.0), 0, 70);
                    WindowTransparencyPercent = pct;
                    WindowTransparencyInput = pct.ToString(CultureInfo.InvariantCulture);
                }

                if (imported.CardOpacity is { } d6)
                {
                    CardOpacity = d6;
                    CardTransparencyPercent = Math.Clamp((int)Math.Round((1.0 - d6) * 100.0), 0, 60);
                }

                if (imported.CardTintStrength is { } d7) CardTintStrength = d7;
                if (!string.IsNullOrWhiteSpace(imported.UiDensity)) SelectedDensity = imported.UiDensity;
                UseSystemAccent = false;
            }
            finally
            {
                _syncingPercent = false;
                _isLoading = false;
            }

            PreviewAppearanceIfReady();
            AppearanceStatusMessage = $"Imported theme '{imported.Name}' from {System.IO.Path.GetFileName(dialog.FileName)}.";
        }
        catch (Exception ex)
        {
            AppearanceStatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void SelectAccentPreset(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return;
        }

        UseSystemAccent = false;
        AccentColorHex = hex;
        PreviewAppearanceIfReady();
        AppearanceStatusMessage = _localization.Format("Settings_AccentApplied", AccentColorHex);
    }

    [RelayCommand]
    private void ApplyCustomAccent()
    {
        UseSystemAccent = false;
        PreviewAppearanceIfReady();
        AppearanceStatusMessage = _localization.Format("Settings_AccentApplied", AccentColorHex);
    }

    [RelayCommand]
    private void SetBackdropBlurPreset(string? percentText)
    {
        if (int.TryParse(percentText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pct))
        {
            BackdropBlurStrength = Math.Clamp(pct, 0, 100);
        }
    }

    [RelayCommand]
    private void SetWindowTransparencyPreset(string? percentText)
    {
        if (int.TryParse(percentText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pct))
        {
            WindowTransparencyPercent = Math.Clamp(pct, 0, 70);
        }
    }

    [RelayCommand]
    private void ApplyWindowTransparencyInput()
    {
        if (int.TryParse(WindowTransparencyInput?.Trim().TrimEnd('%'), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pct))
        {
            WindowTransparencyPercent = Math.Clamp(pct, 0, 70);
        }
        else
        {
            AppearanceStatusMessage = _localization.Get("Settings_InvalidTransparencyInput");
        }
    }

    [RelayCommand]
    private void ResetAppearanceDefaults()
    {
        _syncingPercent = true;
        try
        {
            SelectedLanguage = "system";
            SelectedTheme = "Dark";
            SelectedThemePreset = "Default";
            SelectedChartStyle = "SmoothWave";
            AccentColorHex = "#2563EB";
            CustomSurfaceColorHex = string.Empty;
            CustomCardColorHex = string.Empty;
            CustomProgressColorHex = string.Empty;
            EnableGradientStudio = false;
            SelectedGradientPreset = "None";
            GradientAngle = 135.0;
            WindowGradientStartHex = string.Empty;
            WindowGradientEndHex = string.Empty;
            TabAreaGradientStartHex = string.Empty;
            TabAreaGradientEndHex = string.Empty;
            TitleBarGradientStartHex = string.Empty;
            TitleBarGradientEndHex = string.Empty;
            CardGradientStartHex = string.Empty;
            CardGradientEndHex = string.Empty;
            SelectedFontFamily = "Segoe UI";
            ButtonCornerRadius = 8.0;
            UseSystemAccent = false;
            SelectedBackdrop = "None";
            BackdropBlurStrength = 60;
            SelectedDensity = "Comfortable";
            SelectedTextSize = "Normal";
            BaseFontSize = 13.5;
            CardMaxWidth = 980.0;
            CardCornerRadius = 10.0;
            CardPadding = 14.0;
            SidebarWidth = 236.0;
            WindowOpacity = 1.0;
            WindowTransparencyPercent = 0;
            WindowTransparencyInput = "0";
            CardOpacity = 1.0;
            CardTransparencyPercent = 0;
            CardTintStrength = 0.08;
            EnableAnimations = true;
            ShowSpeedGraphInInspector = true;
        }
        finally
        {
            _syncingPercent = false;
        }

        PreviewAppearanceIfReady();
        AppearanceStatusMessage = _localization.Get("Settings_ResetApplied");
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var previousStartup = _settings.StartWithWindows;

        _settings.DefaultDownloadDirectory = string.IsNullOrWhiteSpace(DefaultDownloadDirectory)
            ? _settings.DefaultDownloadDirectory
            : DefaultDownloadDirectory.Trim();
        _settings.EnablePerTypeDefaultFolders = EnablePerTypeDefaultFolders;
        _settings.DefaultVideoFolder = DefaultVideoFolder?.Trim() ?? string.Empty;
        _settings.DefaultAudioFolder = DefaultAudioFolder?.Trim() ?? string.Empty;
        _settings.DefaultDocumentsFolder = DefaultDocumentsFolder?.Trim() ?? string.Empty;
        _settings.DefaultArchivesFolder = DefaultArchivesFolder?.Trim() ?? string.Empty;
        _settings.DefaultProgramsFolder = DefaultProgramsFolder?.Trim() ?? string.Empty;
        _settings.DefaultOtherFolder = DefaultOtherFolder?.Trim() ?? string.Empty;
        _settings.DefaultMaxConnections = Math.Clamp(DefaultMaxConnections, 1, 48);
        _settings.GlobalSpeedLimitBps = Math.Max(0, GlobalSpeedLimitKbps) * 1024L;
        _settings.ReadTimeoutSeconds = Math.Clamp(ReadTimeoutSeconds, 5, 120);
        _settings.AutoReconnectOnNetworkDrop = AutoReconnectOnNetworkDrop;
        _settings.LowImpactPerformanceMode = LowImpactPerformanceMode;
        _settings.EnableTurboAutoScaling = EnableTurboAutoScaling;
        _settings.PerformanceMode = SelectedPerformanceMode;
        _settings.PreventSleepWhileDownloading = PreventSleepWhileDownloading;
        _settings.MinimumFreeDiskSpaceMb = Math.Clamp(MinimumFreeDiskSpaceMb, 0, 102_400);

        var normalized = ThemeManagerService.NormalizeAppearance(new PortableSettings
        {
            Language = LocalizationManager.NormalizeCode(SelectedLanguage),
            Theme = SelectedTheme,
            ThemePreset = SelectedThemePreset,
            ChartStyle = SelectedChartStyle,
            AccentColorHex = AccentColorHex,
            CustomSurfaceColorHex = CustomSurfaceColorHex,
            CustomCardColorHex = CustomCardColorHex,
            CustomProgressColorHex = CustomProgressColorHex,
            EnableGradientStudio = EnableGradientStudio,
            GradientPreset = SelectedGradientPreset,
            GradientAngle = GradientAngle,
            WindowGradientStartHex = WindowGradientStartHex,
            WindowGradientEndHex = WindowGradientEndHex,
            TabAreaGradientStartHex = TabAreaGradientStartHex,
            TabAreaGradientEndHex = TabAreaGradientEndHex,
            TitleBarGradientStartHex = TitleBarGradientStartHex,
            TitleBarGradientEndHex = TitleBarGradientEndHex,
            CardGradientStartHex = CardGradientStartHex,
            CardGradientEndHex = CardGradientEndHex,
            FontFamilyName = SelectedFontFamily,
            ButtonCornerRadius = ButtonCornerRadius,
            UseSystemAccent = UseSystemAccent,
            WindowBackdrop = SelectedBackdrop,
            BackdropBlurStrength = BackdropBlurStrength,
            UiDensity = SelectedDensity,
            TextSize = SelectedTextSize,
            BaseFontSize = BaseFontSize,
            CardMaxWidth = CardMaxWidth,
            CardCornerRadius = CardCornerRadius,
            CardPadding = CardPadding,
            SidebarWidth = SidebarWidth,
            WindowOpacity = WindowOpacity,
            CardOpacity = CardOpacity,
            CardTintStrength = CardTintStrength,
            EnableAnimations = EnableAnimations,
            ShowSpeedGraphInInspector = ShowSpeedGraphInInspector
        });

        _settings.Language = normalized.Language;
        _settings.Theme = normalized.Theme;
        _settings.ThemePreset = normalized.ThemePreset;
        _settings.ChartStyle = normalized.ChartStyle;
        _settings.AccentColorHex = normalized.AccentColorHex;
        _settings.CustomSurfaceColorHex = normalized.CustomSurfaceColorHex;
        _settings.CustomCardColorHex = normalized.CustomCardColorHex;
        _settings.CustomProgressColorHex = normalized.CustomProgressColorHex;
        _settings.EnableGradientStudio = normalized.EnableGradientStudio;
        _settings.GradientPreset = normalized.GradientPreset;
        _settings.GradientAngle = normalized.GradientAngle;
        _settings.WindowGradientStartHex = normalized.WindowGradientStartHex;
        _settings.WindowGradientEndHex = normalized.WindowGradientEndHex;
        _settings.TabAreaGradientStartHex = normalized.TabAreaGradientStartHex;
        _settings.TabAreaGradientEndHex = normalized.TabAreaGradientEndHex;
        _settings.TitleBarGradientStartHex = normalized.TitleBarGradientStartHex;
        _settings.TitleBarGradientEndHex = normalized.TitleBarGradientEndHex;
        _settings.CardGradientStartHex = normalized.CardGradientStartHex;
        _settings.CardGradientEndHex = normalized.CardGradientEndHex;
        _settings.FontFamilyName = normalized.FontFamilyName;
        _settings.ButtonCornerRadius = normalized.ButtonCornerRadius;
        _settings.UseSystemAccent = normalized.UseSystemAccent;
        _settings.WindowBackdrop = normalized.WindowBackdrop;
        _settings.BackdropBlurStrength = normalized.BackdropBlurStrength;
        _settings.UiDensity = normalized.UiDensity;
        _settings.TextSize = normalized.TextSize;
        _settings.BaseFontSize = normalized.BaseFontSize;
        _settings.CardMaxWidth = normalized.CardMaxWidth;
        _settings.CardCornerRadius = normalized.CardCornerRadius;
        _settings.CardPadding = normalized.CardPadding;
        _settings.SidebarWidth = normalized.SidebarWidth;
        _settings.WindowOpacity = normalized.WindowOpacity;
        _settings.CardOpacity = normalized.CardOpacity;
        _settings.CardTintStrength = normalized.CardTintStrength;
        _settings.EnableAnimations = EnableAnimations;
        _settings.ShowSpeedGraphInInspector = ShowSpeedGraphInInspector;

        _settings.EnableMiniWidget = EnableMiniWidget;
        _settings.EnableDropZone = EnableDropZone;
        _settings.EnableClipboardMonitor = EnableClipboardMonitor;
        _settings.PromptOnBrowserDownload = PromptOnBrowserDownload;
        _settings.ExtensionInterceptMinSizeMb = Math.Clamp(ExtensionInterceptMinSizeMb, 0, 1024);
        _settings.ExtensionIgnoredDomains = ExtensionIgnoredDomains?.Trim() ?? string.Empty;
        _settings.ExtensionMonitoredExtensions = ExtensionMonitoredExtensions?.Trim() ?? string.Empty;
        _settings.EnableToastNotifications = EnableToastNotifications;
        _settings.MinimizeToTrayOnClose = MinimizeToTrayOnClose;
        _settings.StartWithWindows = StartWithWindows;
        _settings.AutoCheckForUpdates = AutoCheckForUpdates;
        _settings.AutoExtractArchives = AutoExtractArchives;
        _settings.ScanWithWindowsDefender = ScanWithWindowsDefender;
        _settings.AutoMoveCompletedDirectory = string.IsNullOrWhiteSpace(AutoMoveCompletedDirectory)
            ? null
            : AutoMoveCompletedDirectory.Trim();
        _settings.AutoConvertMedia = AutoConvertMedia;
        _settings.AutoConvertVideoFormat = string.IsNullOrWhiteSpace(AutoConvertVideoFormat) ? "None" : AutoConvertVideoFormat.Trim();
        _settings.AutoConvertAudioFormat = string.IsNullOrWhiteSpace(AutoConvertAudioFormat) ? "None" : AutoConvertAudioFormat.Trim();
        _settings.AutoConvertOverwriteOriginal = AutoConvertOverwriteOriginal;
        _settings.CustomPostProcessRules = CustomPostProcessRules
            .Select(static r => new CustomPostProcessRule
            {
                Id = string.IsNullOrWhiteSpace(r.Id) ? "pp-" + Guid.NewGuid().ToString("N")[..8] : r.Id,
                Name = r.Name.Trim(),
                IsEnabled = r.IsEnabled,
                DomainPattern = r.DomainPattern?.Trim() ?? string.Empty,
                SourceExtensions = string.IsNullOrWhiteSpace(r.SourceExtensions) ? "*" : r.SourceExtensions.Trim(),
                ActionType = r.ActionType,
                TargetFormat = r.TargetFormat.Trim(),
                OverwriteOriginal = r.OverwriteOriginal,
                TargetDirectory = r.TargetDirectory.Trim(),
                CommandTemplate = r.CommandTemplate.Trim()
            })
            .ToList();
        _settings.EnableDetailedActivityLog = EnableDetailedActivityLog;
        _diagnosticsService?.SetDetailedLogging(EnableDetailedActivityLog);
        _settings.RemoteWebApiEnabled = RemoteWebApiEnabled;
        _settings.RemoteWebApiPort = Math.Clamp(RemoteWebApiPort, 1024, 65535);
        _settings.RemoteWebApiKey = string.IsNullOrWhiteSpace(RemoteWebApiKey)
            ? (_remoteWebHost?.GenerateApiKey() ?? string.Empty)
            : RemoteWebApiKey.Trim();

        _settings.MaxWriteBufferRamMb = Math.Clamp(MaxWriteBufferRamMb, 16, 1024);
        _settings.EnableResumeOverlapVerification = EnableResumeOverlapVerification;
        _settings.EnableHostResolvers = EnableHostResolvers;
        _settings.EnableHttpSequentialPreview = EnableHttpSequentialPreview;
        _settings.EnableAria2Rpc = EnableAria2Rpc;
        _settings.EnableMcpServer = EnableMcpServer;
        _settings.EnableTlsImpersonationFallback = EnableTlsImpersonationFallback;
        _settings.CurlImpersonatePath = CurlImpersonatePath?.Trim() ?? string.Empty;
        _settings.TlsImpersonationProfile = string.IsNullOrWhiteSpace(TlsImpersonationProfile)
            ? "chrome131"
            : TlsImpersonationProfile.Trim();
        _settings.EnableDebrid = EnableDebrid;
        _settings.DebridProvider = string.IsNullOrWhiteSpace(SelectedDebridProvider)
            ? "RealDebrid"
            : SelectedDebridProvider.Trim();
        _settings.DebridApiKey = DebridApiKey?.Trim() ?? string.Empty;
        _settings.SiteRules = SiteRules.ToList();

        if (_diskBackpressure is not null)
        {
            _diskBackpressure.MaxInFlightBytes = _settings.MaxWriteBufferRamMb * 1_048_576L;
        }

        ApplyOverlayVisibility();
        _ecoPowerService?.RefreshPowerStatus();

        if (_remoteWebHost is not null)
        {
            if (_settings.RemoteWebApiEnabled)
            {
                await _remoteWebHost.StartAsync(
                    _settings.RemoteWebApiBindAddress,
                    _settings.RemoteWebApiPort,
                    _settings.RemoteWebApiKey).ConfigureAwait(false);
                RemoteWebApiStatus = $"Running on {_remoteWebHost.ListeningUrl}";
            }
            else if (_remoteWebHost.IsRunning)
            {
                await _remoteWebHost.StopAsync().ConfigureAwait(false);
                RemoteWebApiStatus = "Stopped";
            }
        }

        _bandwidthLimiter.GlobalLimitBytesPerSecond = _settings.GlobalSpeedLimitBps;
        _localization.SetLanguage(_settings.Language);
        _themeManager.ApplyAppearance(_settings);

        if (EnableClipboardMonitor)
        {
            _clipboardMonitor.Start();
        }
        else
        {
            _clipboardMonitor.Stop();
        }

        if (previousStartup != StartWithWindows)
        {
            var exePath = Environment.ProcessPath ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                _startupRegistry.SetEnabled(StartWithWindows, exePath);
            }
        }

        await _settingsStore.SaveAsync(_settings).ConfigureAwait(false);
        CloseRequested?.Invoke(this, true);
    }

    private void ApplyOverlayVisibility()
    {
        if (_windowNavigator is null)
        {
            return;
        }

        void Apply()
        {
            _windowNavigator.SetMiniWidgetVisible(_settings.EnableMiniWidget);
            _windowNavigator.SetDropZoneVisible(_settings.EnableDropZone);
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            _ = dispatcher.InvokeAsync(Apply);
        }
        else
        {
            Apply();
        }
    }

    [RelayCommand]
    private async Task RefreshDetectedBrowsersAsync()
    {
        if (_nativeMessagingInstaller is null || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            var (extDir, browsers) = await Task.Run(() =>
            {
                var dir = _nativeMessagingInstaller.EnsureExtensionDirectorySynchronized();
                var list = _nativeMessagingInstaller.DetectInstalledBrowsers();
                return (dir, list);
            });

            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            ExtensionDirectoryPath = extDir;
            DetectedBrowsers.Clear();
            foreach (var b in browsers)
            {
                DetectedBrowsers.Add(b);
            }
        }
        catch
        {
            // Ignore transient detection errors.
        }
    }

    [RelayCommand]
    private async Task AutoDetectAndInstallBrowsersAsync()
    {
        if (_nativeMessagingInstaller is null || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            var customId = BrowserExtensionId;
            var result = await Task.Run(() => _nativeMessagingInstaller.AutoDetectAndInstallAll(
                customExtensionId: customId,
                openBrowserExtensionPages: true));

            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            ExtensionDirectoryPath = result.ExtensionDirectory;
            if (string.IsNullOrWhiteSpace(BrowserExtensionId))
            {
                BrowserExtensionId = result.EffectiveExtensionId;
            }

            DetectedBrowsers.Clear();
            foreach (var b in result.Browsers)
            {
                DetectedBrowsers.Add(b);
            }

            BrowserIntegrationStatus = result.SummaryMessage;
        }
        catch (Exception ex)
        {
            BrowserIntegrationStatus = ex.Message;
        }
    }

    [RelayCommand]
    private void OpenExtensionFolder()
    {
        if (_nativeMessagingInstaller is null)
        {
            return;
        }

        try
        {
            var dir = _nativeMessagingInstaller.EnsureExtensionDirectorySynchronized();
            ExtensionDirectoryPath = dir;
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            BrowserIntegrationStatus = ex.Message;
        }
    }

    [RelayCommand]
    private async Task InstallBrowserIntegrationAsync()
    {
        if (_nativeMessagingInstaller is null)
        {
            return;
        }

        var id = string.IsNullOrWhiteSpace(BrowserExtensionId)
            ? NativeMessagingInstaller.DefaultDeterministicExtensionId
            : BrowserExtensionId.Trim();
        BrowserExtensionId = id;

        var keys = await Task.Run(() => _nativeMessagingInstaller.InstallAll(id));
        await RefreshDetectedBrowsersAsync();
        BrowserIntegrationStatus = $"Registered NativeHost for {keys.Count} browser(s) (Chrome/Edge/Brave/CocCoc/Vivaldi/Firefox).";
    }

    [RelayCommand]
    private async Task UninstallBrowserIntegrationAsync()
    {
        if (_nativeMessagingInstaller is not null)
        {
            await Task.Run(_nativeMessagingInstaller.UninstallAll);
        }

        await RefreshDetectedBrowsersAsync();
        BrowserIntegrationStatus = "Removed browser Native Messaging host entries.";
    }

    [RelayCommand]
    private void GenerateApiKey()
    {
        RemoteWebApiKey = _remoteWebHost?.GenerateApiKey() ?? Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
    }

    [RelayCommand]
    private void AddSiteRule()
    {
        var domain = NewSiteRuleDomain?.Trim();
        if (string.IsNullOrWhiteSpace(domain))
        {
            return;
        }

        SiteRules.Add(new SiteRule
        {
            DomainPattern = domain,
            MaxConnections = Math.Clamp(NewSiteRuleMaxConnections, 1, 48),
            SequentialMode = NewSiteRuleSequential,
            UseTlsImpersonation = NewSiteRuleUseTls,
            IsEnabled = true
        });
        NewSiteRuleDomain = string.Empty;
    }

    [RelayCommand]
    private void RemoveSiteRule(SiteRule? rule)
    {
        if (rule is not null)
        {
            SiteRules.Remove(rule);
        }
    }

    [RelayCommand]
    private async Task VerifyDebridAccountAsync()
    {
        if (_debridService is null)
        {
            DebridStatusMessage = "Dịch vụ Debrid chưa sẵn sàng.";
            return;
        }

        DebridStatusMessage = "Đang xác thực tài khoản Debrid...";
        var info = await _debridService.VerifyAccountAsync(SelectedDebridProvider, DebridApiKey).ConfigureAwait(true);
        DebridStatusMessage = info.IsValid ? $"✓ {info.Message}" : $"✕ {info.Message}";
    }

    private CancellationToken ResetMediaToolCts()
    {
        _mediaToolCts?.Cancel();
        _mediaToolCts?.Dispose();
        _mediaToolCts = new CancellationTokenSource();
        return _mediaToolCts.Token;
    }

    private Progress<MediaToolDownloadProgress> CreateMediaToolProgressReporter()
    {
        _mediaToolSpeedBuffer.Clear();
        MediaToolSpeedSamples = Array.Empty<double>();
        return new(p =>
        {
            IsMediaToolProgressIndeterminate = p.IsIndeterminate;
            var pct = Math.Clamp(p.ProgressPercent, 0, 100);
            MediaToolDownloadProgress = pct;
            MediaToolPercentDisplay = p.IsIndeterminate ? string.Empty : $"{pct:0}%";

            if (p.SpeedBytesPerSecond > 0)
            {
                var speedText = DownloadRowViewModel.FormatSpeed(p.SpeedBytesPerSecond);
                var etaText = p.Eta.HasValue
                    ? $" · ETA {p.Eta.Value.ToString(@"mm\:ss", CultureInfo.InvariantCulture)}"
                    : string.Empty;
                MediaToolSpeedDisplay = $"{speedText}{etaText}";

                _mediaToolSpeedBuffer.Add(p.SpeedBytesPerSecond);
                if (_mediaToolSpeedBuffer.Count > 36)
                {
                    _mediaToolSpeedBuffer.RemoveAt(0);
                }

                MediaToolSpeedSamples = _mediaToolSpeedBuffer.ToArray();
            }
            else
            {
                MediaToolSpeedDisplay = string.Empty;
            }

            if (!string.IsNullOrWhiteSpace(p.StatusMessage))
            {
                MediaToolsFeedback = p.StatusMessage;
            }
        });
    }

    private void ApplyRemoteCheckStatus(MediaToolRemoteCheck check, bool isFfmpeg)
    {
        var statusText = !check.IsInstalled
            ? _localization.Get("Settings_MediaToolNotInstalled")
            : (!check.IsHealthy
                ? _localization.Get("Settings_MediaToolsBroken")
                : _localization.Format("Settings_MediaToolInstalled", check.InstalledVersion ?? "OK"));

        string? badge = null;
        if (check.IsInstalled)
        {
            if (!check.IsHealthy)
            {
                badge = "⚠ Lỗi";
            }
            else if (check.IsUpdateAvailable && !string.IsNullOrWhiteSpace(check.LatestVersion))
            {
                badge = _localization.Format("Settings_MediaToolsUpdateReady", check.LatestVersion);
            }
            else if (!check.IsUpdateAvailable)
            {
                badge = _localization.Get("Settings_MediaToolsUpToDate");
            }
        }

        if (isFfmpeg)
        {
            IsFfmpegInstalled = check.IsInstalled;
            FfmpegStatusText = statusText;
            FfmpegVersionBadge = badge;
        }
        else
        {
            IsYtDlpInstalled = check.IsInstalled;
            YtDlpStatusText = statusText;
            YtDlpVersionBadge = badge;
        }
    }

    [RelayCommand]
    private void OpenMediaToolsFolder()
    {
        try
        {
            var binDir = _mediaToolUpdater?.BinDirectory ?? Core.AppPaths.GetBinDirectory();
            System.IO.Directory.CreateDirectory(binDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{binDir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MediaToolsFeedback = ex.Message;
        }
    }

    [RelayCommand]
    private void CancelMediaToolOperation()
    {
        _mediaToolCts?.Cancel();
    }

    [RelayCommand]
    private async Task CheckMediaToolsAsync()
    {
        if (_mediaToolUpdater is null || IsUpdatingMediaTools)
        {
            return;
        }

        var ct = ResetMediaToolCts();
        IsUpdatingMediaTools = true;
        MediaToolDownloadProgress = 0;
        MediaToolSpeedDisplay = string.Empty;
        MediaToolPercentDisplay = string.Empty;
        IsMediaToolProgressIndeterminate = true;
        MediaToolsFeedback = _localization.Get("Settings_MediaToolChecking");
        try
        {
            var ytTask = _mediaToolUpdater.CheckYtDlpUpdateAsync(ct);
            var ffTask = _mediaToolUpdater.CheckFfmpegUpdateAsync(ct);
            await Task.WhenAll(ytTask, ffTask);

            ApplyRemoteCheckStatus(await ytTask, isFfmpeg: false);
            ApplyRemoteCheckStatus(await ffTask, isFfmpeg: true);
            MediaToolsFeedback = string.Empty;
        }
        catch (OperationCanceledException)
        {
            MediaToolsFeedback = "Đã hủy kiểm tra phiên bản.";
        }
        finally
        {
            IsMediaToolProgressIndeterminate = false;
            IsUpdatingMediaTools = false;
        }
    }

    [RelayCommand]
    private async Task UpdateYtDlpAsync()
    {
        if (_mediaToolUpdater is null || IsUpdatingMediaTools)
        {
            return;
        }

        var ct = ResetMediaToolCts();
        IsUpdatingMediaTools = true;
        MediaToolDownloadProgress = 0;
        MediaToolSpeedDisplay = string.Empty;
        MediaToolPercentDisplay = string.Empty;
        IsMediaToolProgressIndeterminate = true;
        MediaToolsFeedback = _localization.Format("Settings_MediaToolUpdating", "yt-dlp");
        var progress = CreateMediaToolProgressReporter();
        try
        {
            var result = await _mediaToolUpdater.UpdateYtDlpAsync(progress, forceReinstall: false, ct);
            MediaToolsFeedback = result.Message;
            var check = await _mediaToolUpdater.CheckYtDlpUpdateAsync(CancellationToken.None);
            ApplyRemoteCheckStatus(check, isFfmpeg: false);
            if (result.Success)
            {
                IsMediaToolProgressIndeterminate = false;
                MediaToolDownloadProgress = 100;
                MediaToolPercentDisplay = "100%";
            }
        }
        catch (OperationCanceledException)
        {
            MediaToolsFeedback = "Đã hủy tải yt-dlp.";
        }
        finally
        {
            MediaToolSpeedDisplay = string.Empty;
            IsMediaToolProgressIndeterminate = false;
            IsUpdatingMediaTools = false;
        }
    }

    [RelayCommand]
    private async Task UpdateFfmpegAsync()
    {
        if (_mediaToolUpdater is null || IsUpdatingMediaTools)
        {
            return;
        }

        var ct = ResetMediaToolCts();
        IsUpdatingMediaTools = true;
        MediaToolDownloadProgress = 0;
        MediaToolSpeedDisplay = string.Empty;
        MediaToolPercentDisplay = string.Empty;
        IsMediaToolProgressIndeterminate = true;
        MediaToolsFeedback = _localization.Format("Settings_MediaToolUpdating", "FFmpeg");
        var progress = CreateMediaToolProgressReporter();
        try
        {
            var result = await _mediaToolUpdater.UpdateFfmpegAsync(progress, forceReinstall: false, ct);
            MediaToolsFeedback = result.Message;
            var check = await _mediaToolUpdater.CheckFfmpegUpdateAsync(CancellationToken.None);
            ApplyRemoteCheckStatus(check, isFfmpeg: true);
            if (result.Success)
            {
                IsMediaToolProgressIndeterminate = false;
                MediaToolDownloadProgress = 100;
                MediaToolPercentDisplay = "100%";
            }
        }
        catch (OperationCanceledException)
        {
            MediaToolsFeedback = "Đã hủy tải FFmpeg.";
        }
        finally
        {
            MediaToolSpeedDisplay = string.Empty;
            IsMediaToolProgressIndeterminate = false;
            IsUpdatingMediaTools = false;
        }
    }

    [RelayCommand]
    private async Task RepairYtDlpAsync()
    {
        if (_mediaToolUpdater is null || IsUpdatingMediaTools)
        {
            return;
        }

        var ct = ResetMediaToolCts();
        IsUpdatingMediaTools = true;
        MediaToolDownloadProgress = 0;
        MediaToolSpeedDisplay = string.Empty;
        MediaToolPercentDisplay = string.Empty;
        IsMediaToolProgressIndeterminate = true;
        MediaToolsFeedback = "Đang sửa lỗi và cài lại yt-dlp.exe...";
        var progress = CreateMediaToolProgressReporter();
        try
        {
            var result = await _mediaToolUpdater.RepairYtDlpAsync(progress, ct);
            MediaToolsFeedback = result.Message;
            var check = await _mediaToolUpdater.CheckYtDlpUpdateAsync(CancellationToken.None);
            ApplyRemoteCheckStatus(check, isFfmpeg: false);
        }
        catch (OperationCanceledException)
        {
            MediaToolsFeedback = "Đã hủy sửa lỗi yt-dlp.";
        }
        finally
        {
            MediaToolSpeedDisplay = string.Empty;
            IsMediaToolProgressIndeterminate = false;
            IsUpdatingMediaTools = false;
        }
    }

    [RelayCommand]
    private async Task RepairFfmpegAsync()
    {
        if (_mediaToolUpdater is null || IsUpdatingMediaTools)
        {
            return;
        }

        var ct = ResetMediaToolCts();
        IsUpdatingMediaTools = true;
        MediaToolDownloadProgress = 0;
        MediaToolSpeedDisplay = string.Empty;
        MediaToolPercentDisplay = string.Empty;
        IsMediaToolProgressIndeterminate = true;
        MediaToolsFeedback = "Đang sửa lỗi và cài lại FFmpeg...";
        var progress = CreateMediaToolProgressReporter();
        try
        {
            var result = await _mediaToolUpdater.RepairFfmpegAsync(progress, ct);
            MediaToolsFeedback = result.Message;
            var check = await _mediaToolUpdater.CheckFfmpegUpdateAsync(CancellationToken.None);
            ApplyRemoteCheckStatus(check, isFfmpeg: true);
        }
        catch (OperationCanceledException)
        {
            MediaToolsFeedback = "Đã hủy sửa lỗi FFmpeg.";
        }
        finally
        {
            MediaToolSpeedDisplay = string.Empty;
            IsMediaToolProgressIndeterminate = false;
            IsUpdatingMediaTools = false;
        }
    }

    [RelayCommand]
    private async Task UninstallYtDlpAsync()
    {
        if (_mediaToolUpdater is null || IsUpdatingMediaTools)
        {
            return;
        }

        IsUpdatingMediaTools = true;
        try
        {
            var result = await _mediaToolUpdater.UninstallYtDlpAsync();
            MediaToolsFeedback = result.Message;
            var status = await _mediaToolUpdater.GetYtDlpStatusAsync();
            IsYtDlpInstalled = status.IsInstalled;
            YtDlpStatusText = FormatToolStatus(status);
            YtDlpVersionBadge = null;
        }
        finally
        {
            IsUpdatingMediaTools = false;
        }
    }

    [RelayCommand]
    private async Task UninstallFfmpegAsync()
    {
        if (_mediaToolUpdater is null || IsUpdatingMediaTools)
        {
            return;
        }

        IsUpdatingMediaTools = true;
        try
        {
            var result = await _mediaToolUpdater.UninstallFfmpegAsync();
            MediaToolsFeedback = result.Message;
            var status = await _mediaToolUpdater.GetFfmpegStatusAsync();
            IsFfmpegInstalled = status.IsInstalled;
            FfmpegStatusText = FormatToolStatus(status);
            FfmpegVersionBadge = null;
        }
        finally
        {
            IsUpdatingMediaTools = false;
        }
    }

    private string FormatToolStatus(MediaToolStatus status)
    {
        if (!status.IsInstalled)
        {
            return _localization.Get("Settings_MediaToolNotInstalled");
        }

        var ver = string.IsNullOrWhiteSpace(status.InstalledVersion) ? "OK" : status.InstalledVersion;
        return _localization.Format("Settings_MediaToolInstalled", ver);
    }

    [RelayCommand]
    private async Task CheckForAppUpdatesAsync()
    {
        if (_appUpdater is null || Interlocked.CompareExchange(ref _appUpdateRunningGate, 1, 0) != 0)
        {
            return;
        }

        try
        {
            await CheckForAppUpdatesCoreAsync();
        }
        finally
        {
            Interlocked.Exchange(ref _appUpdateRunningGate, 0);
        }
    }

    private async Task CheckForAppUpdatesCoreAsync()
    {
        if (_appUpdater is null)
        {
            return;
        }

        IsCheckingOrUpdatingApp = true;
        UpdateDownloadProgressPercent = 0;
        AppUpdateSpeedDisplay = string.Empty;
        _appUpdateSpeedBuffer.Clear();
        AppUpdateSpeedSamples = Array.Empty<double>();
        UpdateStatusMessage = _localization.Get("Settings_UpdateChecking");
        try
        {
            var info = await _appUpdater.CheckForUpdateAsync();
            _pendingUpdateInfo = info;
            CurrentAppVersion = info.CurrentVersion;
            LatestAppVersion = info.LatestVersion;
            IsUpdateAvailable = info.IsUpdateAvailable && !string.IsNullOrWhiteSpace(info.DownloadUrl);
            UpdateReleaseNotes = string.IsNullOrWhiteSpace(info.ReleaseNotes)
                ? string.Empty
                : info.ReleaseNotes.Trim();

            if (info.IsUpdateAvailable)
            {
                UpdateStatusMessage = string.IsNullOrWhiteSpace(info.DownloadUrl)
                    ? _localization.Format("Settings_UpdateNoAsset", info.LatestVersion)
                    : _localization.Format("Settings_UpdateAvailable", info.LatestVersion, info.AssetName ?? "release");
            }
            else if (info.StatusMessage.Contains("No GitHub releases", StringComparison.OrdinalIgnoreCase))
            {
                UpdateStatusMessage = _localization.Get("Settings_UpdateNoReleasesYet");
            }
            else
            {
                UpdateStatusMessage = _localization.Format("Settings_UpdateUpToDate", info.CurrentVersion);
            }
        }
        catch (Exception ex)
        {
            IsUpdateAvailable = false;
            UpdateStatusMessage = _localization.Format("Settings_UpdateError", ex.Message);
        }
        finally
        {
            IsCheckingOrUpdatingApp = false;
        }
    }

    [RelayCommand]
    private async Task DownloadAndInstallUpdateAsync()
    {
        if (_appUpdater is null || Interlocked.CompareExchange(ref _appUpdateRunningGate, 1, 0) != 0)
        {
            return;
        }

        try
        {
            if (_pendingUpdateInfo is null || !_pendingUpdateInfo.IsUpdateAvailable)
            {
                await CheckForAppUpdatesCoreAsync();
                if (_pendingUpdateInfo is null || !_pendingUpdateInfo.IsUpdateAvailable)
                {
                    return;
                }
            }

            IsCheckingOrUpdatingApp = true;
            UpdateDownloadProgressPercent = 0;
            AppUpdateSpeedDisplay = string.Empty;
            _appUpdateSpeedBuffer.Clear();
            AppUpdateSpeedSamples = Array.Empty<double>();
            _lastAppUpdateBytes = 0;
            _lastAppUpdateTick = Stopwatch.GetTimestamp();
            UpdateStatusMessage = _localization.Format("Settings_UpdateDownloading", _pendingUpdateInfo.LatestVersion);

            var progress = new Progress<AppUpdateDownloadProgress>(p =>
            {
                UpdateDownloadProgressPercent = p.ProgressPercent;
                var nowTick = Stopwatch.GetTimestamp();
                var dt = (double)(nowTick - _lastAppUpdateTick) / Stopwatch.Frequency;
                if (dt >= 0.15 && p.DownloadedBytes >= _lastAppUpdateBytes)
                {
                    var speed = (p.DownloadedBytes - _lastAppUpdateBytes) / dt;
                    _lastAppUpdateBytes = p.DownloadedBytes;
                    _lastAppUpdateTick = nowTick;
                    if (speed > 0)
                    {
                        AppUpdateSpeedDisplay = DownloadRowViewModel.FormatSpeed(speed);
                        _appUpdateSpeedBuffer.Add(speed);
                        if (_appUpdateSpeedBuffer.Count > 36)
                        {
                            _appUpdateSpeedBuffer.RemoveAt(0);
                        }

                        AppUpdateSpeedSamples = _appUpdateSpeedBuffer.ToArray();
                    }
                }

                UpdateStatusMessage = p.TotalBytes > 0
                    ? $"{_localization.Format("Settings_UpdateDownloading", _pendingUpdateInfo.LatestVersion)} ({p.ProgressPercent:0.0}%)"
                    : p.StatusMessage;
            });

            var result = await _appUpdater.DownloadAndInstallAsync(
                _pendingUpdateInfo,
                progress,
                requestAppShutdown: () =>
                {
                    var dispatcher = System.Windows.Application.Current?.Dispatcher;
                    if (dispatcher is not null && !dispatcher.CheckAccess())
                    {
                        _ = dispatcher.InvokeAsync(() => _windowNavigator?.RequestExitApplication());
                    }
                    else
                    {
                        _windowNavigator?.RequestExitApplication();
                    }
                });

            UpdateStatusMessage = result.Succeeded
                ? _localization.Format("Settings_UpdateRestarting", _pendingUpdateInfo.LatestVersion)
                : _localization.Format("Settings_UpdateError", result.Message);
        }
        catch (Exception ex)
        {
            UpdateStatusMessage = _localization.Format("Settings_UpdateError", ex.Message);
        }
        finally
        {
            IsCheckingOrUpdatingApp = false;
            Interlocked.Exchange(ref _appUpdateRunningGate, 0);
        }
    }

    // ---- 2x2 Task Manager Telemetry (Diagnostics Tab 6) ----

    private void StartTelemetrySampling()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _hardwareInfo ??= SystemHardwareInfo.Collect();
        HardwareSpecsSummary = _hardwareInfo.CompactSummary;
        _telemetrySampler ??= new AppTelemetrySampler();

        SampleTelemetryOnce();

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return;
        }

        if (_telemetryTimer is null)
        {
            _telemetryTimer = new System.Windows.Threading.DispatcherTimer(
                TimeSpan.FromSeconds(1),
                System.Windows.Threading.DispatcherPriority.Background,
                (_, _) => SampleTelemetryOnce(),
                dispatcher);
        }

        if (!_telemetryTimer.IsEnabled)
        {
            _telemetryTimer.Start();
        }
    }

    private void StopTelemetrySampling()
    {
        if (_telemetryTimer is not null && _telemetryTimer.IsEnabled)
        {
            _telemetryTimer.Stop();
        }
    }

    public AppResourceSnapshot SampleTelemetryOnce()
    {
        _hardwareInfo ??= SystemHardwareInfo.Collect();
        if (string.IsNullOrEmpty(HardwareSpecsSummary))
        {
            HardwareSpecsSummary = _hardwareInfo.CompactSummary;
        }

        _telemetrySampler ??= new AppTelemetrySampler();
        double activeNetBps = 0;
        if (_downloadEngine is not null)
        {
            try
            {
                activeNetBps = _downloadEngine.GetActiveSnapshots().Sum(static s => s.SpeedBytesPerSecond);
            }
            catch
            {
                activeNetBps = 0;
            }
        }

        var snap = _telemetrySampler.Sample(activeNetBps);

        CpuAppText = $"{snap.AppCpuPercent:0.0}%";
        CpuSystemText = $"{snap.SystemCpuPercent:0.0}%";
        RamAppText = DownloadRowViewModel.FormatBytes(snap.MemoryWorkingSetBytes);
        RamSystemText = $"{snap.SystemRamUsedPercent:0}%";
        DiskReadText = DownloadRowViewModel.FormatSpeed(snap.DiskReadBytesPerSec);
        DiskWriteText = DownloadRowViewModel.FormatSpeed(snap.DiskWriteBytesPerSec);
        NetworkSpeedText = DownloadRowViewModel.FormatSpeed(snap.NetworkBytesPerSec);

        var uptimeStr = snap.Uptime.TotalHours >= 1
            ? $"{(int)snap.Uptime.TotalHours}h {snap.Uptime.Minutes:D2}m {snap.Uptime.Seconds:D2}s"
            : $"{snap.Uptime.Minutes:D2}m {snap.Uptime.Seconds:D2}s";
        TelemetryProcessMeta = $"Handles: {snap.HandleCount} · Threads: {snap.ThreadCount} · Private: {DownloadRowViewModel.FormatBytes(snap.MemoryPrivateBytes)} · Uptime: {uptimeStr}";

        PushTelemetrySample(_cpuAppBuffer, snap.AppCpuPercent);
        PushTelemetrySample(_cpuSysBuffer, snap.SystemCpuPercent);
        PushTelemetrySample(_ramBuffer, snap.SystemRamUsedPercent);
        PushTelemetrySample(_diskReadBuffer, snap.DiskReadBytesPerSec);
        PushTelemetrySample(_diskWriteBuffer, snap.DiskWriteBytesPerSec);
        PushTelemetrySample(_netBuffer, snap.NetworkBytesPerSec);

        CpuAppHistory = _cpuAppBuffer.ToArray();
        CpuSystemHistory = _cpuSysBuffer.ToArray();
        RamHistory = _ramBuffer.ToArray();
        DiskReadHistory = _diskReadBuffer.ToArray();
        DiskWriteHistory = _diskWriteBuffer.ToArray();
        NetworkHistory = _netBuffer.ToArray();

        return snap;
    }

    private static void PushTelemetrySample(List<double> buffer, double value)
    {
        buffer.Add(Math.Max(0, value));
        if (buffer.Count > 40)
        {
            buffer.RemoveAt(0);
        }
    }

    // ---- Legal Documents Viewer (About Tab 7) ----

    [RelayCommand]
    private void SelectLegalDocument(string? key)
    {
        var doc = LegalDocumentsProvider.Load(key);
        SelectedLegalDocumentKey = doc.Key;
        SelectedLegalDocumentTitle = doc.Title;
        SelectedLegalDocumentContent = doc.Content;
    }

    public string CurrentRuntimeInfo => $".NET {Environment.Version.Major}.{Environment.Version.Minor} · Windows x64";

    [RelayCommand]
    private void OpenDonate()
    {
        _windowNavigator?.ShowDonateDialog();
    }

    [RelayCommand]
    private void OpenGitHubRepo()
    {
        try
        {
            Process.Start(new ProcessStartInfo(UpdateRepositoryUrl) { UseShellExecute = true });
        }
        catch
        {
            // Ignore browser launch failures.
        }
    }

    [RelayCommand]
    private void OpenReleasesPage()
    {
        try
        {
            var url = _pendingUpdateInfo?.ReleasePageUrl;
            if (string.IsNullOrWhiteSpace(url))
            {
                url = $"{UpdateRepositoryUrl}/releases";
            }

            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Ignore browser launch failures.
        }
    }

    partial void OnSelectedCustomPostRuleChanged(CustomPostProcessRule? value)
    {
        if (value is null)
        {
            return;
        }

        EditPostRuleId = value.Id;
        EditPostRuleName = value.Name;
        EditPostRuleDomains = value.DomainPattern;
        EditPostRuleExtensions = value.SourceExtensions;
        EditPostRuleAction = value.ActionType;
        EditPostRuleTargetFormat = string.IsNullOrWhiteSpace(value.TargetFormat) ? "mp4" : value.TargetFormat;
        EditPostRuleOverwriteOriginal = value.OverwriteOriginal;
        EditPostRuleTargetDir = value.TargetDirectory;
        EditPostRuleCommand = value.CommandTemplate;
        EditPostRuleEnabled = value.IsEnabled;
    }

    [RelayCommand]
    private void NewCustomPostRule()
    {
        SelectedCustomPostRule = null;
        EditPostRuleId = string.Empty;
        EditPostRuleName = string.Empty;
        EditPostRuleDomains = string.Empty;
        EditPostRuleExtensions = ".mkv, .webm";
        EditPostRuleAction = PostProcessActionType.ConvertMedia;
        EditPostRuleTargetFormat = "mp4";
        EditPostRuleOverwriteOriginal = false;
        EditPostRuleTargetDir = string.Empty;
        EditPostRuleCommand = string.Empty;
        EditPostRuleEnabled = true;
        CustomPostRuleStatus = "Đang tạo quy tắc hậu kỳ tùy chỉnh mới.";
    }

    [RelayCommand]
    private void ApplyCustomPostPreset(string? presetKey)
    {
        SelectedCustomPostRule = null;
        EditPostRuleId = string.Empty;
        EditPostRuleEnabled = true;
        EditPostRuleDomains = string.Empty;
        switch (presetKey)
        {
            case "soundcloud2mp3":
                EditPostRuleName = "SoundCloud / Spotify MP4 → MP3 (Lưu đè)";
                EditPostRuleDomains = "soundcloud.com, spotify.com";
                EditPostRuleExtensions = ".mp4, .m4a, .opus";
                EditPostRuleAction = PostProcessActionType.ConvertMedia;
                EditPostRuleTargetFormat = "mp3";
                EditPostRuleOverwriteOriginal = true;
                EditPostRuleTargetDir = string.Empty;
                EditPostRuleCommand = string.Empty;
                break;
            case "mkv2mp4":
                EditPostRuleName = "MKV / WebM → MP4 (Lưu đè)";
                EditPostRuleExtensions = ".mkv, .webm, .mov";
                EditPostRuleAction = PostProcessActionType.ConvertMedia;
                EditPostRuleTargetFormat = "mp4";
                EditPostRuleOverwriteOriginal = true;
                EditPostRuleTargetDir = string.Empty;
                EditPostRuleCommand = string.Empty;
                break;
            case "audio2mp3":
                EditPostRuleName = "Âm thanh → MP3 (Giữ bản gốc)";
                EditPostRuleExtensions = ".m4a, .opus, .flac, .wav";
                EditPostRuleAction = PostProcessActionType.ConvertMedia;
                EditPostRuleTargetFormat = "mp3";
                EditPostRuleOverwriteOriginal = false;
                EditPostRuleTargetDir = string.Empty;
                EditPostRuleCommand = string.Empty;
                break;
            case "moveext":
                EditPostRuleName = "Di chuyển tệp thiết kế / ảnh";
                EditPostRuleExtensions = ".psd, .ai, .png, .jpg";
                EditPostRuleAction = PostProcessActionType.MoveToDirectory;
                EditPostRuleTargetDir = System.IO.Path.Combine(DefaultDownloadDirectory, "Design");
                EditPostRuleCommand = string.Empty;
                break;
            case "extractdir":
                EditPostRuleName = "Giải nén file nén vào thư mục riêng";
                EditPostRuleExtensions = ".zip, .rar, .7z";
                EditPostRuleAction = PostProcessActionType.ExtractArchive;
                EditPostRuleTargetDir = System.IO.Path.Combine(DefaultDownloadDirectory, "Extracted");
                EditPostRuleCommand = string.Empty;
                break;
            case "runcmd":
                EditPostRuleName = "Chạy lệnh tùy chỉnh sau khi tải";
                EditPostRuleExtensions = "*";
                EditPostRuleAction = PostProcessActionType.RunCommand;
                EditPostRuleCommand = "echo Downloaded {file} >> \"{dir}\\downloaded_log.txt\"";
                break;
        }

        CustomPostRuleStatus = $"Đã điền mẫu '{EditPostRuleName}' — bấm Thêm / Cập nhật để lưu vào danh sách.";
    }

    [RelayCommand]
    private void AddOrUpdateCustomPostRule()
    {
        var name = string.IsNullOrWhiteSpace(EditPostRuleName)
            ? $"{EditPostRuleAction} ({EditPostRuleExtensions})"
            : EditPostRuleName.Trim();
        var exts = string.IsNullOrWhiteSpace(EditPostRuleExtensions) ? "*" : EditPostRuleExtensions.Trim();

        if (EditPostRuleAction == PostProcessActionType.MoveToDirectory && string.IsNullOrWhiteSpace(EditPostRuleTargetDir))
        {
            CustomPostRuleStatus = "Vui lòng chọn Thư mục đích cho quy tắc di chuyển.";
            return;
        }

        if (EditPostRuleAction == PostProcessActionType.RunCommand && string.IsNullOrWhiteSpace(EditPostRuleCommand))
        {
            CustomPostRuleStatus = "Vui lòng nhập lệnh/script cho quy tắc chạy lệnh.";
            return;
        }

        var rule = new CustomPostProcessRule
        {
            Id = string.IsNullOrWhiteSpace(EditPostRuleId) ? "pp-" + Guid.NewGuid().ToString("N")[..8] : EditPostRuleId,
            Name = name,
            IsEnabled = EditPostRuleEnabled,
            DomainPattern = EditPostRuleDomains?.Trim() ?? string.Empty,
            SourceExtensions = exts,
            ActionType = EditPostRuleAction,
            TargetFormat = string.IsNullOrWhiteSpace(EditPostRuleTargetFormat) ? "mp4" : EditPostRuleTargetFormat.Trim(),
            OverwriteOriginal = EditPostRuleOverwriteOriginal,
            TargetDirectory = EditPostRuleTargetDir.Trim(),
            CommandTemplate = EditPostRuleCommand.Trim()
        };

        var existingIndex = -1;
        for (var i = 0; i < CustomPostProcessRules.Count; i++)
        {
            if (string.Equals(CustomPostProcessRules[i].Id, rule.Id, StringComparison.Ordinal))
            {
                existingIndex = i;
                break;
            }
        }

        if (existingIndex >= 0)
        {
            CustomPostProcessRules[existingIndex] = rule;
            CustomPostRuleStatus = $"Đã cập nhật tùy chọn hậu kỳ '{rule.Name}'. Nhớ bấm Lưu để áp dụng.";
        }
        else
        {
            CustomPostProcessRules.Add(rule);
            CustomPostRuleStatus = $"Đã thêm tùy chọn hậu kỳ '{rule.Name}'. Nhớ bấm Lưu để áp dụng.";
        }

        SelectedCustomPostRule = rule;
    }

    [RelayCommand]
    private void ToggleCustomPostRule(CustomPostProcessRule? rule)
    {
        var target = rule ?? SelectedCustomPostRule;
        if (target is null)
        {
            return;
        }

        var idx = CustomPostProcessRules.IndexOf(target);
        if (idx < 0)
        {
            return;
        }

        var updated = new CustomPostProcessRule
        {
            Id = target.Id,
            Name = target.Name,
            IsEnabled = !target.IsEnabled,
            DomainPattern = target.DomainPattern,
            SourceExtensions = target.SourceExtensions,
            ActionType = target.ActionType,
            TargetFormat = target.TargetFormat,
            OverwriteOriginal = target.OverwriteOriginal,
            TargetDirectory = target.TargetDirectory,
            CommandTemplate = target.CommandTemplate
        };

        CustomPostProcessRules[idx] = updated;
        if (ReferenceEquals(SelectedCustomPostRule, target))
        {
            SelectedCustomPostRule = updated;
        }

        CustomPostRuleStatus = updated.IsEnabled
            ? $"Đã bật quy tắc '{updated.Name}'."
            : $"Đã tạm tắt quy tắc '{updated.Name}'.";
    }

    [RelayCommand]
    private void RemoveCustomPostRule(CustomPostProcessRule? rule)
    {
        var target = rule ?? SelectedCustomPostRule;
        if (target is null)
        {
            return;
        }

        var name = target.Name;
        CustomPostProcessRules.Remove(target);
        if (ReferenceEquals(SelectedCustomPostRule, target))
        {
            NewCustomPostRule();
        }

        CustomPostRuleStatus = $"Đã xóa tùy chọn hậu kỳ '{name}'.";
    }

    partial void OnEnableDetailedActivityLogChanged(bool value)
    {
        if (!_isLoading)
        {
            _settings.EnableDetailedActivityLog = value;
            _diagnosticsService?.SetDetailedLogging(value);
            DiagnosticsStatusMessage = value
                ? "Đã bật lưu log chi tiết (Debug) tức thì."
                : "Đã chuyển về chế độ log tiêu chuẩn (Info).";
            RefreshActivityLogPreview();
        }
    }

    [RelayCommand]
    private void RefreshActivityLogPreview()
    {
        var tail = _diagnosticsService?.ReadRecentLogTail(120) ?? string.Empty;
        ActivityLogPreview = string.IsNullOrWhiteSpace(tail)
            ? "(Chưa có dòng nhật ký nào trong thư mục logs/)"
            : tail;
    }

    [RelayCommand]
    private void CopyActivityLog()
    {
        try
        {
            var text = !string.IsNullOrWhiteSpace(ActivityLogPreview)
                ? ActivityLogPreview
                : (_diagnosticsService?.ReadRecentLogTail(150) ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(text))
            {
                System.Windows.Clipboard.SetText(text);
                DiagnosticsStatusMessage = "Đã sao chép nhật ký hoạt động vào Clipboard.";
            }
        }
        catch (Exception ex)
        {
            DiagnosticsStatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        try
        {
            var dir = _diagnosticsService?.LogsDirectory ?? Core.AppPaths.GetLogsDirectory();
            System.IO.Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            DiagnosticsStatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void ClearOldLogs()
    {
        if (_diagnosticsService is null)
        {
            return;
        }

        var count = _diagnosticsService.ClearOldLogs();
        DiagnosticsStatusMessage = count > 0
            ? $"Đã dọn dẹp {count} tệp nhật ký cũ."
            : "Không có tệp nhật ký cũ nào cần dọn dẹp.";
        RefreshActivityLogPreview();
    }

    [RelayCommand]
    private async Task RunQuickDiagnosticsAndRepairAsync()
    {
        if (_diagnosticsService is null || IsRunningDiagnostics)
        {
            return;
        }

        IsRunningDiagnostics = true;
        DiagnosticsStatusMessage = "Đang chạy tự kiểm tra và sửa lỗi nhanh...";
        try
        {
            var report = await _diagnosticsService.RunQuickRepairAsync(_settings);
            DiagnosticReportText = report.ToDisplayText();
            DiagnosticsStatusMessage = $"Hoàn tất kiểm tra: {report.PassedCount} OK · {report.FixedCount} đã sửa · {report.WarningCount} cảnh báo.";
            RefreshActivityLogPreview();
        }
        catch (Exception ex)
        {
            DiagnosticsStatusMessage = $"Lỗi chẩn đoán: {ex.Message}";
        }
        finally
        {
            IsRunningDiagnostics = false;
        }
    }

    [RelayCommand]
    private async Task ExportDiagnosticBundleAsync()
    {
        if (_diagnosticsService is null || IsRunningDiagnostics)
        {
            return;
        }

        var defaultName = $"JustDownIt-Diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip";
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = defaultName,
            DefaultExt = ".zip",
            Filter = "ZIP Diagnostic Bundle (*.zip)|*.zip"
        };

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return;
        }

        IsRunningDiagnostics = true;
        DiagnosticsStatusMessage = "Đang đóng gói log và cấu hình ẩn mật khẩu (.zip)...";
        try
        {
            var saved = await _diagnosticsService.ExportDiagnosticBundleAsync(dialog.FileName, _settings);
            DiagnosticsStatusMessage = $"Đã xuất gói chẩn đoán an toàn: {saved}";
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{saved}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            DiagnosticsStatusMessage = $"Không thể xuất gói chẩn đoán: {ex.Message}";
        }
        finally
        {
            IsRunningDiagnostics = false;
        }
    }

    [RelayCommand]
    private void SendGitHubBugReport()
    {
        if (_diagnosticsService is null)
        {
            return;
        }

        try
        {
            var excerpt = _diagnosticsService.ReadRecentLogTail(25);
            var url = _diagnosticsService.BuildGitHubBugReportUrl(BugReportDescription, excerpt);
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            DiagnosticsStatusMessage = "Đã mở trang gửi báo lỗi GitHub (đính kèm sẵn thông tin hệ thống & log).";
        }
        catch (Exception ex)
        {
            DiagnosticsStatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        RevertPreview();
        CloseRequested?.Invoke(this, false);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        RefreshOptionLabels(LanguageOptions);
        RefreshOptionLabels(ThemeOptions);
        RefreshOptionLabels(BackdropOptions);
        RefreshOptionLabels(DensityOptions);
        RefreshOptionLabels(TextSizeOptions);
        RefreshOptionLabels(ChartStyleOptions);
        OnPropertyChanged(nameof(YtDlpButtonLabel));
        OnPropertyChanged(nameof(FfmpegButtonLabel));
        OnPropertyChanged(nameof(PerformanceModeDescription));
    }

    private void RefreshOptionLabels(ObservableCollection<LocalizedOptionItem> items)
    {
        foreach (var item in items)
        {
            item.Label = _localization.Get(item.LabelKey);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            StopTelemetrySampling();
            _telemetryTimer = null;
            _mediaToolCts?.Cancel();
            _mediaToolCts?.Dispose();
            _mediaToolCts = null;
            _localization.LanguageChanged -= OnLanguageChanged;
        }
    }
}
