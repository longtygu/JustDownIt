using System.Globalization;
using System.Windows;
using JustDownIt.Core;
using JustDownIt.Core.Abstractions;
using JustDownIt.Core.Engine;
using JustDownIt.Core.Models;
using JustDownIt.Core.Updates;
using JustDownIt.Data;
using JustDownIt.Desktop.Localization;
using JustDownIt.Desktop.Services;
using JustDownIt.Desktop.ViewModels;
using JustDownIt.Desktop.Views;
using JustDownIt.WebApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace JustDownIt.Desktop;

public partial class App : Application, IDisposable
{
    private SingleInstanceGuard? _singleInstanceGuard;
    private ServiceProvider? _serviceProvider;
    private ITrayIconService? _trayIconService;
    private IDownloadEngine? _subscribedEngine;
    private EventHandler<EngineSnapshot>? _traySnapshotHandler;
    private long _lastTrayTooltipTick;
    private int _servicesShutDown;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error(args.Exception, "Unhandled UI dispatcher exception caught.");
            if (MainWindow is null)
            {
                // Startup failed before MainWindow was created: never stay alive as a headless ghost process.
                MessageBox.Show(
                    $"JustDownIt failed to start:\n\n{args.Exception.Message}",
                    "JustDownIt Startup Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                args.Handled = true;
                _singleInstanceGuard?.Dispose();
                _singleInstanceGuard = null;
                Shutdown(1);
                return;
            }

            args.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error(args.Exception, "Unobserved background task exception caught.");
            args.SetObserved();
        };

        try
        {
            await InitializeApplicationAsync(e);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Fatal startup error in JustDownIt.");
            MessageBox.Show(
                $"JustDownIt failed to start:\n\n{ex.Message}",
                "JustDownIt Startup Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            _singleInstanceGuard?.Dispose();
            _singleInstanceGuard = null;
            Shutdown(1);
        }
    }

    private async Task InitializeApplicationAsync(StartupEventArgs e)
    {

        _singleInstanceGuard = new SingleInstanceGuard();
        if (!_singleInstanceGuard.IsPrimaryInstance)
        {
            _singleInstanceGuard.SignalExistingInstance();
            _singleInstanceGuard.Dispose();
            _singleInstanceGuard = null;
            Shutdown(0);
            return;
        }

        var baseDir = AppPaths.GetBaseDirectory();
        var logsDir = AppPaths.GetLogsDirectory(baseDir);
        System.IO.Directory.CreateDirectory(logsDir);

        var settingsStore = new PortableSettingsStore(AppPaths.GetConfigFilePath(baseDir));
        var settings = await settingsStore.LoadAsync();

        var loggingLevelSwitch = new LoggingLevelSwitch(
            settings.EnableDetailedActivityLog ? LogEventLevel.Debug : LogEventLevel.Information);

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.ControlledBy(loggingLevelSwitch)
            .WriteTo.File(
                System.IO.Path.Combine(logsDir, "justdownit-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                formatProvider: CultureInfo.InvariantCulture)
            .CreateLogger();

        var services = new ServiceCollection();
        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.AddSerilog(Log.Logger, dispose: true);
        });

        services.AddSingleton(loggingLevelSwitch);
        services.AddSingleton(settingsStore);
        services.AddJustDownItCore(settings);
        services.AddJustDownItData(AppPaths.GetDatabaseFilePath(baseDir));
        services.AddJustDownItWebApi();

        // Desktop services
        services.AddSingleton<ILocalizationService>(_ => LocalizationManager.Instance);
        services.AddSingleton<IClipboardMonitorService, ClipboardMonitorService>();
        services.AddSingleton<INamedPipeIpcServer, NamedPipeIpcServer>();
        services.AddSingleton<INativeMessagingInstaller, NativeMessagingInstaller>();
        services.AddSingleton<IDiagnosticsService, DiagnosticsService>();
        services.AddSingleton<ThemeManagerService>();
        services.AddSingleton<INotificationService, ToastNotificationService>();
        services.AddSingleton<IStartupRegistryService, StartupRegistryService>();
        services.AddSingleton<ITrayIconService, TrayIconService>();
        services.AddSingleton<IWindowNavigator, WindowNavigator>();

        // ViewModels
        services.AddSingleton<MiniWidgetViewModel>();
        services.AddSingleton<MainViewModel>();
        services.AddTransient<AddDownloadViewModel>();
        services.AddTransient<MediaDownloadViewModel>();
        services.AddTransient<MediaConverterViewModel>();
        services.AddTransient<TorrentSelectionViewModel>();
        services.AddTransient<BatchDownloadViewModel>();
        services.AddTransient<QueueManagerViewModel>();
        services.AddTransient<CategoryRulesViewModel>();
        services.AddTransient<PowerCountdownViewModel>();
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<DonateViewModel>();
        services.AddTransient<TaskDetailsViewModel>();
        services.AddTransient<RefreshAddressViewModel>();
        services.AddTransient<DropZoneViewModel>();
        services.AddTransient<BrowserDownloadPopupViewModel>();

        // Views
        services.AddSingleton<MainWindow>();
        services.AddSingleton<TaskbarMiniWidgetWindow>();
        services.AddSingleton<DropZoneWindow>();

        _serviceProvider = services.BuildServiceProvider();

        var migrator = _serviceProvider.GetRequiredService<DatabaseMigrator>();
        await migrator.MigrateAsync();

        var engine = _serviceProvider.GetRequiredService<IDownloadEngine>();
        await engine.InitializeAsync();

        var torrentEngine = _serviceProvider.GetRequiredService<ITorrentEngine>();
        await torrentEngine.InitializeAsync();

        var localization = _serviceProvider.GetRequiredService<ILocalizationService>();
        localization.SetLanguage(settings.Language);

        var themeManager = _serviceProvider.GetRequiredService<ThemeManagerService>();
        themeManager.ApplyAppearance(settings);

        if (!settings.LegalNoticeAccepted)
        {
            var legalDialog = new LegalNoticeWindow(themeManager);
            var accepted = legalDialog.ShowDialog() == true;
            if (!accepted)
            {
                ShutdownApplication();
                return;
            }

            settings.LegalNoticeAccepted = true;
            try
            {
                await settingsStore.SaveAsync(settings);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not persist LegalNoticeAccepted flag.");
            }
        }

        var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
        MainWindow = mainWindow;

        var navigator = _serviceProvider.GetRequiredService<IWindowNavigator>();
        var mainVm = _serviceProvider.GetRequiredService<MainViewModel>();
        var ecoPower = _serviceProvider.GetRequiredService<IEcoPowerService>();
        var clipboard = _serviceProvider.GetRequiredService<IClipboardMonitorService>();
        var queueManager = _serviceProvider.GetRequiredService<IQueueManager>();
        var scheduler = _serviceProvider.GetRequiredService<ISchedulerService>();
        var ipcServer = _serviceProvider.GetRequiredService<INamedPipeIpcServer>();
        var trayIcon = _serviceProvider.GetRequiredService<ITrayIconService>();
        _trayIconService = trayIcon;

        queueManager.QueueCompleted += (_, args) =>
        {
            Dispatcher.InvokeAsync(() => navigator.ShowPowerCountdownDialog(args.Action));
        };
        ipcServer.DownloadIntercepted += (_, args) =>
        {
            Dispatcher.InvokeAsync(() => navigator.ShowBrowserDownloadPopup(args));
        };
        ipcServer.MediaDownloadRequested += (_, args) =>
        {
            var preset = args.FormatPreset?.Trim().ToLowerInvariant();
            var mediaEngine = _serviceProvider?.GetService<IMediaEngine>();
            var isAudioSource = string.Equals(args.StreamType, "audio", StringComparison.OrdinalIgnoreCase) ||
                                JustDownIt.Core.Media.YtDlpMediaEngine.IsAudioPlatformOrFileUrl(args.Url);
            var isQuickPreset = preset is "best" or "1080p" or "720p" or "mp3" or "m4a" or "flac";
            var audioFmt = preset is "mp3" or "m4a" or "flac"
                ? preset
                : (isAudioSource && preset == "best" ? "mp3" : null);
            var toolsReady = mediaEngine is not null &&
                             mediaEngine.IsYtDlpAvailable &&
                             (audioFmt is null || mediaEngine.IsFfmpegAvailable);

            if (isQuickPreset && toolsReady)
            {
                var notifications = _serviceProvider?.GetService<INotificationService>();
                var formatId = audioFmt is null ? preset : null;
                _ = Task.Run(async () =>
                {
                    var refreshedOnStart = false;
                    var progress = new Progress<MediaProgressUpdate>(_update =>
                    {
                        if (!refreshedOnStart)
                        {
                            refreshedOnStart = true;
                            _ = mainVm.LoadAsync();
                        }
                    });

                    try
                    {
                        var item = await mediaEngine!.DownloadMediaAsync(
                            new MediaDownloadRequest(
                                Url: args.Url,
                                SaveDirectory: settings.DefaultDownloadDirectory,
                                FormatId: formatId,
                                AudioExtractFormat: audioFmt,
                                Cookies: args.Cookies,
                                Referer: args.Referer,
                                UserAgent: args.UserAgent,
                                SuggestedTitle: args.Title,
                                IsAudioOnly: isAudioSource || audioFmt is not null),
                            progress).ConfigureAwait(false);

                        await mainVm.LoadAsync().ConfigureAwait(false);

                        if (item.Status == DownloadStatus.Completed)
                        {
                            notifications?.ShowDownloadCompleted(item.Filename, item.FinalPath);
                        }
                        else if (item.Status == DownloadStatus.Failed)
                        {
                            notifications?.ShowDownloadFailed(item.Filename, item.ErrorMessage ?? "Media download failed.");
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Quick overlay media download failed for {Url}", args.Url);
                        await mainVm.LoadAsync().ConfigureAwait(false);
                        notifications?.ShowDownloadFailed(args.Title ?? "Video", ex.Message);
                    }
                });
                return;
            }

            Dispatcher.InvokeAsync(() => navigator.ShowMediaDownloadDialog(args));
        };
        if (_singleInstanceGuard is not null)
        {
            _singleInstanceGuard.ActivationRequested += (_, _) =>
            {
                Dispatcher.InvokeAsync(() => navigator.ShowMainWindow());
            };
        }
        scheduler.Start();
        ipcServer.Start();

        // Automatically keep staged browser extension files & Native Messaging manifests synced after app updates,
        // and prune old per-download SQLite logs so the database stays lean over long-term 24/7 operation.
        _ = Task.Run(async () =>
        {
            _serviceProvider?.GetService<INativeMessagingInstaller>()?.SyncExtensionAndHostOnStartup();
            try
            {
                if (_serviceProvider?.GetService<IDownloadRepository>() is { } repo)
                {
                    await repo.PruneOldLogsAsync(maxLogsPerDownload: 500).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Startup SQLite log prune skipped.");
            }
        });

        if (settings.RemoteWebApiEnabled && !string.IsNullOrWhiteSpace(settings.RemoteWebApiKey))
        {
            try
            {
                var webHost = _serviceProvider.GetRequiredService<IRemoteWebHostService>();
                await webHost.StartAsync(settings.RemoteWebApiBindAddress, settings.RemoteWebApiPort, settings.RemoteWebApiKey);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Remote Web API host failed to start on {Bind}:{Port}; continuing desktop startup.",
                    settings.RemoteWebApiBindAddress,
                    settings.RemoteWebApiPort);
            }
        }

        if (settings.EnableClipboardMonitor)
        {
            clipboard.Start();
        }

        SetupSystemTray(trayIcon, navigator, mainVm, engine);

        if (settings.EnableMiniWidget)
        {
            navigator.SetMiniWidgetVisible(true);
        }

        if (settings.EnableDropZone)
        {
            navigator.SetDropZoneVisible(true);
        }

        var startMinimized = e.Args.Any(static a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        if (startMinimized)
        {
            ecoPower.SetBackgroundMode(true);
        }
        else
        {
            mainWindow.Show();
        }

        if (settings.AutoCheckForUpdates)
        {
            var updater = _serviceProvider.GetService<IAppUpdater>();
            var notifications = _serviceProvider.GetService<INotificationService>();
            if (updater is not null && notifications is not null)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(4)).ConfigureAwait(false);
                        var info = await updater.CheckForUpdateAsync().ConfigureAwait(false);
                        if (info.IsUpdateAvailable)
                        {
                            mainVm.NotifyUpdateAvailable(info.LatestVersion);
                            notifications.ShowUpdateAvailable(info.LatestVersion, info.ReleasePageUrl);
                        }
                    }
                    catch
                    {
                        // Silent background update check.
                    }
                });
            }
        }
    }

    private void SetupSystemTray(
        ITrayIconService trayIcon,
        IWindowNavigator navigator,
        MainViewModel mainVm,
        IDownloadEngine engine)
    {
        trayIcon.OpenRequested += (_, _) => navigator.ShowMainWindow();
        trayIcon.AddDownloadRequested += (_, _) => navigator.ShowAddDownloadDialog();
        trayIcon.PauseAllRequested += (_, _) => mainVm.StopAllCommand.Execute(null);
        trayIcon.ToggleMiniWidgetRequested += (_, _) => mainVm.ToggleMiniWidgetCommand.Execute(null);
        trayIcon.ToggleDropZoneRequested += (_, _) => mainVm.ToggleDropZoneCommand.Execute(null);
        trayIcon.ExitRequested += (_, _) => ShutdownApplication();
        trayIcon.Initialize();

        _subscribedEngine = engine;
        _traySnapshotHandler = (_, snap) =>
        {
            var now = Environment.TickCount64;
            var prev = Interlocked.Read(ref _lastTrayTooltipTick);
            if (now - prev < 1000 || Interlocked.CompareExchange(ref _lastTrayTooltipTick, now, prev) != prev)
            {
                return;
            }

            var tooltip = snap.ActiveDownloadCount > 0
                ? $"JustDownIt — {snap.ActiveDownloadCount} · {DownloadRowViewModel.FormatSpeed(snap.AggregateSpeedBytesPerSecond)}"
                : "JustDownIt";
            _ = Dispatcher.InvokeAsync(() => _trayIconService?.UpdateTooltip(tooltip));
        };
        engine.SnapshotUpdated += _traySnapshotHandler;
    }

    public void Dispose()
    {
        if (_subscribedEngine is not null && _traySnapshotHandler is not null)
        {
            _subscribedEngine.SnapshotUpdated -= _traySnapshotHandler;
            _subscribedEngine = null;
            _traySnapshotHandler = null;
        }

        _singleInstanceGuard?.Dispose();
        _singleInstanceGuard = null;
        _trayIconService?.Dispose();
        _trayIconService = null;
        _serviceProvider?.Dispose();
        _serviceProvider = null;
        GC.SuppressFinalize(this);
    }

    public void ShutdownApplication()
    {
        _ = ShutdownApplicationAsync();
    }

    private async Task ShutdownApplicationAsync()
    {
        _trayIconService?.Dispose();
        _trayIconService = null;

        _serviceProvider?.GetService<IWindowNavigator>()?.CloseAuxiliaryWindows();

        if (MainWindow is MainWindow main)
        {
            main.ForceCloseForShutdown();
        }

        await ShutdownServicesCoreAsync().ConfigureAwait(true);
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // OnExit in WPF is synchronous: run bounded cleanup on thread-pool so SQLite WAL/engine/logs flush cleanly
        // even when Windows or window-close triggers exit directly without ShutdownApplication().
        try
        {
            Task.Run(ShutdownServicesCoreAsync).Wait(TimeSpan.FromSeconds(3));
        }
        catch (Exception)
        {
            // Best-effort bounded shutdown.
        }

        base.OnExit(e);
    }

    private async Task ShutdownServicesCoreAsync()
    {
        if (Interlocked.Exchange(ref _servicesShutDown, 1) != 0)
        {
            return;
        }

        if (_subscribedEngine is not null && _traySnapshotHandler is not null)
        {
            _subscribedEngine.SnapshotUpdated -= _traySnapshotHandler;
            _subscribedEngine = null;
            _traySnapshotHandler = null;
        }

        _singleInstanceGuard?.Dispose();
        _singleInstanceGuard = null;
        _trayIconService?.Dispose();
        _trayIconService = null;

        if (_serviceProvider is not null)
        {
            var provider = _serviceProvider;
            _serviceProvider = null;

            async Task DisposeSafelyAsync(Func<Task> action)
            {
                try
                {
                    await action().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Never hang application exit on a single slow service teardown.
                }
            }

            if (provider.GetService<IRemoteWebHostService>() is { } webHost)
            {
                await DisposeSafelyAsync(() => webHost.DisposeAsync().AsTask()).ConfigureAwait(false);
            }

            if (provider.GetService<ITorrentEngine>() is { } torrentEngine)
            {
                await DisposeSafelyAsync(() => torrentEngine.DisposeAsync().AsTask()).ConfigureAwait(false);
            }

            if (provider.GetService<INamedPipeIpcServer>() is { } ipc)
            {
                await DisposeSafelyAsync(() => ipc.DisposeAsync().AsTask()).ConfigureAwait(false);
            }

            if (provider.GetService<ISchedulerService>() is { } scheduler)
            {
                await DisposeSafelyAsync(() => scheduler.DisposeAsync().AsTask()).ConfigureAwait(false);
            }

            if (provider.GetService<IClipboardMonitorService>() is { } clipboard)
            {
                clipboard.Dispose();
            }

            if (provider.GetService<IDownloadEngine>() is { } engine)
            {
                await DisposeSafelyAsync(() => engine.DisposeAsync().AsTask()).ConfigureAwait(false);
            }

            if (provider.GetService<IDownloadRepository>() is { } repo)
            {
                await DisposeSafelyAsync(() => repo.CheckpointWalAsync()).ConfigureAwait(false);
            }

            await DisposeSafelyAsync(() => provider.DisposeAsync().AsTask()).ConfigureAwait(false);
        }

        try
        {
            await Log.CloseAndFlushAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Ignore logger flush timeout on exit.
        }
    }
}
