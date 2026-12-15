using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using JustDownIt.Core.Abstractions;
using JustDownIt.Core.Models;
using JustDownIt.Core.Text;

namespace JustDownIt.Core.Media;

public sealed class YtDlpMediaEngine : IMediaEngine
{
    private readonly IDownloadRepository _downloadRepository;
    private readonly IPostProcessor? _postProcessor;
    private readonly PortableSettings? _settings;
    private readonly string? _explicitYtDlpPath;
    private readonly string? _explicitFfmpegPath;
    private readonly ConcurrentDictionary<string, ActiveMediaSession> _activeSessions = new(StringComparer.Ordinal);

    public event EventHandler<DownloadProgressSnapshot>? MediaProgressUpdated;

    private sealed class ActiveMediaSession(CancellationTokenSource linkedCts, DownloadProgressSnapshot snapshot)
    {
        public CancellationTokenSource LinkedCts { get; } = linkedCts;
        public DownloadProgressSnapshot Snapshot { get; set; } = snapshot;
    }

    public IReadOnlyList<DownloadProgressSnapshot> GetActiveMediaDownloads() =>
        _activeSessions.Values.Select(static s => s.Snapshot).ToList();

    public bool CancelActiveMediaDownload(string downloadId)
    {
        if (string.IsNullOrWhiteSpace(downloadId) || !_activeSessions.TryGetValue(downloadId, out var session))
        {
            return false;
        }

        try
        {
            session.LinkedCts.Cancel();
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    public void CancelAllActiveMediaDownloads()
    {
        foreach (var session in _activeSessions.Values)
        {
            try
            {
                session.LinkedCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already finished.
            }
        }
    }

    private void PublishMediaSnapshot(
        DownloadItem item,
        double speedBytesPerSecond,
        TimeSpan? eta,
        int activeConnections,
        bool isActive)
    {
        var snap = new DownloadProgressSnapshot(
            DownloadId: item.Id,
            Filename: item.Filename,
            Status: item.Status,
            TotalBytes: item.TotalBytes,
            DownloadedBytes: item.DownloadedBytes,
            SpeedBytesPerSecond: speedBytesPerSecond,
            EstimatedRemaining: eta,
            ActiveConnections: activeConnections,
            WorkStealCount: 0,
            Chunks: [],
            ErrorMessage: item.ErrorMessage);

        if (isActive && _activeSessions.TryGetValue(item.Id, out var session))
        {
            session.Snapshot = snap;
        }

        MediaProgressUpdated?.Invoke(this, snap);
    }

    public YtDlpMediaEngine(
        IDownloadRepository downloadRepository,
        string? ytDlpPath = null,
        string? ffmpegPath = null,
        IPostProcessor? postProcessor = null,
        PortableSettings? settings = null)
    {
        _downloadRepository = downloadRepository ?? throw new ArgumentNullException(nameof(downloadRepository));
        _explicitYtDlpPath = string.IsNullOrWhiteSpace(ytDlpPath) ? null : Path.GetFullPath(ytDlpPath);
        _explicitFfmpegPath = string.IsNullOrWhiteSpace(ffmpegPath) ? null : Path.GetFullPath(ffmpegPath);
        _postProcessor = postProcessor;
        _settings = settings;
    }

    public bool IsYtDlpAvailable => ResolveExecutablePath(_explicitYtDlpPath, "yt-dlp.exe", AppPaths.GetYtDlpPath()) is not null;
    public bool IsFfmpegAvailable => ResolveExecutablePath(_explicitFfmpegPath, "ffmpeg.exe", AppPaths.GetFfmpegPath()) is not null;

    internal string? ResolveYtDlpExecutable() =>
        ResolveExecutablePath(_explicitYtDlpPath, "yt-dlp.exe", AppPaths.GetYtDlpPath());

    internal string? ResolveFfmpegExecutable() =>
        ResolveExecutablePath(_explicitFfmpegPath, "ffmpeg.exe", AppPaths.GetFfmpegPath());

    private static string? ResolveExecutablePath(string? explicitPath, string exeFileName, string defaultAppPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return File.Exists(explicitPath) ? explicitPath : null;
        }

        if (File.Exists(defaultAppPath))
        {
            return defaultAppPath;
        }

        var installDir = AppPaths.GetInstallDirectory();
        var installBinCandidate = Path.Combine(installDir, "bin", exeFileName);
        if (File.Exists(installBinCandidate))
        {
            return installBinCandidate;
        }

        var installRootCandidate = Path.Combine(installDir, exeFileName);
        if (File.Exists(installRootCandidate))
        {
            return installRootCandidate;
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    var candidate = Path.Combine(dir, exeFileName);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (ArgumentException)
                {
                    // Skip malformed PATH entries.
                }
            }
        }

        return null;
    }

    private static readonly HashSet<string> AllowedAudioFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp3", "flac", "m4a", "wav", "ogg", "opus", "aac"
    };

    private const string DefaultBrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    internal static bool IsDirectPlaylistUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var path = uri.AbsolutePath;
        return path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ||
               path.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase) ||
               path.Contains(".m3u8", StringComparison.OrdinalIgnoreCase) ||
               path.Contains(".mpd", StringComparison.OrdinalIgnoreCase);
    }

    internal static string? NormalizeAsciiReferer(string? rawReferer)
    {
        if (string.IsNullOrWhiteSpace(rawReferer) || ContainsHeaderControlChars(rawReferer))
        {
            return null;
        }

        var trimmed = rawReferer.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            !(string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
              string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        // Uri.AbsoluteUri percent-encodes any non-ASCII Unicode path characters (Vietnamese/CJK/spaces)
        // so strict Nginx/OpenResty/Cloudflare proxies never reject the Referer header with HTTP 400.
        var encoded = uri.AbsoluteUri;
        return encoded.Length <= 1024 ? encoded : uri.GetLeftPart(UriPartial.Authority) + "/";
    }

    internal static string? TryGetOriginReferer(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return null;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return uri.GetLeftPart(UriPartial.Authority) + "/";
    }

    internal static List<(bool UseCookies, string? Referer, string? UserAgent, string? ExtractorArgs, bool AcceptAnyMedia)> BuildProbeAttemptProfiles(
        string validatedUrl,
        string? cookies,
        string? referer,
        string? userAgent)
    {
        var list = new List<(bool UseCookies, string? Referer, string? UserAgent, string? ExtractorArgs, bool AcceptAnyMedia)>();
        var isYouTube = IsYouTubeUrl(validatedUrl);
        var isPlaylist = IsDirectPlaylistUrl(validatedUrl);
        var normalizedReferer = NormalizeAsciiReferer(referer) ?? ResolveDefaultReferer(validatedUrl);
        var originReferer = TryGetOriginReferer(normalizedReferer);
        var streamOrigin = TryGetOriginReferer(validatedUrl);
        var effectiveUa = !string.IsNullOrWhiteSpace(userAgent) && !ContainsHeaderControlChars(userAgent)
            ? userAgent.Trim()
            : DefaultBrowserUserAgent;
        var hasCookies = !string.IsNullOrWhiteSpace(cookies);

        void AddUnique(bool useCookies, string? refHeader, string? ua, string? extArgs, bool acceptAny)
        {
            var entry = (useCookies, refHeader, ua, extArgs, acceptAny);
            if (!list.Contains(entry))
            {
                list.Add(entry);
            }
        }

        if (isYouTube)
        {
            AddUnique(false, normalizedReferer, effectiveUa, null, false);
            AddUnique(false, normalizedReferer, effectiveUa, "youtube:player_client=android_vr,tv_embedded,web", false);
            if (hasCookies)
            {
                AddUnique(true, normalizedReferer, effectiveUa, null, false);
            }

            return list;
        }

        if (isPlaylist)
        {
            // Direct HLS/DASH CDNs frequently reject large third-party cookies or non-ASCII/long Referers with HTTP 400.
            // Try clean origin Referer (no cookies) first, then full Referer (+ cookies), then minimal headerless, then stream-origin.
            AddUnique(false, originReferer, effectiveUa, null, true);
            if (!string.Equals(normalizedReferer, originReferer, StringComparison.OrdinalIgnoreCase) || hasCookies)
            {
                AddUnique(hasCookies, normalizedReferer, effectiveUa, null, true);
            }

            AddUnique(false, null, null, null, false);
            if (!string.IsNullOrWhiteSpace(streamOrigin) &&
                !string.Equals(streamOrigin, originReferer, StringComparison.OrdinalIgnoreCase))
            {
                AddUnique(false, streamOrigin, effectiveUa, null, true);
            }

            return list;
        }

        if (hasCookies)
        {
            AddUnique(true, normalizedReferer, effectiveUa, null, false);
        }

        AddUnique(false, normalizedReferer, effectiveUa, null, false);
        if (!string.Equals(originReferer, normalizedReferer, StringComparison.OrdinalIgnoreCase))
        {
            AddUnique(false, originReferer, effectiveUa, null, false);
        }

        AddUnique(false, null, null, null, false);
        return list;
    }

    public Task<MediaInfo> ProbeFormatsAsync(string url, CancellationToken ct = default) =>
        ProbeFormatsAsync(url, cookies: null, referer: null, userAgent: null, ct);

    public async Task<MediaInfo> ProbeFormatsAsync(
        string url,
        string? cookies,
        string? referer,
        string? userAgent,
        CancellationToken ct = default)
    {
        var validatedUrl = CanonicalizeMediaUrl(ValidateHttpUrl(url));
        var ytDlpExe = ResolveYtDlpExecutable();
        if (string.IsNullOrWhiteSpace(ytDlpExe))
        {
            var expectedPath = _explicitYtDlpPath ?? AppPaths.GetYtDlpPath();
            throw new FileNotFoundException($"yt-dlp.exe not found at '{expectedPath}'.", expectedPath);
        }

        var attempts = BuildProbeAttemptProfiles(validatedUrl, cookies, referer, userAgent);

        Exception? lastFailure = null;
        for (var i = 0; i < attempts.Count; i++)
        {
            var (useCookies, attemptReferer, attemptUa, ytArgs, acceptAny) = attempts[i];
            var (exitCode, stdout, stderr) = await RunYtDlpProbeOnceAsync(
                ytDlpExe,
                validatedUrl,
                useCookies ? cookies : null,
                attemptReferer,
                attemptUa,
                ytArgs,
                acceptAny,
                ct).ConfigureAwait(false);

            if (exitCode == 0 && !string.IsNullOrWhiteSpace(stdout))
            {
                var info = YtDlpParser.ParseInfoJson(stdout, validatedUrl);
                if (info.Formats.Count > 0 || i == attempts.Count - 1)
                {
                    return info with { ResolvedReferer = attemptReferer };
                }

                // Got metadata with 0 formats -> try next strategy if available, keeping this as fallback.
                lastFailure = new InvalidOperationException("No downloadable formats found in this client profile.");
                continue;
            }

            var summary = ExtractCleanErrorMessage(stderr, exitCode);
            lastFailure = new InvalidOperationException($"yt-dlp probe failed: {summary}");
        }

        if (EmbeddedMediaStreamResolver.ShouldAttemptFallback(validatedUrl))
        {
            var resolved = await EmbeddedMediaStreamResolver.ResolveAsync(
                validatedUrl,
                cookies,
                referer,
                userAgent,
                ct).ConfigureAwait(false);

            if (resolved is not null && resolved.Candidates.Count > 0)
            {
                var effectiveUa = !string.IsNullOrWhiteSpace(userAgent) && !ContainsHeaderControlChars(userAgent)
                    ? userAgent.Trim()
                    : DefaultBrowserUserAgent;

                foreach (var candidate in resolved.Candidates.Take(3))
                {
                    var candidateReferers = new[]
                    {
                        NormalizeAsciiReferer(candidate.Referer),
                        null,
                        TryGetOriginReferer(candidate.StreamUrl)
                    }.Distinct(StringComparer.OrdinalIgnoreCase);

                    foreach (var candRef in candidateReferers)
                    {
                        var (exitCode, stdout, stderr) = await RunYtDlpProbeOnceAsync(
                            ytDlpExe,
                            candidate.StreamUrl,
                            cookies: null,
                            referer: candRef,
                            userAgent: candRef is null ? null : effectiveUa,
                            extractorArgs: null,
                            acceptAnyMedia: candRef is not null,
                            ct).ConfigureAwait(false);

                        if (exitCode == 0 && !string.IsNullOrWhiteSpace(stdout))
                        {
                            var info = YtDlpParser.ParseInfoJson(stdout, validatedUrl);
                            var bestTitle = EmbeddedMediaStreamResolver.IsGenericStreamTitle(info.Title) && !string.IsNullOrWhiteSpace(resolved.Title)
                                ? resolved.Title!
                                : info.Title;
                            var bestThumb = !string.IsNullOrWhiteSpace(info.ThumbnailUrl)
                                ? info.ThumbnailUrl
                                : resolved.ThumbnailUrl;

                            return info with
                            {
                                Title = bestTitle,
                                ThumbnailUrl = bestThumb,
                                ResolvedStreamUrl = candidate.StreamUrl,
                                ResolvedReferer = candRef
                            };
                        }

                        lastFailure = new InvalidOperationException($"yt-dlp probe failed on embedded stream: {ExtractCleanErrorMessage(stderr, exitCode)}");
                    }
                }
            }
        }

        throw lastFailure ?? new InvalidOperationException("yt-dlp probe failed.");
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunYtDlpProbeOnceAsync(
        string ytDlpExe,
        string validatedUrl,
        string? cookies,
        string? referer,
        string? userAgent,
        string? extractorArgs,
        bool acceptAnyMedia,
        CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = ytDlpExe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        startInfo.Environment["PYTHONUTF8"] = "1";
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
        startInfo.ArgumentList.Add("-J");
        startInfo.ArgumentList.Add("--encoding");
        startInfo.ArgumentList.Add("utf-8");
        startInfo.ArgumentList.Add("--no-playlist");
        startInfo.ArgumentList.Add("--skip-download");
        startInfo.ArgumentList.Add("--ignore-no-formats-error");
        startInfo.ArgumentList.Add("--no-warnings");

        if (acceptAnyMedia)
        {
            startInfo.ArgumentList.Add("--add-header");
            startInfo.ArgumentList.Add("Accept:*/*");
        }

        if (!string.IsNullOrWhiteSpace(extractorArgs))
        {
            startInfo.ArgumentList.Add("--extractor-args");
            startInfo.ArgumentList.Add(extractorArgs);
        }

        if (!string.IsNullOrWhiteSpace(referer) && !ContainsHeaderControlChars(referer))
        {
            startInfo.ArgumentList.Add("--referer");
            startInfo.ArgumentList.Add(referer.Trim());
        }

        if (!string.IsNullOrWhiteSpace(userAgent) && !ContainsHeaderControlChars(userAgent))
        {
            startInfo.ArgumentList.Add("--user-agent");
            startInfo.ArgumentList.Add(userAgent.Trim());
        }

        string? tempCookieFile = null;
        if (!string.IsNullOrWhiteSpace(cookies))
        {
            tempCookieFile = WriteTemporaryNetscapeCookieFile(validatedUrl, cookies);
            if (!string.IsNullOrWhiteSpace(tempCookieFile))
            {
                startInfo.ArgumentList.Add("--cookies");
                startInfo.ArgumentList.Add(tempCookieFile);
            }
        }

        startInfo.ArgumentList.Add("--");
        startInfo.ArgumentList.Add(validatedUrl);

        using var process = new Process { StartInfo = startInfo };

        try
        {
            process.Start();
            var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = process.StandardError.ReadToEndAsync(ct);

            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            return (process.ExitCode, stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            throw;
        }
        finally
        {
            TryDeleteTempFile(tempCookieFile);
        }
    }

    public static bool IsAudioPlatformOrFileUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var path = uri.AbsolutePath.ToLowerInvariant();
        if (path.EndsWith(".mp3", StringComparison.Ordinal) ||
            path.EndsWith(".m4a", StringComparison.Ordinal) ||
            path.EndsWith(".flac", StringComparison.Ordinal) ||
            path.EndsWith(".ogg", StringComparison.Ordinal) ||
            path.EndsWith(".opus", StringComparison.Ordinal) ||
            path.EndsWith(".wav", StringComparison.Ordinal) ||
            path.EndsWith(".aac", StringComparison.Ordinal))
        {
            return true;
        }

        var host = uri.Host.ToLowerInvariant();
        if (path.Contains("/video-clip/", StringComparison.Ordinal))
        {
            return false;
        }

        return host == "soundcloud.com" || host.EndsWith(".soundcloud.com", StringComparison.Ordinal) ||
               host == "sndcdn.com" || host.EndsWith(".sndcdn.com", StringComparison.Ordinal) ||
               host == "spotify.com" || host.EndsWith(".spotify.com", StringComparison.Ordinal) ||
               host == "zingmp3.vn" || host.EndsWith(".zingmp3.vn", StringComparison.Ordinal) ||
               host == "nhaccuatui.com" || host.EndsWith(".nhaccuatui.com", StringComparison.Ordinal) ||
               host == "bandcamp.com" || host.EndsWith(".bandcamp.com", StringComparison.Ordinal) ||
               host == "mixcloud.com" || host.EndsWith(".mixcloud.com", StringComparison.Ordinal) ||
               host == "audiomack.com" || host.EndsWith(".audiomack.com", StringComparison.Ordinal) ||
               host == "chiasenhac.vn" || host.EndsWith(".chiasenhac.vn", StringComparison.Ordinal) ||
               host == "music.163.com" ||
               host == "y.qq.com" ||
               host == "podcasts.apple.com";
    }

    internal static bool IsAudioOnlyFormatId(string? formatId)
    {
        if (string.IsNullOrWhiteSpace(formatId))
        {
            return false;
        }

        var raw = formatId.Trim().ToLowerInvariant();
        if (raw is "bestaudio" or "audio" or "mp3" or "m4a" or "flac" or "opus" or "ogg" or "wav" or "aac")
        {
            return true;
        }

        return raw.StartsWith("hls_mp3", StringComparison.Ordinal) ||
               raw.StartsWith("http_mp3", StringComparison.Ordinal) ||
               raw.StartsWith("hls_aac", StringComparison.Ordinal) ||
               raw.StartsWith("http_aac", StringComparison.Ordinal) ||
               raw.StartsWith("hls_opus", StringComparison.Ordinal) ||
               raw.StartsWith("http_opus", StringComparison.Ordinal) ||
               raw.StartsWith("audio_", StringComparison.Ordinal) ||
               raw.Contains("audio_only", StringComparison.Ordinal) ||
               raw.Contains("bestaudio", StringComparison.Ordinal);
    }

    internal static string? TryResolveNativeAudioExtension(string? formatId)
    {
        if (string.IsNullOrWhiteSpace(formatId))
        {
            return null;
        }

        var raw = formatId.Trim().ToLowerInvariant();
        if (raw.Contains("flac", StringComparison.Ordinal)) return "flac";
        if (raw.Contains("mp3", StringComparison.Ordinal)) return "mp3";
        if (raw.Contains("opus", StringComparison.Ordinal)) return "opus";
        if (raw.Contains("m4a", StringComparison.Ordinal) || raw.Contains("aac", StringComparison.Ordinal)) return "m4a";
        if (raw.Contains("ogg", StringComparison.Ordinal) || raw.Contains("vorbis", StringComparison.Ordinal)) return "ogg";
        if (raw.Contains("wav", StringComparison.Ordinal)) return "wav";
        return null;
    }

    internal static bool IsYouTubeUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var host = uri.Host.ToLowerInvariant();
        return host == "youtu.be" || host.EndsWith(".youtu.be", StringComparison.Ordinal) ||
               host == "youtube.com" || host.EndsWith(".youtube.com", StringComparison.Ordinal);
    }

    internal static string CanonicalizeMediaUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return url;
        }

        var host = uri.Host.ToLowerInvariant();
        if ((host == "bilibili.com" || host.EndsWith(".bilibili.com", StringComparison.Ordinal)) &&
            uri.AbsolutePath.Contains("/video/", StringComparison.OrdinalIgnoreCase))
        {
            var partVal = TryExtractNumericQueryParam(uri.Query, "p");
            var ub = new UriBuilder(uri)
            {
                Query = partVal is not null ? $"p={partVal}" : string.Empty,
                Fragment = string.Empty
            };
            return ub.Uri.AbsoluteUri;
        }

        if (host == "douyin.com" || host.EndsWith(".douyin.com", StringComparison.Ordinal))
        {
            var modalId = TryExtractNumericQueryParam(uri.Query, "modal_id");
            if (modalId is { Length: >= 15 and <= 22 })
            {
                return $"https://www.douyin.com/video/{modalId}";
            }
        }

        // Preserve exact signed query encoding for all other URLs (especially HLS/DASH CDN tokens).
        return url;
    }

    internal static string? ResolveDefaultReferer(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var host = uri.Host.ToLowerInvariant();
        if (host == "bilibili.com" || host.EndsWith(".bilibili.com", StringComparison.Ordinal) || host == "b23.tv")
        {
            return "https://www.bilibili.com/";
        }

        if (host == "bilibili.tv" || host.EndsWith(".bilibili.tv", StringComparison.Ordinal))
        {
            return "https://www.bilibili.tv/";
        }

        if (host == "iqiyi.com" || host.EndsWith(".iqiyi.com", StringComparison.Ordinal))
        {
            return "https://www.iqiyi.com/";
        }

        if (host == "iq.com" || host.EndsWith(".iq.com", StringComparison.Ordinal))
        {
            return "https://www.iq.com/";
        }

        if (host == "youku.com" || host.EndsWith(".youku.com", StringComparison.Ordinal))
        {
            return "https://v.youku.com/";
        }

        if (host == "v.qq.com" || host.EndsWith(".v.qq.com", StringComparison.Ordinal))
        {
            return "https://v.qq.com/";
        }

        if (host == "wetv.vip" || host.EndsWith(".wetv.vip", StringComparison.Ordinal))
        {
            return "https://wetv.vip/";
        }

        if (host == "mgtv.com" || host.EndsWith(".mgtv.com", StringComparison.Ordinal))
        {
            return "https://www.mgtv.com/";
        }

        if (host == "acfun.cn" || host.EndsWith(".acfun.cn", StringComparison.Ordinal))
        {
            return "https://www.acfun.cn/";
        }

        if (host == "sohu.com" || host.EndsWith(".sohu.com", StringComparison.Ordinal))
        {
            return "https://tv.sohu.com/";
        }

        if (host == "viki.com" || host.EndsWith(".viki.com", StringComparison.Ordinal))
        {
            return "https://www.viki.com/";
        }

        if (host == "douyin.com" || host.EndsWith(".douyin.com", StringComparison.Ordinal))
        {
            return "https://www.douyin.com/";
        }

        if (host == "xiaohongshu.com" || host.EndsWith(".xiaohongshu.com", StringComparison.Ordinal))
        {
            return "https://www.xiaohongshu.com/";
        }

        if (host == "soundcloud.com" || host.EndsWith(".soundcloud.com", StringComparison.Ordinal))
        {
            return "https://soundcloud.com/";
        }

        if (host == "zingmp3.vn" || host.EndsWith(".zingmp3.vn", StringComparison.Ordinal))
        {
            return "https://zingmp3.vn/";
        }

        if (host == "nhaccuatui.com" || host.EndsWith(".nhaccuatui.com", StringComparison.Ordinal))
        {
            return "https://www.nhaccuatui.com/";
        }

        if (host == "bandcamp.com" || host.EndsWith(".bandcamp.com", StringComparison.Ordinal))
        {
            return "https://bandcamp.com/";
        }

        if (host == "mixcloud.com" || host.EndsWith(".mixcloud.com", StringComparison.Ordinal))
        {
            return "https://www.mixcloud.com/";
        }

        if (host == "audiomack.com" || host.EndsWith(".audiomack.com", StringComparison.Ordinal))
        {
            return "https://audiomack.com/";
        }

        if (host == "music.163.com")
        {
            return "https://music.163.com/";
        }

        if (host == "y.qq.com")
        {
            return "https://y.qq.com/";
        }

        return null;
    }

    private static string? TryExtractNumericQueryParam(string query, string key)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return null;
        }

        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
            {
                continue;
            }

            if (string.Equals(pair[..eq], key, StringComparison.OrdinalIgnoreCase))
            {
                var val = Uri.UnescapeDataString(pair[(eq + 1)..]).Trim();
                if (val.Length > 0 && val.All(char.IsAsciiDigit))
                {
                    return val;
                }
            }
        }

        return null;
    }

    private static bool ContainsHeaderControlChars(string value) =>
        value.IndexOfAny(['\r', '\n', '\0']) >= 0;

    public string BuildDownloadArguments(MediaDownloadRequest request, string? ffmpegDirectory = null)
    {
        var list = BuildDownloadArgumentList(request, ffmpegDirectory);
        var sb = new StringBuilder();
        for (var i = 0; i < list.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }

            var arg = list[i];
            if (arg.Contains(' ', StringComparison.Ordinal) ||
                arg.Contains('+', StringComparison.Ordinal) ||
                arg.Contains('%', StringComparison.Ordinal) ||
                arg.Contains("://", StringComparison.Ordinal) ||
                arg.Contains('\\', StringComparison.Ordinal) ||
                arg.Contains(',', StringComparison.Ordinal))
            {
                sb.Append('"').Append(arg.Replace("\"", string.Empty, StringComparison.Ordinal)).Append('"');
            }
            else
            {
                sb.Append(arg);
            }
        }

        return sb.ToString();
    }

    private static List<string> BuildDownloadArgumentList(MediaDownloadRequest request, string? ffmpegDirectory)
    {
        ArgumentNullException.ThrowIfNull(request);
        var validatedUrl = CanonicalizeMediaUrl(ValidateHttpUrl(request.Url));
        var normalizedReferer = NormalizeAsciiReferer(request.Referer) ?? ResolveDefaultReferer(validatedUrl);
        var effectiveUserAgent = !string.IsNullOrWhiteSpace(request.UserAgent) && !ContainsHeaderControlChars(request.UserAgent)
            ? request.UserAgent.Trim()
            : DefaultBrowserUserAgent;
        request = request with
        {
            Url = validatedUrl,
            Referer = normalizedReferer,
            UserAgent = effectiveUserAgent
        };

        var safeSuggested = SanitizeOutputTitle(request.SuggestedTitle);
        var outputTemplate = string.IsNullOrWhiteSpace(safeSuggested)
            ? Path.Combine(Path.GetFullPath(request.SaveDirectory), "%(title)s.%(ext)s")
            : Path.Combine(Path.GetFullPath(request.SaveDirectory), $"{safeSuggested}.%(ext)s");
        var args = new List<string>
        {
            "--newline",
            "--no-playlist",
            "--concurrent-fragments",
            "8",
            "--fragment-retries",
            "10",
            "--retries",
            "10"
        };

        var hasFfmpeg = !string.IsNullOrWhiteSpace(ffmpegDirectory);
        if (hasFfmpeg)
        {
            args.Add("--ffmpeg-location");
            args.Add(Path.GetFullPath(ffmpegDirectory!));
        }

        var isAudioTarget = !string.IsNullOrWhiteSpace(request.AudioExtractFormat) ||
                            request.IsAudioOnly ||
                            IsAudioPlatformOrFileUrl(validatedUrl) ||
                            IsAudioOnlyFormatId(request.FormatId);

        if (!string.IsNullOrWhiteSpace(request.AudioExtractFormat))
        {
            var fmt = request.AudioExtractFormat.Trim().ToLowerInvariant();
            if (!AllowedAudioFormats.Contains(fmt))
            {
                throw new ArgumentException($"Unsupported audio extract format '{request.AudioExtractFormat}'.", nameof(request));
            }

            var rawFmt = request.FormatId?.Trim();
            var hasSpecificAudioId = !string.IsNullOrWhiteSpace(rawFmt) &&
                                     !string.Equals(rawFmt, "best", StringComparison.OrdinalIgnoreCase) &&
                                     !string.Equals(rawFmt, "1080p", StringComparison.OrdinalIgnoreCase) &&
                                     !string.Equals(rawFmt, "720p", StringComparison.OrdinalIgnoreCase);
            var audioSelector = hasSpecificAudioId
                ? $"{SanitizeToken(rawFmt!)}/bestaudio/best"
                : "bestaudio/best";

            args.Add("-f");
            args.Add(audioSelector);
            args.Add("-x");
            args.Add("--audio-format");
            args.Add(fmt);
            args.Add("--audio-quality");
            args.Add("0");
        }
        else if (isAudioTarget)
        {
            // Audio-only platforms/streams (e.g. SoundCloud HLS/AAC/Opus) must NEVER use
            // video+audio merge expressions or --merge-output-format mkv / best[ext=mp4],
            // otherwise yt-dlp wraps audio tracks inside an .mp4/.mkv video container.
            var rawFmt = request.FormatId?.Trim();
            var hasSpecificId = !string.IsNullOrWhiteSpace(rawFmt) &&
                                !string.Equals(rawFmt, "best", StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(rawFmt, "1080p", StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(rawFmt, "720p", StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(rawFmt, "bestaudio", StringComparison.OrdinalIgnoreCase);
            var fallbackAudioSelector = "bestaudio[ext=mp3]/bestaudio[ext=m4a]/bestaudio[ext=opus]/bestaudio/best";
            var audioSelector = hasSpecificId
                ? $"{SanitizeToken(rawFmt!)}/{fallbackAudioSelector}"
                : fallbackAudioSelector;

            args.Add("-f");
            args.Add(audioSelector);

            if (hasFfmpeg)
            {
                var targetAudioExt = TryResolveNativeAudioExtension(rawFmt) ?? "mp3";
                args.Add("-x");
                args.Add("--audio-format");
                args.Add(targetAudioExt);
                args.Add("--audio-quality");
                args.Add("0");
            }
        }
        else if (!string.IsNullOrWhiteSpace(request.FormatId))
        {
            var rawFmt = request.FormatId.Trim();
            string formatExpr;
            if (string.Equals(rawFmt, "best", StringComparison.OrdinalIgnoreCase))
            {
                formatExpr = hasFfmpeg ? "bestvideo+bestaudio/best" : "best[ext=mp4]/best";
            }
            else if (string.Equals(rawFmt, "1080p", StringComparison.OrdinalIgnoreCase))
            {
                formatExpr = hasFfmpeg
                    ? "bestvideo[height<=1080]+bestaudio/best[height<=1080]/best"
                    : "best[height<=1080][ext=mp4]/best[height<=1080]/best";
            }
            else if (string.Equals(rawFmt, "720p", StringComparison.OrdinalIgnoreCase))
            {
                formatExpr = hasFfmpeg
                    ? "bestvideo[height<=720]+bestaudio/best[height<=720]/best"
                    : "best[height<=720][ext=mp4]/best[height<=720]/best";
            }
            else
            {
                var sanitizedFormat = SanitizeToken(rawFmt);
                if (string.IsNullOrWhiteSpace(sanitizedFormat))
                {
                    throw new ArgumentException("Invalid media format ID.", nameof(request));
                }

                formatExpr = hasFfmpeg
                    ? $"{sanitizedFormat}+bestaudio/best"
                    : $"{sanitizedFormat}/best[ext=mp4]/best";
            }

            args.Add("-f");
            args.Add(formatExpr);
            if (hasFfmpeg)
            {
                args.Add("--merge-output-format");
                args.Add("mkv");
            }
        }
        else
        {
            args.Add("-f");
            args.Add(hasFfmpeg ? "bestvideo+bestaudio/best" : "best[ext=mp4]/best");
            if (hasFfmpeg)
            {
                args.Add("--merge-output-format");
                args.Add("mkv");
            }
        }

        if (request.EmbedSubtitles)
        {
            var langs = string.IsNullOrWhiteSpace(request.SubtitleLanguages)
                ? "en"
                : SanitizeToken(request.SubtitleLanguages);
            if (string.IsNullOrWhiteSpace(langs))
            {
                langs = "en";
            }

            args.Add("--write-subs");
            args.Add("--sub-langs");
            args.Add(langs);
            args.Add("--embed-subs");
        }

        args.Add("-o");
        args.Add(outputTemplate);
        args.Add("--");
        args.Add(validatedUrl);
        return args;
    }

    private static string ValidateHttpUrl(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        var trimmed = url.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            !(string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
              string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("Only absolute http/https media URLs are supported.", nameof(url));
        }

        // Preserve signed query strings verbatim when ASCII-clean so pre-signed CDN tokens are never re-encoded into HTTP 400.
        var isAsciiClean = trimmed.All(static c => c is > (char)0x20 and < (char)0x7F);
        return isAsciiClean ? trimmed : uri.AbsoluteUri;
    }

    private static string SanitizeToken(string value)
    {
        var cleaned = new string(value.Trim().Where(static c =>
            char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or ',' or '+').ToArray());
        return cleaned;
    }

    internal static string? SanitizeOutputTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title) || EmbeddedMediaStreamResolver.IsGenericStreamTitle(title))
        {
            return null;
        }

        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(title.Length);
        foreach (var ch in title.Trim())
        {
            if (Array.IndexOf(invalid, ch) >= 0 || ch == '%' || char.IsControl(ch))
            {
                sb.Append(' ');
            }
            else
            {
                sb.Append(ch);
            }
        }

        var normalized = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '.');
        if (normalized.Length > 140)
        {
            normalized = normalized[..140].TrimEnd(' ', '.');
        }

        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }

    public async Task<DownloadItem> DownloadMediaAsync(
        MediaDownloadRequest request,
        IProgress<MediaProgressUpdate>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var validatedUrl = CanonicalizeMediaUrl(ValidateHttpUrl(request.Url));
        var normalizedReferer = NormalizeAsciiReferer(request.Referer) ?? ResolveDefaultReferer(validatedUrl);
        var effectiveUserAgent = !string.IsNullOrWhiteSpace(request.UserAgent) && !ContainsHeaderControlChars(request.UserAgent)
            ? request.UserAgent.Trim()
            : DefaultBrowserUserAgent;
        request = request with
        {
            Url = validatedUrl,
            Referer = normalizedReferer,
            UserAgent = effectiveUserAgent
        };
        var ytDlpExe = ResolveYtDlpExecutable();
        if (string.IsNullOrWhiteSpace(ytDlpExe))
        {
            var expectedPath = _explicitYtDlpPath ?? AppPaths.GetYtDlpPath();
            throw new FileNotFoundException($"yt-dlp.exe not found at '{expectedPath}'.", expectedPath);
        }

        var ffmpegExe = ResolveFfmpegExecutable();
        var ffmpegDir = string.IsNullOrWhiteSpace(ffmpegExe) ? null : Path.GetDirectoryName(ffmpegExe);
        if (!string.IsNullOrWhiteSpace(request.AudioExtractFormat) && string.IsNullOrWhiteSpace(ffmpegDir))
        {
            throw new InvalidOperationException(
                $"Chuyển đổi âm thanh ({request.AudioExtractFormat}) cần có FFmpeg. Vui lòng cài FFmpeg trong Cài đặt > Công cụ Media hoặc nhấn nút Cài đặt công cụ.");
        }

        Directory.CreateDirectory(request.SaveDirectory);

        var initialName = SanitizeOutputTitle(request.SuggestedTitle);
        var now = DateTimeOffset.UtcNow;
        var item = new DownloadItem
        {
            Id = Guid.NewGuid().ToString("N"),
            Url = validatedUrl,
            OriginalUrl = validatedUrl,
            Filename = string.IsNullOrWhiteSpace(initialName) ? "Media Stream" : initialName,
            SaveDirectory = Path.GetFullPath(request.SaveDirectory),
            FinalPath = Path.GetFullPath(request.SaveDirectory),
            TempPath = Path.GetFullPath(request.SaveDirectory),
            Protocol = DownloadProtocol.Media,
            Status = DownloadStatus.Downloading,
            Category = !string.IsNullOrWhiteSpace(request.AudioExtractFormat) ||
                       request.IsAudioOnly ||
                       IsAudioPlatformOrFileUrl(validatedUrl) ||
                       IsAudioOnlyFormatId(request.FormatId)
                ? "Audio"
                : "Video",
            QueueId = "main",
            MediaFormatId = request.FormatId ?? request.AudioExtractFormat,
            CreatedAt = now,
            StartedAt = now,
            UpdatedAt = now
        };

        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var effectiveCt = sessionCts.Token;

        var initialSnap = new DownloadProgressSnapshot(
            DownloadId: item.Id,
            Filename: item.Filename,
            Status: item.Status,
            TotalBytes: item.TotalBytes,
            DownloadedBytes: item.DownloadedBytes,
            SpeedBytesPerSecond: 0,
            EstimatedRemaining: null,
            ActiveConnections: 1,
            WorkStealCount: 0,
            Chunks: []);
        _activeSessions[item.Id] = new ActiveMediaSession(sessionCts, initialSnap);

        await _downloadRepository.UpsertAsync(item, effectiveCt).ConfigureAwait(false);
        PublishMediaSnapshot(item, speedBytesPerSecond: 0, eta: null, activeConnections: 1, isActive: true);
        await _downloadRepository.AppendLogAsync(
            item.Id,
            "Info",
            $"Starting yt-dlp media download ({(ffmpegDir is not null ? "FFmpeg enabled" : "progressive mode without FFmpeg")}): {validatedUrl}",
            effectiveCt).ConfigureAwait(false);

        var isYouTube = IsYouTubeUrl(validatedUrl);
        var isPlaylist = IsDirectPlaylistUrl(validatedUrl);
        var originReferer = TryGetOriginReferer(request.Referer);
        var streamOrigin = TryGetOriginReferer(validatedUrl);
        var downloadAttempts = new List<(bool UseCookies, string? Referer, string? UserAgent, string? ExtractorArgs, bool RelaxedFormat, bool AcceptAnyMedia)>();
        if (isYouTube)
        {
            downloadAttempts.Add((false, request.Referer, request.UserAgent, null, false, false));
            downloadAttempts.Add((false, request.Referer, request.UserAgent, "youtube:player_client=android_vr,tv_embedded,web", true, false));
            if (!string.IsNullOrWhiteSpace(request.Cookies))
            {
                downloadAttempts.Add((true, request.Referer, request.UserAgent, null, true, false));
            }
        }
        else if (isPlaylist)
        {
            downloadAttempts.Add((false, originReferer, request.UserAgent, null, false, true));
            if (!string.Equals(request.Referer, originReferer, StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(request.Cookies))
            {
                downloadAttempts.Add((!string.IsNullOrWhiteSpace(request.Cookies), request.Referer, request.UserAgent, null, false, true));
            }

            downloadAttempts.Add((false, null, null, null, true, false));
            if (!string.IsNullOrWhiteSpace(streamOrigin) &&
                !string.Equals(streamOrigin, originReferer, StringComparison.OrdinalIgnoreCase))
            {
                downloadAttempts.Add((false, streamOrigin, request.UserAgent, null, true, true));
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(request.Cookies))
            {
                downloadAttempts.Add((true, request.Referer, request.UserAgent, null, false, false));
            }

            downloadAttempts.Add((false, request.Referer, request.UserAgent, null, false, false));
            downloadAttempts.Add((false, originReferer, request.UserAgent, null, true, false));
            downloadAttempts.Add((false, null, null, null, true, false));
        }

        try
        {
            var lastExitCode = -1;
            var lastErr = string.Empty;

            foreach (var (useCookies, attemptReferer, attemptUa, extractorArgs, relaxedFormat, acceptAnyMedia) in downloadAttempts)
            {
                var isAudioRequest = !string.IsNullOrWhiteSpace(request.AudioExtractFormat) ||
                                     request.IsAudioOnly ||
                                     IsAudioPlatformOrFileUrl(validatedUrl) ||
                                     IsAudioOnlyFormatId(request.FormatId);
                var attemptReq = relaxedFormat && string.IsNullOrWhiteSpace(request.AudioExtractFormat)
                    ? request with { FormatId = null }
                    : request;
                var argList = BuildDownloadArgumentList(attemptReq, ffmpegDir);

                if (relaxedFormat && string.IsNullOrWhiteSpace(request.AudioExtractFormat))
                {
                    var fIdx = argList.IndexOf("-f");
                    if (fIdx >= 0 && fIdx + 1 < argList.Count)
                    {
                        argList[fIdx + 1] = isAudioRequest
                            ? "bestaudio[ext=mp3]/bestaudio[ext=m4a]/bestaudio/best"
                            : (ffmpegDir is not null ? "bv*+ba/b" : "b[ext=mp4]/b");
                    }
                }

                string? tempCookieFile = null;
                var insertAt = Math.Max(0, argList.Count - 2); // Insert before "--" and URL
                if (acceptAnyMedia)
                {
                    argList.Insert(insertAt++, "--add-header");
                    argList.Insert(insertAt++, "Accept:*/*");
                }

                if (!string.IsNullOrWhiteSpace(extractorArgs))
                {
                    argList.Insert(insertAt++, "--extractor-args");
                    argList.Insert(insertAt++, extractorArgs);
                }

                if (!string.IsNullOrWhiteSpace(attemptReferer) && !ContainsHeaderControlChars(attemptReferer))
                {
                    argList.Insert(insertAt++, "--referer");
                    argList.Insert(insertAt++, attemptReferer.Trim());
                }

                if (!string.IsNullOrWhiteSpace(attemptUa) && !ContainsHeaderControlChars(attemptUa))
                {
                    argList.Insert(insertAt++, "--user-agent");
                    argList.Insert(insertAt++, attemptUa.Trim());
                }

                if (useCookies && !string.IsNullOrWhiteSpace(request.Cookies))
                {
                    tempCookieFile = WriteTemporaryNetscapeCookieFile(validatedUrl, request.Cookies);
                    if (!string.IsNullOrWhiteSpace(tempCookieFile))
                    {
                        argList.Insert(insertAt++, "--cookies");
                        argList.Insert(insertAt++, tempCookieFile);
                    }
                }

                var startInfo = new ProcessStartInfo
                {
                    FileName = ytDlpExe,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                startInfo.Environment["PYTHONUTF8"] = "1";
                startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
                startInfo.ArgumentList.Add("--encoding");
                startInfo.ArgumentList.Add("utf-8");
                foreach (var arg in argList)
                {
                    startInfo.ArgumentList.Add(arg);
                }

                using var process = new Process { StartInfo = startInfo };
                try
                {
                    process.Start();
                    // Drain stderr concurrently to prevent pipe buffer deadlocks on verbose warnings.
                    var stderrTask = process.StandardError.ReadToEndAsync(effectiveCt);
                    long lastDbPersistTick = 0;
                    long lastSnapEmitTick = 0;

                    while (await process.StandardOutput.ReadLineAsync(effectiveCt).ConfigureAwait(false) is { } line)
                    {
                        effectiveCt.ThrowIfCancellationRequested();

                        if (TryExtractDestinationPath(line, out var outputPath))
                        {
                            item.FinalPath = outputPath;
                            item.Filename = FilenameEncodingHelper.NormalizeFilename(Path.GetFileName(outputPath));
                            item.UpdatedAt = DateTimeOffset.UtcNow;
                            await _downloadRepository.UpsertAsync(item, effectiveCt).ConfigureAwait(false);
                            PublishMediaSnapshot(item, speedBytesPerSecond: 0, eta: null, activeConnections: 1, isActive: true);
                        }

                        if (YtDlpParser.TryParseProgressLine(line, out var update) && update is not null)
                        {
                            if (update.TotalBytes is > 0)
                            {
                                item.TotalBytes = update.TotalBytes.Value;
                            }

                            if (update.DownloadedBytes is >= 0)
                            {
                                item.DownloadedBytes = update.DownloadedBytes.Value;
                            }

                            item.UpdatedAt = DateTimeOffset.UtcNow;
                            progress?.Report(update);

                            var nowTick = Environment.TickCount64;
                            if (nowTick - lastSnapEmitTick >= 150 || update.Percent >= 99.9)
                            {
                                lastSnapEmitTick = nowTick;
                                PublishMediaSnapshot(item, update.SpeedBytesPerSecond, update.Eta, activeConnections: 1, isActive: true);
                            }

                            if (nowTick - lastDbPersistTick >= 1200 || update.Percent >= 99.9)
                            {
                                lastDbPersistTick = nowTick;
                                await _downloadRepository.UpsertAsync(item, effectiveCt).ConfigureAwait(false);
                            }
                        }
                    }

                    await process.WaitForExitAsync(effectiveCt).ConfigureAwait(false);
                    lastErr = await stderrTask.ConfigureAwait(false);
                    lastExitCode = process.ExitCode;

                    if (lastExitCode == 0)
                    {
                        break;
                    }
                }
                catch (OperationCanceledException)
                {
                    TryKillProcessTree(process);
                    throw;
                }
                finally
                {
                    TryDeleteTempFile(tempCookieFile);
                }
            }

            if (lastExitCode != 0 && EmbeddedMediaStreamResolver.ShouldAttemptFallback(validatedUrl))
            {
                var resolved = await EmbeddedMediaStreamResolver.ResolveAsync(
                    validatedUrl,
                    request.Cookies,
                    request.Referer,
                    request.UserAgent,
                    ct).ConfigureAwait(false);

                if (resolved is not null && resolved.Candidates.Count > 0)
                {
                    foreach (var candidate in resolved.Candidates.Take(3))
                    {
                        await _downloadRepository.AppendLogAsync(
                            item.Id,
                            "Info",
                            $"Resolved embedded {candidate.StreamKind.ToUpperInvariant()} stream from webpage: {candidate.StreamUrl}",
                            ct).ConfigureAwait(false);

                        var fallbackReq = request with
                        {
                            Url = candidate.StreamUrl,
                            Referer = candidate.Referer,
                            Cookies = null,
                            SuggestedTitle = !string.IsNullOrWhiteSpace(request.SuggestedTitle)
                                ? request.SuggestedTitle
                                : resolved.Title
                        };

                        var argList = BuildDownloadArgumentList(fallbackReq, ffmpegDir);
                        var insertAt = Math.Max(0, argList.Count - 2);
                        if (!string.IsNullOrWhiteSpace(fallbackReq.Referer))
                        {
                            argList.Insert(insertAt++, "--referer");
                            argList.Insert(insertAt++, fallbackReq.Referer.Trim());
                        }

                        if (!string.IsNullOrWhiteSpace(fallbackReq.UserAgent))
                        {
                            argList.Insert(insertAt++, "--user-agent");
                            argList.Insert(insertAt++, fallbackReq.UserAgent.Trim());
                        }

                        var startInfo = new ProcessStartInfo
                        {
                            FileName = ytDlpExe,
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true,
                            StandardOutputEncoding = Encoding.UTF8,
                            StandardErrorEncoding = Encoding.UTF8
                        };
                        startInfo.Environment["PYTHONUTF8"] = "1";
                        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
                        startInfo.ArgumentList.Add("--encoding");
                        startInfo.ArgumentList.Add("utf-8");
                        foreach (var arg in argList)
                        {
                            startInfo.ArgumentList.Add(arg);
                        }

                        using var process = new Process { StartInfo = startInfo };
                        try
                        {
                            process.Start();
                            var stderrTask = process.StandardError.ReadToEndAsync(effectiveCt);
                            long lastDbPersistTick = 0;
                            long lastSnapEmitTick = 0;

                            while (await process.StandardOutput.ReadLineAsync(effectiveCt).ConfigureAwait(false) is { } line)
                            {
                                effectiveCt.ThrowIfCancellationRequested();
                                if (TryExtractDestinationPath(line, out var outputPath))
                                {
                                    item.FinalPath = outputPath;
                                    item.Filename = FilenameEncodingHelper.NormalizeFilename(Path.GetFileName(outputPath));
                                    item.UpdatedAt = DateTimeOffset.UtcNow;
                                    await _downloadRepository.UpsertAsync(item, effectiveCt).ConfigureAwait(false);
                                    PublishMediaSnapshot(item, speedBytesPerSecond: 0, eta: null, activeConnections: 1, isActive: true);
                                }

                                if (YtDlpParser.TryParseProgressLine(line, out var update) && update is not null)
                                {
                                    if (update.TotalBytes is > 0)
                                    {
                                        item.TotalBytes = update.TotalBytes.Value;
                                    }

                                    if (update.DownloadedBytes is >= 0)
                                    {
                                        item.DownloadedBytes = update.DownloadedBytes.Value;
                                    }

                                    item.UpdatedAt = DateTimeOffset.UtcNow;
                                    progress?.Report(update);

                                    var nowTick = Environment.TickCount64;
                                    if (nowTick - lastSnapEmitTick >= 150 || update.Percent >= 99.9)
                                    {
                                        lastSnapEmitTick = nowTick;
                                        PublishMediaSnapshot(item, update.SpeedBytesPerSecond, update.Eta, activeConnections: 1, isActive: true);
                                    }

                                    if (nowTick - lastDbPersistTick >= 1200 || update.Percent >= 99.9)
                                    {
                                        lastDbPersistTick = nowTick;
                                        await _downloadRepository.UpsertAsync(item, effectiveCt).ConfigureAwait(false);
                                    }
                                }
                            }

                            await process.WaitForExitAsync(effectiveCt).ConfigureAwait(false);
                            lastErr = await stderrTask.ConfigureAwait(false);
                            lastExitCode = process.ExitCode;

                            if (lastExitCode == 0)
                            {
                                break;
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            TryKillProcessTree(process);
                            throw;
                        }
                    }
                }
            }

            if (lastExitCode != 0)
            {
                item.Status = DownloadStatus.Failed;
                item.ErrorMessage = ExtractCleanErrorMessage(lastErr, lastExitCode);
                await _downloadRepository.AppendLogAsync(item.Id, "Error", item.ErrorMessage, CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                if (_postProcessor is not null &&
                    _settings is not null &&
                    File.Exists(item.FinalPath) &&
                    (_settings.AutoConvertMedia ||
                     _settings.ScanWithWindowsDefender ||
                     _settings.CustomPostProcessRules.Any(static r => r.IsEnabled) ||
                     !string.IsNullOrWhiteSpace(_settings.AutoMoveCompletedDirectory)))
                {
                    item.Status = DownloadStatus.PostProcessing;
                    item.UpdatedAt = DateTimeOffset.UtcNow;
                    await _downloadRepository.UpsertAsync(item, CancellationToken.None).ConfigureAwait(false);
                    PublishMediaSnapshot(item, speedBytesPerSecond: 0, eta: null, activeConnections: 1, isActive: true);

                    // Respect explicit AudioExtractFormat chosen in Multimedia Extractor; otherwise run Auto Convert.
                    var shouldAutoConvert = _settings.AutoConvertMedia && string.IsNullOrWhiteSpace(request.AudioExtractFormat);
                    var ppOptions = new PostProcessOptions(
                        AutoExtractArchives: false,
                        ScanWithWindowsDefender: _settings.ScanWithWindowsDefender,
                        AutoMoveDirectory: _settings.AutoMoveCompletedDirectory,
                        CompletionAction: PostCompletionAction.None,
                        AutoConvertMedia: shouldAutoConvert,
                        AutoConvertVideoFormat: _settings.AutoConvertVideoFormat,
                        AutoConvertAudioFormat: _settings.AutoConvertAudioFormat,
                        AutoConvertOverwriteOriginal: _settings.AutoConvertOverwriteOriginal,
                        CustomRules: _settings.CustomPostProcessRules);

                    var ppResult = await _postProcessor.ExecuteAsync(item, ppOptions, ct).ConfigureAwait(false);
                    if (ppResult.VirusScanClean == false)
                    {
                        item.Status = DownloadStatus.Failed;
                        item.ErrorMessage = ppResult.DiagnosticMessage ?? "Windows Defender flagged the downloaded media file.";
                        await _downloadRepository.AppendLogAsync(item.Id, "Error", item.ErrorMessage, CancellationToken.None).ConfigureAwait(false);
                        return item;
                    }

                    if (!string.IsNullOrWhiteSpace(ppResult.FinalPathAfterMove) &&
                        !string.Equals(ppResult.FinalPathAfterMove, item.FinalPath, StringComparison.OrdinalIgnoreCase))
                    {
                        item.FinalPath = ppResult.FinalPathAfterMove;
                        item.Filename = Path.GetFileName(ppResult.FinalPathAfterMove);
                    }

                    if (ppResult.Converted && !string.IsNullOrWhiteSpace(ppResult.ConvertedFilePath))
                    {
                        await _downloadRepository.AppendLogAsync(
                            item.Id,
                            "Info",
                            $"Auto-converted media ({(_settings.AutoConvertOverwriteOriginal ? "overwrite" : "copy")}): {ppResult.ConvertedFilePath}",
                            CancellationToken.None).ConfigureAwait(false);
                    }
                    else if (shouldAutoConvert && !string.IsNullOrWhiteSpace(ppResult.DiagnosticMessage))
                    {
                        await _downloadRepository.AppendLogAsync(item.Id, "Warning", ppResult.DiagnosticMessage, CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                }

                if (File.Exists(item.FinalPath))
                {
                    var actualLen = new FileInfo(item.FinalPath).Length;
                    if (actualLen > 0)
                    {
                        item.TotalBytes = actualLen;
                        item.DownloadedBytes = actualLen;
                    }
                }
                else if (item.TotalBytes > 0)
                {
                    item.DownloadedBytes = item.TotalBytes;
                }

                item.Status = DownloadStatus.Completed;
                item.CompletedAt = DateTimeOffset.UtcNow;
                await _downloadRepository.AppendLogAsync(item.Id, "Info", $"Media download completed: {item.FinalPath}", CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            item.Status = DownloadStatus.Canceled;
        }
        finally
        {
            _activeSessions.TryRemove(item.Id, out _);
            item.UpdatedAt = DateTimeOffset.UtcNow;
            await _downloadRepository.UpsertAsync(item, CancellationToken.None).ConfigureAwait(false);
            PublishMediaSnapshot(item, speedBytesPerSecond: 0, eta: null, activeConnections: 0, isActive: false);
        }

        return item;
    }

    private static void TryDeleteTempFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                // Best-effort overwrite before deletion so session cookie tokens do not linger on disk.
                var len = new FileInfo(path).Length;
                if (len is > 0 and <= 1_048_576)
                {
                    File.WriteAllBytes(path, new byte[len]);
                }

                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of temp cookie jar.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of temp cookie jar.
        }
    }

    internal static string ExtractCleanErrorMessage(string? stderr, int exitCode)
    {
        if (string.IsNullOrWhiteSpace(stderr))
        {
            return $"yt-dlp exited with code {exitCode}.";
        }

        var lines = stderr
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var errorLines = lines
            .Where(static l => l.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (errorLines.Length > 0)
        {
            var combined = string.Join(" | ", errorLines.Take(2));
            if (combined.Contains("DRM", StringComparison.OrdinalIgnoreCase))
            {
                return combined + " — Nội dung này được bảo vệ bản quyền DRM (Widevine/PlayReady) nên không thể trích xuất trực tiếp.";
            }

            if (combined.Contains("facebook.com/login.php", StringComparison.OrdinalIgnoreCase))
            {
                return combined + " — Gợi ý: Facebook yêu cầu phiên đăng nhập cho Story/video riêng tư. Hãy bấm nút tải trực tiếp ở góc video bằng Extension JustDownIt để bắt luồng MP4 trực tiếp (fbcdn.net).";
            }

            return combined;
        }

        return lines.Length > 0
            ? lines[^1]
            : $"yt-dlp exited with code {exitCode}.";
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Process never started or already exited.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Process already terminating.
        }
    }

    internal static string? WriteTemporaryNetscapeCookieFile(string url, string cookieHeader)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(cookieHeader))
        {
            return null;
        }

        var host = uri.Host;
        if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && host.Count(static c => c == '.') >= 2)
        {
            host = host[4..];
        }

        var domain = host.StartsWith('.') ? host : "." + host;
        var isSecure = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ? "TRUE" : "FALSE";
        var sb = new StringBuilder();
        sb.AppendLine("# Netscape HTTP Cookie File");

        var count = 0;
        foreach (var pair in cookieHeader.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = pair.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
            {
                continue;
            }

            var name = pair[..eq].Trim();
            var value = pair[(eq + 1)..].Trim();
            if (string.IsNullOrWhiteSpace(name) ||
                name.IndexOfAny(['\r', '\n', '\t', '\0']) >= 0 ||
                value.IndexOfAny(['\r', '\n', '\t', '\0']) >= 0)
            {
                continue;
            }

            sb.Append(domain).Append("\tTRUE\t/\t").Append(isSecure).Append("\t2147483647\t")
                .Append(name).Append('\t').AppendLine(value);
            count++;
        }

        if (count == 0)
        {
            return null;
        }

        var cookieDir = Path.Combine(AppPaths.GetBaseDirectory(), "tmp");
        Directory.CreateDirectory(cookieDir);
        var path = Path.Combine(cookieDir, $"jdi_cookies_{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    private static bool TryExtractDestinationPath(string line, out string path)
    {
        path = string.Empty;
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        const string destPrefix = "[download] Destination:";
        if (line.StartsWith(destPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var candidate = line[destPrefix.Length..].Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                path = candidate;
                return true;
            }
        }

        const string extractPrefix = "[ExtractAudio] Destination:";
        if (line.StartsWith(extractPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var candidate = line[extractPrefix.Length..].Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                path = candidate;
                return true;
            }
        }

        const string extractNoConvertPrefix = "[ExtractAudio] Not converting audio ";
        if (line.StartsWith(extractNoConvertPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var semi = line.IndexOf(';', extractNoConvertPrefix.Length);
            var candidate = (semi > extractNoConvertPrefix.Length
                ? line[extractNoConvertPrefix.Length..semi]
                : line[extractNoConvertPrefix.Length..]).Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                path = candidate;
                return true;
            }
        }

        const string remuxPrefix = "[VideoRemuxer] Remuxing video from ";
        if (line.StartsWith(remuxPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var destIdx = line.LastIndexOf("Destination:", StringComparison.OrdinalIgnoreCase);
            if (destIdx > 0)
            {
                var candidate = line[(destIdx + "Destination:".Length)..].Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(candidate))
                {
                    path = candidate;
                    return true;
                }
            }
        }

        const string mergePrefix = "[Merger] Merging formats into ";
        if (line.StartsWith(mergePrefix, StringComparison.OrdinalIgnoreCase))
        {
            var candidate = line[mergePrefix.Length..].Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                path = candidate;
                return true;
            }
        }

        const string alreadySuffix = " has already been downloaded";
        if (line.StartsWith("[download] ", StringComparison.OrdinalIgnoreCase) &&
            line.EndsWith(alreadySuffix, StringComparison.OrdinalIgnoreCase))
        {
            var candidate = line["[download] ".Length..^alreadySuffix.Length].Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                path = candidate;
                return true;
            }
        }

        return false;
    }
}
