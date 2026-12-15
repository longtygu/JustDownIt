using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using JustDownIt.Core.Abstractions;
using JustDownIt.Core.Models;
using Microsoft.AspNetCore.Http;

namespace JustDownIt.WebApi;

/// <summary>
/// Aria2-compatible JSON-RPC 2.0 endpoint (<c>POST /jsonrpc</c>) allowing third-party browser
/// extensions, download scripts, and Aria2 frontends to drive JustDownIt securely using
/// <c>token:&lt;apiKey&gt;</c> (or <c>X-Api-Key</c>).
/// </summary>
internal sealed class Aria2JsonRpcHandler
{
    private const int MaxAuthFailuresPerMinute = 20;
    private static readonly TimeSpan AuthWindowDuration = TimeSpan.FromMinutes(1);
    private static readonly string[] Aria2EnabledFeatures = ["Async DNS", "BitTorrent", "HTTPS", "Message Digest"];

    private readonly IDownloadEngine _engine;
    private readonly IDownloadRepository _repository;
    private readonly ICategorizationService _categorizer;
    private readonly PortableSettings _settings;
    private readonly byte[] _expectedTokenBytes;
    private readonly ConcurrentDictionary<string, AuthFailureWindow> _authFailures = new(StringComparer.Ordinal);

    public Aria2JsonRpcHandler(
        IDownloadEngine engine,
        IDownloadRepository repository,
        ICategorizationService categorizer,
        PortableSettings settings,
        string apiKey)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _categorizer = categorizer ?? throw new ArgumentNullException(nameof(categorizer));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _expectedTokenBytes = Encoding.UTF8.GetBytes($"token:{apiKey}");
    }

    public async Task HandleAsync(HttpContext context, CancellationToken ct)
    {
        if (!_settings.EnableAria2Rpc)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Response.WriteAsJsonAsync(new { error = "Aria2 JSON-RPC compatibility layer is disabled." }, ct)
                .ConfigureAwait(false);
            return;
        }

        var headerAuthenticated = context.Items.TryGetValue("JustDownIt.ApiKeyAuthenticated", out var flag) &&
                                  flag is true;
        var clientKey = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (!headerAuthenticated && IsAuthRateLimited(clientKey))
        {
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            await context.Response.WriteAsJsonAsync(BuildError(null, 1, "Too many failed authentication attempts."), ct)
                .ConfigureAwait(false);
            return;
        }

        JsonDocument doc;
        try
        {
            doc = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(BuildError(null, -32700, "Parse error"), ct).ConfigureAwait(false);
            return;
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                var results = new List<object>();
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    results.Add(await DispatchSingleAsync(item, headerAuthenticated, clientKey, ct).ConfigureAwait(false));
                }

                await context.Response.WriteAsJsonAsync(results, ct).ConfigureAwait(false);
                return;
            }

            var response = await DispatchSingleAsync(doc.RootElement, headerAuthenticated, clientKey, ct).ConfigureAwait(false);
            await context.Response.WriteAsJsonAsync(response, ct).ConfigureAwait(false);
        }
    }

    private async Task<object> DispatchSingleAsync(JsonElement req, bool headerAuthenticated, string clientKey, CancellationToken ct)
    {
        object? id = req.TryGetProperty("id", out var idEl) ? ExtractId(idEl) : null;
        var method = req.TryGetProperty("method", out var mEl) ? mEl.GetString() : null;
        if (string.IsNullOrWhiteSpace(method))
        {
            return BuildError(id, -32600, "Invalid Request: missing method.");
        }

        var rawParams = req.TryGetProperty("params", out var pEl) && pEl.ValueKind == JsonValueKind.Array
            ? pEl.EnumerateArray().ToList()
            : [];

        var paramOffset = 0;
        if (!headerAuthenticated)
        {
            if (IsAuthRateLimited(clientKey))
            {
                return BuildError(id, 1, "Too many failed authentication attempts.");
            }

            if (rawParams.Count == 0 || rawParams[0].ValueKind != JsonValueKind.String)
            {
                RecordAuthFailure(clientKey);
                return BuildError(id, 1, "Unauthorized");
            }

            var providedToken = rawParams[0].GetString() ?? string.Empty;
            var providedBytes = Encoding.UTF8.GetBytes(providedToken);
            if (providedBytes.Length != _expectedTokenBytes.Length ||
                !CryptographicOperations.FixedTimeEquals(providedBytes, _expectedTokenBytes))
            {
                RecordAuthFailure(clientKey);
                return BuildError(id, 1, "Unauthorized");
            }

            _authFailures.TryRemove(clientKey, out _);
            paramOffset = 1;
        }
        else if (rawParams.Count > 0 &&
                 rawParams[0].ValueKind == JsonValueKind.String &&
                 (rawParams[0].GetString() ?? string.Empty).StartsWith("token:", StringComparison.Ordinal))
        {
            paramOffset = 1;
        }

        var args = rawParams.Skip(paramOffset).ToList();

        try
        {
            return method switch
            {
                "aria2.getVersion" => BuildResult(id, new
                {
                    version = "1.37.0-justdownit",
                    enabledFeatures = Aria2EnabledFeatures
                }),

                "aria2.addUri" => BuildResult(id, await HandleAddUriAsync(args, ct).ConfigureAwait(false)),

                "aria2.pause" or "aria2.forcePause" => BuildResult(id, await HandlePauseAsync(args, ct).ConfigureAwait(false)),

                "aria2.pauseAll" or "aria2.forcePauseAll" => BuildResult(id, await HandlePauseAllAsync(ct).ConfigureAwait(false)),

                "aria2.unpause" => BuildResult(id, await HandleUnpauseAsync(args, ct).ConfigureAwait(false)),

                "aria2.remove" or "aria2.forceRemove" or "aria2.removeDownloadResult" =>
                    BuildResult(id, await HandleRemoveAsync(args, ct).ConfigureAwait(false)),

                "aria2.tellStatus" => BuildResult(id, await HandleTellStatusAsync(args, ct).ConfigureAwait(false)),

                "aria2.tellActive" => BuildResult(id, await HandleTellByBucketAsync("active", ct).ConfigureAwait(false)),

                "aria2.tellWaiting" => BuildResult(id, await HandleTellByBucketAsync("waiting", ct).ConfigureAwait(false)),

                "aria2.tellStopped" => BuildResult(id, await HandleTellByBucketAsync("stopped", ct).ConfigureAwait(false)),

                "aria2.getGlobalStat" => BuildResult(id, await HandleGetGlobalStatAsync(ct).ConfigureAwait(false)),

                _ => BuildError(id, -32601, $"Method not found: {method}")
            };
        }
        catch (KeyNotFoundException ex)
        {
            return BuildError(id, 1, ex.Message);
        }
        catch (ArgumentException ex)
        {
            return BuildError(id, -32602, ex.Message);
        }
        catch (Exception ex)
        {
            return BuildError(id, -32000, ex.Message);
        }
    }

    private async Task<string> HandleAddUriAsync(List<JsonElement> args, CancellationToken ct)
    {
        if (args.Count == 0 || args[0].ValueKind != JsonValueKind.Array)
        {
            throw new ArgumentException("aria2.addUri requires a non-empty URI array.");
        }

        var uris = args[0].EnumerateArray()
            .Where(static e => e.ValueKind == JsonValueKind.String)
            .Select(static e => e.GetString()?.Trim())
            .Where(static s => !string.IsNullOrWhiteSpace(s))
            .Cast<string>()
            .ToList();

        if (uris.Count == 0 || !Uri.TryCreate(uris[0], UriKind.Absolute, out var primaryUri))
        {
            throw new ArgumentException("Valid absolute URI required.");
        }

        if (!IsAllowedScheme(primaryUri.Scheme))
        {
            throw new ArgumentException("Only http, https, ftp, ftps, and sftp URIs are allowed.");
        }

        string? outFilename = null;
        string? requestedDir = null;
        int maxConn = _settings.DefaultMaxConnections;
        Dictionary<string, string>? headers = null;

        if (args.Count >= 2 && args[1].ValueKind == JsonValueKind.Object)
        {
            var opts = args[1];
            if (opts.TryGetProperty("out", out var outEl) && outEl.ValueKind == JsonValueKind.String)
            {
                outFilename = outEl.GetString()?.Trim();
            }

            if (opts.TryGetProperty("dir", out var dirEl) && dirEl.ValueKind == JsonValueKind.String)
            {
                requestedDir = dirEl.GetString()?.Trim();
            }

            if (opts.TryGetProperty("split", out var splitEl) && int.TryParse(splitEl.ToString(), out var parsedSplit) && parsedSplit > 0)
            {
                maxConn = Math.Clamp(parsedSplit, 1, 48);
            }
            else if (opts.TryGetProperty("max-connection-per-server", out var mcsEl) && int.TryParse(mcsEl.ToString(), out var parsedMcs) && parsedMcs > 0)
            {
                maxConn = Math.Clamp(parsedMcs, 1, 48);
            }

            if (opts.TryGetProperty("header", out var hdrEl))
            {
                headers = ParseAria2Headers(hdrEl);
            }
        }

        var filename = !string.IsNullOrWhiteSpace(outFilename)
            ? outFilename
            : Path.GetFileName(Uri.UnescapeDataString(primaryUri.AbsolutePath));
        if (string.IsNullOrWhiteSpace(filename))
        {
            filename = "download.bin";
        }

        var cat = await _categorizer.ResolveAsync(filename, primaryUri, _settings.DefaultDownloadDirectory, ct)
            .ConfigureAwait(false);
        var targetDir = cat.TargetDirectory;

        if (!string.IsNullOrWhiteSpace(requestedDir))
        {
            if (!RemoteWebHostService.TryResolveAllowedSaveDirectory(_settings.DefaultDownloadDirectory, requestedDir, out var safeDir))
            {
                throw new ArgumentException("Requested dir must remain inside DefaultDownloadDirectory.");
            }

            targetDir = safeDir;
        }

        var created = await _engine.EnqueueAsync(new DownloadRequest
        {
            Url = primaryUri.AbsoluteUri,
            SaveDirectory = targetDir,
            Filename = filename,
            Category = cat.CategoryName,
            MaxConnections = maxConn,
            Headers = headers,
            MirrorUrls = uris.Count > 1 ? uris.Skip(1).ToList() : null,
            AutoStart = true
        }, ct).ConfigureAwait(false);

        return created.Id;
    }

    private async Task<string> HandlePauseAsync(List<JsonElement> args, CancellationToken ct)
    {
        var gid = RequireGid(args);
        await _engine.PauseAsync(gid, ct).ConfigureAwait(false);
        return gid;
    }

    private async Task<string> HandlePauseAllAsync(CancellationToken ct)
    {
        await _engine.PauseAllAsync(ct).ConfigureAwait(false);
        return "OK";
    }

    private async Task<string> HandleUnpauseAsync(List<JsonElement> args, CancellationToken ct)
    {
        var gid = RequireGid(args);
        await _engine.ResumeAsync(gid, ct).ConfigureAwait(false);
        return gid;
    }

    private async Task<string> HandleRemoveAsync(List<JsonElement> args, CancellationToken ct)
    {
        var gid = RequireGid(args);
        await _engine.CancelAsync(gid, deleteFiles: false, ct).ConfigureAwait(false);
        await _repository.DeleteAsync(gid, ct).ConfigureAwait(false);
        return gid;
    }

    private async Task<object> HandleTellStatusAsync(List<JsonElement> args, CancellationToken ct)
    {
        var gid = RequireGid(args);
        var item = await _repository.GetByIdAsync(gid, ct).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Download '{gid}' not found.");
        var snap = _engine.GetActiveSnapshots().FirstOrDefault(s => string.Equals(s.DownloadId, gid, StringComparison.Ordinal));
        return MapAria2Status(item, snap);
    }

    private async Task<object> HandleTellByBucketAsync(string bucket, CancellationToken ct)
    {
        var all = await _repository.GetAllAsync(ct).ConfigureAwait(false);
        var activeMap = _engine.GetActiveSnapshots().ToDictionary(static s => s.DownloadId, StringComparer.Ordinal);

        var filtered = all.Where(item =>
        {
            var effectiveStatus = activeMap.TryGetValue(item.Id, out var snap) ? snap.Status : item.Status;
            return bucket switch
            {
                "active" => effectiveStatus is DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Verifying or DownloadStatus.PostProcessing,
                "waiting" => effectiveStatus is DownloadStatus.Queued or DownloadStatus.Paused,
                "stopped" => effectiveStatus is DownloadStatus.Completed or DownloadStatus.Failed or DownloadStatus.Canceled,
                _ => false
            };
        });

        return filtered.Select(item =>
        {
            activeMap.TryGetValue(item.Id, out var snap);
            return MapAria2Status(item, snap);
        }).ToList();
    }

    private async Task<object> HandleGetGlobalStatAsync(CancellationToken ct)
    {
        var snapshots = _engine.GetActiveSnapshots();
        var all = await _repository.GetAllAsync(ct).ConfigureAwait(false);
        var activeIds = snapshots.Select(static s => s.DownloadId).ToHashSet(StringComparer.Ordinal);
        var waiting = all.Count(d => !activeIds.Contains(d.Id) && d.Status is DownloadStatus.Queued or DownloadStatus.Paused);
        var stopped = all.Count(d => !activeIds.Contains(d.Id) && d.Status is DownloadStatus.Completed or DownloadStatus.Failed or DownloadStatus.Canceled);
        var aggSpeed = (long)Math.Round(snapshots.Sum(static s => s.SpeedBytesPerSecond));

        return new
        {
            downloadSpeed = aggSpeed.ToString(CultureInfo.InvariantCulture),
            uploadSpeed = "0",
            numActive = snapshots.Count.ToString(CultureInfo.InvariantCulture),
            numWaiting = waiting.ToString(CultureInfo.InvariantCulture),
            numStopped = stopped.ToString(CultureInfo.InvariantCulture),
            numStoppedTotal = stopped.ToString(CultureInfo.InvariantCulture)
        };
    }

    private static object MapAria2Status(DownloadItem item, DownloadProgressSnapshot? snap)
    {
        var status = snap?.Status ?? item.Status;
        var total = Math.Max(0, snap?.TotalBytes ?? item.TotalBytes);
        var completed = Math.Max(0, snap?.DownloadedBytes ?? item.DownloadedBytes);
        var speed = (long)Math.Round(snap?.SpeedBytesPerSecond ?? 0.0);

        var ariaStatus = status switch
        {
            DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Verifying or DownloadStatus.PostProcessing => "active",
            DownloadStatus.Queued => "waiting",
            DownloadStatus.Paused => "paused",
            DownloadStatus.Completed => "complete",
            DownloadStatus.Failed => "error",
            DownloadStatus.Canceled => "removed",
            _ => "waiting"
        };

        return new
        {
            gid = item.Id,
            status = ariaStatus,
            totalLength = total.ToString(CultureInfo.InvariantCulture),
            completedLength = completed.ToString(CultureInfo.InvariantCulture),
            uploadLength = "0",
            downloadSpeed = speed.ToString(CultureInfo.InvariantCulture),
            uploadSpeed = "0",
            connections = (snap?.ActiveConnections ?? 0).ToString(CultureInfo.InvariantCulture),
            dir = item.SaveDirectory,
            errorMessage = item.ErrorMessage ?? string.Empty,
            files = new[]
            {
                new
                {
                    index = "1",
                    path = item.FinalPath,
                    length = total.ToString(CultureInfo.InvariantCulture),
                    completedLength = completed.ToString(CultureInfo.InvariantCulture),
                    selected = "true",
                    uris = new[] { new { uri = item.Url, status = "used" } }
                }
            }
        };
    }

    private static Dictionary<string, string>? ParseAria2Headers(JsonElement hdrEl)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> lines = hdrEl.ValueKind switch
        {
            JsonValueKind.Array => hdrEl.EnumerateArray().Where(static e => e.ValueKind == JsonValueKind.String).Select(static e => e.GetString() ?? string.Empty),
            JsonValueKind.String => [hdrEl.GetString() ?? string.Empty],
            _ => []
        };

        foreach (var line in lines)
        {
            var idx = line.IndexOf(':');
            if (idx > 0)
            {
                var k = line[..idx].Trim();
                var v = line[(idx + 1)..].Trim();
                if (!string.IsNullOrEmpty(k))
                {
                    dict[k] = v;
                }
            }
        }

        return dict.Count > 0 ? dict : null;
    }

    private static string RequireGid(List<JsonElement> args)
    {
        if (args.Count == 0 || args[0].ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(args[0].GetString()))
        {
            throw new ArgumentException("Missing gid parameter.");
        }

        return args[0].GetString()!.Trim();
    }

    private static bool IsAllowedScheme(string scheme) =>
        string.Equals(scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(scheme, Uri.UriSchemeFtp, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(scheme, "ftps", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(scheme, "sftp", StringComparison.OrdinalIgnoreCase);

    private static object? ExtractId(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString(),
        JsonValueKind.Number => el.TryGetInt64(out var n) ? n : el.GetDouble(),
        _ => null
    };

    private static object BuildResult(object? id, object result) => new
    {
        id,
        jsonrpc = "2.0",
        result
    };

    private static object BuildError(object? id, int code, string message) => new
    {
        id,
        jsonrpc = "2.0",
        error = new { code, message }
    };

    private bool IsAuthRateLimited(string clientKey)
    {
        if (!_authFailures.TryGetValue(clientKey, out var window))
        {
            return false;
        }

        var now = DateTimeOffset.UtcNow;
        if (now - window.WindowStartUtc >= AuthWindowDuration)
        {
            _authFailures.TryRemove(clientKey, out _);
            return false;
        }

        return window.Count >= MaxAuthFailuresPerMinute;
    }

    private void RecordAuthFailure(string clientKey)
    {
        if (_authFailures.Count > 256)
        {
            _authFailures.Clear();
        }

        var now = DateTimeOffset.UtcNow;
        _authFailures.AddOrUpdate(
            clientKey,
            _ => new AuthFailureWindow(now, 1),
            (_, existing) => now - existing.WindowStartUtc >= AuthWindowDuration
                ? new AuthFailureWindow(now, 1)
                : existing with { Count = existing.Count + 1 });
    }

    private sealed record AuthFailureWindow(DateTimeOffset WindowStartUtc, int Count);
}
