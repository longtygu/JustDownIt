using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using JustDownIt.Core.Abstractions;
using JustDownIt.Core.Automation;
using JustDownIt.Core.Engine;
using JustDownIt.Core.Media;
using JustDownIt.Core.Models;
using JustDownIt.Core.Protocols;
using JustDownIt.Core.Text;
using JustDownIt.Core.Updates;
using JustDownIt.Desktop.Services;
using JustDownIt.Desktop.ViewModels;
using JustDownIt.WebApi;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace JustDownIt.Tests.Polish;

public sealed class AutoConvertDiagnosticsAndMediaUiTests : IDisposable
{
    private readonly string _tempDir;

    public AutoConvertDiagnosticsAndMediaUiTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "JustDownIt_V024_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task PostProcessor_AutoConvert_SaveAsCopy_KeepsOriginalAndCreatesConvertedFile()
    {
        var inputMkv = Path.Combine(_tempDir, "sample_video.mkv");
        await File.WriteAllBytesAsync(inputMkv, new byte[] { 1, 2, 3, 4 });

        var invokedArgs = new List<string>();
        var processor = new PostProcessor(
            NullLogger<PostProcessor>.Instance,
            processRunner: (_, args, _) =>
            {
                invokedArgs.Add(args);
                var outPath = ExtractQuotedOutputPath(args);
                File.WriteAllBytes(outPath, new byte[] { 9, 8, 7, 6, 5 });
                return Task.FromResult(0);
            },
            defenderPathResolver: () => null,
            ffmpegPathResolver: () => "ffmpeg.exe");

        var item = new DownloadItem { Id = "1", FinalPath = inputMkv, Filename = "sample_video.mkv" };
        var opts = new PostProcessOptions(
            AutoExtractArchives: false,
            ScanWithWindowsDefender: false,
            AutoMoveDirectory: null,
            CompletionAction: PostCompletionAction.None,
            AutoConvertMedia: true,
            AutoConvertVideoFormat: "mp4",
            AutoConvertAudioFormat: "mp3",
            AutoConvertOverwriteOriginal: false);

        var result = await processor.ExecuteAsync(item, opts);

        Assert.True(result.Converted);
        Assert.NotNull(result.ConvertedFilePath);
        Assert.EndsWith("sample_video.mp4", result.ConvertedFilePath!, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(inputMkv)); // Original preserved in Save-as-copy mode
        Assert.True(File.Exists(result.ConvertedFilePath!));
        Assert.Single(invokedArgs);
        Assert.Contains("-c:v copy", invokedArgs[0], StringComparison.Ordinal);
        Assert.Contains("-movflags +faststart", invokedArgs[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostProcessor_AutoConvert_OverwriteOriginal_ReplacesAudioFile()
    {
        var inputM4a = Path.Combine(_tempDir, "track.m4a");
        await File.WriteAllBytesAsync(inputM4a, new byte[] { 1, 2, 3, 4 });

        string? capturedArgs = null;
        var processor = new PostProcessor(
            NullLogger<PostProcessor>.Instance,
            processRunner: (_, args, _) =>
            {
                capturedArgs = args;
                var outPath = ExtractQuotedOutputPath(args);
                File.WriteAllBytes(outPath, new byte[] { 4, 3, 2, 1, 0 });
                return Task.FromResult(0);
            },
            defenderPathResolver: () => null,
            ffmpegPathResolver: () => "ffmpeg.exe");

        var item = new DownloadItem { Id = "2", FinalPath = inputM4a, Filename = "track.m4a" };
        var opts = new PostProcessOptions(
            AutoExtractArchives: false,
            ScanWithWindowsDefender: false,
            AutoMoveDirectory: null,
            CompletionAction: PostCompletionAction.None,
            AutoConvertMedia: true,
            AutoConvertVideoFormat: "mp4",
            AutoConvertAudioFormat: "mp3",
            AutoConvertOverwriteOriginal: true);

        var result = await processor.ExecuteAsync(item, opts);

        Assert.True(result.Converted);
        Assert.NotNull(result.FinalPathAfterMove);
        Assert.EndsWith("track.mp3", result.FinalPathAfterMove!, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(inputM4a)); // Original removed in Overwrite mode
        Assert.True(File.Exists(result.FinalPathAfterMove!));
        Assert.Contains("-vn -c:a libmp3lame", capturedArgs ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostProcessor_AutoConvert_SkipsWhenAlreadyMatchingTargetFormat()
    {
        var inputMp4 = Path.Combine(_tempDir, "already.mp4");
        await File.WriteAllBytesAsync(inputMp4, new byte[] { 1, 2, 3 });

        var calls = 0;
        var processor = new PostProcessor(
            NullLogger<PostProcessor>.Instance,
            processRunner: (_, _, _) =>
            {
                calls++;
                return Task.FromResult(0);
            },
            defenderPathResolver: () => null,
            ffmpegPathResolver: () => "ffmpeg.exe");

        var item = new DownloadItem { Id = "3", FinalPath = inputMp4, Filename = "already.mp4" };
        var opts = new PostProcessOptions(
            false, false, null, PostCompletionAction.None,
            AutoConvertMedia: true,
            AutoConvertVideoFormat: "mp4",
            AutoConvertAudioFormat: "mp3",
            AutoConvertOverwriteOriginal: true);

        var result = await processor.ExecuteAsync(item, opts);

        Assert.False(result.Converted);
        Assert.Equal(0, calls);
        Assert.True(File.Exists(inputMp4));
    }

    [Fact]
    public async Task PostProcessor_AutoConvert_FallsBackToTranscodeWhenRemuxFails()
    {
        var inputWebm = Path.Combine(_tempDir, "clip.webm");
        await File.WriteAllBytesAsync(inputWebm, new byte[] { 1, 2, 3, 4 });

        var calls = new List<string>();
        var processor = new PostProcessor(
            NullLogger<PostProcessor>.Instance,
            processRunner: (_, args, _) =>
            {
                calls.Add(args);
                if (calls.Count == 1)
                {
                    return Task.FromResult(1); // Simulate incompatible codec for -c:v copy
                }

                var outPath = ExtractQuotedOutputPath(args);
                File.WriteAllBytes(outPath, new byte[] { 7, 7, 7, 7 });
                return Task.FromResult(0);
            },
            defenderPathResolver: () => null,
            ffmpegPathResolver: () => "ffmpeg.exe");

        var item = new DownloadItem { Id = "4", FinalPath = inputWebm, Filename = "clip.webm" };
        var opts = new PostProcessOptions(
            false, false, null, PostCompletionAction.None,
            AutoConvertMedia: true,
            AutoConvertVideoFormat: "mp4",
            AutoConvertAudioFormat: "mp3",
            AutoConvertOverwriteOriginal: false);

        var result = await processor.ExecuteAsync(item, opts);

        Assert.True(result.Converted);
        Assert.Equal(2, calls.Count);
        Assert.Contains("-c:v copy", calls[0], StringComparison.Ordinal);
        Assert.Contains("-c:v libx264", calls[1], StringComparison.Ordinal);
    }

    [Fact]
    public void MediaFormatRowViewModel_BuildsQualitySizeExtensionAndIcon()
    {
        var videoOpt = new MediaFormatOption(
            FormatId: "137",
            Extension: "mp4",
            Height: 1080,
            Width: 1920,
            Fps: 60,
            VideoCodec: "avc1.640028",
            AudioCodec: "mp4a.40.2",
            DynamicRange: "HDR",
            FileSizeBytes: 44_040_192,
            DisplayLabel: "1080p60 mp4");

        var videoRow = new MediaFormatRowViewModel(videoOpt, "https://i.ytimg.com/vi/abc/hqdefault.jpg");
        Assert.Equal("137", videoRow.FormatId);
        Assert.Contains("1080p60", videoRow.QualityDisplay, StringComparison.Ordinal);
        Assert.Contains("HDR", videoRow.QualityDisplay, StringComparison.Ordinal);
        Assert.Contains("avc1 / mp4a", videoRow.QualityDisplay, StringComparison.Ordinal);
        Assert.Equal("42.00 MB", videoRow.SizeDisplay);
        Assert.Equal("MP4", videoRow.ExtensionUpper);
        Assert.Equal("Video24", videoRow.IconSymbol);
        Assert.True(videoRow.HasThumbnail);

        var audioOpt = new MediaFormatOption(
            FormatId: "251",
            Extension: "webm",
            Height: null,
            Width: null,
            Fps: null,
            VideoCodec: "none",
            AudioCodec: "opus",
            DynamicRange: null,
            FileSizeBytes: null,
            DisplayLabel: "audio opus");

        var audioRow = new MediaFormatRowViewModel(audioOpt, "https://i.ytimg.com/vi/abc/hqdefault.jpg");
        Assert.True(audioRow.IsAudioOnly);
        Assert.Equal("Audio · opus", audioRow.QualityDisplay);
        Assert.Equal("—", audioRow.SizeDisplay);
        Assert.Equal("WEBM", audioRow.ExtensionUpper);
        Assert.Equal("MusicNote224", audioRow.IconSymbol);
        Assert.False(audioRow.HasThumbnail);
    }

    [Fact]
    public void MediaDownloadViewModel_CopyErrorCommand_CopiesErrorTextAndTogglesState()
    {
        string? copied = null;
        var vm = new MediaDownloadViewModel(
            new FakeMediaEngine(),
            new PortableSettings { DefaultDownloadDirectory = _tempDir },
            mediaToolUpdater: null,
            clipboardSetter: text => copied = text);

        vm.ErrorMessage = "yt-dlp probe failed: ERROR: Unsupported URL";
        Assert.False(vm.ErrorCopied);

        vm.CopyErrorCommand.Execute(null);

        Assert.Equal("yt-dlp probe failed: ERROR: Unsupported URL", copied);
        Assert.True(vm.ErrorCopied);

        vm.ErrorMessage = "Another error";
        Assert.False(vm.ErrorCopied);
    }

    [Fact]
    public async Task DiagnosticsService_RedactsSecrets_TogglesLiveLogLevel_AndExportsZipBundle()
    {
        var baseDir = Path.Combine(_tempDir, "appbase");
        var logsDir = Path.Combine(baseDir, "logs");
        Directory.CreateDirectory(logsDir);

        var logPath = Path.Combine(logsDir, "justdownit-20261209.log");
        await File.WriteAllTextAsync(
            logPath,
            "2026-12-09 [INF] Started\n2026-12-09 [DBG] Header Cookie: c_user=99999; xs=secretval\n",
            Encoding.UTF8);

        var levelSwitch = new LoggingLevelSwitch(LogEventLevel.Information);
        var diag = new DiagnosticsService(levelSwitch, nativeMessagingInstaller: null, baseDirectoryOverride: baseDir);

        Assert.False(diag.IsDetailedLoggingEnabled);
        diag.SetDetailedLogging(true);
        Assert.True(diag.IsDetailedLoggingEnabled);
        Assert.Equal(LogEventLevel.Debug, levelSwitch.MinimumLevel);

        var tail = diag.ReadRecentLogTail(20);
        Assert.Contains("Started", tail, StringComparison.Ordinal);

        var settings = new PortableSettings
        {
            DefaultDownloadDirectory = _tempDir,
            RemoteWebApiKey = "super-secret-web-api-key",
            DebridApiKey = "super-secret-debrid-key",
            EnableDetailedActivityLog = true
        };

        var zipPath = Path.Combine(_tempDir, "bundle.zip");
        var exported = await diag.ExportDiagnosticBundleAsync(zipPath, settings);

        Assert.True(File.Exists(exported));
        using var zip = ZipFile.OpenRead(exported);
        Assert.NotNull(zip.GetEntry("system-info.txt"));
        var cfgEntry = zip.GetEntry("config-sanitized.json");
        Assert.NotNull(cfgEntry);
        using (var sr = new StreamReader(cfgEntry!.Open()))
        {
            var cfgText = await sr.ReadToEndAsync();
            Assert.DoesNotContain("super-secret-web-api-key", cfgText, StringComparison.Ordinal);
            Assert.DoesNotContain("super-secret-debrid-key", cfgText, StringComparison.Ordinal);
            Assert.Contains("***REDACTED***", cfgText, StringComparison.Ordinal);
        }

        var logEntry = zip.GetEntry("logs/justdownit-20261209.log");
        Assert.NotNull(logEntry);
        using (var sr = new StreamReader(logEntry!.Open()))
        {
            var logText = await sr.ReadToEndAsync();
            Assert.DoesNotContain("c_user=99999", logText, StringComparison.Ordinal);
            Assert.Contains("***REDACTED***", logText, StringComparison.Ordinal);
        }

        var issueUrl = diag.BuildGitHubBugReportUrl("Facebook story error", tail);
        Assert.StartsWith("https://github.com/longtygu/JustDownIt/issues/new?", issueUrl, StringComparison.Ordinal);
        Assert.DoesNotContain("c_user=99999", issueUrl, StringComparison.Ordinal);
    }

    [Fact]
    public void FacebookDirectCdnStream_RoutesToDirectDownload_AndLoginRedirectHasActionableHint()
    {
        var fbCdnUri = new Uri("https://video-hkg4-1.xx.fbcdn.net/v/t42.1790-2/123456_n.mp4?efg=abc&oh=xyz");
        Assert.False(NamedPipeIpcServer.IsMediaPlatformOrStreamUrl(fbCdnUri, "video", "video/mp4"));

        var fbReelUri = new Uri("https://www.facebook.com/reel/1445366010889138");
        Assert.True(NamedPipeIpcServer.IsMediaPlatformOrStreamUrl(fbReelUri, null, null));

        var errMsg = YtDlpMediaEngine.ExtractCleanErrorMessage(
            "ERROR: Unsupported URL: https://www.facebook.com/login.php?next=https%3A%2F%2Fwww.facebook.com%2Fstories%2F123",
            1);
        Assert.Contains("fbcdn.net", errMsg, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PostProcessor_CustomPostProcessRules_ExecutesMultipleChainedRules()
    {
        var inputMkv = Path.Combine(_tempDir, "clip.mkv");
        var movedDir = Path.Combine(_tempDir, "ExportedMp4");
        await File.WriteAllBytesAsync(inputMkv, new byte[] { 1, 2, 3, 4 });

        var commandsRun = new List<(string Exe, string Args)>();
        var processor = new PostProcessor(
            NullLogger<PostProcessor>.Instance,
            processRunner: (exe, args, _) =>
            {
                commandsRun.Add((exe, args));
                if (exe.EndsWith("ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
                {
                    var outPath = ExtractQuotedOutputPath(args);
                    File.WriteAllBytes(outPath, new byte[] { 5, 6, 7, 8, 9 });
                }

                return Task.FromResult(0);
            },
            defenderPathResolver: () => null,
            ffmpegPathResolver: () => "ffmpeg.exe");

        var rules = new List<CustomPostProcessRule>
        {
            new()
            {
                Name = "Disabled rule",
                IsEnabled = false,
                SourceExtensions = "*",
                ActionType = PostProcessActionType.RunCommand,
                CommandTemplate = "echo should_not_run"
            },
            new()
            {
                Name = "Convert MKV to MP4",
                IsEnabled = true,
                SourceExtensions = "*.mkv, .webm",
                ActionType = PostProcessActionType.ConvertMedia,
                TargetFormat = "mp4",
                OverwriteOriginal = true
            },
            new()
            {
                Name = "Move MP4 to ExportedMp4",
                IsEnabled = true,
                SourceExtensions = ".mp4",
                ActionType = PostProcessActionType.MoveToDirectory,
                TargetDirectory = movedDir
            },
            new()
            {
                Name = "Log completion",
                IsEnabled = true,
                SourceExtensions = ".mp4",
                ActionType = PostProcessActionType.RunCommand,
                CommandTemplate = "echo {name} {ext} {file}"
            }
        };

        var item = new DownloadItem { Id = "99", FinalPath = inputMkv, Filename = "clip.mkv" };
        var opts = new PostProcessOptions(
            false, false, null, PostCompletionAction.None,
            CustomRules: rules);

        var result = await processor.ExecuteAsync(item, opts);

        Assert.True(result.Converted);
        Assert.Equal(3, result.CustomRulesExecuted);
        Assert.NotNull(result.FinalPathAfterMove);
        Assert.StartsWith(movedDir, result.FinalPathAfterMove!, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("clip.mp4", result.FinalPathAfterMove!, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(result.FinalPathAfterMove!));
        Assert.False(File.Exists(inputMkv));
        Assert.Equal(2, commandsRun.Count); // ffmpeg + cmd.exe (disabled rule skipped)
        Assert.Equal("cmd.exe", commandsRun[1].Exe);
        Assert.Contains("clip .mp4", commandsRun[1].Args, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CategorizationService_AndViewModel_SupportsWildcardsPresetsAndLiveSimulator()
    {
        var repo = new InMemoryCategoryRuleRepo();
        var settings = new PortableSettings { DefaultDownloadDirectory = _tempDir };
        var service = new CategorizationService(repo, settings);
        var vm = new CategoryRulesViewModel(repo, settings, service);

        // Apply preset & save
        vm.ApplyPresetCommand.Execute(vm.Presets[0]); // Video
        vm.EditPattern = "*.mp4, *.mkv";
        await vm.SaveRuleCommand.ExecuteAsync(null);
        Assert.Single(vm.Rules);
        Assert.False(vm.IsStatusError);

        // Add wildcard domain rule
        vm.NewRuleCommand.Execute(null);
        vm.EditCategoryName = "GitHub Assets";
        vm.EditRuleType = CategoryRuleType.RegexDomain;
        vm.EditPattern = "*.github.com, *.githubusercontent.com";
        vm.EditTargetDirectory = Path.Combine(_tempDir, "GH");
        vm.EditPriority = 10;
        await vm.SaveRuleCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Rules.Count);

        // Test live simulator matching wildcard domain
        vm.TestFilename = "release.zip";
        vm.TestUrl = "https://objects.githubusercontent.com/release.zip";
        await vm.TestRuleCommand.ExecuteAsync(null);
        Assert.True(vm.HasTestResult);
        Assert.Contains("GitHub Assets", vm.TestResultSummary, StringComparison.Ordinal);
        Assert.Equal(Path.Combine(_tempDir, "GH"), vm.TestResultFolder);

        // Test wildcard extension matching
        var extRes = await service.ResolveAsync("episode.mkv", new Uri("https://cdn.example.net/episode.mkv"), _tempDir);
        Assert.Equal("Video", extRes.CategoryName);
    }

    [Fact]
    public void DonateViewModel_MatchesJustCryptDnsTiersBankInfoAndCopyBehavior()
    {
        string? copied = null;
        using var vm = new DonateViewModel(clipboardSetter: text => copied = text);

        Assert.Equal("VP Bank", vm.BankName);
        Assert.Equal("59182087777", vm.AccountNumber);
        Assert.Equal("NGUYEN THANH LONG", vm.AccountHolder);
        Assert.Equal(5, vm.Tiers.Count);
        Assert.Same(vm.Tiers[0], vm.SelectedTier);
        Assert.True(vm.Tiers[0].IsSelected);
        Assert.Equal("mua cho long banh my", vm.SelectedTier.TransferContent);
        Assert.EndsWith("/Resources/Donate/qr-10k.jpg", vm.SelectedTier.QrPackUri, StringComparison.Ordinal);

        vm.SelectTierCommand.Execute(vm.Tiers[4]);
        Assert.False(vm.Tiers[0].IsSelected);
        Assert.True(vm.Tiers[4].IsSelected);
        Assert.Equal("ban phuoc ban loc", vm.SelectedTier.TransferContent);
        Assert.EndsWith("/Resources/Donate/qr-500k.jpg", vm.SelectedTier.QrPackUri, StringComparison.Ordinal);

        vm.CopyValueCommand.Execute(vm.AccountNumber);
        Assert.Equal("59182087777", copied);
        Assert.Contains("59182087777", vm.CopiedFeedback ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void DonateQrImages_AreEmbeddedAsValidJpegResourcesInDesktopAssembly()
    {
        var asm = typeof(DonateViewModel).Assembly;
        using var resStream = asm.GetManifestResourceStream("JustDownIt.g.resources");
        Assert.NotNull(resStream);

        using var reader = new System.Resources.ResourceReader(resStream!);
        var entries = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in reader)
        {
            if (entry.Key is string key && key.StartsWith("resources/donate/qr-", StringComparison.OrdinalIgnoreCase) && entry.Value is Stream s)
            {
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                entries[key] = ms.ToArray();
            }
        }

        string[] expectedKeys =
        [
            "resources/donate/qr-10k.jpg",
            "resources/donate/qr-50k.jpg",
            "resources/donate/qr-100k.jpg",
            "resources/donate/qr-200k.jpg",
            "resources/donate/qr-500k.jpg"
        ];

        foreach (var key in expectedKeys)
        {
            Assert.True(entries.TryGetValue(key, out var bytes), $"Missing embedded QR resource: {key}");
            Assert.True(bytes!.Length > 10_000, $"QR resource too small: {key}");
            // Verify JPEG SOI magic bytes (FF D8 FF)
            Assert.Equal(0xFF, bytes[0]);
            Assert.Equal(0xD8, bytes[1]);
            Assert.Equal(0xFF, bytes[2]);
        }
    }

    [Fact]
    public void FilenameEncodingHelper_RepairsMojibakeRfc2047PercentAndPreservesValidUnicode()
    {
        // Classic UTF-8-as-Latin1 mojibake (Vietnamese, Japanese, Russian, Korean)
        var viUtf8Bytes = Encoding.UTF8.GetBytes("Tài liệu Tiếng Việt.mp4");
        var viMojibake = Encoding.Latin1.GetString(viUtf8Bytes);
        Assert.Equal("Tài liệu Tiếng Việt.mp4", FilenameEncodingHelper.NormalizeFilename(viMojibake));

        var jaMojibake = Encoding.Latin1.GetString(Encoding.UTF8.GetBytes("日本語のビデオ.mkv"));
        Assert.Equal("日本語のビデオ.mkv", FilenameEncodingHelper.NormalizeFilename(jaMojibake));

        var ruMojibake = Encoding.Latin1.GetString(Encoding.UTF8.GetBytes("Русский файл.zip"));
        Assert.Equal("Русский файл.zip", FilenameEncodingHelper.NormalizeFilename(ruMojibake));

        // RFC 2047 Base64 encoded word
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("Nhạc Việt 2026.mp3"));
        Assert.Equal("Nhạc Việt 2026.mp3", FilenameEncodingHelper.NormalizeFilename($"=?UTF-8?B?{b64}?="));

        // Percent-encoded UTF-8
        Assert.Equal("Tiếng Việt.pdf", FilenameEncodingHelper.NormalizeFilename("Ti%E1%BA%BFng%20Vi%E1%BB%87t.pdf"));

        // Already-valid Unicode & German Latin-1 must NEVER be corrupted
        Assert.Equal("Über_Größe_日本語_Tiếng Việt.mkv", FilenameEncodingHelper.NormalizeFilename("Über_Größe_日本語_Tiếng Việt.mkv"));
        Assert.Equal("Über.pdf", FilenameEncodingHelper.NormalizeFilename("Über.pdf"));

        // DownloadRowViewModel automatically repairs legacy mojibake rows on display
        var row = new DownloadRowViewModel(new DownloadItem { Id = "u1", Filename = viMojibake });
        Assert.Equal("Tài liệu Tiếng Việt.mp4", row.Filename);
    }

    [Fact]
    public void ThemeManagerService_ContrastForegroundAndUnicodeFallbackFont_AreAlwaysReadable()
    {
        // Dark Win98 navy (#000080) & Royal Blue (#2563EB) MUST get pure white foreground (never black!)
        Assert.Equal(System.Windows.Media.Colors.White, ThemeManagerService.GetContrastForegroundColor(System.Windows.Media.Color.FromRgb(0x00, 0x00, 0x80)));
        Assert.Equal(System.Windows.Media.Colors.White, ThemeManagerService.GetContrastForegroundColor(System.Windows.Media.Color.FromRgb(0x25, 0x63, 0xEB)));

        // Bright pastel yellow (#FDE047) MUST get dark text for contrast
        var darkFg = ThemeManagerService.GetContrastForegroundColor(System.Windows.Media.Color.FromRgb(0xFD, 0xE0, 0x47));
        Assert.NotEqual(System.Windows.Media.Colors.White, darkFg);

        // Composite Unicode font family preserves primary font + CJK/Thai/Vietnamese/Emoji fallback chain
        var ff = ThemeManagerService.BuildUnicodeFontFamily("Tahoma");
        Assert.Contains("Tahoma", ff.Source, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Segoe UI", ff.Source, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Meiryo UI", ff.Source, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Malgun Gothic", ff.Source, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Leelawadee UI", ff.Source, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task HttpProtocolHandler_SendAnywhereOneShotRelay_SkipsHeadProbeAndStreamsSingleConnection()
    {
        var sendAnywhereUri = new Uri("https://file-sg1.send-anywhere.com/web/v1/key/123456/download");
        var estmobUri = new Uri("https://relay.estmob.com/transfer/abc123");
        var normalUri = new Uri("https://releases.ubuntu.com/24.04/ubuntu.iso");

        Assert.True(HttpProtocolHandler.IsOneShotOrLiveRelayHost(sendAnywhereUri));
        Assert.True(HttpProtocolHandler.IsOneShotOrLiveRelayHost(estmobUri));
        Assert.False(HttpProtocolHandler.IsOneShotOrLiveRelayHost(normalUri));

        using var handler = new HttpProtocolHandler(NullLogger<HttpProtocolHandler>.Instance);
        // Must return instantaneously WITHOUT making any network HEAD/Range request that would hang or expire the key.
        var probe = await handler.ProbeAsync(
            new DownloadRequest
            {
                Url = sendAnywhereUri.AbsoluteUri,
                SaveDirectory = _tempDir,
                Filename = "Send Anywhere (2026-12-15).zip"
            },
            CancellationToken.None);

        Assert.Equal(-1, probe.TotalBytes);
        Assert.False(probe.SupportsRanges);
        Assert.Equal("Send Anywhere (2026-12-15).zip", probe.SuggestedFilename);
        Assert.Equal(sendAnywhereUri.AbsoluteUri, probe.FinalUrl);
    }

    [Fact]
    public void EmbeddedMediaStreamResolver_ExtractsMotchillHlsStreamTitleAndThumbnail_AndSkipsBlankPlaceholder()
    {
        Assert.True(EmbeddedMediaStreamResolver.ShouldAttemptFallback("https://motchilly.xyz/phim/tru-ac-nhan-gian/tap-full"));
        Assert.False(EmbeddedMediaStreamResolver.ShouldAttemptFallback("https://www.youtube.com/watch?v=dQw4w9WgXcQ"));
        Assert.False(EmbeddedMediaStreamResolver.ShouldAttemptFallback("https://s6.kkphimplayer6.com/20260206/KuWPy2nG/index.m3u8"));

        const string sampleHtml = """
            <!doctype html>
            <html>
            <head>
              <title>Xem Phim Trừ Ác Nhân Gian Tập Full Vietsub - Motchill</title>
              <meta property="og:title" content="Xem Phim Trừ Ác Nhân Gian Tập Full Vietsub - Motchill" />
              <meta property="og:image" content="http://motchilly.xyz/storage/hinh-anh/tru-ac-nhan-gian-thumb.jpg" />
            </head>
            <body>
              <a onclick="chooseStreamingServer(this)"
                 data-type="m3u8"
                 data-id="24444"
                 data-link="https://s6.kkphimplayer6.com/20260206/KuWPy2nG/index.m3u8"
                 class="streaming-server current btn-sv btn btn-primary">Server #1</a>
              <a onclick="chooseStreamingServer(this)"
                 data-type="embed"
                 data-id="24446"
                 data-link="https://s3.streamvsmov.com/video/f9312bfb-3b25-41a4-8f7b-372acfe97c5d"
                 class="streaming-server btn-sv btn btn-primary">Server #2</a>
              <script>
                const fake = { file: "/themes/motchill/static/player/1s_blank.mp4" };
              </script>
            </body>
            </html>
            """;

        var resolved = EmbeddedMediaStreamResolver.ExtractFromHtml(
            sampleHtml,
            new Uri("https://motchilly.xyz/phim/tru-ac-nhan-gian/tap-full"));

        Assert.Equal("Xem Phim Trừ Ác Nhân Gian Tập Full Vietsub - Motchill", resolved.Title);
        Assert.Equal("https://motchilly.xyz/storage/hinh-anh/tru-ac-nhan-gian-thumb.jpg", resolved.ThumbnailUrl);
        Assert.True(resolved.Candidates.Count >= 1);
        Assert.Equal("https://s6.kkphimplayer6.com/20260206/KuWPy2nG/index.m3u8", resolved.Candidates[0].StreamUrl);
        Assert.Equal("hls", resolved.Candidates[0].StreamKind);
        Assert.Equal("https://motchilly.xyz/", resolved.Candidates[0].Referer);
        Assert.DoesNotContain(resolved.Candidates, c => c.StreamUrl.Contains("1s_blank.mp4", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void YtDlpParser_HlsFormatWithoutVcodecAndTildeSpacedProgress_ParsesAsVideoWithEstimatedSize()
    {
        const string hlsJson = """
            {
              "id": "index",
              "title": "index",
              "duration": 4450,
              "formats": [
                {
                  "format_id": "3500",
                  "ext": "mp4",
                  "protocol": "m3u8_native",
                  "width": 1920,
                  "height": 820,
                  "tbr": 3500.0
                }
              ],
              "subtitles": {}
            }
            """;

        var info = YtDlpParser.ParseInfoJson(hlsJson, "https://motchilly.xyz/phim/tru-ac-nhan-gian/tap-full");
        Assert.Single(info.Formats);
        var opt = info.Formats[0];
        Assert.Equal("3500", opt.FormatId);
        Assert.Equal(820, opt.Height);
        Assert.True(opt.FileSizeBytes is > 1_900_000_000 and < 2_000_000_000);

        var row = new MediaFormatRowViewModel(opt, "https://motchilly.xyz/thumb.jpg");
        Assert.False(row.IsAudioOnly);
        Assert.Equal("Video24", row.IconSymbol);
        Assert.Contains("820p", row.QualityDisplay, StringComparison.Ordinal);
        Assert.DoesNotContain("video-only", row.QualityDisplay, StringComparison.OrdinalIgnoreCase);

        Assert.True(YtDlpParser.TryParseProgressLine(
            "[download]   2.5% of ~ 883.61MiB at  113.72KiB/s ETA Unknown (frag 28/1113)",
            out var update));
        Assert.NotNull(update);
        Assert.Equal(2.5, update!.Percent, 2);
        Assert.True(update.TotalBytes > 800_000_000);
        Assert.True(update.SpeedBytesPerSecond > 100_000);
        Assert.Null(update.Eta);
    }

    [Fact]
    public void YtDlpMediaEngine_BuildDownloadArguments_UsesSanitizedSuggestedTitleAndConcurrentFragments()
    {
        var engine = new YtDlpMediaEngine(new StubDownloadRepository());
        var args = engine.BuildDownloadArguments(new MediaDownloadRequest(
            Url: "https://s6.kkphimplayer6.com/20260206/KuWPy2nG/index.m3u8",
            SaveDirectory: _tempDir,
            FormatId: "3500",
            SuggestedTitle: "Xem Phim: Trừ Ác Nhân Gian / Tập Full?"));

        Assert.Contains("--concurrent-fragments 8", args, StringComparison.Ordinal);
        Assert.Contains("Xem Phim Trừ Ác Nhân Gian Tập Full.%(ext)s", args, StringComparison.Ordinal);
        Assert.DoesNotContain("%(title)s", args, StringComparison.Ordinal);
    }

    [Fact]
    public void CjkStreamingPlatforms_CanonicalizeUrls_ResolveDefaultReferers_AndRouteToMediaEngine()
    {
        Assert.Equal(
            "https://www.bilibili.com/video/BV1xx411c7mD?p=3",
            YtDlpMediaEngine.CanonicalizeMediaUrl("https://www.bilibili.com/video/BV1xx411c7mD?p=3&spm_id_from=333.1007&vd_source=abc"));

        Assert.Equal(
            "https://www.douyin.com/video/7412345678901234567",
            YtDlpMediaEngine.CanonicalizeMediaUrl("https://www.douyin.com/discover?modal_id=7412345678901234567"));

        Assert.Equal("https://www.bilibili.com/", YtDlpMediaEngine.ResolveDefaultReferer("https://www.bilibili.com/video/BV1xx411c7mD"));
        Assert.Equal("https://www.iqiyi.com/", YtDlpMediaEngine.ResolveDefaultReferer("https://www.iqiyi.com/v_19rrk3abc.html"));
        Assert.Equal("https://www.iq.com/", YtDlpMediaEngine.ResolveDefaultReferer("https://www.iq.com/play/sample-12345"));
        Assert.Equal("https://v.youku.com/", YtDlpMediaEngine.ResolveDefaultReferer("https://v.youku.com/v_show/id_XMTIzNDU=.html"));
        Assert.Equal("https://v.qq.com/", YtDlpMediaEngine.ResolveDefaultReferer("https://v.qq.com/x/cover/mzc00200abc/z0045xyz.html"));
        Assert.Equal("https://wetv.vip/", YtDlpMediaEngine.ResolveDefaultReferer("https://wetv.vip/en/play/abc123/def456"));
        Assert.Equal("https://www.mgtv.com/", YtDlpMediaEngine.ResolveDefaultReferer("https://www.mgtv.com/b/123456/789012.html"));

        string[] platformUrls =
        [
            "https://www.bilibili.com/bangumi/play/ep12345",
            "https://b23.tv/abc123",
            "https://www.iqiyi.com/v_19rrk3abc.html",
            "https://www.iq.com/play/sample-12345",
            "https://v.youku.com/v_show/id_XMTIzNDU=.html",
            "https://v.qq.com/x/cover/mzc00200abc/z0045xyz.html",
            "https://wetv.vip/en/play/abc123/def456",
            "https://www.mgtv.com/b/123456/789012.html",
            "https://www.acfun.cn/v/ac123456"
        ];
        foreach (var u in platformUrls)
        {
            Assert.True(NamedPipeIpcServer.IsMediaPlatformOrStreamUrl(new Uri(u), null, null), $"Expected media routing for {u}");
        }

        var drmErr = YtDlpMediaEngine.ExtractCleanErrorMessage("ERROR: [iq.com] This video is DRM protected", 1);
        Assert.Contains("DRM", drmErr, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Widevine", drmErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SecurityHardening_BlocksCommandInjection_ZipSlip_Ssrf_DnsRebinding_AndUnsafeMime()
    {
        // 1. Command injection neutralization in PostProcessor RunCommand placeholders
        var safeCmd = PostProcessor.BuildSafePostProcessCommand(
            "echo {name} {file}",
            @"C:\Downloads\movie & calc.exe %COMSPEC%.mp4",
            @"C:\Downloads",
            "movie & calc.exe | whoami %COMSPEC%",
            ".mp4");
        Assert.DoesNotContain('&', safeCmd);
        Assert.DoesNotContain('|', safeCmd);
        Assert.DoesNotContain('%', safeCmd);

        // 2. Zip Slip traversal & untrusted update host protection in GitHubAppUpdater
        var evilZip = Path.Combine(_tempDir, "evil-update.zip");
        using (var zip = ZipFile.Open(evilZip, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("../../pwned.dll");
            using var sw = new StreamWriter(entry.Open());
            sw.Write("malicious");
        }

        var extractDest = Path.Combine(_tempDir, "extract-dest");
        Directory.CreateDirectory(extractDest);
        Assert.Throws<InvalidDataException>(() => GitHubAppUpdater.ExtractZipSafely(evilZip, extractDest));
        Assert.False(File.Exists(Path.Combine(_tempDir, "pwned.dll")));

        Assert.True(GitHubAppUpdater.IsTrustedUpdateAssetUri(new Uri("https://github.com/longtygu/JustDownIt/releases/download/v0.2.8/setup.exe")));
        Assert.True(GitHubAppUpdater.IsTrustedUpdateAssetUri(new Uri("https://release-assets.githubusercontent.com/file.zip")));
        Assert.False(GitHubAppUpdater.IsTrustedUpdateAssetUri(new Uri("http://github.com/longtygu/JustDownIt/releases/download/v0.2.8/setup.exe")));
        Assert.False(GitHubAppUpdater.IsTrustedUpdateAssetUri(new Uri("https://evil.example.com/setup.exe")));

        // 3. SSRF private/loopback guard in EmbeddedMediaStreamResolver
        Assert.False(EmbeddedMediaStreamResolver.IsSafePublicUri(new Uri("http://127.0.0.1:17891/ipc")));
        Assert.False(EmbeddedMediaStreamResolver.IsSafePublicUri(new Uri("http://localhost/admin")));
        Assert.False(EmbeddedMediaStreamResolver.IsSafePublicUri(new Uri("http://169.254.169.254/latest/meta-data/")));
        Assert.False(EmbeddedMediaStreamResolver.IsSafePublicUri(new Uri("http://192.168.1.1/")));
        Assert.False(EmbeddedMediaStreamResolver.IsSafePublicUri(new Uri("http://10.0.0.5/")));
        Assert.True(EmbeddedMediaStreamResolver.IsSafePublicUri(new Uri("https://example.com/watch")));

        // 4. Loopback IPC bridge DNS rebinding, CRLF origin injection & URL scheme guards
        Assert.True(NamedPipeIpcServer.IsAllowedLoopbackHostHeader("127.0.0.1:17891"));
        Assert.True(NamedPipeIpcServer.IsAllowedLoopbackHostHeader("localhost:17891"));
        Assert.False(NamedPipeIpcServer.IsAllowedLoopbackHostHeader("evil.com:17891"));
        Assert.True(NamedPipeIpcServer.IsAllowedExtensionOrigin("chrome-extension://abcdefghijklmnop"));
        Assert.False(NamedPipeIpcServer.IsAllowedExtensionOrigin("https://evil.com"));
        Assert.False(NamedPipeIpcServer.IsAllowedExtensionOrigin("chrome-extension://abcdefghijklmnop\r\nX-Injected: 1"));
        Assert.True(NamedPipeIpcServer.IsAllowedDownloadScheme("https"));
        Assert.False(NamedPipeIpcServer.IsAllowedDownloadScheme("file"));
        Assert.False(NamedPipeIpcServer.IsAllowedDownloadScheme("javascript"));

        // 5. Loopback preview XSS Content-Type & remote filename traversal guards
        Assert.Equal("application/octet-stream", HttpPartPreviewServer.SanitizePreviewContentType("text/html; charset=utf-8"));
        Assert.Equal("application/octet-stream", HttpPartPreviewServer.SanitizePreviewContentType("image/svg+xml"));
        Assert.Equal("video/mp4", HttpPartPreviewServer.SanitizePreviewContentType("video/mp4"));
        Assert.Equal("evil.exe", RemoteWebHostService.SanitizeRemoteFilename(@"..\..\Windows\System32\evil.exe"));
        Assert.Equal("download.bin", RemoteWebHostService.SanitizeRemoteFilename(".."));
    }

    [Fact]
    public async Task MediaDownloadViewModel_MinimizeToMain_DetachesActiveDownloadWithoutCanceling_AndUpdatesSpeedChart()
    {
        var downloadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowFinish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var wasCanceled = false;

        var fakeEngine = new DetachableTestMediaEngine(async (req, progress, ct) =>
        {
            downloadStarted.TrySetResult();
            progress?.Report(new MediaProgressUpdate(
                Percent: 45.0,
                TotalBytes: 100_000_000,
                DownloadedBytes: 45_000_000,
                SpeedBytesPerSecond: 12_500_000,
                Eta: TimeSpan.FromSeconds(5)));

            try
            {
                await allowFinish.Task.WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                wasCanceled = true;
                throw;
            }

            return new DownloadItem
            {
                Id = "media-detach-1",
                Url = req.Url,
                Filename = "sample-video.mp4",
                FinalPath = Path.Combine(req.SaveDirectory, "sample-video.mp4"),
                TotalBytes = 100_000_000,
                DownloadedBytes = 100_000_000,
                Status = DownloadStatus.Completed
            };
        });

        var vm = new MediaDownloadViewModel(
            fakeEngine,
            new PortableSettings { DefaultDownloadDirectory = _tempDir });
        vm.Url = "https://example.com/stream.m3u8";

        var minimizedRaised = false;
        var closeRaised = false;
        vm.MinimizeToMainRequested += (_, _) => minimizedRaised = true;
        vm.CloseRequested += (_, _) => closeRaised = true;

        var downloadTask = vm.DownloadCommand.ExecuteAsync(null);
        await downloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        // Allow Progress<T> callback to dispatch
        await Task.Delay(50);

        Assert.True(vm.ShowLiveTelemetryPanel);
        Assert.True(vm.SpeedGraphPoints.Count >= 1);
        Assert.Equal("45.0%", vm.ProgressPercentDisplay);

        // User clicks "Thu nhỏ về giao diện chính" and dialog closes -> Dispose() must NOT cancel yt-dlp!
        vm.MinimizeToMainCommand.Execute(null);
        Assert.True(minimizedRaised);
        Assert.True(closeRaised);
        Assert.True(vm.IsDetachedToBackground);
        vm.Dispose();

        // Let background download complete cleanly after dialog disposal
        allowFinish.TrySetResult(true);
        await downloadTask.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(wasCanceled);

        // Also verify 100% yt-dlp completion progress line parser
        Assert.True(YtDlpParser.TryParseProgressLine(
            "[download] 100% of 42.15MiB in 00:05 at 8.43MiB/s",
            out var completedUpdate));
        Assert.NotNull(completedUpdate);
        Assert.Equal(100.0, completedUpdate!.Percent, 1);
    }

    [Fact]
    public void YtDlpMediaEngine_HlsHttp400Protection_NormalizesReferer_PreservesSignedQuery_AndAddsHeaderlessFallback()
    {
        // 1. Signed CDN tokens must NOT be altered by CanonicalizeMediaUrl
        const string signedM3u8 = "https://cdn.example.com/live/index.m3u8?token=abc%2Bdef%2F123%3D&exp=1799999999";
        Assert.Equal(signedM3u8, YtDlpMediaEngine.CanonicalizeMediaUrl(signedM3u8));
        Assert.True(YtDlpMediaEngine.IsDirectPlaylistUrl(signedM3u8));

        // 2. Non-ASCII Vietnamese Referer must be percent-encoded to strict RFC 9110 ASCII
        var asciiRef = YtDlpMediaEngine.NormalizeAsciiReferer("https://site.example.com/phim/trừ-ác-nhân-gian/tập-1");
        Assert.NotNull(asciiRef);
        Assert.True(asciiRef!.All(static c => c is >= (char)0x20 and < (char)0x7F));
        Assert.Equal("https://site.example.com/", YtDlpMediaEngine.TryGetOriginReferer(asciiRef));

        // 3. Direct .m3u8 probe profiles try clean origin-only (no cookies) first, then full, then headerless, then stream-origin
        var profiles = YtDlpMediaEngine.BuildProbeAttemptProfiles(
            signedM3u8,
            cookies: "session=huge_cookie_value",
            referer: "https://site.example.com/phim/trừ-ác-nhân-gian/tập-1",
            userAgent: "Mozilla/5.0 Test");

        Assert.True(profiles.Count >= 4);
        Assert.False(profiles[0].UseCookies);
        Assert.Equal("https://site.example.com/", profiles[0].Referer);
        Assert.True(profiles[0].AcceptAnyMedia);
        Assert.Contains(profiles, static p => !p.UseCookies && p.Referer is null && p.UserAgent is null);
        Assert.Contains(profiles, static p => !p.UseCookies && p.Referer == "https://cdn.example.com/");
    }

    [Fact]
    public void UniversalVideoAndAudioDiscovery_ExtractsAudioTagsJsonLdOgMedia_AndRoutesPlatformsVsDirectAudio()
    {
        const string podcastHtml = """
            <!doctype html>
            <html>
            <head>
              <meta property="og:title" content="Ambient Synth Session #42" />
              <meta property="og:audio" content="https://cdn.music.example/tracks/session42.mp3" />
              <script type="application/ld+json">
                {
                  "@type": "AudioObject",
                  "contentUrl": "https:\/\/cdn.music.example\/tracks\/session42-lossless.flac"
                }
              </script>
            </head>
            <body>
              <audio src="https://cdn.music.example/tracks/session42-preview.m4a"></audio>
            </body>
            </html>
            """;

        var resolved = EmbeddedMediaStreamResolver.ExtractFromHtml(
            podcastHtml,
            new Uri("https://music.example/episode/42"));

        Assert.Equal("Ambient Synth Session #42", resolved.Title);
        Assert.Contains(resolved.Candidates, c => c.StreamUrl.EndsWith("session42.mp3", StringComparison.OrdinalIgnoreCase) && c.StreamKind == "audio");
        Assert.Contains(resolved.Candidates, c => c.StreamUrl.EndsWith("session42-lossless.flac", StringComparison.OrdinalIgnoreCase) && c.StreamKind == "audio");
        Assert.Contains(resolved.Candidates, c => c.StreamUrl.EndsWith("session42-preview.m4a", StringComparison.OrdinalIgnoreCase) && c.StreamKind == "audio");

        // Audio streaming platforms & HLS playlists route to Multimedia Extractor (yt-dlp)
        Assert.True(NamedPipeIpcServer.IsMediaPlatformOrStreamUrl(new Uri("https://soundcloud.com/artist/track-name"), null, null));
        Assert.True(NamedPipeIpcServer.IsMediaPlatformOrStreamUrl(new Uri("https://zingmp3.vn/bai-hat/Ten-Bai-Hat/ZW6789AB.html"), null, null));
        Assert.True(NamedPipeIpcServer.IsMediaPlatformOrStreamUrl(new Uri("https://www.nhaccuatui.com/bai-hat/ten-bai-hat.abc.html"), null, null));
        Assert.True(NamedPipeIpcServer.IsMediaPlatformOrStreamUrl(new Uri("https://artist.bandcamp.com/track/demo"), null, null));
        Assert.True(NamedPipeIpcServer.IsMediaPlatformOrStreamUrl(new Uri("https://cf-hls-media.sndcdn.com/playlist/abc/index.m3u8"), "hls", "application/vnd.apple.mpegurl"));

        // Direct progressive audio files route to fast multi-segment HTTP download
        Assert.False(NamedPipeIpcServer.IsMediaPlatformOrStreamUrl(new Uri("https://mp3-s1-zmp3.zmdcdn.me/track128.mp3"), "audio", "audio/mpeg"));
        Assert.False(NamedPipeIpcServer.IsMediaPlatformOrStreamUrl(new Uri("https://cdn.example.com/song.flac"), "audio", "audio/flac"));

        // Audio platform categorization & default Referers
        Assert.True(YtDlpMediaEngine.IsAudioPlatformOrFileUrl("https://soundcloud.com/artist/track-name"));
        Assert.True(YtDlpMediaEngine.IsAudioPlatformOrFileUrl("https://zingmp3.vn/bai-hat/Ten-Bai-Hat/ZW6789AB.html"));
        Assert.False(YtDlpMediaEngine.IsAudioPlatformOrFileUrl("https://zingmp3.vn/video-clip/Ten-MV/ZW6789AB.html"));
        Assert.Equal("https://soundcloud.com/", YtDlpMediaEngine.ResolveDefaultReferer("https://soundcloud.com/artist/track-name"));
        Assert.Equal("https://zingmp3.vn/", YtDlpMediaEngine.ResolveDefaultReferer("https://zingmp3.vn/bai-hat/Ten-Bai-Hat/ZW6789AB.html"));
    }

    [Fact]
    public void AudioDownloadFix_SoundCloudAndAudioStreams_ExtractNativeAudioInsteadOfMp4OrMkv()
    {
        var engine = new YtDlpMediaEngine(new StubDownloadRepository());

        // 1. SoundCloud URL with FFmpeg available and no explicit AudioExtractFormat -> auto-extracts MP3, never merges MKV/MP4
        var scArgs = engine.BuildDownloadArguments(
            new MediaDownloadRequest(
                Url: "https://soundcloud.com/artist/midnight-groove",
                SaveDirectory: _tempDir,
                FormatId: "hls_aac_160k"),
            ffmpegDirectory: _tempDir);

        Assert.Contains("-x --audio-format m4a --audio-quality 0", scArgs, StringComparison.Ordinal);
        Assert.DoesNotContain("--merge-output-format", scArgs, StringComparison.Ordinal);
        Assert.DoesNotContain("+bestaudio", scArgs, StringComparison.Ordinal);
        Assert.DoesNotContain("[ext=mp4]", scArgs, StringComparison.Ordinal);

        // 2. SoundCloud URL with "best" preset and FFmpeg -> defaults to MP3 extraction
        var scBestArgs = engine.BuildDownloadArguments(
            new MediaDownloadRequest(
                Url: "https://soundcloud.com/artist/midnight-groove",
                SaveDirectory: _tempDir,
                FormatId: "best"),
            ffmpegDirectory: _tempDir);

        Assert.Contains("-x --audio-format mp3 --audio-quality 0", scBestArgs, StringComparison.Ordinal);
        Assert.DoesNotContain("--merge-output-format", scBestArgs, StringComparison.Ordinal);

        // 3. Audio-only selection without FFmpeg -> selects native audio formats, never [ext=mp4]
        var noFfmpegAudio = engine.BuildDownloadArguments(
            new MediaDownloadRequest(
                Url: "https://soundcloud.com/artist/midnight-groove",
                SaveDirectory: _tempDir,
                IsAudioOnly: true),
            ffmpegDirectory: null);

        Assert.Contains("bestaudio[ext=mp3]/bestaudio[ext=m4a]", noFfmpegAudio, StringComparison.Ordinal);
        Assert.DoesNotContain("[ext=mp4]", noFfmpegAudio, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostProcessor_DomainSpecificCustomRule_ConvertsSoundCloudAndSpotifyMp4ToMp3Only()
    {
        var scMp4 = Path.Combine(_tempDir, "sc-track.mp4");
        var ytMp4 = Path.Combine(_tempDir, "yt-video.mp4");
        await File.WriteAllBytesAsync(scMp4, [0x00, 0x01, 0x02, 0x03]);
        await File.WriteAllBytesAsync(ytMp4, [0x00, 0x01, 0x02, 0x03]);

        var invokedCommands = new List<string>();
        var processor = new PostProcessor(
            NullLogger<PostProcessor>.Instance,
            processRunner: async (exe, args, ct) =>
            {
                invokedCommands.Add(args);
                var outPath = ExtractQuotedOutputPath(args);
                await File.WriteAllBytesAsync(outPath, [0x49, 0x44, 0x33, 0x04], ct);
                return 0;
            },
            defenderPathResolver: () => null,
            ffmpegPathResolver: () => @"C:\fake\ffmpeg.exe");

        var domainRule = new CustomPostProcessRule
        {
            Name = "SoundCloud/Spotify MP4 -> MP3",
            IsEnabled = true,
            DomainPattern = "soundcloud.com, spotify.com",
            SourceExtensions = ".mp4",
            ActionType = PostProcessActionType.ConvertMedia,
            TargetFormat = "mp3",
            OverwriteOriginal = true
        };

        var options = new PostProcessOptions(
            AutoExtractArchives: false,
            ScanWithWindowsDefender: false,
            AutoMoveDirectory: null,
            CompletionAction: PostCompletionAction.None,
            CustomRules: [domainRule]);

        // SoundCloud item matches domain + .mp4 -> converts and replaces with .mp3
        var scItem = new DownloadItem
        {
            Id = "dl-sc-1",
            Url = "https://cf-hls-media.sndcdn.com/playlist/track.m3u8",
            OriginalUrl = "https://soundcloud.com/artist/sc-track",
            Filename = "sc-track.mp4",
            FinalPath = scMp4,
            SaveDirectory = _tempDir
        };
        var scRes = await processor.ExecuteAsync(scItem, options);
        Assert.True(scRes.Converted);
        Assert.Equal(1, scRes.CustomRulesExecuted);
        Assert.EndsWith(".mp3", scRes.FinalPathAfterMove!, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(scRes.FinalPathAfterMove));
        Assert.False(File.Exists(scMp4));
        Assert.Single(invokedCommands);

        // YouTube item does NOT match soundcloud.com / spotify.com -> skipped untouched
        var ytItem = new DownloadItem
        {
            Id = "dl-yt-1",
            Url = "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
            OriginalUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
            Filename = "yt-video.mp4",
            FinalPath = ytMp4,
            SaveDirectory = _tempDir
        };
        var ytRes = await processor.ExecuteAsync(ytItem, options);
        Assert.False(ytRes.Converted);
        Assert.Equal(0, ytRes.CustomRulesExecuted);
        Assert.True(File.Exists(ytMp4));
        Assert.Single(invokedCommands);

        // Direct unit assertions on domain matcher
        Assert.True(PostProcessor.MatchesDomainPattern("https://open.spotify.com/track/123", "soundcloud.com, spotify.com"));
        Assert.True(PostProcessor.MatchesDomainPattern("https://m.soundcloud.com/artist/song", "*.soundcloud.com"));
        Assert.False(PostProcessor.MatchesDomainPattern("https://vimeo.com/123456", "soundcloud.com, spotify.com"));
        Assert.Contains("[soundcloud.com, spotify.com]", domainRule.SummaryText, StringComparison.Ordinal);
    }

    [Fact]
    public void MediaConverterService_ParsesProbeMetadata_AndBuildsQualityArguments()
    {
        const string sampleStderr = """
            Input #0, matroska,webm, from 'sample.mkv':
              Duration: 00:04:12.50, start: 0.000000, bitrate: 3450 kb/s
              Stream #0:0: Video: h264 (High), yuv420p(tv, bt709), 1920x1080 [SAR 1:1 DAR 16:9], 60 fps, 60 tbr
              Stream #0:1: Audio: opus, 48000 Hz, stereo, fltp, 160 kb/s
            """;

        var summary = MediaConverterService.ParseProbeOutput(@"C:\videos\sample.mkv", 104_857_600, sampleStderr);
        Assert.True(summary.HasVideo);
        Assert.True(summary.HasAudio);
        Assert.Equal("h264", summary.VideoCodec);
        Assert.Equal("1920x1080", summary.Resolution);
        Assert.Equal(60, summary.Fps);
        Assert.Equal("opus", summary.AudioCodec);
        Assert.Equal(48000, summary.AudioSampleRateHz);
        Assert.Equal(160, summary.AudioBitrateKbps);
        Assert.NotNull(summary.Duration);
        Assert.Equal(252.5, summary.Duration!.Value.TotalSeconds, 1);

        var svc = new MediaConverterService(() => @"C:\fake\ffmpeg.exe");
        var videoArgs = svc.BuildFfmpegArguments(
            new MediaConvertRequest(
                InputPath: Path.Combine(_tempDir, "in.mkv"),
                OutputDirectory: _tempDir,
                TargetFormat: "mp4",
                VideoCodec: "libx264",
                VideoCrf: 20,
                EncodingPreset: "fast",
                VideoResolution: "720",
                VideoFps: "30",
                AudioBitrate: "256k",
                AudioSampleRate: "48000",
                AudioChannels: "stereo"),
            Path.Combine(_tempDir, "out.mp4"));

        Assert.Contains("-c:v libx264", videoArgs, StringComparison.Ordinal);
        Assert.Contains("-crf 20", videoArgs, StringComparison.Ordinal);
        Assert.Contains("-preset fast", videoArgs, StringComparison.Ordinal);
        Assert.Contains("scale=-2:720", videoArgs, StringComparison.Ordinal);
        Assert.Contains("-r 30", videoArgs, StringComparison.Ordinal);
        Assert.Contains("-c:a aac -b:a 256k -ar 48000 -ac 2", videoArgs, StringComparison.Ordinal);
        Assert.Contains("-movflags +faststart", videoArgs, StringComparison.Ordinal);

        var audioArgs = svc.BuildFfmpegArguments(
            new MediaConvertRequest(
                InputPath: Path.Combine(_tempDir, "song.mp4"),
                OutputDirectory: _tempDir,
                TargetFormat: "mp3",
                AudioBitrate: "320k",
                AudioSampleRate: "44100",
                AudioChannels: "stereo"),
            Path.Combine(_tempDir, "song.mp3"));

        Assert.Contains("-vn -c:a libmp3lame -b:a 320k -ar 44100 -ac 2", audioArgs, StringComparison.Ordinal);
    }

    [Fact]
    public void AppleLiquidGlassTheme_ProvidesTranslucentSpecularPaletteAndMacChrome()
    {
        var preset = AppearancePaletteBuilder.ResolvePreset("AppleLiquidGlass");
        Assert.Equal("AppleLiquidGlass", preset.Id);
        Assert.Equal(OsChromeStyle.AppleLiquidGlass, preset.ChromeStyle);
        Assert.Equal("Acrylic", preset.RecommendedBackdrop);
        Assert.Equal(16, preset.CardCornerRadius);
        Assert.True(preset.HasGlossHighlight);

        var lightPalette = AppearancePaletteBuilder.Build(
            isDark: false,
            accentHex: preset.AccentHex,
            windowOpacity: 0.78,
            backdropType: "Acrylic",
            cardOpacity: 0.76,
            cardTintStrength: 0.10,
            backdropBlurStrength: 75,
            themePreset: preset.Id);

        Assert.Equal(OsChromeStyle.AppleLiquidGlass, lightPalette.ChromeStyle);
        Assert.True(lightPalette.WindowSurface.A < 220);
        Assert.True(lightPalette.Panel.A < 180);
        Assert.Equal(255, lightPalette.CardBorder.R);
        Assert.Equal(255, lightPalette.CardBorder.G);
        Assert.Equal(255, lightPalette.CardBorder.B);

        var titleBrush = ThemeManagerService.BuildTitleBarBrush(lightPalette);
        Assert.IsType<System.Windows.Media.LinearGradientBrush>(titleBrush);
    }

    private sealed class DetachableTestMediaEngine(
        Func<MediaDownloadRequest, IProgress<MediaProgressUpdate>?, CancellationToken, Task<DownloadItem>> onDownload) : IMediaEngine
    {
        public bool IsYtDlpAvailable => true;
        public bool IsFfmpegAvailable => true;
        public Task<MediaInfo> ProbeFormatsAsync(string url, CancellationToken ct = default) => throw new NotImplementedException();
        public string BuildDownloadArguments(MediaDownloadRequest request, string? ffmpegDirectory = null) => string.Empty;
        public Task<DownloadItem> DownloadMediaAsync(
            MediaDownloadRequest request,
            IProgress<MediaProgressUpdate>? progress = null,
            CancellationToken ct = default) => onDownload(request, progress, ct);
    }

    private sealed class StubDownloadRepository : IDownloadRepository
    {
        public Task<DownloadItem?> GetByIdAsync(string id, CancellationToken ct = default) => Task.FromResult<DownloadItem?>(null);
        public Task<IReadOnlyList<DownloadItem>> GetAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<DownloadItem>>([]);
        public Task UpsertAsync(DownloadItem item, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpdateProgressAsync(string id, long downloadedBytes, DownloadStatus status, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteAsync(string id, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<DownloadChunk>> GetChunksAsync(string downloadId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<DownloadChunk>>([]);
        public Task SaveChunksAsync(string downloadId, IReadOnlyList<DownloadChunk> chunks, CancellationToken ct = default) => Task.CompletedTask;
        public Task AppendLogAsync(string downloadId, string level, string message, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<DownloadLogEntry>> GetLogsAsync(string downloadId, int limit = 200, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<DownloadLogEntry>>([]);
    }

    private sealed class InMemoryCategoryRuleRepo : ICategoryRuleRepository
    {
        private readonly Dictionary<string, CategoryRule> _items = new(StringComparer.Ordinal);

        public Task<IReadOnlyList<CategoryRule>> GetAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CategoryRule>>(_items.Values.OrderBy(static r => r.Priority).ToList());

        public Task UpsertAsync(CategoryRule rule, CancellationToken ct = default)
        {
            _items[rule.Id] = rule;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string id, CancellationToken ct = default)
        {
            _items.Remove(id);
            return Task.CompletedTask;
        }
    }

    private static string ExtractQuotedOutputPath(string args)
    {
        var lastQuote = args.LastIndexOf('"');
        var prevQuote = args.LastIndexOf('"', lastQuote - 1);
        return args[(prevQuote + 1)..lastQuote];
    }

    private sealed class FakeMediaEngine : IMediaEngine
    {
        public bool IsYtDlpAvailable => true;
        public bool IsFfmpegAvailable => true;
        public Task<MediaInfo> ProbeFormatsAsync(string url, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MediaInfo> ProbeFormatsAsync(string url, string? cookies, string? referer, string? userAgent, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<DownloadItem> DownloadMediaAsync(MediaDownloadRequest request, IProgress<MediaProgressUpdate>? progress = null, CancellationToken ct = default) => throw new NotImplementedException();
        public string BuildDownloadArguments(MediaDownloadRequest request, string? ffmpegDirectory = null) => string.Empty;
    }
}
