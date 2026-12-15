using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using JustDownIt.Core.Abstractions;
using JustDownIt.Core.Models;

namespace JustDownIt.Core.Engine;

public interface IHttpPartPreviewServer : IAsyncDisposable
{
    bool IsRunning { get; }
    Task<string> GetPreviewUrlAsync(string downloadId, CancellationToken ct = default);
    Task StopAsync();
}

/// <summary>
/// Loopback-only HTTP range server that streams an actively downloading <c>.jdi.part</c> file
/// (or completed file) to local media players (VLC, MPV, Windows Media Player) while sequential
/// download mode fills the leading bytes. Bound strictly to <c>127.0.0.1</c> with a random
/// per-session bearer path token.
/// </summary>
public sealed class HttpPartPreviewServer : IHttpPartPreviewServer
{
    private readonly IDownloadRepository _repository;
    private readonly IDownloadEngine _engine;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly string _sessionToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoopTask;
    private int _port;
    private int _disposed;

    public HttpPartPreviewServer(IDownloadRepository repository, IDownloadEngine engine)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
    }

    public bool IsRunning => _listener is { IsListening: true };

    public async Task<string> GetPreviewUrlAsync(string downloadId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadId);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        var item = await _repository.GetByIdAsync(downloadId, ct).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Download '{downloadId}' not found.");

        await EnsureStartedAsync(ct).ConfigureAwait(false);
        var safeName = Uri.EscapeDataString(string.IsNullOrWhiteSpace(item.Filename) ? "preview.bin" : item.Filename);
        return $"http://127.0.0.1:{_port.ToString(CultureInfo.InvariantCulture)}/preview/{_sessionToken}/{Uri.EscapeDataString(downloadId)}/{safeName}";
    }

    private async Task EnsureStartedAsync(CancellationToken ct)
    {
        if (IsRunning)
        {
            return;
        }

        await _lifecycleLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsRunning)
            {
                return;
            }

            _port = ReserveFreeLoopbackPort();
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{_port.ToString(CultureInfo.InvariantCulture)}/");
            listener.Start();

            _listener = listener;
            _cts = new CancellationTokenSource();
            _acceptLoopTask = Task.Run(() => AcceptLoopAsync(listener, _cts.Token), CancellationToken.None);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync()
    {
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            _cts?.Cancel();
            if (_listener is not null)
            {
                try
                {
                    _listener.Stop();
                    _listener.Close();
                }
                catch
                {
                    // Ignore shutdown errors.
                }

                _listener = null;
            }

            if (_acceptLoopTask is not null)
            {
                try
                {
                    await _acceptLoopTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort wait.
                }

                _acceptLoopTask = null;
            }

            _cts?.Dispose();
            _cts = null;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            _ = Task.Run(() => HandleRequestAsync(ctx, ct), CancellationToken.None);
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        var req = ctx.Request;
        var resp = ctx.Response;
        try
        {
            var segments = (req.Url?.AbsolutePath ?? string.Empty)
                .Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 3 ||
                !string.Equals(segments[0], "preview", StringComparison.Ordinal) ||
                !CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.UTF8.GetBytes(segments[1]),
                    System.Text.Encoding.UTF8.GetBytes(_sessionToken)))
            {
                resp.StatusCode = 403;
                resp.Close();
                return;
            }

            var downloadId = Uri.UnescapeDataString(segments[2]);
            var item = await _repository.GetByIdAsync(downloadId, ct).ConfigureAwait(false);
            if (item is null)
            {
                resp.StatusCode = 404;
                resp.Close();
                return;
            }

            var filePath = File.Exists(item.FinalPath)
                ? item.FinalPath
                : (File.Exists(item.TempPath) ? item.TempPath : null);
            if (filePath is null)
            {
                resp.StatusCode = 404;
                resp.Close();
                return;
            }

            var isCompleted = string.Equals(filePath, item.FinalPath, StringComparison.OrdinalIgnoreCase);
            var totalBytes = isCompleted
                ? new FileInfo(filePath).Length
                : (item.TotalBytes > 0 ? item.TotalBytes : new FileInfo(filePath).Length);

            if (totalBytes <= 0)
            {
                resp.StatusCode = 503;
                resp.Close();
                return;
            }

            resp.ContentType = SanitizePreviewContentType(item.MimeType);
            resp.AddHeader("X-Content-Type-Options", "nosniff");
            resp.AddHeader("Accept-Ranges", "bytes");

            long start = 0;
            long end = totalBytes - 1;
            var isRangeRequest = false;

            var rangeHeader = req.Headers["Range"];
            if (!string.IsNullOrWhiteSpace(rangeHeader) &&
                rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            {
                var spec = rangeHeader[6..].Split(',')[0].Trim();
                var dash = spec.IndexOf('-');
                if (dash >= 0)
                {
                    var startStr = spec[..dash].Trim();
                    var endStr = spec[(dash + 1)..].Trim();
                    if (string.IsNullOrEmpty(startStr) && long.TryParse(endStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var suffixLen))
                    {
                        start = Math.Max(0, totalBytes - suffixLen);
                        isRangeRequest = true;
                    }
                    else if (long.TryParse(startStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedStart))
                    {
                        start = parsedStart;
                        if (!string.IsNullOrEmpty(endStr) && long.TryParse(endStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedEnd))
                        {
                            end = Math.Min(totalBytes - 1, parsedEnd);
                        }

                        isRangeRequest = true;
                    }
                }
            }

            if (start < 0 || start >= totalBytes || end < start)
            {
                resp.StatusCode = 416;
                resp.AddHeader("Content-Range", $"bytes */{totalBytes.ToString(CultureInfo.InvariantCulture)}");
                resp.Close();
                return;
            }

            // Wait briefly if the player requests bytes just ahead of the active contiguous frontier.
            if (!isCompleted)
            {
                var available = await WaitForAvailableFrontierAsync(downloadId, start, filePath, ct).ConfigureAwait(false);
                if (available <= start)
                {
                    resp.StatusCode = 503;
                    resp.AddHeader("Retry-After", "1");
                    resp.Close();
                    return;
                }

                // Cap end to what is currently readable for clean player buffering.
                if (end >= available)
                {
                    end = available - 1;
                }
            }

            var lengthToSend = (end - start) + 1;
            resp.StatusCode = isRangeRequest ? 206 : 200;
            if (isRangeRequest)
            {
                resp.AddHeader("Content-Range", $"bytes {start}-{end}/{totalBytes}");
            }

            resp.ContentLength64 = lengthToSend;

            if (string.Equals(req.HttpMethod, "HEAD", StringComparison.OrdinalIgnoreCase))
            {
                resp.Close();
                return;
            }

            await using var fs = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                65_536,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            fs.Position = start;

            var buf = new byte[65_536];
            var remaining = lengthToSend;
            while (remaining > 0 && !ct.IsCancellationRequested)
            {
                var toRead = (int)Math.Min(buf.Length, remaining);
                var read = await fs.ReadAsync(buf.AsMemory(0, toRead), ct).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                await resp.OutputStream.WriteAsync(buf.AsMemory(0, read), ct).ConfigureAwait(false);
                remaining -= read;
            }

            await resp.OutputStream.FlushAsync(ct).ConfigureAwait(false);
            resp.Close();
        }
        catch (Exception)
        {
            try
            {
                resp.Abort();
            }
            catch
            {
                // Client disconnected.
            }
        }
    }

    private async Task<long> WaitForAvailableFrontierAsync(string downloadId, long neededOffset, string partPath, CancellationToken ct)
    {
        for (var i = 0; i < 20 && !ct.IsCancellationRequested; i++)
        {
            var contiguous = _engine.GetContiguousPreviewBytes(downloadId);
            if (contiguous <= 0 && File.Exists(partPath))
            {
                // Fallback for paused downloads where chunks were already persisted.
                var chunks = await _repository.GetChunksAsync(downloadId, ct).ConfigureAwait(false);
                var coord = new SegmentCoordinator();
                coord.InitializeSegments(chunks);
                contiguous = coord.GetContiguousDownloadedPrefixBytes();
            }

            if (contiguous > neededOffset)
            {
                return contiguous;
            }

            await Task.Delay(150, ct).ConfigureAwait(false);
        }

        return _engine.GetContiguousPreviewBytes(downloadId);
    }

    internal static string SanitizePreviewContentType(string? mimeType)
    {
        if (string.IsNullOrWhiteSpace(mimeType))
        {
            return "application/octet-stream";
        }

        var cleaned = mimeType.Split(';')[0].Trim();
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned.IndexOfAny(['\r', '\n', '\0']) >= 0)
        {
            return "application/octet-stream";
        }

        // Prevent active browser script execution on loopback preview origin.
        if (cleaned.Contains("html", StringComparison.OrdinalIgnoreCase) ||
            cleaned.Contains("svg", StringComparison.OrdinalIgnoreCase) ||
            cleaned.Contains("javascript", StringComparison.OrdinalIgnoreCase) ||
            cleaned.Contains("xml", StringComparison.OrdinalIgnoreCase))
        {
            return "application/octet-stream";
        }

        return cleaned;
    }

    private static int ReserveFreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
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
}
