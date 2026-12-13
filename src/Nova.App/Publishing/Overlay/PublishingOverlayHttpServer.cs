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

        var requestLine = await ReadRequestLineAsync(stream, headerTimeoutCts.Token).ConfigureAwait(false);
        if (requestLine is null)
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

        var parts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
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

        var method = parts[0].ToUpperInvariant();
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

        var rawTarget = parts[1];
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

    private static async Task<string?> ReadRequestLineAsync(NetworkStream stream, CancellationToken cancellationToken)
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
                var firstLineEnd = span.IndexOf("\r\n"u8);
                var lineLength = firstLineEnd >= 0 ? firstLineEnd : headerEnd;
                return Encoding.ASCII.GetString(span[..lineLength]);
            }
        }

        return null;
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
