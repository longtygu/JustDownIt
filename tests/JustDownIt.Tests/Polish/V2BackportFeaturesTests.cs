using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using JustDownIt.Core.Abstractions;
using JustDownIt.Core.Automation;
using JustDownIt.Core.Engine;
using JustDownIt.Core.Media;
using JustDownIt.Core.Models;
using JustDownIt.Core.Updates;
using JustDownIt.Desktop.Controls;
using JustDownIt.Desktop.Localization;
using JustDownIt.Desktop.Services;
using JustDownIt.Desktop.ViewModels;
using JustDownIt.Desktop.Views;
using Xunit;

namespace JustDownIt.Tests.Polish;

public sealed class V2BackportFeaturesTests
{
    [Fact]
    public void ShrinkPlanner_ComputesVideoAudioVerdictsAndNeverUpscales()
    {
        var svc = new MediaConverterService(() => null);

        // 1. Short 20s 1080p video targeting 10 MB (~3730 kbps >= 2500) -> Good quality, keeps 1080p (no downscale)
        var shortVideo = new MediaProbeSummary(
            "clip.mp4", 40L * 1024 * 1024, TimeSpan.FromSeconds(20),
            "h264", "1920x1080", 60, "aac", 192, 48000, HasVideo: true, HasAudio: true, Width: 1920, Height: 1080);
        var planGood = svc.PlanShrink(shortVideo, 10.0);
        Assert.Equal(ShrinkVerdict.Ready, planGood.Verdict);
        Assert.Equal(ShrinkGrade.Good, planGood.Grade);
        Assert.True(planGood.VideoBitrateKbps >= 1800);
        Assert.Null(planGood.TargetHeight);
        Assert.Equal("mp4", planGood.OutputExtension);

        // 2. Already smaller than target -> AlreadySmall
        var tinyVideo = shortVideo with { FileSizeBytes = 5L * 1024 * 1024 };
        var planSmall = svc.PlanShrink(tinyVideo, 10.0);
        Assert.Equal(ShrinkVerdict.AlreadySmall, planSmall.Verdict);

        // 3. Very long 3-hour video targeting 5 MB -> TooLong
        var longVideo = shortVideo with { FileSizeBytes = 2L * 1024 * 1024 * 1024, Duration = TimeSpan.FromHours(3) };
        var planTooLong = svc.PlanShrink(longVideo, 5.0);
        Assert.Equal(ShrinkVerdict.TooLong, planTooLong.Verdict);

        // 4. Medium 120s 4K video targeting 10 MB -> Ok/Low, scales down to <= 720p & caps FPS to 30
        var fourK = new MediaProbeSummary(
            "4k.mp4", 200L * 1024 * 1024, TimeSpan.FromSeconds(120),
            "hevc", "3840x2160", 60, "aac", 192, 48000, HasVideo: true, HasAudio: true, Width: 3840, Height: 2160);
        var planDown = svc.PlanShrink(fourK, 10.0);
        Assert.Equal(ShrinkVerdict.Ready, planDown.Verdict);
        Assert.NotNull(planDown.TargetHeight);
        Assert.True(planDown.TargetHeight <= 720);
        Assert.Equal(30, planDown.TargetFps);

        // 5. Low-res 480p video must NEVER upscale even when bitrate is abundant
        var sdVideo = shortVideo with { Resolution = "854x480", Width = 854, Height = 480 };
        var planNoUpscale = svc.PlanShrink(sdVideo, 10.0);
        Assert.Null(planNoUpscale.TargetHeight);

        // 6. Audio-only FLAC targeting 5 MB for 3 minutes -> MP3 ladder Good/Ok
        var flacAudio = new MediaProbeSummary(
            "track.flac", 35L * 1024 * 1024, TimeSpan.FromMinutes(3),
            null, null, null, "flac", 1411, 44100, HasVideo: false, HasAudio: true);
        var planAudio = svc.PlanShrink(flacAudio, 5.0);
        Assert.Equal(ShrinkVerdict.Ready, planAudio.Verdict);
        Assert.True(planAudio.IsAudioOnly);
        Assert.Equal("mp3", planAudio.OutputExtension);
        Assert.InRange(planAudio.AudioBitrateKbps, 160, 320);
        Assert.Equal(ShrinkGrade.Good, planAudio.Grade);

        // 7. Missing duration -> InvalidInput
        var badProbe = shortVideo with { Duration = null };
        Assert.Equal(ShrinkVerdict.InvalidInput, svc.PlanShrink(badProbe, 10.0).Verdict);
    }

    [Fact]
    public void TelemetryChartControl_ParsesAll5StylesAndRendersOnStaWithoutError()
    {
        foreach (var style in Enum.GetValues<SpeedChartStyle>())
        {
            var id = style.ToId();
            Assert.Equal(style, SpeedChartStyleExtensions.Parse(id));
        }

        Assert.Equal(SpeedChartStyle.SmoothWave, SpeedChartStyleExtensions.Parse(null));
        Assert.Equal(SpeedChartStyle.SmoothWave, SpeedChartStyleExtensions.Parse("unknown"));

        Exception? staEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                var samples = new double[] { 0, 12.5, 45.0, double.NaN, 82.0, 64.5, 95.0, 51.0 };
                var secondary = new double[] { 5, 18, 22, 30, 40, 38, 44, 35 };

                foreach (var style in Enum.GetValues<SpeedChartStyle>())
                {
                    var chart = new TelemetryChartControl
                    {
                        Width = 300,
                        Height = 80,
                        ChartStyle = style,
                        Samples = samples,
                        SecondarySamples = secondary,
                        MaxValueOverride = 100
                    };
                    chart.Measure(new Size(300, 80));
                    chart.Arrange(new Rect(0, 0, 300, 80));

                    var visual = new DrawingVisual();
                    using (var dc = visual.RenderOpen())
                    {
                        var renderMethod = typeof(TelemetryChartControl).GetMethod(
                            "OnRender",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        Assert.NotNull(renderMethod);
                        renderMethod!.Invoke(chart, [dc]);
                    }
                }
            }
            catch (Exception ex)
            {
                staEx = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        if (staEx is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staEx).Throw();
        }
    }

    [Fact]
    public void SystemTelemetryService_CollectsHardwareAndBoundedSnapshots()
    {
        var hw = SystemHardwareInfo.Collect();
        Assert.False(string.IsNullOrWhiteSpace(hw.CpuName));
        Assert.True(hw.LogicalCores >= 1);
        Assert.True(hw.TotalRamBytes > 0);
        Assert.Contains("RAM", hw.CompactSummary, StringComparison.Ordinal);

        var sampler = new AppTelemetrySampler();
        var s1 = sampler.Sample(1_500_000);
        Thread.Sleep(60);
        var s2 = sampler.Sample(2_500_000);

        Assert.InRange(s2.AppCpuPercent, 0.0, 100.0);
        Assert.InRange(s2.SystemCpuPercent, 0.0, 100.0);
        Assert.InRange(s2.SystemRamUsedPercent, 0.0, 100.0);
        Assert.True(s2.MemoryWorkingSetBytes > 0);
        Assert.True(s2.DiskReadBytesPerSec >= 0);
        Assert.True(s2.DiskWriteBytesPerSec >= 0);
        Assert.Equal(2_500_000, s2.NetworkBytesPerSec);
        Assert.True(s2.HandleCount > 0);
        Assert.True(s2.ThreadCount > 0);
        Assert.True(s1.Uptime >= TimeSpan.Zero);
    }

    [Fact]
    public void LegalDocumentsProvider_LoadsAll6LegalDocsAndDefaultsAreCorrect()
    {
        var defaults = new PortableSettings();
        Assert.Equal("SmoothWave", defaults.ChartStyle);
        Assert.False(defaults.LegalNoticeAccepted);

        foreach (var key in new[]
        {
            LegalDocumentsProvider.DisclaimerKey,
            LegalDocumentsProvider.PrivacyKey,
            LegalDocumentsProvider.LicenseKey,
            LegalDocumentsProvider.SecurityKey,
            LegalDocumentsProvider.ThirdPartyKey,
            LegalDocumentsProvider.NoticeKey
        })
        {
            var doc = LegalDocumentsProvider.Load(key);
            Assert.False(string.IsNullOrWhiteSpace(doc.Title));
            Assert.True(doc.Content.Length > 100, $"Expected non-trivial content for {key}");
        }
    }

    [Fact]
    public async Task SettingsViewModel_GuardsDuplicateUpdateClicksAndSamplesTelemetry()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "jdi-v2backport-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var settings = new PortableSettings();
            var store = new PortableSettingsStore(Path.Combine(tmpDir, "config.json"));
            using var themeManager = new ThemeManagerService();
            var fakeUpdater = new SlowFakeAppUpdater();
            using var vm = new SettingsViewModel(
                settings,
                store,
                new TokenBucketBandwidthLimiter(),
                themeManager,
                new DummyStartup(),
                new DummyClipboard(),
                appUpdater: fakeUpdater);

            await vm.CheckForAppUpdatesCommand.ExecuteAsync(null);
            Assert.True(vm.IsUpdateAvailable);
            Assert.True(vm.CanInstallAppUpdate);

            // Fire two concurrent install attempts — Interlocked gate must prevent duplicate download!
            var t1 = vm.DownloadAndInstallUpdateCommand.ExecuteAsync(null);
            await fakeUpdater.DownloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(vm.CanInstallAppUpdate);

            var t2 = vm.DownloadAndInstallUpdateCommand.ExecuteAsync(null);
            fakeUpdater.ReleaseDownload.TrySetResult(true);
            await Task.WhenAll(t1, t2);

            Assert.Equal(1, fakeUpdater.DownloadInvocationCount);

            // Sample telemetry deterministically and verify 4 chart histories populate
            var snap = vm.SampleTelemetryOnce();
            Assert.True(snap.MemoryWorkingSetBytes > 0);
            Assert.Single(vm.CpuAppHistory);
            Assert.Single(vm.RamHistory);
            Assert.Single(vm.DiskWriteHistory);
            Assert.Single(vm.NetworkHistory);
            Assert.False(string.IsNullOrWhiteSpace(vm.HardwareSpecsSummary));
        }
        finally
        {
            try { Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task PostProcessor_ScanFileOnDemandAsync_HandlesAllOutcomes()
    {
        var tmpFile = Path.Combine(Path.GetTempPath(), $"jdi-defender-test-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(tmpFile, "benign test file");
        try
        {
            var missing = await PostProcessor.ScanFileOnDemandAsync(tmpFile + ".missing");
            Assert.Equal(DefenderScanOutcome.Skipped, missing.Outcome);

            var noCli = await PostProcessor.ScanFileOnDemandAsync(tmpFile, defenderPathResolver: () => null);
            Assert.Equal(DefenderScanOutcome.Skipped, noCli.Outcome);

            var clean = await PostProcessor.ScanFileOnDemandAsync(
                tmpFile,
                defenderPathResolver: () => "MpCmdRun.exe",
                processRunner: (_, _, _) => Task.FromResult(0));
            Assert.Equal(DefenderScanOutcome.Clean, clean.Outcome);
            Assert.Equal(0, clean.ExitCode);

            var threat = await PostProcessor.ScanFileOnDemandAsync(
                tmpFile,
                defenderPathResolver: () => "MpCmdRun.exe",
                processRunner: (_, _, _) => Task.FromResult(2));
            Assert.Equal(DefenderScanOutcome.ThreatDetected, threat.Outcome);
            Assert.Equal(2, threat.ExitCode);
        }
        finally
        {
            try { File.Delete(tmpFile); } catch { }
        }
    }

    [Fact]
    public async Task TaskDetailsViewModel_PreviewsTextAndNonLockingImage()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "jdi-preview-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var vm = new TaskDetailsViewModel(new DummyEngine(), new DummyRepo());

            // 1. Large UTF-8 text (> 32 KB) -> truncated cleanly
            var txtPath = Path.Combine(tmpDir, "notes.txt");
            await File.WriteAllTextAsync(txtPath, new string('A', 40_000), Encoding.UTF8);
            await vm.LoadPreviewAsync(txtPath);
            Assert.True(vm.IsTextPreview);
            Assert.Contains("32 KB", vm.PreviewText, StringComparison.Ordinal);

            // 2. Non-locking PNG image preview (file MUST be deletable right after loading!)
            var pngPath = Path.Combine(tmpDir, "sample.png");
            var wb = BitmapSource.Create(
                4, 4, 96, 96, PixelFormats.Bgra32, null, new byte[4 * 4 * 4], 4 * 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(wb));
            await using (var fs = File.Create(pngPath))
            {
                encoder.Save(fs);
            }

            await vm.LoadPreviewAsync(pngPath);
            Assert.True(vm.IsImagePreview);
            Assert.NotNull(vm.PreviewImage);
            Assert.True(vm.PreviewImage!.IsFrozen);

            // Proof that file handle is NOT locked
            File.Delete(pngPath);
            Assert.False(File.Exists(pngPath));
        }
        finally
        {
            try { Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Localization_All7LanguagesHaveNewV040Keys()
    {
        var requiredKeys = new[]
        {
            "Legal_Title", "Legal_AcceptBtn", "Legal_DeclineBtn",
            "Media_LegalNotice", "Torrent_LegalNotice", "About_LegalHeader",
            "Settings_ChartStyleHeader", "ChartStyle_SmoothWave", "ChartStyle_TaskManager",
            "ChartStyle_BarHistogram", "ChartStyle_MinimalLine", "ChartStyle_Oscilloscope",
            "Telemetry_Header", "Telemetry_CpuTitle", "Telemetry_MemoryTitle",
            "Telemetry_DiskTitle", "Telemetry_NetworkTitle",
            "Shrink_ModeConvert", "Shrink_ModeShrink", "Shrink_Header",
            "Details_TabPreview", "Details_ScanDefenderBtn",
            "Settings_GradientHeader", "Settings_GradientToggle", "Settings_GradientHint",
            "Settings_GradientPresetsLabel", "Settings_GradientAngleLabel",
            "Settings_GradientZone_Window", "Settings_GradientZone_Tabs",
            "Settings_GradientZone_TitleBar", "Settings_GradientZone_Cards",
            "Settings_GradientStartHex", "Settings_GradientEndHex", "Settings_GradientResetBtn"
        };

        var langs = new[] { "en", "vi", "ru", "ja", "ko", "th", "de" };
        var previous = LocalizationManager.Instance.CurrentLanguageCode;
        try
        {
            foreach (var lang in langs)
            {
                LocalizationManager.Instance.SetLanguage(lang);
                foreach (var key in requiredKeys)
                {
                    var value = LocalizationManager.Instance.Get(key);
                    Assert.False(string.IsNullOrWhiteSpace(value), $"Empty localization for '{key}' in '{lang}'");
                    Assert.NotEqual(key, value);
                }
            }
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage(previous);
        }
    }

    [Fact]
    public void GradientStudio_BuildsPerZoneBrushesAndNormalizesSettings()
    {
        Assert.Equal(8, GradientBrushBuilder.BuiltInPresets.Count);

        foreach (var preset in GradientBrushBuilder.BuiltInPresets)
        {
            var win = GradientBrushBuilder.CreateLinearBrush(preset.WindowStartHex, preset.WindowEndHex, preset.Angle);
            var tab = GradientBrushBuilder.CreateLinearBrush(preset.TabStartHex, preset.TabEndHex, preset.Angle);
            var title = GradientBrushBuilder.CreateLinearBrush(preset.TitleStartHex, preset.TitleEndHex, preset.Angle);
            var card = GradientBrushBuilder.CreateLinearBrush(preset.CardStartHex, preset.CardEndHex, preset.Angle);

            Assert.NotNull(win);
            Assert.NotNull(tab);
            Assert.NotNull(title);
            Assert.NotNull(card);
            Assert.True(win!.IsFrozen);
            Assert.True(tab!.IsFrozen);
            Assert.True(title!.IsFrozen);
            Assert.True(card!.IsFrozen);
            Assert.NotEqual(preset.WindowStartHex, preset.TitleStartHex);
        }

        // Invalid hex returns null gracefully
        Assert.Null(GradientBrushBuilder.CreateLinearBrush("", "#123456", 90));
        Assert.Null(GradientBrushBuilder.CreateLinearBrush("not-a-color", "#123456", 90));

        // NormalizeAppearance clamps GradientAngle (0..360) and normalizes hex casing
        var normalized = ThemeManagerService.NormalizeAppearance(new PortableSettings
        {
            EnableGradientStudio = true,
            GradientPreset = "OceanDepth",
            GradientAngle = 420,
            WindowGradientStartHex = "0b1220",
            WindowGradientEndHex = "#132a4a",
            TabAreaGradientStartHex = "#101b33",
            TabAreaGradientEndHex = "#1b2e4b",
            TitleBarGradientStartHex = "#0f3460",
            TitleBarGradientEndHex = "#0284c7",
            CardGradientStartHex = "#162238",
            CardGradientEndHex = "#1e314d"
        });
        Assert.True(normalized.EnableGradientStudio);
        Assert.Equal(360.0, normalized.GradientAngle);
        Assert.Equal("#0B1220", normalized.WindowGradientStartHex);
        Assert.Equal("#0284C7", normalized.TitleBarGradientEndHex);

        // SettingsViewModel applies presets, swaps zones, updates LiveThemePreview, and resets cleanly
        var tmpDir = Path.Combine(Path.GetTempPath(), "jdi-grad-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var settings = new PortableSettings();
            var store = new PortableSettingsStore(Path.Combine(tmpDir, "config.json"));
            using var themeManager = new ThemeManagerService();
            using var vm = new SettingsViewModel(
                settings,
                store,
                new TokenBucketBandwidthLimiter(),
                themeManager,
                new DummyStartup(),
                new DummyClipboard());

            vm.ApplyGradientPresetCommand.Execute("SunsetEmber");
            Assert.True(vm.EnableGradientStudio);
            Assert.Equal("SunsetEmber", vm.SelectedGradientPreset);
            Assert.Equal("#9D174D", vm.TitleBarGradientStartHex);
            Assert.Equal("#EA580C", vm.TitleBarGradientEndHex);
            Assert.NotNull(vm.LiveThemePreview?.WindowBgOverride);
            Assert.NotNull(vm.LiveThemePreview?.TabAreaBgOverride);
            Assert.NotNull(vm.LiveThemePreview?.TitleBarBgOverride);
            Assert.NotNull(vm.LiveThemePreview?.CardBgOverride);

            vm.SwapZoneGradientCommand.Execute("title");
            Assert.Equal("#EA580C", vm.TitleBarGradientStartHex);
            Assert.Equal("#9D174D", vm.TitleBarGradientEndHex);

            vm.ResetGradientStudioCommand.Execute(null);
            Assert.False(vm.EnableGradientStudio);
            Assert.Equal(string.Empty, vm.WindowGradientStartHex);
            Assert.Null(vm.LiveThemePreview?.WindowBgOverride);
        }
        finally
        {
            try { Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LegalNoticeWindow_InstantiatesCleanlyOnStaWithVisibleActionButtons()
    {
        Exception? staEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var themeManager = new ThemeManagerService();
                var win = new LegalNoticeWindow(themeManager);

                Assert.NotNull(win.FindName("BtnDisclaimer"));
                Assert.NotNull(win.FindName("BtnPrivacy"));
                Assert.NotNull(win.FindName("BtnLicense"));
                Assert.NotNull(win.FindName("BtnSecurity"));
                Assert.NotNull(win.FindName("BtnThirdParty"));
                Assert.NotNull(win.FindName("BtnNotice"));

                var accept = Assert.IsType<System.Windows.Controls.Button>(win.FindName("BtnAccept"));
                var decline = Assert.IsType<System.Windows.Controls.Button>(win.FindName("BtnDecline"));
                Assert.Equal(Visibility.Visible, accept.Visibility);
                Assert.Equal(Visibility.Visible, decline.Visibility);
                Assert.True(accept.IsDefault);
                Assert.True(accept.MinWidth >= 150);
                Assert.True(decline.MinWidth >= 120);
            }
            catch (Exception ex)
            {
                staEx = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        if (staEx is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staEx).Throw();
        }
    }

    [Fact]
    public void InstallerLegalNotice_ExistsAndReferencedInIss()
    {
        var cur = new DirectoryInfo(AppContext.BaseDirectory);
        string? repoRoot = null;
        for (var i = 0; i < 8 && cur is not null; i++)
        {
            if (File.Exists(Path.Combine(cur.FullName, "JustDownIt.sln")))
            {
                repoRoot = cur.FullName;
                break;
            }

            cur = cur.Parent;
        }

        Assert.False(string.IsNullOrWhiteSpace(repoRoot));
        var noticePath = Path.Combine(repoRoot!, "installer", "INSTALLER_LEGAL_NOTICE.txt");
        var issPath = Path.Combine(repoRoot!, "installer", "JustDownIt.iss");

        Assert.True(File.Exists(noticePath), "installer/INSTALLER_LEGAL_NOTICE.txt must exist");
        var bytes = File.ReadAllBytes(noticePath);
        Assert.True(bytes.Length > 400);
        Assert.Equal(0xEF, bytes[0]);
        Assert.Equal(0xBB, bytes[1]);
        Assert.Equal(0xBF, bytes[2]);

        var issContent = File.ReadAllText(issPath);
        Assert.Contains(@"LicenseFile=..\LICENSE", issContent, StringComparison.Ordinal);
        Assert.Contains("InfoBeforeFile=INSTALLER_LEGAL_NOTICE.txt", issContent, StringComparison.Ordinal);
    }

    private sealed class SlowFakeAppUpdater : IAppUpdater
    {
        public string CurrentVersion => "0.3.1";
        public string RepositoryUrl => "https://github.com/longtygu/JustDownIt";
        public int DownloadInvocationCount;
        public TaskCompletionSource<bool> DownloadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseDownload { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<AppUpdateInfo> CheckForUpdateAsync(CancellationToken ct = default) =>
            Task.FromResult(new AppUpdateInfo(
                CurrentVersion: CurrentVersion,
                LatestVersion: "0.4.0",
                IsUpdateAvailable: true,
                ReleaseTitle: "JustDownIt v0.4.0",
                ReleaseNotes: "Test release notes",
                ReleasePageUrl: $"{RepositoryUrl}/releases/tag/v0.4.0",
                DownloadUrl: "https://example.com/setup.exe",
                AssetName: "JustDownIt-0.4.0-win-x64-setup.exe",
                AssetSizeBytes: 1_000_000,
                ExpectedSha256: null,
                StatusMessage: "Update available"));

        public async Task<AppUpdateInstallResult> DownloadAndInstallAsync(
            AppUpdateInfo updateInfo,
            IProgress<AppUpdateDownloadProgress>? progress = null,
            Action? requestAppShutdown = null,
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref DownloadInvocationCount);
            DownloadStarted.TrySetResult(true);
            progress?.Report(new AppUpdateDownloadProgress(500_000, 1_000_000, 50.0, "Downloading..."));
            await ReleaseDownload.Task.WaitAsync(ct);
            return new AppUpdateInstallResult(true, true, "Done");
        }
    }

    private sealed class DummyStartup : IStartupRegistryService
    {
        public bool IsEnabled() => false;
        public void SetEnabled(bool enabled, string executablePath) { }
    }

    private sealed class DummyClipboard : IClipboardMonitorService
    {
        public bool IsMonitoring => false;
        public event EventHandler<ClipboardUrlDetectedEventArgs>? UrlsDetected { add { } remove { } }
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
    }

    private sealed class DummyEngine : IDownloadEngine
    {
        public event EventHandler<EngineSnapshot>? SnapshotUpdated { add { } remove { } }
        public bool IsIdleTimerRunning => false;
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<DownloadItem> EnqueueAsync(DownloadRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public Task StartAsync(string downloadId, CancellationToken ct = default) => Task.CompletedTask;
        public Task PauseAsync(string downloadId, CancellationToken ct = default) => Task.CompletedTask;
        public Task ResumeAsync(string downloadId, CancellationToken ct = default) => Task.CompletedTask;
        public Task CancelAsync(string downloadId, bool deleteFiles = false, CancellationToken ct = default) => Task.CompletedTask;
        public Task RefreshDownloadUrlAsync(string downloadId, string newUrl, IReadOnlyDictionary<string, string>? newHeaders = null, string? cookies = null, CancellationToken ct = default) => Task.CompletedTask;
        public IReadOnlyList<DownloadProgressSnapshot> GetActiveSnapshots() => [];
        public int? GetWorkStealCount(string downloadId) => null;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class DummyRepo : IDownloadRepository
    {
        public Task<DownloadItem?> GetByIdAsync(string id, CancellationToken ct = default) => Task.FromResult<DownloadItem?>(null);
        public Task<IReadOnlyList<DownloadItem>> GetAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<DownloadItem>>([]);
        public Task UpsertAsync(DownloadItem item, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpdateProgressAsync(string downloadId, long downloadedBytes, DownloadStatus status, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteAsync(string downloadId, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveChunksAsync(string downloadId, IReadOnlyList<DownloadChunk> chunks, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<DownloadChunk>> GetChunksAsync(string downloadId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<DownloadChunk>>([]);
        public Task AppendLogAsync(string downloadId, string level, string message, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<DownloadLogEntry>> GetLogsAsync(string downloadId, int limit = 200, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<DownloadLogEntry>>([]);
    }
}
