using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PeerCast.Nova.App;

/// <summary>
/// OBS ブラウザソース向けにループバック（127.0.0.1）専用の HTML / JSON / SSE 配信を行う軽量 HTTP サーバー。
/// </summary>
internal sealed class PublishingOverlayHttpServer : IAsyncDisposable
{
    private const int MaximumConcurrentClients = 32;
    private const int MaximumRequestHeaderBytes = 8 * 1024;
    private static readonly TimeSpan HeaderReadTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SsePollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SseKeepAliveInterval = TimeSpan.FromSeconds(15);

    private readonly object _gate = new();
    private readonly object _sseGate = new();
    private readonly Func<PublishingOverlaySnapshot> _snapshotProvider;
    private readonly int _requestedPort;
    private readonly bool _allowDynamicFallback;
    private readonly ConcurrentDictionary<long, Task> _clients = new();
    private readonly SemaphoreSlim _clientSlots = new(MaximumConcurrentClients, MaximumConcurrentClients);
    private readonly CancellationTokenSource _stopSource = new();
    private TcpListener? _listener;
    private TaskCompletionSource<bool> _sseSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _acceptTask;
    private Task? _disposeTask;
    private long _nextClientId;
    private int _port;
    private bool _started;
    private bool _disposed;

    internal PublishingOverlayHttpServer(
        Func<PublishingOverlaySnapshot> snapshotProvider,
        int port = PublishingOverlayPreferences.DefaultPort,
        bool allowDynamicFallback = true)
    {
        _snapshotProvider = snapshotProvider ?? throw new ArgumentNullException(nameof(snapshotProvider));
        if (port < 0 || port > PublishingOverlayPreferences.MaxPort)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        _requestedPort = port;
        _allowDynamicFallback = allowDynamicFallback;
    }

    internal int Port
    {
        get
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (!_started)
                {
                    throw new InvalidOperationException("オーバーレイ HTTP サーバーはまだ開始されていません。");
                }

                return _port;
            }
        }
    }

    internal void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started)
            {
                return;
            }

            var listener = new TcpListener(IPAddress.Loopback, _requestedPort);
            try
            {
                listener.Start();
            }
            catch (SocketException) when (_requestedPort > 0 && _allowDynamicFallback)
            {
                listener.Dispose();
                listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
            }

            _listener = listener;
            _port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _started = true;
            _acceptTask = AcceptLoopAsync(listener, _stopSource.Token);
        }
    }

    internal void NotifyStateChanged()
    {
        TaskCompletionSource<bool> current;
        lock (_sseGate)
        {
            current = _sseSignal;
            _sseSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        _ = current.TrySetResult(true);
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposeTask is not null)
            {
                return new ValueTask(_disposeTask);
            }

            _disposed = true;
            _disposeTask = DisposeCoreAsync();
            return new ValueTask(_disposeTask);
        }
    }

    private Task<bool> WaitForStateChangeAsync(CancellationToken cancellationToken)
    {
        TaskCompletionSource<bool> current;
        lock (_sseGate)
        {
            current = _sseSignal;
        }

        return current.Task.WaitAsync(SsePollInterval, cancellationToken);
    }

    private async Task DisposeCoreAsync()
    {
        try
        {
            await _stopSource.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
        }

        NotifyStateChanged();

        try
        {
            _listener?.Stop();
        }
        catch (SocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }

        if (_acceptTask is not null)
        {
            try
            {
                await _acceptTask.ConfigureAwait(false);
            }
            catch
            {
            }
        }

        var activeClients = _clients.Values.ToArray();
        if (activeClients.Length > 0)
        {
            try
            {
                await Task.WhenAll(activeClients).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        _clientSlots.Dispose();
        _stopSource.Dispose();
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                continue;
            }

            var clientId = Interlocked.Increment(ref _nextClientId);
            var task = Task.Run(
                () => HandleClientLifecycleAsync(clientId, client, cancellationToken),
                CancellationToken.None);
            _clients[clientId] = task;
        }
    }

    private async Task HandleClientLifecycleAsync(
        long clientId,
        TcpClient client,
        CancellationToken cancellationToken)
    {
        var slotAcquired = false;
        try
        {
            using (client)
            {
                client.NoDelay = true;
                await using var stream = client.GetStream();

                if (!_clientSlots.Wait(0, CancellationToken.None))
                {
                    await WriteTextResponseAsync(
                            stream,
                            503,
                            "Service Unavailable",
                            "text/plain; charset=utf-8",
                            "Too many overlay clients.",
                            includeBody: true,
                            cancellationToken)
                        .ConfigureAwait(false);
                    return;
                }

                slotAcquired = true;
                await HandleClientAsync(stream, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (IOException)
        {
        }
        catch (SocketException)
        {
        }
        finally
        {
            _ = _clients.TryRemove(clientId, out _);
            if (slotAcquired)
            {
                _clientSlots.Release();
            }
        }
    }

    private async Task HandleClientAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        using var headerTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        headerTimeoutCts.CancelAfter(HeaderReadTimeout);

        (string Method, string Target, Dictionary<string, string> Headers)? request;
        try
        {
            request = await ReadRequestAsync(stream, headerTimeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (request is null)
        {
            await WriteTextResponseAsync(
                    stream,
                    400,
                    "Bad Request",
                    "text/plain; charset=utf-8",
                    "Bad Request",
                    includeBody: true,
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (!IsAllowedRequestHeaders(request.Value.Headers, _port))
        {
            await WriteTextResponseAsync(
                    stream,
                    403,
                    "Forbidden",
                    "text/plain; charset=utf-8",
                    "Forbidden",
                    includeBody: true,
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var method = request.Value.Method.ToUpperInvariant();
        var isHead = method == "HEAD";
        if (method != "GET" && !isHead)
        {
            await WriteTextResponseAsync(
                    stream,
                    405,
                    "Method Not Allowed",
                    "text/plain; charset=utf-8",
                    "Method Not Allowed",
                    includeBody: true,
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var rawTarget = request.Value.Target;
        var queryIndex = rawTarget.IndexOf('?');
        var path = queryIndex >= 0 ? rawTarget[..queryIndex] : rawTarget;

        switch (path)
        {
            case "/":
            case "/overlay":
            case "/overlay/combined":
                await WriteHtmlResponseAsync(
                        stream,
                        PublishingOverlayHtmlTemplates.RenderPage(PublishingOverlayKind.Combined),
                        !isHead,
                        cancellationToken)
                    .ConfigureAwait(false);
                break;

            case "/overlay/status":
                await WriteHtmlResponseAsync(
                        stream,
                        PublishingOverlayHtmlTemplates.RenderPage(PublishingOverlayKind.Status),
                        !isHead,
                        cancellationToken)
                    .ConfigureAwait(false);
                break;

            case "/overlay/comments":
                await WriteHtmlResponseAsync(
                        stream,
                        PublishingOverlayHtmlTemplates.RenderPage(PublishingOverlayKind.Comments),
                        !isHead,
                        cancellationToken)
                    .ConfigureAwait(false);
                break;

            case "/api/overlay/snapshot":
                var json = PublishingOverlaySnapshotSerializer.SerializeJson(_snapshotProvider());
                await WriteTextResponseAsync(
                        stream,
                        200,
                        "OK",
                        "application/json; charset=utf-8",
                        json,
                        !isHead,
                        cancellationToken)
                    .ConfigureAwait(false);
                break;

            case "/api/overlay/events":
                await HandleSseStreamAsync(stream, isHead, cancellationToken).ConfigureAwait(false);
                break;

            default:
                await WriteTextResponseAsync(
                        stream,
                        404,
                        "Not Found",
                        "text/plain; charset=utf-8",
                        "Not Found",
                        !isHead,
                        cancellationToken)
                    .ConfigureAwait(false);
                break;
        }
    }

    private async Task HandleSseStreamAsync(NetworkStream stream, bool isHead, CancellationToken cancellationToken)
    {
        var headers = Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\n" +
            "Content-Type: text/event-stream; charset=utf-8\r\n" +
            "Cache-Control: no-store\r\n" +
            "Connection: keep-alive\r\n" +
            "X-Content-Type-Options: nosniff\r\n" +
            "Referrer-Policy: no-referrer\r\n" +
            "\r\n");
        await stream.WriteAsync(headers, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);

        if (isHead)
        {
            return;
        }

        var initial = _snapshotProvider();
        var lastComparable = PublishingOverlaySnapshotSerializer.SerializeComparableJson(initial);
        var initialPayload = FormatSseSnapshotEvent(PublishingOverlaySnapshotSerializer.SerializeJson(initial));
        await stream.WriteAsync(initialPayload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);

        var lastSentUtc = DateTimeOffset.UtcNow;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await WaitForStateChangeAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }

            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            var current = _snapshotProvider();
            var comparable = PublishingOverlaySnapshotSerializer.SerializeComparableJson(current);
            if (!string.Equals(comparable, lastComparable, StringComparison.Ordinal))
            {
                lastComparable = comparable;
                var payload = FormatSseSnapshotEvent(PublishingOverlaySnapshotSerializer.SerializeJson(current));
                await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                lastSentUtc = DateTimeOffset.UtcNow;
            }
            else if (DateTimeOffset.UtcNow - lastSentUtc >= SseKeepAliveInterval)
            {
                var keepAlive = Encoding.ASCII.GetBytes(": keepalive\n\n");
                await stream.WriteAsync(keepAlive, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                lastSentUtc = DateTimeOffset.UtcNow;
            }
        }
    }

    private static byte[] FormatSseSnapshotEvent(string json) =>
        Encoding.UTF8.GetBytes($"event: snapshot\ndata: {json}\n\n");

    private static async Task<(string Method, string Target, Dictionary<string, string> Headers)?> ReadRequestAsync(
        NetworkStream stream,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[MaximumRequestHeaderBytes];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken)
                .ConfigureAwait(false);
            if (read <= 0)
            {
                return null;
            }

            total += read;
            var span = buffer.AsSpan(0, total);
            var headerEnd = span.IndexOf("\r\n\r\n"u8);
            if (headerEnd >= 0)
            {
                var headerText = Encoding.ASCII.GetString(span[..headerEnd]);
                var lines = headerText.Split("\r\n", StringSplitOptions.None);
                if (lines.Length == 0)
                {
                    return null;
                }

                var parts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 ||
                    string.IsNullOrWhiteSpace(parts[0]) ||
                    string.IsNullOrWhiteSpace(parts[1]))
                {
                    return null;
                }

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (var i = 1; i < lines.Length; i++)
                {
                    var line = lines[i];
                    if (line.Length == 0)
                    {
                        continue;
                    }

                    var colon = line.IndexOf(':');
                    if (colon <= 0)
                    {
                        return null;
                    }

                    var name = line[..colon].Trim();
                    if (name.Length == 0)
                    {
                        return null;
                    }

                    var value = line[(colon + 1)..].Trim();
                    if (headers.ContainsKey(name))
                    {
                        if (name.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("Origin", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("Sec-Fetch-Site", StringComparison.OrdinalIgnoreCase))
                        {
                            return null;
                        }

                        continue;
                    }

                    headers[name] = value;
                }

                return (parts[0], parts[1], headers);
            }
        }

        return null;
    }

    internal static bool IsAllowedRequestHeaders(
        IReadOnlyDictionary<string, string> headers,
        int listeningPort)
    {
        ArgumentNullException.ThrowIfNull(headers);

        if (headers.ContainsKey("Origin"))
        {
            return false;
        }

        if (headers.TryGetValue("Sec-Fetch-Site", out var fetchSite))
        {
            var normalizedFetchSite = fetchSite.Trim();
            if (!normalizedFetchSite.Equals("same-origin", StringComparison.OrdinalIgnoreCase) &&
                !normalizedFetchSite.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (!headers.TryGetValue("Host", out var hostValue))
        {
            return true;
        }

        if (!TryParseHostHeader(hostValue, out var host, out var port))
        {
            return false;
        }

        var isLoopbackHost =
            string.Equals(host, "127.0.0.1", StringComparison.Ordinal) ||
            string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(host, "[::1]", StringComparison.Ordinal);
        if (!isLoopbackHost)
        {
            return false;
        }

        return !port.HasValue || port.Value == listeningPort;
    }

    private static bool TryParseHostHeader(
        string value,
        out string host,
        out int? port)
    {
        host = string.Empty;
        port = null;

        var trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        foreach (var ch in trimmed)
        {
            if (ch == ',' || char.IsWhiteSpace(ch))
            {
                return false;
            }
        }

        if (trimmed[0] == '[')
        {
            var closingBracket = trimmed.IndexOf(']');
            if (closingBracket <= 1)
            {
                return false;
            }

            host = trimmed[..(closingBracket + 1)];
            var remainder = trimmed[(closingBracket + 1)..];
            if (remainder.Length == 0)
            {
                return true;
            }

            if (remainder[0] != ':')
            {
                return false;
            }

            return TryParseHostPort(remainder[1..], out port);
        }

        var colonIndex = trimmed.IndexOf(':');
        if (colonIndex < 0)
        {
            host = trimmed;
            return true;
        }

        if (trimmed.IndexOf(':', colonIndex + 1) >= 0)
        {
            return false;
        }

        host = trimmed[..colonIndex];
        if (host.Length == 0)
        {
            return false;
        }

        return TryParseHostPort(trimmed[(colonIndex + 1)..], out port);
    }

    private static bool TryParseHostPort(string portText, out int? port)
    {
        port = null;
        if (portText.Length is < 1 or > 5)
        {
            return false;
        }

        foreach (var ch in portText)
        {
            if (!char.IsAsciiDigit(ch))
            {
                return false;
            }
        }

        if (!int.TryParse(portText, CultureInfo.InvariantCulture, out var parsed) || parsed is < 1 or > 65535)
        {
            return false;
        }

        port = parsed;
        return true;
    }

    private static Task WriteHtmlResponseAsync(
        NetworkStream stream,
        string html,
        bool includeBody,
        CancellationToken cancellationToken) =>
        WriteTextResponseAsync(
            stream,
            200,
            "OK",
            "text/html; charset=utf-8",
            html,
            includeBody,
            cancellationToken,
            extraHeaders:
                "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; img-src 'none'; object-src 'none'; base-uri 'none'\r\n");

    private static async Task WriteTextResponseAsync(
        NetworkStream stream,
        int statusCode,
        string reasonPhrase,
        string contentType,
        string bodyText,
        bool includeBody,
        CancellationToken cancellationToken,
        string extraHeaders = "")
    {
        var bodyBytes = Encoding.UTF8.GetBytes(bodyText);
        var headerText = string.Create(
            CultureInfo.InvariantCulture,
            $"HTTP/1.1 {statusCode} {reasonPhrase}\r\nContent-Type: {contentType}\r\nContent-Length: {bodyBytes.Length}\r\nCache-Control: no-store\r\nConnection: close\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n{extraHeaders}\r\n");
        var headerBytes = Encoding.ASCII.GetBytes(headerText);
        await stream.WriteAsync(headerBytes, cancellationToken).ConfigureAwait(false);
        if (includeBody && bodyBytes.Length > 0)
        {
            await stream.WriteAsync(bodyBytes, cancellationToken).ConfigureAwait(false);
        }

        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}
