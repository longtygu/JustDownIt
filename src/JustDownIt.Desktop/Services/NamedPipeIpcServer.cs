using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using JustDownIt.Core.Abstractions;
using JustDownIt.Core.Ipc;
using JustDownIt.Core.Models;
using Microsoft.Extensions.Logging;

namespace JustDownIt.Desktop.Services;

public sealed class BrowserDownloadInterceptedEventArgs : EventArgs
{
    public BrowserDownloadInterceptedEventArgs(
        string url,
        string filename,
        string saveDirectory,
        string category,
        long reportedFileSize,
        IReadOnlyDictionary<string, string>? headers,
        string? cookies,
        string? mimeType,
        bool hasAuthoritativeFilename = false)
    {
        Url = url;
        Filename = filename;
        SaveDirectory = saveDirectory;
        Category = category;
        ReportedFileSize = reportedFileSize;
        Headers = headers;
        Cookies = cookies;
        MimeType = mimeType;
        HasAuthoritativeFilename = hasAuthoritativeFilename;
    }

    public string Url { get; }
    public string Filename { get; }
    public string SaveDirectory { get; }
    public string Category { get; }
    public long ReportedFileSize { get; }
    public IReadOnlyDictionary<string, string>? Headers { get; }
    public string? Cookies { get; }
    public string? MimeType { get; }
    public bool HasAuthoritativeFilename { get; }
}

public sealed class BrowserMediaDownloadRequestedEventArgs : EventArgs
{
    public BrowserMediaDownloadRequestedEventArgs(
        string url,
        string? title,
        string? cookies,
        string? referer,
        string? userAgent,
        string? streamType,
        string? formatPreset = null)
    {
        Url = url;
        Title = title;
        Cookies = cookies;
        Referer = referer;
        UserAgent = userAgent;
        StreamType = streamType;
        FormatPreset = formatPreset;
    }

    public string Url { get; }
    public string? Title { get; }
    public string? Cookies { get; }
    public string? Referer { get; }
    public string? UserAgent { get; }
    public string? StreamType { get; }
    public string? FormatPreset { get; }
}

public interface INamedPipeIpcServer : IAsyncDisposable
{
    bool IsRunning { get; }
    int? ListeningLoopbackPort { get; }
    event EventHandler<SniffedMediaIpcPayload>? MediaSniffed;
    event EventHandler<BrowserDownloadInterceptedEventArgs>? DownloadIntercepted;
    event EventHandler<BrowserMediaDownloadRequestedEventArgs>? MediaDownloadRequested;
    void Start();
    Task StopAsync();
}

public sealed class NamedPipeIpcServer : INamedPipeIpcServer
{
    public const string DefaultPipeName = "JustDownItPipe";
    public const int DefaultLoopbackPort = 17891;

    private static readonly string[] DefaultMonitoredExtensions =
    [
        ".zip", ".rar", ".7z", ".tar", ".gz", ".iso", ".exe", ".msi",
        ".mp4", ".mkv", ".webm", ".mp3", ".flac", ".m4a", ".pdf"
    ];

    private readonly string _pipeName;
    private readonly int? _configuredLoopbackPort;
    private readonly IDownloadEngine _engine;
    private readonly ICategorizationService _categorizer;
    private readonly PortableSettings _settings;
    private readonly ILogger<NamedPipeIpcServer> _logger;
    private readonly object _sync = new();

    private CancellationTokenSource? _cts;
    private Task? _acceptLoopTask;
    private TcpListener? _httpListener;
    private Task? _httpAcceptLoopTask;

    public NamedPipeIpcServer(
        IDownloadEngine engine,
        ICategorizationService categorizer,
        PortableSettings settings,
        ILogger<NamedPipeIpcServer> logger,
        string pipeName = DefaultPipeName,
        int? loopbackBridgePort = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _categorizer = categorizer ?? throw new ArgumentNullException(nameof(categorizer));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _pipeName = string.IsNullOrWhiteSpace(pipeName) ? DefaultPipeName : pipeName;
        _configuredLoopbackPort = loopbackBridgePort
            ?? (string.Equals(_pipeName, DefaultPipeName, StringComparison.OrdinalIgnoreCase)
                ? DefaultLoopbackPort
                : null);
    }

    public event EventHandler<SniffedMediaIpcPayload>? MediaSniffed;
    public event EventHandler<BrowserDownloadInterceptedEventArgs>? DownloadIntercepted;
    public event EventHandler<BrowserMediaDownloadRequestedEventArgs>? MediaDownloadRequested;

    public bool IsRunning
    {
        get
        {
            lock (_sync)
            {
                return _acceptLoopTask is not null && !_acceptLoopTask.IsCompleted;
            }
        }
    }

    public int? ListeningLoopbackPort { get; private set; }

    public void Start()
    {
        lock (_sync)
        {
            if (_acceptLoopTask is not null && !_acceptLoopTask.IsCompleted)
            {
                return;
            }

            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            var initialPipe = CreateSecuredPipeServer();
            _acceptLoopTask = Task.Run(() => AcceptLoopAsync(initialPipe, ct), CancellationToken.None);
            StartLoopbackBridge_NoLock(ct);
        }
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        Task? loopTask;
        TcpListener? httpListener;
        Task? httpLoopTask;
        lock (_sync)
        {
            cts = _cts;
            loopTask = _acceptLoopTask;
            httpListener = _httpListener;
            httpLoopTask = _httpAcceptLoopTask;
            _cts = null;
            _acceptLoopTask = null;
            _httpListener = null;
            _httpAcceptLoopTask = null;
            ListeningLoopbackPort = null;
        }

        if (cts is not null)
        {
            await cts.CancelAsync().ConfigureAwait(false);
            try
            {
                httpListener?.Stop();
                httpListener?.Dispose();
            }
            catch (Exception)
            {
                // Ignore listener cleanup errors on shutdown.
            }

            if (loopTask is not null)
            {
                try
                {
                    await loopTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Expected on shutdown.
                }
            }

            if (httpLoopTask is not null)
            {
                try
                {
                    await httpLoopTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Expected on shutdown.
                }
            }

            cts.Dispose();
        }
    }

    private void StartLoopbackBridge_NoLock(CancellationToken ct)
    {
        if (_configuredLoopbackPort is not { } port || port < 0)
        {
            return;
        }

        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            ListeningLoopbackPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            _httpListener = listener;
            _httpAcceptLoopTask = Task.Run(() => AcceptHttpLoopAsync(listener, ct), CancellationToken.None);
        }
        catch (SocketException ex)
        {
            ListeningLoopbackPort = null;
            if (_logger.IsEnabled(LogLevel.Warning))
            {
                _logger.LogWarning(ex, "Loopback browser extension bridge on 127.0.0.1:{Port} could not start.", port);
            }
        }
    }

    private async Task AcceptHttpLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient? client = null;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                var accepted = client;
                client = null;
                _ = Task.Run(() => HandleHttpClientAsync(accepted, ct), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                client?.Dispose();
                break;
            }
            catch (ObjectDisposedException)
            {
                client?.Dispose();
                break;
            }
            catch (SocketException)
            {
                client?.Dispose();
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleHttpClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        await using (var stream = client.GetStream())
        {
            try
            {
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCts.CancelAfter(TimeSpan.FromSeconds(5));
                var requestToken = readCts.Token;

                var headerBytes = new byte[32_768];
                var totalRead = 0;
                var headerEndIndex = -1;

                while (totalRead < headerBytes.Length)
                {
                    var n = await stream.ReadAsync(headerBytes.AsMemory(totalRead, headerBytes.Length - totalRead), requestToken)
                        .ConfigureAwait(false);
                    if (n == 0)
                    {
                        break;
                    }

                    totalRead += n;
                    headerEndIndex = FindHeaderTerminator(headerBytes, totalRead);
                    if (headerEndIndex >= 0)
                    {
                        break;
                    }
                }

                if (headerEndIndex < 0)
                {
                    await WriteHttpResponseAsync(stream, 400, "Bad Request", null, "{\"ok\":false,\"message\":\"Invalid HTTP headers.\"}", requestToken)
                        .ConfigureAwait(false);
                    return;
                }

                var headerText = Encoding.ASCII.GetString(headerBytes, 0, headerEndIndex);
                var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length == 0)
                {
                    return;
                }

                var requestParts = lines[0].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                var method = requestParts.Length > 0 ? requestParts[0] : string.Empty;
                var path = requestParts.Length > 1 ? requestParts[1] : "/";

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (var i = 1; i < lines.Length; i++)
                {
                    var colon = lines[i].IndexOf(':', StringComparison.Ordinal);
                    if (colon <= 0)
                    {
                        continue;
                    }

                    var key = lines[i][..colon].Trim();
                    var val = lines[i][(colon + 1)..].Trim();
                    headers[key] = val;
                }

                headers.TryGetValue("Host", out var hostHeader);
                if (!IsAllowedLoopbackHostHeader(hostHeader))
                {
                    await WriteHttpResponseAsync(stream, 403, "Forbidden", null, "{\"ok\":false,\"message\":\"Invalid Host header.\"}", requestToken)
                        .ConfigureAwait(false);
                    return;
                }

                headers.TryGetValue("Origin", out var origin);
                if (!IsAllowedExtensionOrigin(origin))
                {
                    await WriteHttpResponseAsync(stream, 403, "Forbidden", null, "{\"ok\":false,\"message\":\"Untrusted origin.\"}", requestToken)
                        .ConfigureAwait(false);
                    return;
                }

                var corsOrigin = string.IsNullOrWhiteSpace(origin) ? null : origin.Trim();

                if (string.Equals(method, "OPTIONS", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteHttpResponseAsync(stream, 204, "No Content", corsOrigin, string.Empty, requestToken)
                        .ConfigureAwait(false);
                    return;
                }

                if (!string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase) ||
                    !(string.Equals(path, "/ipc", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(path, "/", StringComparison.OrdinalIgnoreCase)))
                {
                    await WriteHttpResponseAsync(stream, 404, "Not Found", corsOrigin, "{\"ok\":false,\"message\":\"Not found.\"}", requestToken)
                        .ConfigureAwait(false);
                    return;
                }

                var contentLength = 0;
                if (headers.TryGetValue("Content-Length", out var lenText))
                {
                    _ = int.TryParse(lenText, NumberStyles.Integer, CultureInfo.InvariantCulture, out contentLength);
                }

                if (contentLength <= 0 || contentLength > IpcMessageFraming.MaxFrameBytes)
                {
                    await WriteHttpResponseAsync(stream, 400, "Bad Request", corsOrigin, "{\"ok\":false,\"message\":\"Invalid Content-Length.\"}", requestToken)
                        .ConfigureAwait(false);
                    return;
                }

                var bodyStart = headerEndIndex + 4;
                var alreadyBuffered = Math.Max(0, totalRead - bodyStart);
                var bodyBuffer = new byte[contentLength];
                var copied = Math.Min(alreadyBuffered, contentLength);
                if (copied > 0)
                {
                    Buffer.BlockCopy(headerBytes, bodyStart, bodyBuffer, 0, copied);
                }

                if (copied < contentLength)
                {
                    await stream.ReadExactlyAsync(bodyBuffer.AsMemory(copied, contentLength - copied), requestToken)
                        .ConfigureAwait(false);
                }

                var requestJson = Encoding.UTF8.GetString(bodyBuffer);
                var responseJson = await ProcessMessageAsync(requestJson, ct).ConfigureAwait(false);
                await WriteHttpResponseAsync(stream, 200, "OK", corsOrigin, responseJson, requestToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException)
            {
                // Transient loopback client disconnect.
            }
            catch (Exception ex)
            {
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug(ex, "Loopback HTTP bridge client error.");
                }
            }
        }
    }

    private static int FindHeaderTerminator(byte[] buffer, int length)
    {
        for (var i = 0; i <= length - 4; i++)
        {
            if (buffer[i] == (byte)'\r' &&
                buffer[i + 1] == (byte)'\n' &&
                buffer[i + 2] == (byte)'\r' &&
                buffer[i + 3] == (byte)'\n')
            {
                return i;
            }
        }

        return -1;
    }

    internal static bool IsAllowedLoopbackHostHeader(string? hostHeader)
    {
        if (string.IsNullOrWhiteSpace(hostHeader))
        {
            return true;
        }

        var trimmed = hostHeader.Trim();
        if (trimmed.IndexOfAny(['\r', '\n', ' ', '\t', '/', '@']) >= 0)
        {
            return false;
        }

        var hostPart = trimmed;
        if (trimmed.StartsWith('['))
        {
            var closeBracket = trimmed.IndexOf(']');
            if (closeBracket < 0)
            {
                return false;
            }

            hostPart = trimmed[1..closeBracket];
        }
        else
        {
            var colon = trimmed.IndexOf(':');
            if (colon >= 0)
            {
                hostPart = trimmed[..colon];
            }
        }

        return string.Equals(hostPart, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(hostPart, "localhost", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(hostPart, "::1", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsAllowedExtensionOrigin(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin))
        {
            return true;
        }

        var trimmed = origin.Trim();
        if (trimmed.IndexOfAny(['\r', '\n', '\0', ' ', '\t']) >= 0)
        {
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var originUri))
        {
            return false;
        }

        var schemeAllowed =
            string.Equals(originUri.Scheme, "chrome-extension", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(originUri.Scheme, "moz-extension", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(originUri.Scheme, "edge-extension", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(originUri.Scheme, "extension", StringComparison.OrdinalIgnoreCase);

        if (!schemeAllowed || string.IsNullOrWhiteSpace(originUri.Host))
        {
            return false;
        }

        return originUri.Host.Length is >= 8 and <= 64 &&
               originUri.Host.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
    }

    private static async Task WriteHttpResponseAsync(
        Stream stream,
        int statusCode,
        string reasonPhrase,
        string? corsOrigin,
        string jsonBody,
        CancellationToken ct)
    {
        var bodyBytes = string.IsNullOrEmpty(jsonBody) ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(jsonBody);
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"HTTP/1.1 {statusCode} {reasonPhrase}\r\n");
        if (!string.IsNullOrWhiteSpace(corsOrigin))
        {
            sb.Append(CultureInfo.InvariantCulture, $"Access-Control-Allow-Origin: {corsOrigin}\r\n");
            sb.Append("Access-Control-Allow-Methods: POST, OPTIONS\r\n");
            sb.Append("Access-Control-Allow-Headers: Content-Type\r\n");
            sb.Append("Access-Control-Allow-Private-Network: true\r\n");
        }

        if (bodyBytes.Length > 0)
        {
            sb.Append("Content-Type: application/json; charset=utf-8\r\n");
        }

        sb.Append(CultureInfo.InvariantCulture, $"Content-Length: {bodyBytes.Length}\r\n");
        sb.Append("Connection: close\r\n\r\n");

        var headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
        if (bodyBytes.Length > 0)
        {
            await stream.WriteAsync(bodyBytes, ct).ConfigureAwait(false);
        }

        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private async Task AcceptLoopAsync(NamedPipeServerStream? initialPipe, CancellationToken ct)
    {
        var nextPipe = initialPipe;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = nextPipe ?? CreateSecuredPipeServer();
                nextPipe = null;
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                var connectedPipe = server;
                server = null;
                _ = Task.Run(() => HandleClientAsync(connectedPipe, ct), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                if (server is not null)
                {
                    await server.DisposeAsync().ConfigureAwait(false);
                }

                break;
            }
            catch (Exception ex)
            {
                if (server is not null)
                {
                    await server.DisposeAsync().ConfigureAwait(false);
                }

                if (_logger.IsEnabled(LogLevel.Warning))
                {
                    _logger.LogWarning(ex, "NamedPipe accept loop transient failure.");
                }

                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using (pipe)
        {
            try
            {
                var requestJson = await IpcMessageFraming.ReadFrameAsync(pipe, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(requestJson))
                {
                    return;
                }

                var responseJson = await ProcessMessageAsync(requestJson, ct).ConfigureAwait(false);
                await IpcMessageFraming.WriteFrameAsync(pipe, responseJson, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Clean shutdown.
            }
            catch (Exception ex)
            {
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug(ex, "NamedPipe client handling error.");
                }
            }
        }
    }

    internal async Task<string> ProcessMessageAsync(string requestJson, CancellationToken ct)
    {
        IpcEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<IpcEnvelope>(requestJson);
        }
        catch (JsonException ex)
        {
            return JsonSerializer.Serialize(new IpcAckPayload("error", null, false, Message: ex.Message));
        }

        if (envelope is null || string.IsNullOrWhiteSpace(envelope.Type))
        {
            return JsonSerializer.Serialize(new IpcAckPayload("error", envelope?.RequestId, false, Message: "Missing message type."));
        }

        switch (envelope.Type)
        {
            case "ping":
                var appVer = typeof(NamedPipeIpcServer).Assembly.GetName().Version;
                var verString = appVer is null ? "0.0.2" : $"{appVer.Major}.{appVer.Minor}.{Math.Max(0, appVer.Build)}";
                var extVerString = ReadStagedExtensionVersion(verString);
                return JsonSerializer.Serialize(new
                {
                    type = "pong",
                    requestId = envelope.RequestId,
                    version = verString,
                    extensionVersion = extVerString
                });

            case "get_config":
                var minSizeBytes = Math.Clamp(_settings.ExtensionInterceptMinSizeMb, 0, 1024) * 1_048_576L;
                var monitoredExtensions = ExtensionFilterRules.ParseExtensions(
                    _settings.ExtensionMonitoredExtensions,
                    DefaultMonitoredExtensions);
                var ignoredDomains = ExtensionFilterRules.ParseDomains(_settings.ExtensionIgnoredDomains);

                return JsonSerializer.Serialize(new BrowserConfigSyncPayload(
                    Type: "config_sync",
                    RequestId: envelope.RequestId,
                    InterceptEnabled: true,
                    MinFileSizeBytes: minSizeBytes,
                    MonitoredExtensions: monitoredExtensions,
                    IgnoredDomains: ignoredDomains));

            case "download_media":
            case "add_download":
                if (string.IsNullOrWhiteSpace(envelope.Url) || !Uri.TryCreate(envelope.Url, UriKind.Absolute, out var uri))
                {
                    return JsonSerializer.Serialize(new IpcAckPayload("error", envelope.RequestId, false, Message: "Invalid download URL."));
                }

                if (!IsAllowedDownloadScheme(uri.Scheme))
                {
                    return JsonSerializer.Serialize(new IpcAckPayload("error", envelope.RequestId, false, Message: "Unsupported URL scheme."));
                }

                var safeReferer = SanitizeHeaderValue(envelope.Referer);
                var safeUserAgent = SanitizeHeaderValue(envelope.UserAgent);
                var safeCookies = SanitizeHeaderValue(envelope.Cookies);

                if ((string.Equals(envelope.Type, "download_media", StringComparison.OrdinalIgnoreCase) ||
                     IsMediaPlatformOrStreamUrl(uri, envelope.StreamType, envelope.MimeType)) &&
                    MediaDownloadRequested is not null)
                {
                    MediaDownloadRequested.Invoke(
                        this,
                        new BrowserMediaDownloadRequestedEventArgs(
                            url: uri.AbsoluteUri,
                            title: envelope.PageTitle ?? envelope.Filename,
                            cookies: safeCookies,
                            referer: safeReferer,
                            userAgent: safeUserAgent,
                            streamType: envelope.StreamType,
                            formatPreset: envelope.FormatPreset));

                    return JsonSerializer.Serialize(new IpcAckPayload(
                        "ack",
                        envelope.RequestId,
                        true,
                        Message: "Opening Media Downloader (yt-dlp)."));
                }

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (envelope.Headers is not null)
                {
                    foreach (var (k, v) in envelope.Headers)
                    {
                        var cleanK = SanitizeHeaderValue(k);
                        var cleanV = SanitizeHeaderValue(v);
                        if (!string.IsNullOrWhiteSpace(cleanK) && cleanV is not null)
                        {
                            headers[cleanK] = cleanV;
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(safeUserAgent))
                {
                    headers["User-Agent"] = safeUserAgent;
                }

                if (!string.IsNullOrWhiteSpace(safeReferer))
                {
                    headers["Referer"] = safeReferer;
                }

                var browserProvidedName = !string.IsNullOrWhiteSpace(envelope.Filename)
                    ? SanitizeLeafFilename(envelope.Filename)
                    : null;
                var hasAuthoritativeFilename = !string.IsNullOrWhiteSpace(browserProvidedName) &&
                    !JustDownIt.Core.Protocols.HttpProtocolHandler.IsGenericOrExtensionlessName(browserProvidedName);

                var rawName = !string.IsNullOrWhiteSpace(browserProvidedName)
                    ? browserProvidedName
                    : Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
                var fileName = string.IsNullOrWhiteSpace(rawName)
                    ? "download.bin"
                    : rawName;
                fileName = JustDownIt.Core.Protocols.HttpProtocolHandler.EnsureExtensionFromMimeType(fileName, envelope.MimeType);

                var cat = await _categorizer.ResolveAsync(fileName, uri, _settings.DefaultDownloadDirectory, ct)
                    .ConfigureAwait(false);

                if (_settings.PromptOnBrowserDownload && DownloadIntercepted is not null)
                {
                    DownloadIntercepted.Invoke(
                        this,
                        new BrowserDownloadInterceptedEventArgs(
                            url: uri.AbsoluteUri,
                            filename: fileName,
                            saveDirectory: cat.TargetDirectory,
                            category: cat.CategoryName,
                            reportedFileSize: envelope.FileSize ?? -1,
                            headers: headers.Count > 0 ? headers : null,
                            cookies: envelope.Cookies,
                            mimeType: envelope.MimeType,
                            hasAuthoritativeFilename: hasAuthoritativeFilename));

                    return JsonSerializer.Serialize(new IpcAckPayload(
                        "ack",
                        envelope.RequestId,
                        true,
                        Message: "Prompting user confirmation."));
                }

                var item = await _engine.EnqueueAsync(new DownloadRequest
                {
                    Url = uri.AbsoluteUri,
                    SaveDirectory = cat.TargetDirectory,
                    Filename = fileName,
                    Category = cat.CategoryName,
                    MaxConnections = _settings.DefaultMaxConnections,
                    Headers = headers.Count > 0 ? headers : null,
                    Cookies = envelope.Cookies,
                    AutoStart = true
                }, ct).ConfigureAwait(false);

                return JsonSerializer.Serialize(new IpcAckPayload("ack", envelope.RequestId, true, DownloadId: item.Id));

            case "sniffed_media":
                if (string.IsNullOrWhiteSpace(envelope.StreamUrl))
                {
                    return JsonSerializer.Serialize(new IpcAckPayload("error", envelope.RequestId, false, Message: "Missing streamUrl."));
                }

                MediaSniffed?.Invoke(this, new SniffedMediaIpcPayload(
                    envelope.PageUrl ?? string.Empty,
                    envelope.PageTitle ?? string.Empty,
                    envelope.StreamUrl,
                    envelope.StreamType ?? "stream",
                    envelope.Headers));

                return JsonSerializer.Serialize(new IpcAckPayload("ack", envelope.RequestId, true));

            default:
                return JsonSerializer.Serialize(new IpcAckPayload("error", envelope.RequestId, false, Message: $"Unknown type '{envelope.Type}'."));
        }
    }

    internal static bool IsMediaPlatformOrStreamUrl(Uri uri, string? streamType, string? mimeType)
    {
        if (!string.IsNullOrWhiteSpace(streamType) &&
            (string.Equals(streamType, "youtube", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(streamType, "hls", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(streamType, "dash", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(streamType, "media", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var path = uri.AbsolutePath;
        if (path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(mimeType) &&
            (mimeType.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) ||
             mimeType.Contains("dash+xml", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var host = uri.Host.ToLowerInvariant();
        var full = uri.AbsoluteUri;
        var pathLower = uri.AbsolutePath.ToLowerInvariant();
        var isDirectCdnVideo = full.Contains("/video/tos/", StringComparison.OrdinalIgnoreCase) ||
                               full.Contains("mime_type=video_mp4", StringComparison.OrdinalIgnoreCase) ||
                               host.EndsWith(".fbcdn.net", StringComparison.Ordinal) ||
                               host.EndsWith(".cdninstagram.com", StringComparison.Ordinal);

        var isDirectAudioFile = pathLower.EndsWith(".mp3", StringComparison.Ordinal) ||
                                pathLower.EndsWith(".m4a", StringComparison.Ordinal) ||
                                pathLower.EndsWith(".flac", StringComparison.Ordinal) ||
                                pathLower.EndsWith(".ogg", StringComparison.Ordinal) ||
                                pathLower.EndsWith(".oga", StringComparison.Ordinal) ||
                                pathLower.EndsWith(".opus", StringComparison.Ordinal) ||
                                pathLower.EndsWith(".wav", StringComparison.Ordinal) ||
                                pathLower.EndsWith(".aac", StringComparison.Ordinal) ||
                                pathLower.EndsWith(".weba", StringComparison.Ordinal) ||
                                (!string.IsNullOrWhiteSpace(mimeType) &&
                                 mimeType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) &&
                                 !mimeType.Contains("mpegurl", StringComparison.OrdinalIgnoreCase));

        if (isDirectCdnVideo || isDirectAudioFile)
        {
            return false;
        }

        return host.Contains("youtube.com", StringComparison.Ordinal) ||
               host == "youtu.be" ||
               host.EndsWith(".youtu.be", StringComparison.Ordinal) ||
               host.Contains("tiktok.com", StringComparison.Ordinal) ||
               host.Contains("vimeo.com", StringComparison.Ordinal) ||
               host.Contains("bilibili.com", StringComparison.Ordinal) ||
               host.Contains("bilibili.tv", StringComparison.Ordinal) ||
               host == "b23.tv" ||
               host.Contains("iqiyi.com", StringComparison.Ordinal) ||
               host == "iq.com" ||
               host.EndsWith(".iq.com", StringComparison.Ordinal) ||
               host.Contains("youku.com", StringComparison.Ordinal) ||
               host == "v.qq.com" ||
               host.EndsWith(".v.qq.com", StringComparison.Ordinal) ||
               host.Contains("wetv.vip", StringComparison.Ordinal) ||
               host.Contains("mgtv.com", StringComparison.Ordinal) ||
               host.Contains("acfun.cn", StringComparison.Ordinal) ||
               host.Contains("sohu.com", StringComparison.Ordinal) ||
               host.Contains("viki.com", StringComparison.Ordinal) ||
               host.Contains("nicovideo.jp", StringComparison.Ordinal) ||
               host.Contains("xiaohongshu.com", StringComparison.Ordinal) ||
               host.Contains("dailymotion.com", StringComparison.Ordinal) ||
               host.Contains("soundcloud.com", StringComparison.Ordinal) ||
               host.Contains("zingmp3.vn", StringComparison.Ordinal) ||
               host.Contains("nhaccuatui.com", StringComparison.Ordinal) ||
               host.Contains("bandcamp.com", StringComparison.Ordinal) ||
               host.Contains("mixcloud.com", StringComparison.Ordinal) ||
               host.Contains("audiomack.com", StringComparison.Ordinal) ||
               host.Contains("chiasenhac.vn", StringComparison.Ordinal) ||
               host == "music.163.com" ||
               host == "y.qq.com" ||
               host == "podcasts.apple.com" ||
               host.Contains("rumble.com", StringComparison.Ordinal) ||
               host.Contains("odysee.com", StringComparison.Ordinal) ||
               host.Contains("streamable.com", StringComparison.Ordinal) ||
               host.Contains("douyin.com", StringComparison.Ordinal) ||
               host == "fb.watch" ||
               (host.Contains("facebook.com", StringComparison.Ordinal) &&
                (full.Contains("/videos/", StringComparison.OrdinalIgnoreCase) ||
                 full.Contains("/reel/", StringComparison.OrdinalIgnoreCase) ||
                 full.Contains("/watch", StringComparison.OrdinalIgnoreCase))) ||
               (host.Contains("instagram.com", StringComparison.Ordinal) &&
                (full.Contains("/reel/", StringComparison.OrdinalIgnoreCase) ||
                 full.Contains("/p/", StringComparison.OrdinalIgnoreCase) ||
                 full.Contains("/tv/", StringComparison.OrdinalIgnoreCase))) ||
               ((host == "x.com" || host.EndsWith(".x.com", StringComparison.Ordinal) ||
                 host == "twitter.com" || host.EndsWith(".twitter.com", StringComparison.Ordinal)) &&
                full.Contains("/status/", StringComparison.OrdinalIgnoreCase)) ||
               (host.Contains("reddit.com", StringComparison.Ordinal) &&
                full.Contains("/comments/", StringComparison.OrdinalIgnoreCase)) ||
               (host.Contains("twitch.tv", StringComparison.Ordinal) &&
                full.Contains("/videos/", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsAllowedDownloadScheme(string? scheme) =>
        string.Equals(scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(scheme, Uri.UriSchemeFtp, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(scheme, "ftps", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(scheme, "sftp", StringComparison.OrdinalIgnoreCase);

    private static string? SanitizeHeaderValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var cleaned = value.Replace("\r", string.Empty, StringComparison.Ordinal)
                           .Replace("\n", string.Empty, StringComparison.Ordinal)
                           .Replace("\0", string.Empty, StringComparison.Ordinal)
                           .Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned;
    }

    private static string? SanitizeLeafFilename(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var leaf = Path.GetFileName(raw.Replace('/', '\\').Trim());
        if (string.IsNullOrWhiteSpace(leaf) || leaf is "." or "..")
        {
            return null;
        }

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(leaf.Where(c => !invalid.Contains(c) && !char.IsControl(c)).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or ".." ? null : cleaned;
    }

    private static string ReadStagedExtensionVersion(string fallback)
    {
        try
        {
            var manifestPath = Path.Combine(AppContext.BaseDirectory, "extension", "manifest.json");
            if (!File.Exists(manifestPath))
            {
                return fallback;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (doc.RootElement.TryGetProperty("version", out var verProp))
            {
                var ver = verProp.GetString();
                if (!string.IsNullOrWhiteSpace(ver))
                {
                    return ver.Trim();
                }
            }
        }
        catch
        {
            // Fallback to assembly version if manifest cannot be read.
        }

        return fallback;
    }

    private NamedPipeServerStream CreateSecuredPipeServer()
    {
        if (OperatingSystem.IsWindows())
        {
            var identity = WindowsIdentity.GetCurrent().User;
            if (identity is not null)
            {
                var security = new PipeSecurity();
                security.AddAccessRule(new PipeAccessRule(
                    identity,
                    PipeAccessRights.FullControl,
                    AccessControlType.Allow));

                return NamedPipeServerStreamAcl.Create(
                    _pipeName,
                    PipeDirection.InOut,
                    maxNumberOfServerInstances: 4,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: 65_536,
                    outBufferSize: 65_536,
                    security);
            }
        }

        return new NamedPipeServerStream(
            _pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 4,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);
    }

    public ValueTask DisposeAsync() => new(StopAsync());
}
