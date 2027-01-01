using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shell;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustDownIt.Core.Abstractions;
using JustDownIt.Core.Engine;
using JustDownIt.Core.Models;
using JustDownIt.Desktop.Controls;
using JustDownIt.Desktop.Localization;
using JustDownIt.Desktop.Services;
using Wpf.Ui.Controls;

namespace JustDownIt.Desktop.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private const int MaxGraphSamples = 40;

    private readonly IDownloadEngine _engine;
    private readonly IDownloadRepository _downloadRepository;
    private readonly IQueueRepository _queueRepository;
    private readonly IEcoPowerService _ecoPowerService;
    private readonly IClipboardMonitorService _clipboardMonitor;
    private readonly PortableSettings _settings;
    private readonly IWindowNavigator _navigator;
    private readonly INotificationService _notifications;
    private readonly MiniWidgetViewModel _miniWidgetViewModel;
    private readonly Action<Action> _uiDispatcher;
    private readonly ITorrentEngine? _torrentEngine;
    private readonly IMediaEngine? _mediaEngine;
    private readonly IHttpPartPreviewServer? _partPreviewServer;
    private readonly ILocalizationService _localization;
    private readonly PortableSettingsStore? _settingsStore;
    private readonly UiThrottleDispatcher<EngineSnapshot> _snapshotThrottler;
    private readonly List<double> _rawSpeedSamples = [];
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private readonly ConcurrentDictionary<string, byte> _pendingDeletionIds = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DownloadProgressSnapshot> _liveMediaSnapshots = new(StringComparer.Ordinal);
    private long _lastMediaSyncRequestTick;
    private HashSet<string> _lastActiveDownloadIds = new(StringComparer.Ordinal);
    private long _lastAutoWorkloadRefreshTick;
    private bool _syncingFilters;
    private int _disposed;

    [ObservableProperty]
    private DownloadRowViewModel? _selectedDownload;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSingleSelectionMode))]
    [NotifyPropertyChangedFor(nameof(CheckedDownloadCount))]
    [NotifyPropertyChangedFor(nameof(HasCheckedDownloads))]
    [NotifyPropertyChangedFor(nameof(SelectionModeSummary))]
    private bool _isBulkSelectionMode;

    public bool IsSingleSelectionMode => !IsBulkSelectionMode;
    public int CheckedDownloadCount => FilteredDownloads.Count(static r => r.IsChecked);
    public bool HasCheckedDownloads => CheckedDownloadCount > 0;
    public string SelectionModeSummary => $"{CheckedDownloadCount} / {FilteredDownloads.Count}";

    public bool? IsAllFilteredChecked
    {
        get
        {
            if (FilteredDownloads.Count == 0)
            {
                return false;
            }

            var checkedCount = FilteredDownloads.Count(static r => r.IsChecked);
            if (checkedCount == 0)
            {
                return false;
            }

            return checkedCount == FilteredDownloads.Count ? true : null;
        }
        set
        {
            var check = value == true;
            foreach (var row in FilteredDownloads)
            {
                row.IsChecked = check;
            }

            NotifyRowCheckedChanged();
        }
    }

    partial void OnIsBulkSelectionModeChanged(bool value)
    {
        if (!value)
        {
            foreach (var row in AllDownloads)
            {
                row.IsChecked = false;
            }
        }

        NotifyRowCheckedChanged();
    }

    public void NotifyRowCheckedChanged()
    {
        OnPropertyChanged(nameof(CheckedDownloadCount));
        OnPropertyChanged(nameof(HasCheckedDownloads));
        OnPropertyChanged(nameof(SelectionModeSummary));
        OnPropertyChanged(nameof(IsAllFilteredChecked));
    }

    [RelayCommand]
    private void SetSelectionMode(string? mode)
    {
        IsBulkSelectionMode = string.Equals(mode, "bulk", StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    private void SelectAllVisible()
    {
        IsBulkSelectionMode = true;
        foreach (var row in FilteredDownloads)
        {
            row.IsChecked = true;
        }

        NotifyRowCheckedChanged();
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var row in AllDownloads)
        {
            row.IsChecked = false;
        }

        NotifyRowCheckedChanged();
    }

    private List<DownloadRowViewModel> GetActionTargetRows()
    {
        if (IsBulkSelectionMode)
        {
            var checkedRows = FilteredDownloads.Where(static r => r.IsChecked).ToList();
            if (checkedRows.Count > 0)
            {
                return checkedRows;
            }
        }

        return SelectedDownload is not null ? [SelectedDownload] : [];
    }

    [ObservableProperty]
    private string _selectedStatusFilter = "All";

    [ObservableProperty]
    private string _selectedCategoryFilter = "All";

    [ObservableProperty]
    private string _selectedProtocolFilter = "All";

    [ObservableProperty]
    private bool _isCategoriesExpanded = true;

    private bool _userOverrodeCategoriesExpanded;
    private bool _isAdaptingSidebarHeight;

    partial void OnIsCategoriesExpandedChanged(bool value)
    {
        if (!_isAdaptingSidebarHeight)
        {
            _userOverrodeCategoriesExpanded = true;
        }
    }

    public void AdaptSidebarToViewportHeight(double viewportHeight)
    {
        if (_userOverrodeCategoriesExpanded || viewportHeight <= 0 || double.IsNaN(viewportHeight))
        {
            return;
        }

        var shouldExpand = viewportHeight >= 860;
        var shouldCollapse = viewportHeight < 820;
        if (!shouldExpand && !shouldCollapse)
        {
            return;
        }

        _isAdaptingSidebarHeight = true;
        try
        {
            IsCategoriesExpanded = shouldExpand;
        }
        finally
        {
            _isAdaptingSidebarHeight = false;
        }
    }

    [ObservableProperty]
    private SidebarFilterOption? _selectedStatusOption;

    [ObservableProperty]
    private SidebarFilterOption? _selectedCategoryOption;

    [ObservableProperty]
    private SidebarFilterOption? _selectedMediaOption;

    [ObservableProperty]
    private SidebarFilterOption? _selectedTorrentOption;

    [ObservableProperty]
    private string _selectedQueueFilter = "All";

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private bool _isInspectorExpanded = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AvailableUpdateBannerText))]
    [NotifyPropertyChangedFor(nameof(AvailableUpdateTooltip))]
    private bool _hasAvailableUpdate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AvailableUpdateBannerText))]
    private string _availableUpdateVersion = string.Empty;

    public string AvailableUpdateBannerText => HasAvailableUpdate && !string.IsNullOrWhiteSpace(AvailableUpdateVersion)
        ? _localization.Format("UpdateBanner_Format", AvailableUpdateVersion)
        : string.Empty;

    public string AvailableUpdateTooltip => _localization.Get("UpdateBanner_Tooltip");

    public void NotifyUpdateAvailable(string latestVersion)
    {
        if (string.IsNullOrWhiteSpace(latestVersion))
        {
            return;
        }

        _uiDispatcher(() =>
        {
            AvailableUpdateVersion = latestVersion.Trim().TrimStart('v', 'V');
            HasAvailableUpdate = true;
        });
    }

    [ObservableProperty]
    private bool _showSpeedGraph = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SegmentViewToggleLabel))]
    private bool _isCompactSegmentView;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SegmentTrayToggleTooltip))]
    private bool _isSegmentTrayExpanded = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CopyUrlButtonLabel))]
    private bool _urlJustCopied;

    public string SegmentViewToggleLabel => IsCompactSegmentView
        ? _localization.Get("Inspector_SegmentView_Compact")
        : _localization.Get("Inspector_SegmentView_Cards");

    public string SegmentTrayToggleTooltip => IsSegmentTrayExpanded
        ? _localization.Get("Inspector_SegmentTray_Collapse")
        : _localization.Get("Inspector_SegmentTray_Expand");

    public string CopyUrlButtonLabel => UrlJustCopied
        ? _localization.Get("Inspector_UrlCopied")
        : _localization.Get("Inspector_CopyUrl");

    [ObservableProperty]
    private TaskbarItemProgressState _taskbarProgressState = TaskbarItemProgressState.None;

    [ObservableProperty]
    private double _taskbarProgressValue;

    [ObservableProperty]
    private string _aggregateSpeedDisplay = "0 B/s";

    [ObservableProperty]
    private string _powerProfileBadge = "AC Power";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEcoMode))]
    [NotifyPropertyChangedFor(nameof(IsBalanceMode))]
    [NotifyPropertyChangedFor(nameof(IsTurboMode))]
    [NotifyPropertyChangedFor(nameof(IsHeavy24x7Mode))]
    [NotifyPropertyChangedFor(nameof(IsAutoMode))]
    [NotifyPropertyChangedFor(nameof(PerformanceModeTooltip))]
    private DownloadPerformanceMode _selectedPerformanceMode = DownloadPerformanceMode.Auto;

    public bool IsEcoMode => SelectedPerformanceMode == DownloadPerformanceMode.Eco;
    public bool IsBalanceMode => SelectedPerformanceMode == DownloadPerformanceMode.Balance;
    public bool IsTurboMode => SelectedPerformanceMode == DownloadPerformanceMode.Turbo;
    public bool IsHeavy24x7Mode => SelectedPerformanceMode == DownloadPerformanceMode.Heavy24x7;
    public bool IsAutoMode => SelectedPerformanceMode == DownloadPerformanceMode.Auto;

    public string PerformanceModeTooltip => SelectedPerformanceMode switch
    {
        DownloadPerformanceMode.Eco => _localization.Get("Mode_Eco_Desc"),
        DownloadPerformanceMode.Balance => _localization.Get("Mode_Balance_Desc"),
        DownloadPerformanceMode.Turbo => _localization.Get("Mode_Turbo_Desc"),
        DownloadPerformanceMode.Heavy24x7 => _localization.Get("Mode_Heavy24x7_Desc"),
        DownloadPerformanceMode.Auto => _localization.Format(
            "Mode_Auto_ActiveTooltip",
            GetLocalizedModeName(_ecoPowerService.ResolveEffectiveMode())),
        _ => _localization.Get("Mode_Balance_Desc")
    };

    private string GetLocalizedModeName(DownloadPerformanceMode mode) => mode switch
    {
        DownloadPerformanceMode.Eco => _localization.Get("Mode_Eco"),
        DownloadPerformanceMode.Balance => _localization.Get("Mode_Balance"),
        DownloadPerformanceMode.Turbo => _localization.Get("Mode_Turbo"),
        DownloadPerformanceMode.Heavy24x7 => _localization.Get("Mode_Heavy24x7"),
        _ => _localization.Get("Mode_Auto")
    };

    [ObservableProperty]
    private int _activeDownloadCount;

    [ObservableProperty]
    private int _totalDownloadCount;

    [ObservableProperty]
    private bool _isMiniWidgetVisible;

    [ObservableProperty]
    private bool _isDropZoneVisible;

    [ObservableProperty]
    private PointCollection _speedGraphPoints = [];

    [ObservableProperty]
    private PointCollection _speedGraphAreaPoints = [];

    [ObservableProperty]
    private IReadOnlyList<double> _speedSamples = Array.Empty<double>();

    [ObservableProperty]
    private SpeedChartStyle _activeChartStyle = SpeedChartStyle.SmoothWave;

    public MainViewModel(
        IDownloadEngine engine,
        IDownloadRepository downloadRepository,
        IQueueRepository queueRepository,
        IEcoPowerService ecoPowerService,
        IClipboardMonitorService clipboardMonitor,
        PortableSettings settings,
        IWindowNavigator navigator,
        INotificationService notifications,
        MiniWidgetViewModel miniWidgetViewModel,
        Action<Action>? uiDispatcher = null,
        ITorrentEngine? torrentEngine = null,
        ILocalizationService? localizationService = null,
        PortableSettingsStore? settingsStore = null,
        IHttpPartPreviewServer? partPreviewServer = null,
        IMediaEngine? mediaEngine = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _downloadRepository = downloadRepository ?? throw new ArgumentNullException(nameof(downloadRepository));
        _queueRepository = queueRepository ?? throw new ArgumentNullException(nameof(queueRepository));
        _ecoPowerService = ecoPowerService ?? throw new ArgumentNullException(nameof(ecoPowerService));
        _clipboardMonitor = clipboardMonitor ?? throw new ArgumentNullException(nameof(clipboardMonitor));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _navigator = navigator ?? throw new ArgumentNullException(nameof(navigator));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _miniWidgetViewModel = miniWidgetViewModel ?? throw new ArgumentNullException(nameof(miniWidgetViewModel));
        _uiDispatcher = uiDispatcher ?? DefaultWpfDispatch;
        _torrentEngine = torrentEngine;
        _mediaEngine = mediaEngine;
        _partPreviewServer = partPreviewServer;
        _localization = localizationService ?? LocalizationManager.Instance;
        _settingsStore = settingsStore;
        _selectedPerformanceMode = _settings.PerformanceMode;

        _snapshotThrottler = new UiThrottleDispatcher<EngineSnapshot>(
            () => _ecoPowerService.CurrentPolicy.UiRefreshIntervalMs,
            snap => _uiDispatcher(() => ApplySnapshotOnUi(snap)));

        _isMiniWidgetVisible = _settings.EnableMiniWidget;
        _isDropZoneVisible = _settings.EnableDropZone;
        _showSpeedGraph = _settings.ShowSpeedGraphInInspector;
        _isCompactSegmentView = _settings.CompactSegmentView;
        _activeChartStyle = SpeedChartStyleExtensions.Parse(_settings.ChartStyle);

        StatusFilterOptions =
        [
            new("All", "Filter_Status_All", _localization.Get("Filter_Status_All"), SymbolRegular.List24),
            new("Downloading", "Filter_Status_Downloading", _localization.Get("Filter_Status_Downloading"), SymbolRegular.ArrowDownload24),
            new("Paused", "Filter_Status_Paused", _localization.Get("Filter_Status_Paused"), SymbolRegular.Pause24),
            new("Completed", "Filter_Status_Completed", _localization.Get("Filter_Status_Completed"), SymbolRegular.CheckmarkCircle24),
            new("Failed", "Filter_Status_Failed", _localization.Get("Filter_Status_Failed"), SymbolRegular.ErrorCircle24),
            new("Queued", "Filter_Status_Queued", _localization.Get("Filter_Status_Queued"), SymbolRegular.Clock24)
        ];

        CategoryFilterOptions =
        [
            new("All", "Filter_Category_All", _localization.Get("Filter_Category_All"), SymbolRegular.Grid24),
            new("General", "Filter_Category_General", _localization.Get("Filter_Category_General"), SymbolRegular.Box24),
            new("Video", "Filter_Category_Video", _localization.Get("Filter_Category_Video"), SymbolRegular.Video24),
            new("Audio", "Filter_Category_Audio", _localization.Get("Filter_Category_Audio"), SymbolRegular.MusicNote224),
            new("Documents", "Filter_Category_Documents", _localization.Get("Filter_Category_Documents"), SymbolRegular.Document24),
            new("Archives", "Filter_Category_Archives", _localization.Get("Filter_Category_Archives"), SymbolRegular.Archive24),
            new("Programs", "Filter_Category_Programs", _localization.Get("Filter_Category_Programs"), SymbolRegular.Apps24),
            new("Torrents", "Filter_Category_Torrents", _localization.Get("Filter_Category_Torrents"), SymbolRegular.Globe24)
        ];

        MediaFilterOptions =
        [
            new("Media", "Sidebar_MediaItem", _localization.Get("Sidebar_MediaItem"), SymbolRegular.Video24)
        ];

        TorrentFilterOptions =
        [
            new("Torrent", "Sidebar_TorrentItem", _localization.Get("Sidebar_TorrentItem"), SymbolRegular.Globe24)
        ];

        _selectedStatusOption = StatusFilterOptions[0];
        _selectedCategoryOption = CategoryFilterOptions[0];

        UpdatePowerBadge(_ecoPowerService.CurrentPolicy);

        _engine.SnapshotUpdated += OnEngineSnapshotUpdated;
        _ecoPowerService.PolicyChanged += OnEcoPolicyChanged;
        _clipboardMonitor.UrlsDetected += OnClipboardUrlsDetected;
        _localization.LanguageChanged += OnLanguageChanged;
        ThemeManagerService.GlobalAppearanceChanged += OnGlobalAppearanceChanged;
        if (_torrentEngine is not null)
        {
            _torrentEngine.TorrentProgressUpdated += OnTorrentProgressUpdated;
        }

        if (_mediaEngine is not null)
        {
            _mediaEngine.MediaProgressUpdated += OnMediaProgressUpdated;
        }
    }

    public ObservableCollection<DownloadRowViewModel> AllDownloads { get; } = [];
    public ObservableCollection<DownloadRowViewModel> FilteredDownloads { get; } = [];
    public ObservableCollection<DownloadQueue> Queues { get; } = [];
    public ObservableCollection<DownloadLogEntry> SelectedItemLogs { get; } = [];
    public ObservableCollection<SidebarFilterOption> StatusFilterOptions { get; }
    public ObservableCollection<SidebarFilterOption> CategoryFilterOptions { get; }
    public ObservableCollection<SidebarFilterOption> MediaFilterOptions { get; }
    public ObservableCollection<SidebarFilterOption> TorrentFilterOptions { get; }

    public IReadOnlyList<string> StatusFilters { get; } =
        ["All", "Downloading", "Paused", "Completed", "Failed", "Queued"];

    public IReadOnlyList<string> CategoryFilters { get; } =
        ["All", "General", "Video", "Audio", "Documents", "Archives", "Programs", "Torrents"];

    public async Task LoadAsync(CancellationToken ct = default)
    {
        await _loadLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var items = await _downloadRepository.GetAllAsync(ct).ConfigureAwait(false);
            var queues = await _queueRepository.GetAllAsync(ct).ConfigureAwait(false);
            var activeSnapshots = _engine.GetActiveSnapshots().ToList();
            if (_mediaEngine is not null)
            {
                activeSnapshots.AddRange(_mediaEngine.GetActiveMediaDownloads());
            }

            _uiDispatcher(() =>
            {
                var selectedId = SelectedDownload?.Id;
                var checkedIds = AllDownloads
                    .Where(static r => r.IsChecked)
                    .Select(static r => r.Id)
                    .ToHashSet(StringComparer.Ordinal);
                var previousQueue = string.IsNullOrWhiteSpace(SelectedQueueFilter) ? "All" : SelectedQueueFilter;

                // Clear selection before clearing ItemsSource so WPF DataGrid cleanly tears down RowDetailsTemplate.
                SelectedDownload = null;

                AllDownloads.Clear();
                foreach (var item in items)
                {
                    var row = new DownloadRowViewModel(item)
                    {
                        IsChecked = IsBulkSelectionMode && checkedIds.Contains(item.Id)
                    };
                    var activeSnap = activeSnapshots.FirstOrDefault(s => string.Equals(s.DownloadId, item.Id, StringComparison.Ordinal));
                    if (activeSnap is not null)
                    {
                        row.ApplySnapshot(activeSnap);
                    }

                    AllDownloads.Add(row);
                }

                _syncingFilters = true;
                try
                {
                    Queues.Clear();
                    Queues.Add(new DownloadQueue { Id = "All", Name = _localization.Get("Main_AllQueues") });
                    foreach (var q in queues)
                    {
                        Queues.Add(q);
                    }

                    SelectedQueueFilter = Queues.Any(q => string.Equals(q.Id, previousQueue, StringComparison.OrdinalIgnoreCase))
                        ? previousQueue
                        : "All";
                }
                finally
                {
                    _syncingFilters = false;
                }

                ApplyFilters();

                if (!string.IsNullOrWhiteSpace(selectedId))
                {
                    SelectedDownload = FilteredDownloads.FirstOrDefault(r => string.Equals(r.Id, selectedId, StringComparison.Ordinal));
                }
            });
        }
        finally
        {
            _loadLock.Release();
        }
    }

    partial void OnSelectedStatusOptionChanged(SidebarFilterOption? value)
    {
        if (_syncingFilters || value is null)
        {
            return;
        }

        _syncingFilters = true;
        try
        {
            SelectedMediaOption = null;
            SelectedTorrentOption = null;
            SelectedProtocolFilter = "All";
            SelectedStatusFilter = value.Key;
        }
        finally
        {
            _syncingFilters = false;
        }

        ApplyFilters();
    }

    partial void OnSelectedCategoryOptionChanged(SidebarFilterOption? value)
    {
        if (_syncingFilters || value is null)
        {
            return;
        }

        _syncingFilters = true;
        try
        {
            SelectedMediaOption = null;
            SelectedTorrentOption = null;
            SelectedProtocolFilter = "All";
            SelectedCategoryFilter = value.Key;
        }
        finally
        {
            _syncingFilters = false;
        }

        ApplyFilters();
    }

    partial void OnSelectedMediaOptionChanged(SidebarFilterOption? value)
    {
        if (_syncingFilters || value is null)
        {
            return;
        }

        _syncingFilters = true;
        try
        {
            SelectedTorrentOption = null;
            SelectedStatusFilter = "All";
            SelectedStatusOption = StatusFilterOptions.FirstOrDefault();
            SelectedCategoryFilter = "All";
            SelectedCategoryOption = CategoryFilterOptions.FirstOrDefault();
            SelectedProtocolFilter = "Media";
        }
        finally
        {
            _syncingFilters = false;
        }

        ApplyFilters();
    }

    partial void OnSelectedTorrentOptionChanged(SidebarFilterOption? value)
    {
        if (_syncingFilters || value is null)
        {
            return;
        }

        _syncingFilters = true;
        try
        {
            SelectedMediaOption = null;
            SelectedStatusFilter = "All";
            SelectedStatusOption = StatusFilterOptions.FirstOrDefault();
            SelectedCategoryFilter = "All";
            SelectedCategoryOption = CategoryFilterOptions.FirstOrDefault();
            SelectedProtocolFilter = "Torrent";
        }
        finally
        {
            _syncingFilters = false;
        }

        ApplyFilters();
    }

    partial void OnSelectedProtocolFilterChanged(string value)
    {
        if (!_syncingFilters)
        {
            _syncingFilters = true;
            try
            {
                SelectedMediaOption = string.Equals(value, "Media", StringComparison.OrdinalIgnoreCase)
                    ? MediaFilterOptions.FirstOrDefault()
                    : null;
                SelectedTorrentOption = string.Equals(value, "Torrent", StringComparison.OrdinalIgnoreCase)
                    ? TorrentFilterOptions.FirstOrDefault()
                    : null;
            }
            finally
            {
                _syncingFilters = false;
            }

            ApplyFilters();
        }
    }

    partial void OnSelectedStatusFilterChanged(string value)
    {
        if (!_syncingFilters)
        {
            _syncingFilters = true;
            try
            {
                SelectedStatusOption = StatusFilterOptions.FirstOrDefault(o => string.Equals(o.Key, value, StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                _syncingFilters = false;
            }

            ApplyFilters();
        }
    }

    partial void OnSelectedCategoryFilterChanged(string value)
    {
        if (!_syncingFilters)
        {
            _syncingFilters = true;
            try
            {
                SelectedCategoryOption = CategoryFilterOptions.FirstOrDefault(o => string.Equals(o.Key, value, StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                _syncingFilters = false;
            }

            ApplyFilters();
        }
    }

    partial void OnSelectedQueueFilterChanged(string value)
    {
        if (_syncingFilters)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            _syncingFilters = true;
            try
            {
                SelectedQueueFilter = "All";
            }
            finally
            {
                _syncingFilters = false;
            }
        }

        ApplyFilters();
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilters();

    partial void OnSelectedDownloadChanged(DownloadRowViewModel? value)
    {
        UrlJustCopied = false;
        if (value is null)
        {
            SelectedItemLogs.Clear();
            return;
        }

        _ = RefreshSelectedLogsAsync(value.Id);
        if (value.Chunks.Count == 0)
        {
            _ = RefreshSelectedChunksAsync(value);
        }
    }

    private async Task RefreshSelectedChunksAsync(DownloadRowViewModel row)
    {
        try
        {
            var persisted = await _downloadRepository.GetChunksAsync(row.Id).ConfigureAwait(false);
            _uiDispatcher(() =>
            {
                if (row.Chunks.Count == 0)
                {
                    row.ApplyPersistedChunks(persisted);
                }
            });
        }
        catch
        {
            // Ignore transient repository reads.
        }
    }

    public void ApplyFilters()
    {
        var selectedId = SelectedDownload?.Id;
        FilteredDownloads.Clear();
        foreach (var row in AllDownloads)
        {
            if (!MatchesFilters(row))
            {
                continue;
            }

            FilteredDownloads.Add(row);
        }

        if (!string.IsNullOrWhiteSpace(selectedId))
        {
            SelectedDownload = FilteredDownloads.FirstOrDefault(r => string.Equals(r.Id, selectedId, StringComparison.Ordinal));
        }

        UpdateFilterCounts();
        NotifyRowCheckedChanged();
    }

    public void HandleWindowHiddenToTray()
    {
        _ecoPowerService.SetBackgroundMode(true);
        _rawSpeedSamples.Clear();
        SpeedGraphPoints = [];
        SpeedGraphAreaPoints = [];
        SpeedSamples = Array.Empty<double>();
        SelectedItemLogs.Clear();
    }

    public void HandleWindowRestored()
    {
        _ecoPowerService.SetBackgroundMode(false);
        if (SelectedDownload is not null)
        {
            _ = RefreshSelectedLogsAsync(SelectedDownload.Id);
        }
    }

    internal void ApplySnapshotOnUi(EngineSnapshot snapshot)
    {
        var mediaSnapshots = _liveMediaSnapshots.Values.ToList();
        var combinedItems = new List<DownloadProgressSnapshot>(snapshot.Items.Count + mediaSnapshots.Count);
        combinedItems.AddRange(snapshot.Items);
        combinedItems.AddRange(mediaSnapshots);

        var combinedSpeed = snapshot.AggregateSpeedBytesPerSecond + mediaSnapshots.Sum(static s => s.SpeedBytesPerSecond);
        var combinedActiveCount = snapshot.ActiveDownloadCount + mediaSnapshots.Count;

        AggregateSpeedDisplay = combinedSpeed > 0
            ? DownloadRowViewModel.FormatSpeed(combinedSpeed)
            : "0 B/s";

        var mergedEngineSnapshot = mediaSnapshots.Count > 0
            ? new EngineSnapshot(combinedActiveCount, combinedSpeed, combinedItems)
            : snapshot;
        _miniWidgetViewModel.UpdateFromSnapshot(mergedEngineSnapshot, _ecoPowerService.CurrentProfile);

        var activeIds = new HashSet<string>(StringComparer.Ordinal);
        long totalBytes = 0;
        long downloadedBytes = 0;
        var hasMissingActiveRow = false;
        var statusChanged = false;

        foreach (var snap in combinedItems)
        {
            activeIds.Add(snap.DownloadId);
            if (snap.TotalBytes > 0)
            {
                totalBytes += snap.TotalBytes;
                downloadedBytes += Math.Min(snap.DownloadedBytes, snap.TotalBytes);
            }

            var row = AllDownloads.FirstOrDefault(r => string.Equals(r.Id, snap.DownloadId, StringComparison.Ordinal));
            if (row is not null)
            {
                var prevStatus = row.Status;
                row.ApplySnapshot(snap);
                if (prevStatus != row.Status)
                {
                    statusChanged = true;
                }
            }
            else
            {
                hasMissingActiveRow = true;
            }
        }

        var hadInactiveTransition = _lastActiveDownloadIds.Any(id => !activeIds.Contains(id));
        _lastActiveDownloadIds = activeIds;

        if (combinedActiveCount > 0)
        {
            if (totalBytes > 0)
            {
                TaskbarProgressState = TaskbarItemProgressState.Normal;
                TaskbarProgressValue = Math.Clamp((double)downloadedBytes / totalBytes, 0.0, 1.0);
            }
            else
            {
                TaskbarProgressState = TaskbarItemProgressState.Indeterminate;
                TaskbarProgressValue = 0;
            }

            if (hasMissingActiveRow || hadInactiveTransition)
            {
                _ = SyncNonActiveRowsFromRepositoryAsync(activeIds, combinedItems);
            }
        }
        else
        {
            TaskbarProgressState = TaskbarItemProgressState.None;
            TaskbarProgressValue = 0;
            _ = SyncNonActiveRowsFromRepositoryAsync(activeIds, combinedItems);
        }

        if (statusChanged)
        {
            ApplyFilters();
        }
        else
        {
            UpdateFilterCounts();
        }

        if (SelectedPerformanceMode == DownloadPerformanceMode.Auto)
        {
            var nowTicks = Environment.TickCount64;
            if (nowTicks - _lastAutoWorkloadRefreshTick >= 5000)
            {
                _lastAutoWorkloadRefreshTick = nowTicks;
                _ecoPowerService.RefreshPowerStatus();
                OnPropertyChanged(nameof(PerformanceModeTooltip));
            }
        }

        if (!_ecoPowerService.IsBackgroundMode && IsInspectorExpanded)
        {
            UpdateSpeedGraph(combinedSpeed);
        }
    }

    private async Task SyncNonActiveRowsFromRepositoryAsync(
        HashSet<string> activeIds,
        IReadOnlyList<DownloadProgressSnapshot>? liveSnapshots = null)
    {
        try
        {
            var all = await _downloadRepository.GetAllAsync().ConfigureAwait(false);
            var activeSnapshots = liveSnapshots ?? _engine.GetActiveSnapshots();

            _uiDispatcher(() =>
            {
                var changed = false;
                foreach (var item in all)
                {
                    if (_pendingDeletionIds.ContainsKey(item.Id))
                    {
                        continue;
                    }

                    var row = AllDownloads.FirstOrDefault(r => string.Equals(r.Id, item.Id, StringComparison.Ordinal));
                    if (row is null)
                    {
                        var inserted = new DownloadRowViewModel(item);
                        var activeSnap = activeSnapshots.FirstOrDefault(s => string.Equals(s.DownloadId, item.Id, StringComparison.Ordinal));
                        if (activeSnap is not null)
                        {
                            inserted.ApplySnapshot(activeSnap);
                        }

                        AllDownloads.Insert(0, inserted);
                        changed = true;
                        continue;
                    }

                    if (activeIds.Contains(item.Id))
                    {
                        continue;
                    }

                    var previousStatus = row.Status;
                    row.ApplyItem(item);
                    if (previousStatus != item.Status)
                    {
                        changed = true;
                        if (item.Status == DownloadStatus.Completed)
                        {
                            _notifications.ShowDownloadCompleted(item.Filename, item.FinalPath);
                        }
                        else if (item.Status == DownloadStatus.Failed)
                        {
                            _notifications.ShowDownloadFailed(item.Filename, item.ErrorMessage ?? "Download failed.");
                        }
                    }
                }

                if (changed)
                {
                    ApplyFilters();
                }
            });
        }
        catch
        {
            // Ignore transient shutdown repository reads.
        }
    }

    private async Task RefreshSelectedLogsAsync(string downloadId)
    {
        try
        {
            var logs = await _downloadRepository.GetLogsAsync(downloadId, 100).ConfigureAwait(false);
            _uiDispatcher(() =>
            {
                SelectedItemLogs.Clear();
                foreach (var entry in logs)
                {
                    SelectedItemLogs.Add(entry);
                }
            });
        }
        catch
        {
            // Ignore transient repository errors.
        }
    }

    private void UpdateSpeedGraph(double speedBytesPerSecond)
    {
        _rawSpeedSamples.Add(speedBytesPerSecond);
        if (_rawSpeedSamples.Count > MaxGraphSamples)
        {
            _rawSpeedSamples.RemoveAt(0);
        }

        var maxSpeed = Math.Max(1024.0, _rawSpeedSamples.Max());
        const double width = 320.0;
        const double height = 84.0;

        var points = new PointCollection(_rawSpeedSamples.Count);
        var areaPoints = new PointCollection(_rawSpeedSamples.Count + 2)
        {
            new(0, height)
        };
        var stepX = _rawSpeedSamples.Count > 1 ? width / (_rawSpeedSamples.Count - 1) : width;

        for (var i = 0; i < _rawSpeedSamples.Count; i++)
        {
            var x = i * stepX;
            var y = height - Math.Clamp((_rawSpeedSamples[i] / maxSpeed) * (height - 6.0), 0.0, height - 6.0) - 3.0;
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
        SpeedSamples = _rawSpeedSamples.ToArray();
    }

    private void UpdateFilterCounts()
    {
        TotalDownloadCount = AllDownloads.Count;
        ActiveDownloadCount = AllDownloads.Count(static r => r.Status == DownloadStatus.Downloading);

        foreach (var opt in StatusFilterOptions)
        {
            opt.Count = string.Equals(opt.Key, "All", StringComparison.OrdinalIgnoreCase)
                ? AllDownloads.Count
                : AllDownloads.Count(r => string.Equals(r.Status.ToString(), opt.Key, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var opt in CategoryFilterOptions)
        {
            if (string.Equals(opt.Key, "All", StringComparison.OrdinalIgnoreCase))
            {
                opt.Count = AllDownloads.Count;
            }
            else if (string.Equals(opt.Key, "Torrents", StringComparison.OrdinalIgnoreCase))
            {
                opt.Count = AllDownloads.Count(static r => r.Protocol == DownloadProtocol.Torrent);
            }
            else
            {
                opt.Count = AllDownloads.Count(r => string.Equals(r.Category, opt.Key, StringComparison.OrdinalIgnoreCase));
            }
        }

        foreach (var opt in MediaFilterOptions)
        {
            opt.Count = AllDownloads.Count(static r => r.Protocol == DownloadProtocol.Media);
        }

        foreach (var opt in TorrentFilterOptions)
        {
            opt.Count = AllDownloads.Count(static r => r.Protocol == DownloadProtocol.Torrent);
        }
    }

    private bool MatchesFilters(DownloadRowViewModel row)
    {
        if (!string.Equals(SelectedProtocolFilter, "All", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(SelectedProtocolFilter, "Media", StringComparison.OrdinalIgnoreCase) &&
                row.Protocol != DownloadProtocol.Media)
            {
                return false;
            }

            if (string.Equals(SelectedProtocolFilter, "Torrent", StringComparison.OrdinalIgnoreCase) &&
                row.Protocol != DownloadProtocol.Torrent)
            {
                return false;
            }
        }

        if (!string.Equals(SelectedStatusFilter, "All", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(row.Status.ToString(), SelectedStatusFilter, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (!string.Equals(SelectedCategoryFilter, "All", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(SelectedCategoryFilter, "Torrents", StringComparison.OrdinalIgnoreCase))
            {
                if (row.Protocol != DownloadProtocol.Torrent)
                {
                    return false;
                }
            }
            else if (!string.Equals(row.Category, SelectedCategoryFilter, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(SelectedQueueFilter) &&
            !string.Equals(SelectedQueueFilter, "All", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(row.QueueId, SelectedQueueFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            var q = SearchQuery.Trim();
            if (!row.Filename.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !row.Url.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private void OnEngineSnapshotUpdated(object? sender, EngineSnapshot snapshot)
    {
        _snapshotThrottler.TrySubmit(snapshot);
    }

    private void OnTorrentProgressUpdated(object? sender, TorrentProgressSnapshot snapshot)
    {
        _uiDispatcher(() =>
        {
            var row = AllDownloads.FirstOrDefault(r => string.Equals(r.Id, snapshot.DownloadId, StringComparison.Ordinal));
            if (row is not null)
            {
                row.ApplyTorrentSnapshot(snapshot);
            }
        });
    }

    private void OnMediaProgressUpdated(object? sender, DownloadProgressSnapshot snapshot)
    {
        var isActive = snapshot.Status is DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.PostProcessing;
        if (isActive)
        {
            _liveMediaSnapshots[snapshot.DownloadId] = snapshot;
        }
        else
        {
            _liveMediaSnapshots.TryRemove(snapshot.DownloadId, out _);
        }

        _uiDispatcher(() => ApplyMediaSnapshotOnUi(snapshot, isActive));
    }

    private void ApplyMediaSnapshotOnUi(DownloadProgressSnapshot snapshot, bool isActive)
    {
        var row = AllDownloads.FirstOrDefault(r => string.Equals(r.Id, snapshot.DownloadId, StringComparison.Ordinal));
        var statusChanged = false;
        if (row is not null)
        {
            var prevStatus = row.Status;
            row.ApplySnapshot(snapshot);
            statusChanged = prevStatus != row.Status;
            if (statusChanged && !isActive)
            {
                if (snapshot.Status == DownloadStatus.Completed)
                {
                    _notifications.ShowDownloadCompleted(snapshot.Filename, row.FinalPath);
                }
                else if (snapshot.Status == DownloadStatus.Failed)
                {
                    _notifications.ShowDownloadFailed(snapshot.Filename, snapshot.ErrorMessage ?? "Media download failed.");
                }
            }
        }
        else
        {
            var now = Environment.TickCount64;
            if (now - _lastMediaSyncRequestTick >= 250 || !isActive)
            {
                _lastMediaSyncRequestTick = now;
                var liveList = _engine.GetActiveSnapshots().Concat(_liveMediaSnapshots.Values).ToList();
                var activeIds = liveList.Select(static s => s.DownloadId).ToHashSet(StringComparer.Ordinal);
                _ = SyncNonActiveRowsFromRepositoryAsync(activeIds, liveList);
            }
        }

        var engineActive = _engine.GetActiveSnapshots();
        var mediaActive = _liveMediaSnapshots.Values.ToList();
        var combinedItems = engineActive.Concat(mediaActive).ToList();
        var combinedSpeed = combinedItems.Sum(static s => s.SpeedBytesPerSecond);
        var combinedActiveCount = combinedItems.Count;

        AggregateSpeedDisplay = combinedSpeed > 0
            ? DownloadRowViewModel.FormatSpeed(combinedSpeed)
            : "0 B/s";

        _miniWidgetViewModel.UpdateFromSnapshot(
            new EngineSnapshot(combinedActiveCount, combinedSpeed, combinedItems),
            _ecoPowerService.CurrentProfile);

        if (combinedActiveCount > 0)
        {
            long totalBytes = 0;
            long downloadedBytes = 0;
            foreach (var s in combinedItems)
            {
                if (s.TotalBytes > 0)
                {
                    totalBytes += s.TotalBytes;
                    downloadedBytes += Math.Min(s.DownloadedBytes, s.TotalBytes);
                }
            }

            if (totalBytes > 0)
            {
                TaskbarProgressState = TaskbarItemProgressState.Normal;
                TaskbarProgressValue = Math.Clamp((double)downloadedBytes / totalBytes, 0.0, 1.0);
            }
            else
            {
                TaskbarProgressState = TaskbarItemProgressState.Indeterminate;
                TaskbarProgressValue = 0;
            }
        }
        else
        {
            TaskbarProgressState = TaskbarItemProgressState.None;
            TaskbarProgressValue = 0;
        }

        if (statusChanged)
        {
            ApplyFilters();
        }
        else
        {
            UpdateFilterCounts();
        }

        if (!_ecoPowerService.IsBackgroundMode && IsInspectorExpanded)
        {
            UpdateSpeedGraph(combinedSpeed);
        }
    }

    private void OnEcoPolicyChanged(object? sender, EcoPolicy policy)
    {
        _uiDispatcher(() =>
        {
            if (SelectedPerformanceMode != _settings.PerformanceMode)
            {
                SelectedPerformanceMode = _settings.PerformanceMode;
            }

            _miniWidgetViewModel.SyncModeFromSettings();
            UpdatePowerBadge(policy);
        });
    }

    private void OnClipboardUrlsDetected(object? sender, ClipboardUrlDetectedEventArgs e)
    {
        if (!_settings.EnableClipboardMonitor || e.Urls.Count == 0)
        {
            return;
        }

        _uiDispatcher(() => _navigator.ShowAddDownloadDialog(e.Urls[0]));
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        _uiDispatcher(() =>
        {
            foreach (var opt in StatusFilterOptions)
            {
                opt.Label = _localization.Get(opt.LabelKey);
            }

            foreach (var opt in CategoryFilterOptions)
            {
                opt.Label = _localization.Get(opt.LabelKey);
            }

            foreach (var opt in MediaFilterOptions)
            {
                opt.Label = _localization.Get(opt.LabelKey);
            }

            foreach (var opt in TorrentFilterOptions)
            {
                opt.Label = _localization.Get(opt.LabelKey);
            }

            var allQueue = Queues.FirstOrDefault(static q => string.Equals(q.Id, "All", StringComparison.OrdinalIgnoreCase));
            if (allQueue is not null)
            {
                allQueue.Name = _localization.Get("Main_AllQueues");
            }

            UpdatePowerBadge(_ecoPowerService.CurrentPolicy);
            OnPropertyChanged(nameof(SegmentViewToggleLabel));
            OnPropertyChanged(nameof(SegmentTrayToggleTooltip));
            OnPropertyChanged(nameof(CopyUrlButtonLabel));
            OnPropertyChanged(nameof(AvailableUpdateBannerText));
            OnPropertyChanged(nameof(AvailableUpdateTooltip));
        });
    }

    private void UpdatePowerBadge(EcoPolicy policy)
    {
        PowerProfileBadge = policy.Profile switch
        {
            PowerProfile.BatterySaver => _localization.Get("Power_BatterySaver"),
            PowerProfile.Battery => _localization.Get("Power_Battery"),
            _ => _localization.Get("Power_Ac")
        };
        OnPropertyChanged(nameof(PerformanceModeTooltip));
    }

    [RelayCommand]
    private void AddUrl()
    {
        _navigator.ShowAddDownloadDialog();
        _ = LoadAsync();
    }

    [RelayCommand]
    private async Task StartSelectedAsync()
    {
        var targets = GetActionTargetRows();
        if (targets.Count == 0)
        {
            return;
        }

        foreach (var row in targets)
        {
            try
            {
                if (row.Protocol == DownloadProtocol.Torrent && _torrentEngine is not null)
                {
                    await _torrentEngine.ResumeTorrentAsync(row.Id).ConfigureAwait(false);
                }
                else if (row.Protocol == DownloadProtocol.Media)
                {
                    if (targets.Count == 1)
                    {
                        _uiDispatcher(() => _navigator.ShowMediaDownloadDialog(row.Url));
                        return;
                    }
                }
                else
                {
                    await _engine.ResumeAsync(row.Id).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _notifications.ShowDownloadFailed(row.Filename, ex.Message);
            }
        }

        await LoadAsync().ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task PauseSelectedAsync()
    {
        var targets = GetActionTargetRows();
        if (targets.Count == 0)
        {
            return;
        }

        foreach (var row in targets)
        {
            try
            {
                if (row.Protocol == DownloadProtocol.Torrent && _torrentEngine is not null)
                {
                    await _torrentEngine.PauseTorrentAsync(row.Id).ConfigureAwait(false);
                }
                else if (row.Protocol == DownloadProtocol.Media && _mediaEngine is not null)
                {
                    _mediaEngine.CancelActiveMediaDownload(row.Id);
                }
                else
                {
                    await _engine.PauseAsync(row.Id).ConfigureAwait(false);
                }
            }
            catch
            {
                // Keep UI responsive on transient pause failures.
            }
        }

        await LoadAsync().ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task StopAllAsync()
    {
        try
        {
            await _engine.PauseAllAsync().ConfigureAwait(false);
            _mediaEngine?.CancelAllActiveMediaDownloads();

            if (_torrentEngine is not null)
            {
                var torrentTasks = _torrentEngine.GetActiveTorrents()
                    .Select(t => _torrentEngine.PauseTorrentAsync(t.DownloadId))
                    .ToArray();
                if (torrentTasks.Length > 0)
                {
                    await Task.WhenAll(torrentTasks).ConfigureAwait(false);
                }
            }

            await LoadAsync().ConfigureAwait(false);
        }
        catch
        {
            // Keep UI responsive even if an active session was concurrently removed.
        }
    }

    [RelayCommand]
    private void OpenSelectedFile()
    {
        if (SelectedDownload is not null)
        {
            _navigator.OpenFile(SelectedDownload.FinalPath);
        }
    }

    [RelayCommand]
    private void OpenSelectedFolder()
    {
        if (SelectedDownload is not null)
        {
            _navigator.OpenContainingFolder(SelectedDownload.FinalPath);
        }
    }

    [RelayCommand]
    private void OpenTaskDetails()
    {
        if (SelectedDownload is not null)
        {
            _navigator.ShowTaskDetailsWindow(SelectedDownload.Id);
        }
    }

    [RelayCommand]
    private async Task RefreshSelectedAddressAsync()
    {
        if (SelectedDownload is null || SelectedDownload.Protocol == DownloadProtocol.Torrent)
        {
            return;
        }

        if (_navigator.ShowRefreshAddressDialog(SelectedDownload.Id))
        {
            await LoadAsync().ConfigureAwait(false);
        }
    }

    [RelayCommand]
    private Task RemoveSelectedAsync() => DeleteSelectedCoreAsync(deleteFiles: false);

    [RelayCommand]
    private Task DeleteSelectedWithFileAsync() => DeleteSelectedCoreAsync(deleteFiles: true);

    private async Task DeleteSelectedCoreAsync(bool deleteFiles)
    {
        var targets = GetActionTargetRows();
        if (targets.Count == 0)
        {
            return;
        }

        foreach (var row in targets)
        {
            _pendingDeletionIds.TryAdd(row.Id, 0);
        }

        // Immediately detach selection and remove rows on UI thread so WPF DataGrid RowDetails
        // tears down cleanly without freezing while multi-GB files & sockets clean up in background.
        _uiDispatcher(() =>
        {
            foreach (var row in targets)
            {
                if (ReferenceEquals(SelectedDownload, row))
                {
                    SelectedDownload = null;
                }

                FilteredDownloads.Remove(row);
                AllDownloads.Remove(row);
            }

            UpdateFilterCounts();
            NotifyRowCheckedChanged();
        });

        var hadError = false;
        foreach (var row in targets)
        {
            try
            {
                if (row.Protocol == DownloadProtocol.Torrent && _torrentEngine is not null)
                {
                    await _torrentEngine.StopAndRemoveTorrentAsync(row.Id, deleteFiles: deleteFiles).ConfigureAwait(false);
                }
                else if (row.Protocol == DownloadProtocol.Media && _mediaEngine is not null)
                {
                    _mediaEngine.CancelActiveMediaDownload(row.Id);
                    if (deleteFiles && !string.IsNullOrWhiteSpace(row.FinalPath) && File.Exists(row.FinalPath))
                    {
                        try
                        {
                            File.Delete(row.FinalPath);
                        }
                        catch (IOException)
                        {
                            // Ignore locked media file.
                        }
                    }
                }
                else
                {
                    await _engine.CancelAsync(row.Id, deleteFiles: deleteFiles).ConfigureAwait(false);
                }

                await _downloadRepository.DeleteAsync(row.Id).ConfigureAwait(false);
            }
            catch
            {
                hadError = true;
            }
            finally
            {
                _pendingDeletionIds.TryRemove(row.Id, out _);
            }
        }

        if (hadError)
        {
            await LoadAsync().ConfigureAwait(false);
        }
    }

    [RelayCommand]
    private async Task SetPerformanceModeAsync(string? modeName)
    {
        if (string.IsNullOrWhiteSpace(modeName) ||
            !Enum.TryParse<DownloadPerformanceMode>(modeName, ignoreCase: true, out var mode))
        {
            return;
        }

        _settings.ApplyPerformanceMode(mode);
        SelectedPerformanceMode = mode;
        _ecoPowerService.RefreshPowerStatus();

        if (_settingsStore is not null)
        {
            try
            {
                await _settingsStore.SaveAsync(_settings).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // Keep live mode active even if disk config is momentarily locked.
            }
        }
    }

    [RelayCommand]
    private void OpenUpdatesFromBanner()
    {
        _navigator.ShowSettingsWindow(initialTabIndex: 5);
    }

    private void OnGlobalAppearanceChanged(object? sender, EventArgs e)
    {
        var style = SpeedChartStyleExtensions.Parse(_settings.ChartStyle);
        _uiDispatcher(() => ActiveChartStyle = style);
    }

    [RelayCommand]
    private void OpenSettings()
    {
        _navigator.ShowSettingsWindow();
        ShowSpeedGraph = _settings.ShowSpeedGraphInInspector;
        IsMiniWidgetVisible = _settings.EnableMiniWidget;
        IsDropZoneVisible = _settings.EnableDropZone;
        SelectedPerformanceMode = _settings.PerformanceMode;
        ActiveChartStyle = SpeedChartStyleExtensions.Parse(_settings.ChartStyle);
    }

    [RelayCommand]
    private void OpenMediaDownload()
    {
        _navigator.ShowMediaDownloadDialog();
        _ = LoadAsync();
    }

    [RelayCommand]
    private void OpenMediaConverter()
    {
        _navigator.ShowMediaConverterWindow();
    }

    [RelayCommand]
    private void ConvertSelectedFiles()
    {
        var targets = GetActionTargetRows();
        var paths = targets
            .Select(static r => r.FinalPath)
            .Where(static p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        _navigator.ShowMediaConverterWindow(paths.Count > 0 ? paths : null);
    }

    [RelayCommand]
    private void OpenTorrentDialog()
    {
        _navigator.ShowTorrentSelectionDialog();
        _ = LoadAsync();
    }

    [RelayCommand]
    private void EditSelectedTorrentFiles()
    {
        if (SelectedDownload is null || SelectedDownload.Protocol != DownloadProtocol.Torrent)
        {
            return;
        }

        _navigator.ShowTorrentFilesDialog(SelectedDownload.Id, SelectedDownload.Filename);
        _ = LoadAsync();
    }

    [RelayCommand]
    private void OpenBatchDownload()
    {
        _navigator.ShowBatchDownloadDialog();
        _ = LoadAsync();
    }

    [RelayCommand]
    private void OpenQueueManager()
    {
        _navigator.ShowQueueManagerWindow();
        _ = LoadAsync();
    }

    [RelayCommand]
    private void OpenCategoryRules()
    {
        _navigator.ShowCategoryRulesWindow();
    }

    [RelayCommand]
    private void ToggleMiniWidget()
    {
        IsMiniWidgetVisible = !IsMiniWidgetVisible;
        _settings.EnableMiniWidget = IsMiniWidgetVisible;
        _navigator.SetMiniWidgetVisible(IsMiniWidgetVisible);
    }

    [RelayCommand]
    private void ToggleDropZone()
    {
        IsDropZoneVisible = !IsDropZoneVisible;
        _settings.EnableDropZone = IsDropZoneVisible;
        _navigator.SetDropZoneVisible(IsDropZoneVisible);
    }

    [RelayCommand]
    private void ToggleInspector()
    {
        IsInspectorExpanded = !IsInspectorExpanded;
    }

    [RelayCommand]
    private void ToggleSegmentTray()
    {
        IsSegmentTrayExpanded = !IsSegmentTrayExpanded;
    }

    [RelayCommand]
    private async Task ToggleSegmentViewAsync()
    {
        IsCompactSegmentView = !IsCompactSegmentView;
        _settings.CompactSegmentView = IsCompactSegmentView;
        if (_settingsStore is not null)
        {
            try
            {
                await _settingsStore.SaveAsync(_settings).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // Keep UI toggle responsive even if config file is momentarily busy.
            }
        }
    }

    [RelayCommand]
    private async Task PreviewSelectedHttpVideoAsync()
    {
        var selected = SelectedDownload;
        if (selected is null || _partPreviewServer is null || !_settings.EnableHttpSequentialPreview)
        {
            return;
        }

        try
        {
            await _engine.SetSequentialModeAsync(selected.Id, sequentialMode: true).ConfigureAwait(false);
            var previewUrl = await _partPreviewServer.GetPreviewUrlAsync(selected.Id).ConfigureAwait(false);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(previewUrl)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _notifications.ShowDownloadFailed(selected.Filename, $"Không mở được xem trước HTTP: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task CopySelectedUrlAsync()
    {
        var url = SelectedDownload?.Url;
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            Clipboard.SetText(url);
            UrlJustCopied = true;
            await Task.Delay(1800).ConfigureAwait(false);
            _uiDispatcher(() => UrlJustCopied = false);
        }
        catch
        {
            // Ignore clipboard contention.
        }
    }

    private static void DefaultWpfDispatch(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        if (!dispatcher.HasShutdownStarted)
        {
            _ = dispatcher.InvokeAsync(action);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _engine.SnapshotUpdated -= OnEngineSnapshotUpdated;
        _ecoPowerService.PolicyChanged -= OnEcoPolicyChanged;
        _clipboardMonitor.UrlsDetected -= OnClipboardUrlsDetected;
        _localization.LanguageChanged -= OnLanguageChanged;
        ThemeManagerService.GlobalAppearanceChanged -= OnGlobalAppearanceChanged;
        if (_torrentEngine is not null)
        {
            _torrentEngine.TorrentProgressUpdated -= OnTorrentProgressUpdated;
        }

        if (_mediaEngine is not null)
        {
            _mediaEngine.MediaProgressUpdated -= OnMediaProgressUpdated;
        }

        _snapshotThrottler.Dispose();
        _loadLock.Dispose();
    }
}
