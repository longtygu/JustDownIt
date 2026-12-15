using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using JustDownIt.Core.Abstractions;
using JustDownIt.Core.Engine;
using JustDownIt.Core.Models;
using JustDownIt.Core.Text;
using Microsoft.Extensions.Logging;

namespace JustDownIt.Core.Protocols;

/// <summary>
/// Multi-segment HTTP/1.1, HTTP/2, and HTTP/3 (QUIC with silent Win10 fallback) downloader
/// supporting Range probing, Work-Stealing, proxies, cookies, custom headers, auth, and backoff retry.
/// </summary>
public sealed class HttpProtocolHandler : IDownloadProtocolHandler, IDisposable
{
    public const int ResumeOverlapBytes = 64;
    private const int NetworkReadBufferSize = 262_144; // 256 KB
    private const int Http2StreamWindowBytes = 16 * 1024 * 1024; // 16 MB BDP receive window
    private const long DnsCacheTtlMs = 60_000;
    private const long HostConcurrencyCapTtlMs = 10 * 60_000; // 10 minutes
    private readonly ConcurrentDictionary<string, byte> _http3DisabledHosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _http2RequiredHosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (IPAddress[] Addresses, long ExpiryTick)> _dnsCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (int MaxConnections, long ExpiryTick)> _hostConcurrencyLimits = new(StringComparer.OrdinalIgnoreCase);
    private int _dnsRoundRobinCounter;
    private readonly ILogger<HttpProtocolHandler> _logger;
    private readonly HttpClient _directClient;

    public HttpProtocolHandler(ILogger<HttpProtocolHandler> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _directClient = CreateHttpClient(proxy: null);
    }

    public DownloadProtocol Protocol => DownloadProtocol.Http;

    public bool CanHandle(Uri uri) =>
        uri is not null &&
        (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));

    private static readonly TimeSpan ProbeHeadTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ProbeRangeTimeout = TimeSpan.FromSeconds(15);

    internal static bool IsOneShotOrLiveRelayHost(Uri uri)
    {
        if (uri is null)
        {
            return false;
        }

        var host = uri.Host.ToLowerInvariant();
        if (host == "send-anywhere.com" || host.EndsWith(".send-anywhere.com", StringComparison.Ordinal) ||
            host == "sendanywhe.re" || host.EndsWith(".sendanywhe.re", StringComparison.Ordinal) ||
            host == "send-anywhere.net" || host.EndsWith(".send-anywhere.net", StringComparison.Ordinal) ||
            host == "estmob.com" || host.EndsWith(".estmob.com", StringComparison.Ordinal))
        {
            return true;
        }

        return uri.AbsolutePath.Contains("/web/v1/key/", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<ProbeResult> ProbeAsync(DownloadRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        var uri = new Uri(request.Url, UriKind.Absolute);

        // One-shot / live on-the-fly relay hosts (e.g. Send Anywhere dynamic ZIP transfers)
        // stall on HEAD or invalidate single-use tokens when probed with Range: bytes=0-0.
        // Skip extra probe round-trips and stream directly via a single GET request.
        if (IsOneShotOrLiveRelayHost(uri))
        {
            var fallbackSegment = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
            var directName = !string.IsNullOrWhiteSpace(request.Filename)
                ? SanitizeFilename(request.Filename)
                : (!string.IsNullOrWhiteSpace(fallbackSegment) ? SanitizeFilename(fallbackSegment) : "download.bin");
            return new ProbeResult(
                TotalBytes: -1,
                SupportsRanges: false,
                SuggestedFilename: directName,
                ETag: null,
                LastModified: null,
                MimeType: null,
                FinalUrl: uri.AbsoluteUri,
                NegotiatedHttpVersion: "1.1");
        }

        HttpClient? proxyClient = null;
        var client = GetClient(request.Proxy, out proxyClient);

        try
        {
            HttpResponseMessage? headResponse = null;
            try
            {
                using var headCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                headCts.CancelAfter(ProbeHeadTimeout);
                headResponse = await SendWithHttp3FallbackAsync(
                    client,
                    () =>
                    {
                        var req = CreateRequest(HttpMethod.Head, uri, request.Headers, request.Cookies, request.Auth);
                        // Close probe connection immediately so strict limit_conn=1 hosts (e.g. Fshare)
                        // do not count the idle HEAD socket against the download connection quota.
                        req.Headers.ConnectionClose = true;
                        return req;
                    },
                    HttpCompletionOption.ResponseHeadersRead,
                    headCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // HEAD timed out (common on live relay / streaming servers that ignore HEAD) — fall back to GET Range.
            }
            catch (HttpRequestException) when (!ct.IsCancellationRequested)
            {
                // HEAD rejected/reset at transport layer — fall back cleanly to GET Range.
            }

            using (headResponse)
            {
                if (headResponse is not null &&
                    headResponse.IsSuccessStatusCode &&
                    headResponse.Content.Headers.ContentLength is long headLength &&
                    headLength >= 0)
                {
                    var acceptsRanges = headResponse.Headers.AcceptRanges.Any(
                        static r => string.Equals(r, "bytes", StringComparison.OrdinalIgnoreCase));

                    var headFinalUri = headResponse.RequestMessage?.RequestUri ?? uri;
                    var headMime = headResponse.Content.Headers.ContentType?.MediaType;
                    var cdFromHead = ExtractContentDispositionFilename(headResponse);
                    var headPathSegment = Path.GetFileName(Uri.UnescapeDataString(headFinalUri.AbsolutePath));

                    var suggestedName = ResolveFilename(headResponse, headFinalUri, request.Filename);
                    var finalUrl = headFinalUri.AbsoluteUri;
                    var eTag = headResponse.Headers.ETag?.ToString();
                    var lastMod = headResponse.Content.Headers.LastModified?.ToString("R", CultureInfo.InvariantCulture);
                    var mimeType = headMime;
                    var httpVer = headResponse.Version.ToString();

                    // Many CDNs (including Google Drive) omit Content-Disposition on HEAD and only emit it on GET.
                    if (cdFromHead is null &&
                        IsGenericOrExtensionlessName(request.Filename) &&
                        IsGenericOrExtensionlessName(headPathSegment))
                    {
                        try
                        {
                            using var hintCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            hintCts.CancelAfter(ProbeHeadTimeout);
                            using var rangeHintResp = await SendWithHttp3FallbackAsync(
                                client,
                                () =>
                                {
                                    var req = CreateRequest(HttpMethod.Get, headFinalUri, request.Headers, request.Cookies, request.Auth);
                                    req.Headers.Range = new RangeHeaderValue(0, 0);
                                    return req;
                                },
                                HttpCompletionOption.ResponseHeadersRead,
                                hintCts.Token).ConfigureAwait(false);

                            if (rangeHintResp.IsSuccessStatusCode)
                            {
                                var rangeFinalUri = rangeHintResp.RequestMessage?.RequestUri ?? headFinalUri;
                                var rangeMime = rangeHintResp.Content.Headers.ContentType?.MediaType;
                                var resolvedFromRange = ResolveFilename(rangeHintResp, rangeFinalUri, request.Filename);
                                if (!IsGenericOrExtensionlessName(resolvedFromRange) ||
                                    ExtractContentDispositionFilename(rangeHintResp) is not null)
                                {
                                    suggestedName = resolvedFromRange;
                                }
                                else if (!string.IsNullOrWhiteSpace(rangeMime))
                                {
                                    suggestedName = EnsureExtensionFromMimeType(suggestedName, rangeMime);
                                }

                                if (!string.IsNullOrWhiteSpace(rangeMime))
                                {
                                    mimeType = rangeMime;
                                }

                                if (rangeHintResp.StatusCode == HttpStatusCode.PartialContent)
                                {
                                    acceptsRanges = true;
                                }

                                finalUrl = rangeFinalUri.AbsoluteUri;
                            }
                        }
                        catch (Exception) when (!ct.IsCancellationRequested)
                        {
                            // Keep HEAD metadata cleanly if server rejects follow-up GET Range probe.
                        }
                    }

                    return new ProbeResult(
                        TotalBytes: headLength,
                        SupportsRanges: acceptsRanges && headLength > 0,
                        SuggestedFilename: suggestedName,
                        ETag: eTag,
                        LastModified: lastMod,
                        MimeType: mimeType,
                        FinalUrl: finalUrl,
                        NegotiatedHttpVersion: httpVer);
                }
            }

            // Fallback probe using GET Range: bytes=0-0 (bounded timeout so servers never hang forever in Probing).
            HttpResponseMessage? rangeResponse = null;
            try
            {
                using var rangeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                rangeCts.CancelAfter(ProbeRangeTimeout);
                rangeResponse = await SendWithHttp3FallbackAsync(
                    client,
                    () =>
                    {
                        var req = CreateRequest(HttpMethod.Get, uri, request.Headers, request.Cookies, request.Auth);
                        req.Headers.Range = new RangeHeaderValue(0, 0);
                        req.Headers.ConnectionClose = true;
                        return req;
                    },
                    HttpCompletionOption.ResponseHeadersRead,
                    rangeCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Bounded fallback: let DownloadAsync attempt a plain single-stream GET without Range.
                var fallbackSeg = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
                var fallbackName = !string.IsNullOrWhiteSpace(request.Filename)
                    ? SanitizeFilename(request.Filename)
                    : (!string.IsNullOrWhiteSpace(fallbackSeg) ? SanitizeFilename(fallbackSeg) : "download.bin");
                return new ProbeResult(
                    TotalBytes: -1,
                    SupportsRanges: false,
                    SuggestedFilename: fallbackName,
                    ETag: null,
                    LastModified: null,
                    MimeType: null,
                    FinalUrl: uri.AbsoluteUri,
                    NegotiatedHttpVersion: null);
            }

            using (rangeResponse)
            {
                // Servers that explicitly reject Range probes (416 / 405 / 501) may still serve a plain single-stream GET.
                if (rangeResponse.StatusCode is HttpStatusCode.RequestedRangeNotSatisfiable
                    or HttpStatusCode.MethodNotAllowed
                    or HttpStatusCode.NotImplemented)
                {
                    var fallbackUri = rangeResponse.RequestMessage?.RequestUri ?? uri;
                    var fallbackName = ResolveFilename(rangeResponse, fallbackUri, request.Filename);
                    return new ProbeResult(
                        TotalBytes: -1,
                        SupportsRanges: false,
                        SuggestedFilename: fallbackName,
                        ETag: null,
                        LastModified: null,
                        MimeType: rangeResponse.Content.Headers.ContentType?.MediaType,
                        FinalUrl: fallbackUri.AbsoluteUri,
                        NegotiatedHttpVersion: rangeResponse.Version.ToString());
                }

                rangeResponse.EnsureSuccessStatusCode();

                long totalBytes = -1;
                var supportsRanges = false;

                if (rangeResponse.StatusCode == HttpStatusCode.PartialContent)
                {
                    supportsRanges = true;
                    totalBytes = rangeResponse.Content.Headers.ContentRange?.Length ?? -1;
                }
                else if (rangeResponse.Content.Headers.ContentLength is long fullLen)
                {
                    totalBytes = fullLen;
                    supportsRanges = rangeResponse.Headers.AcceptRanges.Any(
                        static r => string.Equals(r, "bytes", StringComparison.OrdinalIgnoreCase)) && fullLen > 0;
                }

                var effectiveUri = rangeResponse.RequestMessage?.RequestUri ?? uri;
                var name = ResolveFilename(rangeResponse, effectiveUri, request.Filename);
                var effectiveUrl = effectiveUri.AbsoluteUri;

                return new ProbeResult(
                    TotalBytes: totalBytes,
                    SupportsRanges: supportsRanges && totalBytes > 0,
                    SuggestedFilename: name,
                    ETag: rangeResponse.Headers.ETag?.ToString(),
                    LastModified: rangeResponse.Content.Headers.LastModified?.ToString("R", CultureInfo.InvariantCulture),
                    MimeType: rangeResponse.Content.Headers.ContentType?.MediaType,
                    FinalUrl: effectiveUrl,
                    NegotiatedHttpVersion: rangeResponse.Version.ToString());
            }
        }
        finally
        {
            proxyClient?.Dispose();
        }
    }

    internal static int ComputeEffectiveWorkerCount(
        int requestedConnections,
        long totalBytes,
        bool supportsRanges,
        bool enableTurboAutoScaling,
        bool lowImpactMode,
        bool isAcPower,
        DownloadPerformanceMode performanceMode = DownloadPerformanceMode.Turbo,
        int activeDownloadCount = 1)
    {
        if (!supportsRanges)
        {
            return 1;
        }

        var concurrentFiles = Math.Max(1, activeDownloadCount);
        var baseCount = Math.Clamp(requestedConnections, 1, 48);
        var resolvedMode = performanceMode == DownloadPerformanceMode.Auto
            ? (lowImpactMode || !isAcPower
                ? DownloadPerformanceMode.Eco
                : (totalBytes >= 64L * 1024 * 1024 ? DownloadPerformanceMode.Turbo : DownloadPerformanceMode.Balance))
            : performanceMode;

        if (resolvedMode == DownloadPerformanceMode.Eco)
        {
            // Minimal footprint so games, heavy apps, and background browsing stay silky smooth.
            var ecoCap = Math.Max(2, 8 / concurrentFiles);
            baseCount = Math.Min(baseCount, Math.Min(6, ecoCap));
        }
        else if (resolvedMode == DownloadPerformanceMode.Heavy24x7)
        {
            // Steady, server-friendly concurrency for 100+ files across days without port/IP exhaustion.
            var heavyCap = Math.Max(4, 32 / concurrentFiles);
            baseCount = Math.Min(baseCount, Math.Min(16, heavyCap));
        }
        else if (resolvedMode == DownloadPerformanceMode.Balance)
        {
            var balancedCap = Math.Max(4, 48 / concurrentFiles);
            baseCount = Math.Min(baseCount, Math.Min(24, balancedCap));
        }
        else if (enableTurboAutoScaling && !lowImpactMode && isAcPower && totalBytes > 0)
        {
            var turboTarget = totalBytes switch
            {
                >= 64L * 1024 * 1024 => 48,
                >= 16L * 1024 * 1024 => 32,
                >= 4L * 1024 * 1024 => 16,
                _ => baseCount
            };
            var sharedTurboBudget = Math.Max(8, 64 / concurrentFiles);
            baseCount = Math.Min(Math.Max(baseCount, turboTarget), sharedTurboBudget);
        }

        if (totalBytes > 0)
        {
            var maxUseful = (int)Math.Clamp(totalBytes / SegmentCoordinator.MinWorkStealRemainingBytes, 1L, 48L);
            return Math.Clamp(baseCount, 1, maxUseful);
        }

        return Math.Clamp(baseCount, 1, 48);
    }

    public async Task DownloadAsync(DownloadTaskContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);

        HttpClient? proxyClient = null;
        var client = GetClient(context.GetProxy(), out proxyClient);

        try
        {
            using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            RemoteResourceChangedException? remoteChangedEx = null;
            Exception? fatalEx = null;

            int GetDesiredWorkerCount()
            {
                if (!context.Item.SupportsRanges)
                {
                    return 1;
                }

                var dynamicTarget = context.GetDynamicTargetWorkerCount();
                if (dynamicTarget.HasValue)
                {
                    return Math.Clamp(dynamicTarget.Value, 1, 48);
                }

                return ComputeEffectiveWorkerCount(
                    context.EffectiveMaxConnections,
                    context.Item.TotalBytes,
                    context.Item.SupportsRanges,
                    context.EnableTurboAutoScaling,
                    context.LowImpactMode,
                    context.IsAcPower,
                    context.PerformanceMode,
                    context.ActiveDownloadCount);
            }

            var hostKey = TryGetHostKey(context.GetCurrentUrl());
            var cachedHostCap = GetCachedHostConcurrencyCap(hostKey);

            MirrorPool? mirrorPool = null;
            var candidateMirrors = context.GetMirrorUrls();
            if (candidateMirrors.Count > 0 && context.Item.SupportsRanges && context.Item.TotalBytes > 0)
            {
                var primaryUri = new Uri(context.GetCurrentUrl(), UriKind.Absolute);
                mirrorPool = await MirrorPool.VerifyAndBuildAsync(
                    client,
                    primaryUri,
                    context.Item.TotalBytes,
                    candidateMirrors,
                    context.GetHeaders(),
                    context.GetCookies(),
                    context.GetAuth(),
                    context.LogAsync,
                    sessionCts.Token).ConfigureAwait(false);
            }
            using var scaleSignal = new SemaphoreSlim(0, 1);
            void NotifyScaleReady()
            {
                try
                {
                    if (scaleSignal.CurrentCount == 0)
                    {
                        scaleSignal.Release();
                    }
                }
                catch (SemaphoreFullException)
                {
                    // Already signaled.
                }
                catch (ObjectDisposedException)
                {
                    // Session already completed.
                }
            }

            var workerBudget = new WorkerConcurrencyBudget(initialHostCeiling: cachedHostCap, onRampGrown: NotifyScaleReady);
            var slots = new Task?[48];

            void TryScaleUp()
            {
                if (sessionCts.IsCancellationRequested)
                {
                    return;
                }

                var desired = GetDesiredWorkerCount();
                workerBudget.TryRecoverIfHealthy(desired);
                var effectiveLimit = workerBudget.GetEffectiveLimit(desired);

                for (var slot = 0; slot < effectiveLimit; slot++)
                {
                    if (slots[slot] is not null)
                    {
                        continue;
                    }

                    if (!context.Coordinator.TryAcquireNextSegment(out var initialLease) &&
                        !context.Coordinator.TryStealWork(out initialLease))
                    {
                        break;
                    }

                    if (initialLease is null)
                    {
                        break;
                    }

                    var workerId = slot;
                    var firstLease = initialLease;
                    slots[workerId] = Task.Run(async () =>
                    {
                        try
                        {
                            await RunWorkerAsync(
                                workerId,
                                firstLease,
                                client,
                                context,
                                workerBudget,
                                GetDesiredWorkerCount,
                                hostKey,
                                mirrorPool,
                                sessionCts.Token).ConfigureAwait(false);
                        }
                        catch (RemoteResourceChangedException ex)
                        {
                            Interlocked.CompareExchange(ref remoteChangedEx, ex, null);
                            await sessionCts.CancelAsync().ConfigureAwait(false);
                            throw;
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            Interlocked.CompareExchange(ref fatalEx, ex, null);
                            await sessionCts.CancelAsync().ConfigureAwait(false);
                            throw;
                        }
                    }, CancellationToken.None);
                }
            }

            TryScaleUp();

            while (true)
            {
                var running = new List<Task>(48);
                for (var i = 0; i < slots.Length; i++)
                {
                    var task = slots[i];
                    if (task is null)
                    {
                        continue;
                    }

                    if (task.IsCompleted)
                    {
                        slots[i] = null;
                        if (task.IsFaulted && task.Exception is { InnerException: { } inner })
                        {
                            if (inner is RemoteResourceChangedException rce)
                            {
                                Interlocked.CompareExchange(ref remoteChangedEx, rce, null);
                            }
                            else if (inner is not OperationCanceledException)
                            {
                                Interlocked.CompareExchange(ref fatalEx, inner, null);
                            }
                        }
                    }
                    else
                    {
                        running.Add(task);
                    }
                }

                if (fatalEx is null && remoteChangedEx is null && !sessionCts.IsCancellationRequested)
                {
                    TryScaleUp();

                    // Re-collect any newly spawned workers before deciding whether we are done.
                    running.Clear();
                    for (var i = 0; i < slots.Length; i++)
                    {
                        if (slots[i] is { } t)
                        {
                            running.Add(t);
                        }
                    }
                }

                if (running.Count == 0)
                {
                    break;
                }

                if (sessionCts.IsCancellationRequested)
                {
                    try
                    {
                        await Task.WhenAll(running).ConfigureAwait(false);
                    }
                    catch
                    {
                        // Handled below via remoteChangedEx / fatalEx / ct.
                    }
                }
                else
                {
                    var signalTask = scaleSignal.WaitAsync(250, sessionCts.Token);
                    running.Add(signalTask);
                    try
                    {
                        await Task.WhenAny(running).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // Expected on cancellation.
                    }
                }
            }

            if (remoteChangedEx is not null && !ct.IsCancellationRequested)
            {
                throw remoteChangedEx;
            }

            if (ct.IsCancellationRequested)
            {
                ct.ThrowIfCancellationRequested();
            }

            if (fatalEx is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(fatalEx).Throw();
            }
        }
        finally
        {
            proxyClient?.Dispose();
        }
    }

    private async Task RunWorkerAsync(
        int workerId,
        SegmentLease firstLease,
        HttpClient client,
        DownloadTaskContext context,
        WorkerConcurrencyBudget workerBudget,
        Func<int> desiredWorkerProvider,
        string hostKey,
        MirrorPool? mirrorPool,
        CancellationToken ct)
    {
        var lease = firstLease;
        while (!ct.IsCancellationRequested)
        {
            var completedSegment = await DownloadSegmentWithRetriesAsync(
                workerId,
                lease,
                client,
                context,
                workerBudget,
                desiredWorkerProvider,
                hostKey,
                mirrorPool,
                ct).ConfigureAwait(false);

            if (!completedSegment)
            {
                // Excess worker yielded cleanly back to Pending due to host concurrency cap.
                return;
            }

            var effectiveLimit = workerBudget.GetEffectiveLimit(desiredWorkerProvider());
            if (workerBudget.ActiveHealthyWorkers >= effectiveLimit && workerId >= effectiveLimit)
            {
                return;
            }

            if (!context.Coordinator.TryAcquireNextSegment(out var nextLease) &&
                !context.Coordinator.TryStealWork(out nextLease))
            {
                return;
            }

            if (nextLease is null)
            {
                return;
            }

            lease = nextLease;
        }
    }

    private async Task<bool> DownloadSegmentWithRetriesAsync(
        int workerId,
        SegmentLease lease,
        HttpClient client,
        DownloadTaskContext context,
        WorkerConcurrencyBudget workerBudget,
        Func<int> desiredWorkerProvider,
        string hostKey,
        MirrorPool? mirrorPool,
        CancellationToken ct)
    {
        var attempt = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var currentLimit = workerBudget.GetEffectiveLimit(desiredWorkerProvider());
            if (workerBudget.ActiveHealthyWorkers >= currentLimit)
            {
                context.Coordinator.ReleaseToPending(lease.ChunkIndex);
                return false;
            }

            var primaryUri = new Uri(context.GetCurrentUrl(), UriKind.Absolute);
            var targetUri = mirrorPool is not null ? mirrorPool.PickSource(workerId, attempt) : primaryUri;
            var isMirrorTarget = mirrorPool is not null && !mirrorPool.IsPrimary(targetUri);

            try
            {
                await ExecuteSingleSegmentAttemptAsync(
                    workerId,
                    lease,
                    client,
                    context,
                    workerBudget,
                    currentLimit,
                    primaryUri,
                    targetUri,
                    ct).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (isMirrorTarget && mirrorPool is not null)
            {
                var dropped = mirrorPool.ReportFailure(targetUri);
                attempt++;
                context.Coordinator.ResetUnflushed(lease.ChunkIndex);
                await context.LogAsync(
                    "Warning",
                    $"Mirror {targetUri.Host} failed on chunk {lease.ChunkIndex} ({ex.Message}){(dropped ? " [dropped]" : string.Empty)}; switching source.")
                    .ConfigureAwait(false);
                continue;
            }
            catch (RemoteResourceChangedException ex)
            {
                context.Coordinator.ResetUnflushed(lease.ChunkIndex);
                await context.LogAsync("Warning", $"Worker {workerId} chunk {lease.ChunkIndex} detected remote file change: {ex.Message}")
                    .ConfigureAwait(false);
                throw;
            }
            catch (NonRetryableHttpException ex)
            {
                // Strict file hosts (e.g., Fshare / Nginx limit_conn / anti-leech WAF) often return HTTP 403
                // ONLY on excess parallel sockets while another worker is actively streaming fine. Never kill the download!
                if (ex.StatusCode == HttpStatusCode.Forbidden &&
                    workerBudget.ActiveHealthyWorkers > 0)
                {
                    await YieldExcessWorkerAsync(workerId, lease, context, workerBudget, hostKey, $"HTTP {(int)ex.StatusCode}")
                        .ConfigureAwait(false);
                    return false;
                }

                context.Coordinator.ResetUnflushed(lease.ChunkIndex);
                context.Coordinator.MarkFailed(lease.ChunkIndex);
                await context.LogAsync("Error", $"Worker {workerId} chunk {lease.ChunkIndex} fatal HTTP {(int)ex.StatusCode}: {ex.Message}")
                    .ConfigureAwait(false);
                throw;
            }
            catch (RetryableHttpException ex) when (workerBudget.ActiveHealthyWorkers > 0 || (workerId > 0 && (workerBudget.HasProvenHealthyTraffic || attempt >= 1)))
            {
                // ANY worker (including worker #0 if worker #1 won the race on a limit_conn=1 host like Fshare!)
                // must yield cleanly when another worker is actively streaming, locking the host cap without failing.
                await YieldExcessWorkerAsync(workerId, lease, context, workerBudget, hostKey, $"HTTP {(int)ex.StatusCode}")
                    .ConfigureAwait(false);
                return false;
            }
            catch (RetryableHttpException ex) when (attempt < (workerBudget.IsHostCapped ? context.MaxRetries + 3 : context.MaxRetries))
            {
                attempt++;
                context.Coordinator.ResetUnflushed(lease.ChunkIndex);
                if (workerBudget.ActiveHealthyWorkers > 0)
                {
                    await YieldExcessWorkerAsync(workerId, lease, context, workerBudget, hostKey, $"HTTP {(int)ex.StatusCode}")
                        .ConfigureAwait(false);
                    return false;
                }

                workerBudget.ScaleDownOnRateLimit(desiredWorkerProvider());

                var delayMs = ex.RetryAfter is { } retryAfter
                    ? Math.Clamp((int)retryAfter.TotalMilliseconds, 500, 60_000)
                    : Math.Max(workerBudget.IsHostCapped ? 1500 : 0, ComputeBackoffDelayMs(context.BaseRetryDelayMs, attempt));

                await context.LogAsync(
                    "Warning",
                    $"Worker {workerId} chunk {lease.ChunkIndex} HTTP {(int)ex.StatusCode}; concurrency capped at {workerBudget.RateLimitCeiling}, retrying in {delayMs} ms (attempt {attempt}/{(workerBudget.IsHostCapped ? context.MaxRetries + 3 : context.MaxRetries)}).")
                    .ConfigureAwait(false);

                await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (workerBudget.ActiveHealthyWorkers > 0 && IsConnectionRejectionError(ex))
            {
                // Host dropped/reset excess parallel socket while another connection is actively streaming.
                await YieldExcessWorkerAsync(workerId, lease, context, workerBudget, hostKey, ex.GetType().Name)
                    .ConfigureAwait(false);
                return false;
            }
            catch (Exception ex) when (context.AutoReconnectOnNetworkDrop && !context.IsNetworkAvailable() && attempt < context.MaxRetries + 3)
            {
                attempt++;
                context.Coordinator.ResetUnflushed(lease.ChunkIndex);

                await context.LogAsync(
                    "Warning",
                    $"Worker {workerId} chunk {lease.ChunkIndex} network lost ({ex.Message}); waiting for connectivity...")
                    .ConfigureAwait(false);

                await WaitForNetworkConnectivityAsync(context, ct).ConfigureAwait(false);
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < context.MaxRetries)
            {
                attempt++;
                context.Coordinator.ResetUnflushed(lease.ChunkIndex);

                var delayMs = ComputeBackoffDelayMs(context.BaseRetryDelayMs, attempt);

                await context.LogAsync(
                    "Warning",
                    $"Worker {workerId} chunk {lease.ChunkIndex} transient error ({ex.Message}); retrying in {delayMs} ms (attempt {attempt}/{context.MaxRetries}).")
                    .ConfigureAwait(false);

                await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (workerBudget.ActiveHealthyWorkers > 0)
                {
                    await YieldExcessWorkerAsync(workerId, lease, context, workerBudget, hostKey, ex.GetType().Name)
                        .ConfigureAwait(false);
                    return false;
                }

                context.Coordinator.ResetUnflushed(lease.ChunkIndex);
                context.Coordinator.MarkFailed(lease.ChunkIndex);
                await context.LogAsync(
                    "Error",
                    $"Worker {workerId} chunk {lease.ChunkIndex} failed after {context.MaxRetries} retries: {ex.Message}")
                    .ConfigureAwait(false);
                throw;
            }
        }
    }

    private async Task YieldExcessWorkerAsync(
        int workerId,
        SegmentLease lease,
        DownloadTaskContext context,
        WorkerConcurrencyBudget workerBudget,
        string hostKey,
        string reason)
    {
        var provenHealthy = workerBudget.ActiveHealthyWorkers;
        var detectedCap = Math.Max(1, provenHealthy > 0 ? provenHealthy : workerId);
        workerBudget.LockHostCeiling(detectedCap);
        RecordHostConcurrencyCap(hostKey, workerBudget.RateLimitCeiling);
        context.Coordinator.ReleaseToPending(lease.ChunkIndex);

        await context.LogAsync(
            "Info",
            $"Host '{hostKey}' limited parallel connections ({reason}); locked optimal concurrency at {workerBudget.RateLimitCeiling} and yielded worker #{workerId} cleanly.")
            .ConfigureAwait(false);
    }

    private static bool IsConnectionRejectionError(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is SocketException or HttpRequestException or IOException)
            {
                return true;
            }
        }

        return false;
    }

    private static string TryGetHostKey(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : string.Empty;

    private int? GetCachedHostConcurrencyCap(string hostKey)
    {
        if (string.IsNullOrWhiteSpace(hostKey))
        {
            return null;
        }

        if (_hostConcurrencyLimits.TryGetValue(hostKey, out var entry))
        {
            if (Environment.TickCount64 < entry.ExpiryTick)
            {
                return entry.MaxConnections;
            }

            _hostConcurrencyLimits.TryRemove(hostKey, out _);
        }

        return null;
    }

    private void RecordHostConcurrencyCap(string hostKey, int maxConnections)
    {
        if (string.IsNullOrWhiteSpace(hostKey))
        {
            return;
        }

        var clamped = Math.Clamp(maxConnections, 1, 48);
        var expiry = Environment.TickCount64 + HostConcurrencyCapTtlMs;
        _hostConcurrencyLimits.AddOrUpdate(
            hostKey,
            (clamped, expiry),
            (_, prev) => (Math.Min(prev.MaxConnections, clamped), expiry));
    }

    private static int ComputeBackoffDelayMs(int baseRetryDelayMs, int attempt) =>
        Math.Min(30_000, (baseRetryDelayMs * (1 << Math.Min(attempt - 1, 8))) + Random.Shared.Next(25, 200));

    private static async Task WaitForNetworkConnectivityAsync(DownloadTaskContext context, CancellationToken ct)
    {
        if (context.IsNetworkAvailable())
        {
            return;
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs args)
        {
            if (args.IsAvailable || context.IsNetworkAvailable())
            {
                tcs.TrySetResult(true);
            }
        }

        NetworkChange.NetworkAvailabilityChanged += OnAvailabilityChanged;
        try
        {
            using var maxWaitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var waitMinutes = context.PerformanceMode == DownloadPerformanceMode.Heavy24x7 ? 60 : 5;
            maxWaitCts.CancelAfter(TimeSpan.FromMinutes(waitMinutes));

            while (!context.IsNetworkAvailable() && !maxWaitCts.IsCancellationRequested)
            {
                var delayTask = Task.Delay(1500, maxWaitCts.Token);
                await Task.WhenAny(tcs.Task, delayTask).ConfigureAwait(false);
                if (tcs.Task.IsCompleted)
                {
                    break;
                }
            }

            ct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Max wait elapsed; return to retry loop which will fail or re-attempt cleanly.
        }
        finally
        {
            NetworkChange.NetworkAvailabilityChanged -= OnAvailabilityChanged;
        }
    }

    private async Task ExecuteSingleSegmentAttemptAsync(
        int workerId,
        SegmentLease lease,
        HttpClient client,
        DownloadTaskContext context,
        WorkerConcurrencyBudget workerBudget,
        int currentWorkerLimit,
        Uri primaryUri,
        Uri targetUri,
        CancellationToken ct)
    {
        if (!context.Coordinator.TryGetCurrentRange(lease.ChunkIndex, out var startFrom, out var rangeEnd))
        {
            return;
        }

        if (rangeEnd >= 0 && startFrom > rangeEnd)
        {
            context.Coordinator.MarkCompleted(lease.ChunkIndex);
            return;
        }

        var (safeHeaders, safeCookies, safeAuth) = MirrorPool.FilterCredentialsForTarget(
            primaryUri,
            targetUri,
            context.GetHeaders(),
            context.GetCookies(),
            context.GetAuth());
        var sentIfRange = false;
        var useParallelTcpConnections = context.Item.SupportsRanges && context.EffectiveMaxConnections > 1;

        var overlapLength = 0;
        long requestStart = startFrom;
        byte[]? expectedOverlap = null;

        if (context.EnableResumeOverlapVerification &&
            context.Item.SupportsRanges &&
            rangeEnd >= 0 &&
            startFrom > lease.StartOffset)
        {
            var candidateOverlap = (int)Math.Min(ResumeOverlapBytes, startFrom - lease.StartOffset);
            if (candidateOverlap > 0 && startFrom >= candidateOverlap)
            {
                var diskBytes = new byte[candidateOverlap];
                if (await context.FileWriter.ReadExactAsync(startFrom - candidateOverlap, diskBytes, ct).ConfigureAwait(false))
                {
                    overlapLength = candidateOverlap;
                    requestStart = startFrom - candidateOverlap;
                    expectedOverlap = diskBytes;
                }
            }
        }

        HttpRequestMessage BuildSegmentRequest()
        {
            var req = CreateRequest(
                HttpMethod.Get,
                targetUri,
                safeHeaders,
                safeCookies,
                safeAuth);

            if (context.Item.SupportsRanges && rangeEnd >= 0)
            {
                req.Headers.Range = new RangeHeaderValue(requestStart, rangeEnd);
                if (MirrorPool.IsSameOrigin(primaryUri, targetUri))
                {
                    sentIfRange = TryAttachIfRangeHeader(req, context.Item.ETag, context.Item.LastModified);
                }
            }

            return req;
        }

        HttpResponseMessage response;
        var headerTimeoutSeconds = Math.Max(20, context.ReadTimeoutSeconds);
        using (var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            headerCts.CancelAfter(TimeSpan.FromSeconds(headerTimeoutSeconds));
            try
            {
                response = useParallelTcpConnections
                    ? await SendParallelSegmentRequestAsync(client, BuildSegmentRequest, HttpCompletionOption.ResponseHeadersRead, headerCts.Token).ConfigureAwait(false)
                    : await SendWithHttp3FallbackAsync(client, BuildSegmentRequest, HttpCompletionOption.ResponseHeadersRead, headerCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"Server did not send HTTP response headers within {headerTimeoutSeconds}s (host may require direct browser relay or expired one-time link).");
            }
        }

        using var ownedResponse = response;

        if (response.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            throw new RemoteResourceChangedException(
                $"Server returned {(int)response.StatusCode} ({response.ReasonPhrase}) for range {requestStart}-{rangeEnd}.");
        }

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Gone or HttpStatusCode.NotFound)
        {
            throw new NonRetryableHttpException(
                response.StatusCode,
                $"Server returned {(int)response.StatusCode} ({response.ReasonPhrase}).");
        }

        if (response.StatusCode is HttpStatusCode.TooManyRequests
                or HttpStatusCode.ServiceUnavailable
                or HttpStatusCode.BadGateway
                or HttpStatusCode.GatewayTimeout
                or (HttpStatusCode)509)
        {
            TimeSpan? retryAfter = null;
            if (response.Headers.RetryAfter?.Delta is { } delta)
            {
                retryAfter = delta;
            }
            else if (response.Headers.RetryAfter?.Date is { } date)
            {
                var diff = date - DateTimeOffset.UtcNow;
                if (diff > TimeSpan.Zero)
                {
                    retryAfter = diff;
                }
            }

            throw new RetryableHttpException(
                response.StatusCode,
                retryAfter,
                $"Server returned {(int)response.StatusCode} ({response.ReasonPhrase}).");
        }

        response.EnsureSuccessStatusCode();

        if (context.Item.SupportsRanges && rangeEnd >= 0 && response.StatusCode == HttpStatusCode.OK)
        {
            if (sentIfRange || startFrom > 0)
            {
                throw new RemoteResourceChangedException(
                    "Server returned 200 OK instead of 206 Partial Content for a conditional/resumed range request.");
            }
        }

        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            ValidatePartialContentConsistency(context.Item, response);
        }
        else if (context.Item.TotalBytes <= 0 &&
                 response.StatusCode == HttpStatusCode.OK &&
                 response.Content.Headers.ContentLength is long liveLen &&
                 liveLen > 0)
        {
            // Populate real file size live when ProbeAsync skipped HEAD/Range for a one-shot relay stream.
            context.Item.TotalBytes = liveLen;
        }

        workerBudget.BeginHealthyStream();
        try
        {
            await using var networkStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);

            if (overlapLength > 0 && expectedOverlap is not null && response.StatusCode == HttpStatusCode.PartialContent)
            {
                var contentRangeFrom = response.Content.Headers.ContentRange?.From;
                if (contentRangeFrom is long actualFrom && actualFrom != requestStart && actualFrom != startFrom)
                {
                    throw new RemoteResourceChangedException(
                        $"Server returned unexpected Content-Range start {actualFrom} (expected {requestStart}).");
                }

                if (!contentRangeFrom.HasValue || contentRangeFrom.Value == requestStart)
                {
                    var actualOverlap = new byte[overlapLength];
                    var filled = 0;
                    while (filled < overlapLength)
                    {
                        var n = await networkStream.ReadAsync(actualOverlap.AsMemory(filled, overlapLength - filled), ct)
                            .ConfigureAwait(false);
                        if (n <= 0)
                        {
                            throw new IOException(
                                $"Premature EOF while reading {overlapLength}-byte resume overlap on chunk {lease.ChunkIndex}.");
                        }

                        filled += n;
                    }

                    if (!actualOverlap.AsSpan().SequenceEqual(expectedOverlap))
                    {
                        throw new RemoteResourceChangedException(
                            $"Resume {overlapLength}-byte overlap verification failed at offset {startFrom}: remote file content changed silently.");
                    }
                }
            }
            var flushSizeBytes = currentWorkerLimit > 16 && !context.LowImpactMode
                ? Math.Min(context.BufferFlushSizeBytes, 1_048_576)
                : context.BufferFlushSizeBytes;
            await using var bufferedWriter = context.FileWriter.CreateBufferedWriter(
                flushSizeBytes,
                newCommittedOffset => context.Coordinator.MarkFlushed(lease.ChunkIndex, newCommittedOffset));

            var readBuffer = ArrayPool<byte>.Shared.Rent(NetworkReadBufferSize);
            var stallTimeout = TimeSpan.FromSeconds(context.ReadTimeoutSeconds);
            var rearmIntervalMs = Math.Clamp((long)(stallTimeout.TotalMilliseconds / 4.0), 200L, 1_500L);
            var nextRearmTick = 0L;
            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

            try
            {
                while (true)
                {
                    var nowTick = Environment.TickCount64;
                    if (nowTick >= nextRearmTick)
                    {
                        readCts.CancelAfter(stallTimeout);
                        nextRearmTick = nowTick + rearmIntervalMs;
                    }

                    var read = await networkStream.ReadAsync(readBuffer.AsMemory(0, NetworkReadBufferSize), readCts.Token)
                        .ConfigureAwait(false);

                    if (read <= 0)
                    {
                        break;
                    }

                    if (!context.Coordinator.TryClaimBytes(
                            lease.ChunkIndex,
                            read,
                            out var acceptedBytes,
                            out var writeOffset,
                            out var reachedChunkEnd))
                    {
                        break;
                    }

                    await context.BandwidthLimiter.ThrottleAsync(context.Item.Id, acceptedBytes, ct).ConfigureAwait(false);
                    await bufferedWriter.AppendAsync(writeOffset, readBuffer.AsMemory(0, acceptedBytes), ct)
                        .ConfigureAwait(false);

                    context.ReportLiveBytes(acceptedBytes);

                    if (reachedChunkEnd)
                    {
                        break;
                    }
                }

                readCts.CancelAfter(Timeout.InfiniteTimeSpan);
                await bufferedWriter.FlushAsync(ct).ConfigureAwait(false);

                if (context.Coordinator.TryGetCurrentRange(lease.ChunkIndex, out var committed, out var expectedEnd) &&
                    expectedEnd >= 0 &&
                    committed <= expectedEnd)
                {
                    throw new IOException($"Premature EOF on chunk {lease.ChunkIndex}: committed {committed}, expected > {expectedEnd}.");
                }

                context.Coordinator.MarkCompleted(lease.ChunkIndex);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                await BestEffortFlushAsync(bufferedWriter, workerId).ConfigureAwait(false);
                throw new TimeoutException($"Worker {workerId} chunk {lease.ChunkIndex} stalled after {context.ReadTimeoutSeconds}s without data.");
            }
            catch (OperationCanceledException)
            {
                // Flush already-verified buffered bytes before suspending so Pause/Resume loses zero downloaded data.
                await BestEffortFlushAsync(bufferedWriter, workerId).ConfigureAwait(false);
                throw;
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException)
            {
                // Preserve all already-received bytes on unexpected socket drops before retrying the remainder.
                await BestEffortFlushAsync(bufferedWriter, workerId).ConfigureAwait(false);
                throw;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(readBuffer);
            }
        }
        finally
        {
            workerBudget.EndHealthyStream();
        }
    }

    private async Task BestEffortFlushAsync(ZeroMergeFileWriter.ChunkBufferedWriter bufferedWriter, int workerId)
    {
        try
        {
            await bufferedWriter.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception flushEx)
        {
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug(flushEx, "Best-effort flush failed for worker {WorkerId}", workerId);
            }
        }
    }

    /// <summary>
    /// Issues multi-segment range requests over independent HTTP/1.1 TCP connections so each worker
    /// receives its own OS-tuned TCP congestion window instead of being multiplexed onto a single
    /// HTTP/2 socket by SocketsHttpHandler. Automatically falls back to HTTP/2 (16 MB window) if a
    /// server rejects HTTP/1.1.
    /// </summary>
    private async Task<HttpResponseMessage> SendParallelSegmentRequestAsync(
        HttpClient client,
        Func<HttpRequestMessage> requestFactory,
        HttpCompletionOption completionOption,
        CancellationToken ct)
    {
        var req = requestFactory();
        var hostKey = req.RequestUri?.Authority ?? string.Empty;

        if (!_http2RequiredHosts.ContainsKey(hostKey))
        {
            req.Version = HttpVersion.Version11;
            req.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;

            var response = await client.SendAsync(req, completionOption, ct).ConfigureAwait(false);
            if (response.StatusCode is not (HttpStatusCode.HttpVersionNotSupported or HttpStatusCode.UpgradeRequired))
            {
                return response;
            }

            response.Dispose();
            _http2RequiredHosts.TryAdd(hostKey, 0);
        }
        else
        {
            req.Dispose();
        }

        var h2Req = requestFactory();
        h2Req.Version = HttpVersion.Version20;
        h2Req.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
        return await client.SendAsync(h2Req, completionOption, ct).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendWithHttp3FallbackAsync(
        HttpClient client,
        Func<HttpRequestMessage> requestFactory,
        HttpCompletionOption completionOption,
        CancellationToken ct)
    {
        var probeRequest = requestFactory();
        var isHttps = string.Equals(probeRequest.RequestUri?.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        var hostKey = probeRequest.RequestUri?.Authority ?? string.Empty;

        if (isHttps && !_http3DisabledHosts.ContainsKey(hostKey))
        {
            probeRequest.Version = HttpVersion.Version30;
            probeRequest.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;

            try
            {
                return await client.SendAsync(probeRequest, completionOption, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsQuicOrHttp3Failure(ex, ct))
            {
                probeRequest.Dispose();
                _http3DisabledHosts.TryAdd(hostKey, 0);
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug(ex, "HTTP/3 unavailable for {Host}; silently falling back to HTTP/2 / HTTP/1.1.", hostKey);
                }
            }
        }
        else
        {
            probeRequest.Dispose();
        }

        var fallbackRequest = requestFactory();
        fallbackRequest.Version = HttpVersion.Version20;
        fallbackRequest.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
        return await client.SendAsync(fallbackRequest, completionOption, ct).ConfigureAwait(false);
    }

    private static bool IsQuicOrHttp3Failure(Exception ex, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || ex is OperationCanceledException)
        {
            return false;
        }

        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is NotSupportedException or PlatformNotSupportedException)
            {
                return true;
            }

            var typeName = current.GetType().Name;
            if (typeName.Contains("Quic", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return ex is HttpRequestException hre &&
               (hre.Message.Contains("QUIC", StringComparison.OrdinalIgnoreCase) ||
                hre.Message.Contains("HTTP/3", StringComparison.OrdinalIgnoreCase) ||
                hre.Message.Contains("HTTP_3", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool TryAttachIfRangeHeader(HttpRequestMessage request, string? eTag, string? lastModified)
    {
        if (!string.IsNullOrWhiteSpace(eTag) &&
            EntityTagHeaderValue.TryParse(eTag.Trim(), out var parsedETag) &&
            !parsedETag.IsWeak)
        {
            request.Headers.IfRange = new RangeConditionHeaderValue(parsedETag);
            return true;
        }

        if (!string.IsNullOrWhiteSpace(lastModified) &&
            DateTimeOffset.TryParse(
                lastModified.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsedDate))
        {
            request.Headers.IfRange = new RangeConditionHeaderValue(parsedDate);
            return true;
        }

        return false;
    }

    private static void ValidatePartialContentConsistency(DownloadItem item, HttpResponseMessage response)
    {
        if (response.Content.Headers.ContentRange?.Length is long contentRangeTotal &&
            item.TotalBytes > 0 &&
            contentRangeTotal != item.TotalBytes)
        {
            throw new RemoteResourceChangedException(
                $"Remote file size changed from {item.TotalBytes} to {contentRangeTotal} bytes.");
        }

        if (!string.IsNullOrWhiteSpace(item.ETag) &&
            EntityTagHeaderValue.TryParse(item.ETag.Trim(), out var expectedTag) &&
            !expectedTag.IsWeak &&
            response.Headers.ETag is { IsWeak: false } actualTag &&
            !string.Equals(expectedTag.Tag, actualTag.Tag, StringComparison.Ordinal))
        {
            throw new RemoteResourceChangedException(
                $"Remote ETag changed from {expectedTag.Tag} to {actualTag.Tag}.");
        }
    }

    private static HttpRequestMessage CreateRequest(
        HttpMethod method,
        Uri uri,
        IReadOnlyDictionary<string, string>? headers,
        string? cookies,
        AuthConfig? auth)
    {
        var request = new HttpRequestMessage(method, uri);

        if (headers is not null)
        {
            foreach (var (key, value) in headers)
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }

                request.Headers.TryAddWithoutValidation(key, value);
            }
        }

        if (!string.IsNullOrWhiteSpace(cookies))
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookies);
        }

        if (auth is not null)
        {
            switch (auth.Type)
            {
                case AuthType.Basic when !string.IsNullOrEmpty(auth.Username):
                    var raw = $"{auth.Username}:{auth.PasswordOrToken ?? string.Empty}";
                    var token = Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
                    request.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
                    break;

                case AuthType.Bearer when !string.IsNullOrWhiteSpace(auth.PasswordOrToken):
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.PasswordOrToken);
                    break;
            }
        }

        if (request.Headers.UserAgent.Count == 0)
        {
            request.Headers.TryAddWithoutValidation(
                "User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        }

        if (request.Headers.Accept.Count == 0)
        {
            request.Headers.TryAddWithoutValidation("Accept", "*/*");
        }

        return request;
    }

    private static readonly HashSet<string> GenericFilenameStems = new(StringComparer.OrdinalIgnoreCase)
    {
        "download", "file", "get", "uc", "index", "media",
        "videoplayback", "stream", "attachment", "blob", "untitled", "object"
    };

    public static bool IsGenericOrExtensionlessName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return true;
        }

        var trimmed = Path.GetFileName(name.Trim());
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return true;
        }

        var ext = Path.GetExtension(trimmed);
        if (string.IsNullOrEmpty(ext))
        {
            return true;
        }

        var stem = Path.GetFileNameWithoutExtension(trimmed);
        return string.IsNullOrWhiteSpace(stem) || GenericFilenameStems.Contains(stem);
    }

    public static string? GetExtensionForMimeType(string? mimeType)
    {
        if (string.IsNullOrWhiteSpace(mimeType))
        {
            return null;
        }

        var normalized = mimeType.Split(';', 2)[0].Trim().ToUpperInvariant();
        return normalized switch
        {
            "VIDEO/MP4" => ".mp4",
            "VIDEO/X-MATROSKA" => ".mkv",
            "VIDEO/WEBM" => ".webm",
            "VIDEO/QUICKTIME" => ".mov",
            "VIDEO/X-MSVIDEO" => ".avi",
            "VIDEO/X-FLV" => ".flv",
            "VIDEO/MPEG" => ".mpeg",
            "AUDIO/MPEG" => ".mp3",
            "AUDIO/MP4" or "AUDIO/X-M4A" => ".m4a",
            "AUDIO/FLAC" => ".flac",
            "AUDIO/WAV" or "AUDIO/X-WAV" => ".wav",
            "AUDIO/OGG" => ".ogg",
            "AUDIO/WEBM" => ".weba",
            "APPLICATION/PDF" => ".pdf",
            "APPLICATION/ZIP" or "APPLICATION/X-ZIP-COMPRESSED" => ".zip",
            "APPLICATION/X-7Z-COMPRESSED" => ".7z",
            "APPLICATION/VND.RAR" or "APPLICATION/X-RAR-COMPRESSED" => ".rar",
            "APPLICATION/GZIP" or "APPLICATION/X-GZIP" => ".gz",
            "APPLICATION/X-TAR" => ".tar",
            "APPLICATION/X-ISO9660-IMAGE" => ".iso",
            "APPLICATION/X-MSDOWNLOAD" or "APPLICATION/VND.MICROSOFT.PORTABLE-EXECUTABLE" => ".exe",
            "APPLICATION/X-MSI" => ".msi",
            "APPLICATION/VND.ANDROID.PACKAGE-ARCHIVE" => ".apk",
            "APPLICATION/X-BITTORRENT" => ".torrent",
            "APPLICATION/JSON" => ".json",
            "TEXT/PLAIN" => ".txt",
            "TEXT/CSV" => ".csv",
            "IMAGE/PNG" => ".png",
            "IMAGE/JPEG" => ".jpg",
            "IMAGE/WEBP" => ".webp",
            "IMAGE/GIF" => ".gif",
            _ => null
        };
    }

    public static string EnsureExtensionFromMimeType(string filename, string? mimeType)
    {
        var sanitized = SanitizeFilename(filename);
        var mappedExt = GetExtensionForMimeType(mimeType);
        if (string.IsNullOrEmpty(mappedExt))
        {
            return sanitized;
        }

        var currentExt = Path.GetExtension(sanitized);
        if (string.IsNullOrEmpty(currentExt))
        {
            return sanitized + mappedExt;
        }

        if (string.Equals(sanitized, "download.bin", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(mappedExt, ".bin", StringComparison.OrdinalIgnoreCase))
        {
            return "download" + mappedExt;
        }

        return sanitized;
    }

    internal static string? ExtractContentDispositionFilename(HttpResponseMessage response)
    {
        var cd = response.Content.Headers.ContentDisposition;
        var parsedCandidate = cd?.FileNameStar ?? cd?.FileName;
        if (!string.IsNullOrWhiteSpace(parsedCandidate))
        {
            var leaf = Path.GetFileName(parsedCandidate.Trim().Trim('"', '\''));
            if (!string.IsNullOrWhiteSpace(leaf))
            {
                return SanitizeFilename(leaf);
            }
        }

        if (response.Content.Headers.TryGetValues("Content-Disposition", out var rawValues))
        {
            foreach (var raw in rawValues)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                string? fallbackBasic = null;
                foreach (var part in raw.Split(';'))
                {
                    var trimmed = part.Trim();
                    if (trimmed.StartsWith("filename*=", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = trimmed["filename*=".Length..].Trim().Trim('"', '\'');
                        var firstQuote = val.IndexOf('\'', StringComparison.Ordinal);
                        var secondQuote = firstQuote >= 0 ? val.IndexOf('\'', firstQuote + 1) : -1;
                        if (secondQuote >= 0)
                        {
                            val = val[(secondQuote + 1)..];
                        }

                        try
                        {
                            val = Uri.UnescapeDataString(val);
                        }
                        catch (UriFormatException)
                        {
                            // Keep unescaped raw segment if malformed.
                        }

                        var leaf = Path.GetFileName(val.Trim());
                        if (!string.IsNullOrWhiteSpace(leaf))
                        {
                            return SanitizeFilename(leaf);
                        }
                    }
                    else if (fallbackBasic is null && trimmed.StartsWith("filename=", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = trimmed["filename=".Length..].Trim().Trim('"', '\'');
                        var leaf = Path.GetFileName(val);
                        if (!string.IsNullOrWhiteSpace(leaf))
                        {
                            fallbackBasic = SanitizeFilename(leaf);
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(fallbackBasic))
                {
                    return fallbackBasic;
                }
            }
        }

        return null;
    }

    private static string ResolveFilename(HttpResponseMessage response, Uri uri, string? explicitFilename)
    {
        var mimeType = response.Content.Headers.ContentType?.MediaType;

        if (!string.IsNullOrWhiteSpace(explicitFilename) && !IsGenericOrExtensionlessName(explicitFilename))
        {
            return SanitizeFilename(Path.GetFileName(explicitFilename.Trim()));
        }

        var cdName = ExtractContentDispositionFilename(response);
        if (!string.IsNullOrWhiteSpace(cdName))
        {
            return EnsureExtensionFromMimeType(cdName, mimeType);
        }

        var pathSegment = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
        var fallback = !string.IsNullOrWhiteSpace(explicitFilename)
            ? SanitizeFilename(Path.GetFileName(explicitFilename.Trim()))
            : !string.IsNullOrWhiteSpace(pathSegment)
                ? SanitizeFilename(pathSegment)
                : "download.bin";

        return EnsureExtensionFromMimeType(fallback, mimeType);
    }

    private static string SanitizeFilename(string name)
    {
        var normalized = FilenameEncodingHelper.NormalizeFilename(name);
        var leaf = Path.GetFileName(normalized);
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(leaf.Where(c => !invalid.Contains(c)).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "download.bin" : cleaned;
    }

    private HttpClient GetClient(ProxyConfig? proxy, out HttpClient? disposableProxyClient)
    {
        if (proxy is null || proxy.Type == ProxyType.None)
        {
            disposableProxyClient = null;
            return _directClient;
        }

        disposableProxyClient = CreateHttpClient(proxy);
        return disposableProxyClient;
    }

    private HttpClient CreateHttpClient(ProxyConfig? proxy)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            EnableMultipleHttp2Connections = true,
            InitialHttp2StreamWindowSize = Http2StreamWindowBytes,
            KeepAlivePingPolicy = HttpKeepAlivePingPolicy.WithActiveRequests,
            KeepAlivePingDelay = TimeSpan.FromSeconds(15),
            KeepAlivePingTimeout = TimeSpan.FromSeconds(5),
            MaxConnectionsPerServer = 128,
            UseCookies = false
        };

        var webProxy = proxy?.ToWebProxy();
        if (webProxy is not null)
        {
            handler.UseProxy = true;
            handler.Proxy = webProxy;
        }
        else
        {
            // Spread parallel connections across all CDN edge IPs returned by DNS (round-robin)
            // with TCP_NODELAY and automatic per-IP failover, while preserving OS TCP Auto-Tuning.
            handler.ConnectCallback = ConnectMultiIpRoundRobinAsync;
        }

        return new HttpClient(handler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    private async ValueTask<Stream> ConnectMultiIpRoundRobinAsync(
        SocketsHttpConnectionContext context,
        CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host;
        var port = context.DnsEndPoint.Port;

        IPAddress[] addresses;
        if (IPAddress.TryParse(host, out var literalIp))
        {
            addresses = [literalIp];
        }
        else
        {
            var now = Environment.TickCount64;
            if (_dnsCache.TryGetValue(host, out var cached) && now < cached.ExpiryTick && cached.Addresses.Length > 0)
            {
                addresses = cached.Addresses;
            }
            else
            {
                addresses = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
                if (addresses.Length > 0)
                {
                    if (_dnsCache.Count > 256)
                    {
                        _dnsCache.Clear();
                    }

                    _dnsCache[host] = (addresses, now + DnsCacheTtlMs);
                }
            }
        }

        if (addresses.Length == 0)
        {
            throw new SocketException((int)SocketError.HostNotFound);
        }

        var startIndex = addresses.Length == 1
            ? 0
            : (int)((uint)Interlocked.Increment(ref _dnsRoundRobinCounter) % (uint)addresses.Length);

        Exception? lastException = null;
        var attempts = Math.Min(addresses.Length, 4);
        for (var offset = 0; offset < attempts; offset++)
        {
            var ip = addresses[(startIndex + offset) % addresses.Length];
            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };

            try
            {
                await socket.ConnectAsync(new IPEndPoint(ip, port), ct).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && offset + 1 < attempts)
            {
                socket.Dispose();
                lastException = ex;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw lastException ?? new SocketException((int)SocketError.HostUnreachable);
    }

    internal sealed class WorkerConcurrencyBudget
    {
        private readonly Action? _onRampGrown;
        private int _rateLimitCeiling;
        private int _rampWindow;
        private int _activeHealthyWorkers;
        private int _totalHealthyResponses;
        private int _isHostCapped;
        private long _lastScaleDownTick;
        private long _lastRecoverTick;

        public WorkerConcurrencyBudget(int? initialHostCeiling = null, Action? onRampGrown = null)
        {
            _onRampGrown = onRampGrown;
            if (initialHostCeiling.HasValue)
            {
                var clamped = Math.Clamp(initialHostCeiling.Value, 1, 48);
                _rateLimitCeiling = clamped;
                _rampWindow = clamped;
                _isHostCapped = 1;
            }
            else
            {
                // True ACK-paced slow-start from 1 connection: guarantees worker #0 always wins the first slot
                // on strict limit_conn=1 hosts (Fshare Free) without racing, while fast CDNs double on every
                // verified RTT wave (1->2->4->8->16->32->48 in ~180ms).
                _rateLimitCeiling = 48;
                _rampWindow = 1;
                _isHostCapped = 0;
            }
        }

        public int RateLimitCeiling => Volatile.Read(ref _rateLimitCeiling);
        public int RampWindow => Volatile.Read(ref _rampWindow);
        public int ActiveHealthyWorkers => Volatile.Read(ref _activeHealthyWorkers);
        public bool HasProvenHealthyTraffic => Volatile.Read(ref _totalHealthyResponses) > 0;
        public bool IsHostCapped => Volatile.Read(ref _isHostCapped) != 0;

        public int GetEffectiveLimit(int dynamicTarget)
        {
            var ceiling = Volatile.Read(ref _rateLimitCeiling);
            var ramp = Volatile.Read(ref _rampWindow);
            return Math.Clamp(Math.Min(Math.Max(1, dynamicTarget), Math.Min(ceiling, ramp)), 1, 48);
        }

        public void BeginHealthyStream(long? nowTickOverride = null)
        {
            _ = nowTickOverride;
            Interlocked.Increment(ref _activeHealthyWorkers);
            var totalHealthy = Interlocked.Increment(ref _totalHealthyResponses);

            if (Volatile.Read(ref _isHostCapped) != 0)
            {
                return;
            }

            var currentRamp = Volatile.Read(ref _rampWindow);
            if (currentRamp >= 48)
            {
                return;
            }

            if (totalHealthy >= currentRamp)
            {
                var nextRamp = Math.Min(48, currentRamp * 2);
                if (Interlocked.CompareExchange(ref _rampWindow, nextRamp, currentRamp) == currentRamp)
                {
                    _onRampGrown?.Invoke();
                }
            }
        }

        public void EndHealthyStream()
        {
            if (Interlocked.Decrement(ref _activeHealthyWorkers) < 0)
            {
                Interlocked.Exchange(ref _activeHealthyWorkers, 0);
            }
        }

        public void LockHostCeiling(int maxAllowed, long? nowTickOverride = null)
        {
            var clamped = Math.Clamp(maxAllowed, 1, 48);
            var now = nowTickOverride ?? Environment.TickCount64;
            Interlocked.Exchange(ref _isHostCapped, 1);
            Interlocked.Exchange(ref _lastScaleDownTick, now);
            Interlocked.Exchange(ref _lastRecoverTick, now);

            while (true)
            {
                var current = Volatile.Read(ref _rateLimitCeiling);
                var next = Math.Min(current, clamped);
                if (next >= current || Interlocked.CompareExchange(ref _rateLimitCeiling, next, current) == current)
                {
                    break;
                }
            }

            while (true)
            {
                var currentRamp = Volatile.Read(ref _rampWindow);
                var nextRamp = Math.Min(currentRamp, clamped);
                if (nextRamp >= currentRamp || Interlocked.CompareExchange(ref _rampWindow, nextRamp, currentRamp) == currentRamp)
                {
                    break;
                }
            }
        }

        public void ScaleDownOnRateLimit(int currentTarget, long? nowTickOverride = null)
        {
            var now = nowTickOverride ?? Environment.TickCount64;
            var prevTick = Volatile.Read(ref _lastScaleDownTick);
            if (prevTick != 0 && now - prevTick < 1500)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref _lastScaleDownTick, now, prevTick) != prevTick)
            {
                return;
            }

            Interlocked.Exchange(ref _lastRecoverTick, now);

            while (true)
            {
                var current = Volatile.Read(ref _rateLimitCeiling);
                var reference = Math.Min(current, Math.Max(2, currentTarget));
                var next = Math.Max(1, reference / 2);
                if (next >= current || Interlocked.CompareExchange(ref _rateLimitCeiling, next, current) == current)
                {
                    return;
                }
            }
        }

        /// <summary>
        /// AIMD recovery: for transient CDN rate limits, gently steps concurrency back up by +2 every 4s
        /// after 10s without rejections. For strict host-capped servers (e.g. Fshare limit_conn),
        /// holds steady at the proven ceiling to avoid sawtooth throttling and re-bans.
        /// </summary>
        public bool TryRecoverIfHealthy(int dynamicTarget, long? nowTickOverride = null)
        {
            if (Volatile.Read(ref _isHostCapped) != 0)
            {
                return false;
            }

            var ceiling = Volatile.Read(ref _rateLimitCeiling);
            var target = Math.Clamp(dynamicTarget, 1, 48);
            if (ceiling >= target)
            {
                return false;
            }

            var now = nowTickOverride ?? Environment.TickCount64;
            var lastDown = Volatile.Read(ref _lastScaleDownTick);
            if (lastDown != 0 && now - lastDown < 10_000)
            {
                return false;
            }

            var lastRecover = Volatile.Read(ref _lastRecoverTick);
            if (lastRecover != 0 && now - lastRecover < 4_000)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref _lastRecoverTick, now, lastRecover) != lastRecover)
            {
                return false;
            }

            var next = Math.Min(target, ceiling + 2);
            return Interlocked.CompareExchange(ref _rateLimitCeiling, next, ceiling) == ceiling;
        }
    }

    public void Dispose()
    {
        _directClient.Dispose();
    }

    private sealed class NonRetryableHttpException : Exception
    {
        public NonRetryableHttpException(HttpStatusCode statusCode, string message) : base(message)
        {
            StatusCode = statusCode;
        }

        public HttpStatusCode StatusCode { get; }
    }

    private sealed class RetryableHttpException : Exception
    {
        public RetryableHttpException(HttpStatusCode statusCode, TimeSpan? retryAfter, string message) : base(message)
        {
            StatusCode = statusCode;
            RetryAfter = retryAfter;
        }

        public HttpStatusCode StatusCode { get; }
        public TimeSpan? RetryAfter { get; }
    }
}
