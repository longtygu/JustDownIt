using System.Net;
using System.Security.Cryptography;
using JustDownIt.Core.Abstractions;
using JustDownIt.Core.Engine;
using JustDownIt.Core.Models;
using JustDownIt.WebApi.Hubs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace JustDownIt.WebApi;

/// <summary>
/// Optional embedded Kestrel + SignalR remote control server for LAN access.
/// Disabled by default until explicitly started by the user.
/// </summary>
public sealed class RemoteWebHostService : IRemoteWebHostService
{
    private readonly IDownloadEngine _engine;
    private readonly IDownloadRepository _downloadRepository;
    private readonly ICategorizationService _categorizer;
    private readonly IEcoPowerService _ecoPowerService;
    private readonly PortableSettings _settings;
    private readonly IRemoteZipService? _remoteZipService;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    private WebApplication? _app;
    private IHubContext<DownloadsHub>? _hubContext;
    private long _lastSnapshotBroadcastTick;
    private int _disposed;

    public RemoteWebHostService(
        IDownloadEngine engine,
        IDownloadRepository downloadRepository,
        ICategorizationService categorizer,
        IEcoPowerService ecoPowerService,
        PortableSettings settings,
        IRemoteZipService? remoteZipService = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _downloadRepository = downloadRepository ?? throw new ArgumentNullException(nameof(downloadRepository));
        _categorizer = categorizer ?? throw new ArgumentNullException(nameof(categorizer));
        _ecoPowerService = ecoPowerService ?? throw new ArgumentNullException(nameof(ecoPowerService));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _remoteZipService = remoteZipService;
    }

    public bool IsRunning => _app is not null;
    public string? ListeningUrl { get; private set; }

    public string GenerateApiKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    public async Task StartAsync(string bindAddress, int port, string apiKey, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);

        await _lifecycleLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_app is not null)
            {
                await StopCoreAsync().ConfigureAwait(false);
            }

            IPAddress ip;
            if (string.IsNullOrWhiteSpace(bindAddress) || string.Equals(bindAddress, "0.0.0.0", StringComparison.Ordinal))
            {
                ip = IPAddress.Any;
            }
            else if (!IPAddress.TryParse(bindAddress.Trim(), out ip!))
            {
                ip = IPAddress.Loopback;
            }

            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.Services.AddSignalR();
            builder.WebHost.UseKestrel(options =>
            {
                options.Limits.MaxRequestBodySize = 2 * 1024 * 1024; // 2 MiB JSON/RPC safety cap
                options.Listen(ip, port);
            });

            var app = builder.Build();
            app.Use(async (ctx, next) =>
            {
                ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
                ctx.Response.Headers["X-Frame-Options"] = "DENY";
                ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
                await next().ConfigureAwait(false);
            });
            app.UseMiddleware<ApiKeyAuthMiddleware>(apiKey);

            app.MapGet("/", () => Results.Content(WebUiHtml.IndexHtml, "text/html; charset=utf-8"));

            app.MapGet("/api/downloads", async (CancellationToken reqCt) =>
            {
                var items = await _downloadRepository.GetAllAsync(reqCt).ConfigureAwait(false);
                var active = _engine.GetActiveSnapshots().ToDictionary(static s => s.DownloadId, StringComparer.Ordinal);
                var dto = items.Select(d =>
                {
                    active.TryGetValue(d.Id, out var snap);
                    return new
                    {
                        id = d.Id,
                        filename = d.Filename,
                        url = d.Url,
                        status = (snap?.Status ?? d.Status).ToString(),
                        totalBytes = snap?.TotalBytes ?? d.TotalBytes,
                        downloadedBytes = snap?.DownloadedBytes ?? d.DownloadedBytes,
                        speedBps = snap?.SpeedBytesPerSecond ?? 0.0,
                        category = d.Category
                    };
                });

                return Results.Ok(dto);
            });

            app.MapPost("/api/downloads", async (AddDownloadRemoteDto body, CancellationToken reqCt) =>
            {
                if (string.IsNullOrWhiteSpace(body.Url) || !Uri.TryCreate(body.Url.Trim(), UriKind.Absolute, out var uri))
                {
                    return Results.BadRequest(new { error = "Valid absolute URL required." });
                }

                if (!IsAllowedRemoteScheme(uri.Scheme))
                {
                    return Results.BadRequest(new { error = "Only http, https, ftp, ftps, and sftp URLs are allowed." });
                }

                var rawFilename = !string.IsNullOrWhiteSpace(body.Filename)
                    ? body.Filename.Trim()
                    : Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
                var filename = SanitizeRemoteFilename(rawFilename);

                var cat = await _categorizer.ResolveAsync(filename, uri, _settings.DefaultDownloadDirectory, reqCt)
                    .ConfigureAwait(false);

                var targetSaveDirectory = cat.TargetDirectory;
                if (!string.IsNullOrWhiteSpace(body.SaveDirectory))
                {
                    if (!TryResolveAllowedSaveDirectory(_settings.DefaultDownloadDirectory, body.SaveDirectory, out var safeDir))
                    {
                        return Results.BadRequest(new
                        {
                            error = "SaveDirectory must stay within the configured DefaultDownloadDirectory."
                        });
                    }

                    targetSaveDirectory = safeDir;
                }

                var created = await _engine.EnqueueAsync(new DownloadRequest
                {
                    Url = uri.AbsoluteUri,
                    SaveDirectory = targetSaveDirectory,
                    Filename = filename,
                    Category = cat.CategoryName,
                    MaxConnections = body.MaxConnections > 0 ? body.MaxConnections : _settings.DefaultMaxConnections,
                    AutoStart = true
                }, reqCt).ConfigureAwait(false);

                return Results.Created($"/api/downloads/{created.Id}", new { id = created.Id, filename = created.Filename });
            });

            app.MapPost("/api/downloads/{id}/pause", async (string id, CancellationToken reqCt) =>
            {
                await _engine.PauseAsync(id, reqCt).ConfigureAwait(false);
                return Results.Ok(new { id, status = "Paused" });
            });

            app.MapPost("/api/downloads/{id}/resume", async (string id, CancellationToken reqCt) =>
            {
                await _engine.ResumeAsync(id, reqCt).ConfigureAwait(false);
                return Results.Ok(new { id, status = "Resumed" });
            });

            app.MapDelete("/api/downloads/{id}", async (string id, bool? deleteFiles, CancellationToken reqCt) =>
            {
                await _engine.CancelAsync(id, deleteFiles ?? false, reqCt).ConfigureAwait(false);
                await _downloadRepository.DeleteAsync(id, reqCt).ConfigureAwait(false);
                return Results.NoContent();
            });

            app.MapGet("/api/stats", async (CancellationToken reqCt) =>
            {
                var snapshots = _engine.GetActiveSnapshots();
                var all = await _downloadRepository.GetAllAsync(reqCt).ConfigureAwait(false);
                return Results.Ok(new
                {
                    activeCount = snapshots.Count,
                    totalCount = all.Count,
                    aggregateSpeedBps = snapshots.Sum(static s => s.SpeedBytesPerSecond),
                    powerProfile = _ecoPowerService.CurrentProfile.ToString(),
                    aria2RpcEnabled = _settings.EnableAria2Rpc,
                    mcpServerEnabled = _settings.EnableMcpServer
                });
            });

            var aria2Handler = new Aria2JsonRpcHandler(_engine, _downloadRepository, _categorizer, _settings, apiKey);
            app.MapPost("/jsonrpc", (HttpContext ctx, CancellationToken reqCt) => aria2Handler.HandleAsync(ctx, reqCt));

            var mcpHandler = new McpServerHandler(_engine, _downloadRepository, _categorizer, _ecoPowerService, _settings, _remoteZipService);
            app.MapPost("/mcp", (HttpContext ctx, CancellationToken reqCt) => mcpHandler.HandleAsync(ctx, reqCt));

            app.MapHub<DownloadsHub>("/hubs/downloads");

            await app.StartAsync(ct).ConfigureAwait(false);

            _app = app;
            _hubContext = app.Services.GetRequiredService<IHubContext<DownloadsHub>>();
            ListeningUrl = app.Urls.FirstOrDefault();
            _engine.SnapshotUpdated += OnEngineSnapshotUpdated;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        await _lifecycleLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task StopCoreAsync()
    {
        _engine.SnapshotUpdated -= OnEngineSnapshotUpdated;
        _hubContext = null;
        ListeningUrl = null;

        if (_app is not null)
        {
            await _app.StopAsync().ConfigureAwait(false);
            await _app.DisposeAsync().ConfigureAwait(false);
            _app = null;
        }
    }

    private void OnEngineSnapshotUpdated(object? sender, EngineSnapshot snapshot)
    {
        var hub = _hubContext;
        if (hub is null)
        {
            return;
        }

        var now = Environment.TickCount64;
        var prev = Interlocked.Read(ref _lastSnapshotBroadcastTick);
        if (now - prev < 500 || Interlocked.CompareExchange(ref _lastSnapshotBroadcastTick, now, prev) != prev)
        {
            return;
        }

        _ = BroadcastSnapshotSafeAsync(hub, snapshot);
    }

    private static async Task BroadcastSnapshotSafeAsync(IHubContext<DownloadsHub> hub, EngineSnapshot snapshot)
    {
        try
        {
            await hub.Clients.All.SendAsync("SnapshotUpdated", snapshot).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // Host stopped while broadcast was in flight.
        }
        catch (OperationCanceledException)
        {
            // Host shutting down.
        }
        catch (Exception)
        {
            // Ignore transient SignalR client disconnect errors.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopAsync().ConfigureAwait(false);
        _lifecycleLock.Dispose();
    }

    private static bool IsAllowedRemoteScheme(string scheme) =>
        string.Equals(scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(scheme, Uri.UriSchemeFtp, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(scheme, "ftps", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(scheme, "sftp", StringComparison.OrdinalIgnoreCase);

    internal static bool TryResolveAllowedSaveDirectory(
        string allowedRoot,
        string? requestedDirectory,
        out string resolvedDirectory)
    {
        var fullRoot = Path.GetFullPath(string.IsNullOrWhiteSpace(allowedRoot) ? AppContext.BaseDirectory : allowedRoot);
        var trimmedRoot = fullRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrEmpty(trimmedRoot))
        {
            trimmedRoot = fullRoot;
        }

        if (string.IsNullOrWhiteSpace(requestedDirectory))
        {
            resolvedDirectory = fullRoot;
            return true;
        }

        var trimmedRequest = requestedDirectory.Trim();
        string fullCandidate;
        try
        {
            fullCandidate = Path.IsPathRooted(trimmedRequest)
                ? Path.GetFullPath(trimmedRequest)
                : Path.GetFullPath(Path.Combine(fullRoot, trimmedRequest));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            resolvedDirectory = string.Empty;
            return false;
        }

        var trimmedCandidate = fullCandidate.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(trimmedCandidate, trimmedRoot, StringComparison.OrdinalIgnoreCase))
        {
            resolvedDirectory = fullCandidate;
            return true;
        }

        var rootPrefix = trimmedRoot.EndsWith(Path.DirectorySeparatorChar)
            ? trimmedRoot
            : trimmedRoot + Path.DirectorySeparatorChar;

        if (fullCandidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            resolvedDirectory = fullCandidate;
            return true;
        }

        resolvedDirectory = string.Empty;
        return false;
    }

    internal static string SanitizeRemoteFilename(string? rawFilename)
    {
        if (string.IsNullOrWhiteSpace(rawFilename))
        {
            return "download.bin";
        }

        var leaf = Path.GetFileName(rawFilename.Replace('/', '\\').Trim());
        if (string.IsNullOrWhiteSpace(leaf) || leaf is "." or "..")
        {
            return "download.bin";
        }

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(leaf.Where(c => !invalid.Contains(c) && !char.IsControl(c)).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or ".." ? "download.bin" : cleaned;
    }

    private sealed record AddDownloadRemoteDto(
        string Url,
        string? Filename = null,
        string? SaveDirectory = null,
        int MaxConnections = 0);
}
