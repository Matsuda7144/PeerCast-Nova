using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using PeerCast.Nova.Core.Recording;

namespace PeerCast.Nova.App;

/// <summary>
/// 録画中の .partial / 確定済み FLV ファイルをループバック HTTP 経由で追っかけ再生向けに配信する軽量プロキシホスト。
/// </summary>
internal sealed class RecordingTimeshiftHttpHost : IAsyncDisposable
{
    private const int MaximumConcurrentClients = 16;
    private const int MaximumRequestHeaderBytes = 8 * 1024;
    private const int StreamBufferSize = 64 * 1024;
    private const string TimeshiftPathPrefix = "/timeshift/";
    private static readonly TimeSpan DefaultHeaderReadTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan InitialDataTimeout = TimeSpan.FromSeconds(15);

    private readonly object _gate = new();
    private readonly TcpListener _listener;
    private readonly TimeSpan _headerReadTimeout;
    private readonly ConcurrentDictionary<Guid, RecordingLiveFileHandle> _sessions = new();
    private readonly ConcurrentDictionary<long, Task> _clients = new();
    private readonly SemaphoreSlim _clientSlots = new(MaximumConcurrentClients, MaximumConcurrentClients);
    private readonly CancellationTokenSource _stopSource = new();
    private Task? _acceptTask;
    private Task? _disposeTask;
    private long _nextClientId;
    private int _port;
    private bool _started;
    private bool _disposed;

    public RecordingTimeshiftHttpHost(int port = 0)
        : this(port, DefaultHeaderReadTimeout)
    {
    }

    internal RecordingTimeshiftHttpHost(int port, TimeSpan headerReadTimeout)
    {
        if (port < 0 || port > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(headerReadTimeout, TimeSpan.Zero);

        _listener = new TcpListener(IPAddress.Loopback, port);
        _headerReadTimeout = headerReadTimeout;
    }

    public int Port
    {
        get
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (!_started)
                {
                    throw new InvalidOperationException("追っかけ再生 HTTP ホストはまだ開始されていません。");
                }

                return _port;
            }
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started)
            {
                return;
            }

            _listener.Start();
            _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _started = true;
            _acceptTask = AcceptLoopAsync(_stopSource.Token);
        }
    }

    public string RegisterSession(RecordingLiveFileHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_started)
            {
                throw new InvalidOperationException("セッション登録前に追っかけ再生 HTTP ホストを開始してください。");
            }
        }

        _sessions[handle.SessionId.Value] = handle;
        return BuildBaseUrl(handle.SessionId);
    }

    public void UnregisterSession(RecordingSessionId sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        _ = _sessions.TryRemove(sessionId.Value, out _);
    }

    public string BuildBaseUrl(RecordingSessionId sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        return string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{Port}{TimeshiftPathPrefix}{sessionId.Value:N}");
    }

    public string BuildSeekUrl(RecordingSessionId sessionId, uint startMilliseconds)
    {
        var baseUrl = BuildBaseUrl(sessionId);
        return startMilliseconds == 0
            ? baseUrl
            : string.Create(CultureInfo.InvariantCulture, $"{baseUrl}?startMs={startMilliseconds}");
    }

    public string BuildLiveUrl(RecordingSessionId sessionId) =>
        $"{BuildBaseUrl(sessionId)}?live=1";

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

    private async Task DisposeCoreAsync()
    {
        try
        {
            await _stopSource.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            _listener.Stop();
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

        _sessions.Clear();
        _clientSlots.Dispose();
        _stopSource.Dispose();
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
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
                await using var networkStream = client.GetStream();

                if (!_clientSlots.Wait(0, CancellationToken.None))
                {
                    await WriteErrorResponseAsync(networkStream, 503, "Service Unavailable", cancellationToken)
                        .ConfigureAwait(false);
                    return;
                }

                slotAcquired = true;
                await HandleClientAsync(networkStream, cancellationToken).ConfigureAwait(false);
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
        catch (Exception)
        {
        }
        finally
        {
            if (slotAcquired)
            {
                _ = _clientSlots.Release();
            }

            _ = _clients.TryRemove(clientId, out _);
        }
    }

    private async Task HandleClientAsync(
        NetworkStream stream,
        CancellationToken cancellationToken)
    {
        using var headerTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        headerTimeoutCts.CancelAfter(_headerReadTimeout);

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
            await WriteErrorResponseAsync(stream, 400, "Bad Request", cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!IsAllowedRequestHeaders(request.Value.Headers, _port))
        {
            await WriteErrorResponseAsync(stream, 403, "Forbidden", cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!string.Equals(request.Value.Method, "GET", StringComparison.Ordinal))
        {
            await WriteErrorResponseAsync(stream, 405, "Method Not Allowed", cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!TryParseTarget(request.Value.Target, out var sessionId, out var mode, out var startMs))
        {
            await WriteErrorResponseAsync(stream, mode == RequestParseErrorKind.BadRequest ? 400 : 404,
                mode == RequestParseErrorKind.BadRequest ? "Bad Request" : "Not Found", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (!_sessions.TryGetValue(sessionId, out var liveHandle))
        {
            await WriteErrorResponseAsync(stream, 404, "Not Found", cancellationToken).ConfigureAwait(false);
            return;
        }

        var snapshot = await WaitForInitialDataAsync(liveHandle, cancellationToken).ConfigureAwait(false);
        if (snapshot is null ||
            string.IsNullOrWhiteSpace(snapshot.Value.CurrentPath) ||
            snapshot.Value.BytesWritten <= 0)
        {
            await WriteErrorResponseAsync(stream, 503, "Source Not Ready", cancellationToken).ConfigureAwait(false);
            return;
        }

        byte[]? bootstrapBytes = null;
        long startOffset = 0;

        if (mode == RequestParseErrorKind.Live)
        {
            if (liveHandle.TryGetLatestKeyframe(out var latestKeyframe) &&
                liveHandle.TryBuildSeekBootstrapBytes() is { } bootstrap)
            {
                bootstrapBytes = bootstrap;
                startOffset = latestKeyframe.ByteOffset;
            }
        }
        else if (mode == RequestParseErrorKind.Seek && startMs > 0)
        {
            if (liveHandle.TryFindKeyframeAtOrBefore(startMs, out var targetKeyframe) &&
                liveHandle.TryBuildSeekBootstrapBytes() is { } bootstrap)
            {
                bootstrapBytes = bootstrap;
                startOffset = targetKeyframe.ByteOffset;
            }
        }

        var headerBytes = Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\n" +
            "Server: PeerCastNova\r\n" +
            "Content-Type: video/x-flv\r\n" +
            "Cache-Control: no-store\r\n" +
            "Connection: close\r\n\r\n");

        await stream.WriteAsync(headerBytes, cancellationToken).ConfigureAwait(false);
        if (bootstrapBytes is { Length: > 0 })
        {
            await stream.WriteAsync(bootstrapBytes, cancellationToken).ConfigureAwait(false);
        }

        await using var fileStream = OpenLiveFileWithRetry(liveHandle, startOffset);
        if (fileStream is null)
        {
            return;
        }

        await StreamGrowingFileAsync(stream, fileStream, liveHandle, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<RecordingLiveFileSnapshot?> WaitForInitialDataAsync(
        RecordingLiveFileHandle liveHandle,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(InitialDataTimeout);

        try
        {
            while (true)
            {
                var snapshot = liveHandle.GetSnapshot();
                if (snapshot.BytesWritten > 0 && !string.IsNullOrWhiteSpace(snapshot.CurrentPath))
                {
                    return snapshot;
                }

                if (snapshot.IsClosed)
                {
                    return null;
                }

                snapshot = await liveHandle.WaitForUpdateAsync(snapshot.BytesWritten, timeoutCts.Token)
                    .ConfigureAwait(false);
                if (snapshot.BytesWritten > 0 && !string.IsNullOrWhiteSpace(snapshot.CurrentPath))
                {
                    return snapshot;
                }

                if (snapshot.IsClosed)
                {
                    return null;
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private static FileStream? OpenLiveFileWithRetry(
        RecordingLiveFileHandle liveHandle,
        long startOffset)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var snapshot = liveHandle.GetSnapshot();
            var candidates = new[] { snapshot.CurrentPath, snapshot.FinalPath };
            foreach (var candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    continue;
                }

                try
                {
                    var stream = new FileStream(
                        candidate,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete,
                        StreamBufferSize,
                        FileOptions.Asynchronous | FileOptions.SequentialScan);
                    if (startOffset > 0 && startOffset <= stream.Length)
                    {
                        stream.Position = startOffset;
                    }
                    else if (startOffset > stream.Length)
                    {
                        stream.Position = stream.Length;
                    }

                    return stream;
                }
                catch (FileNotFoundException)
                {
                    // リネーム直後の場合は次の候補または最新スナップショットで再試行する。
                }
                catch (DirectoryNotFoundException)
                {
                }
                catch (IOException) when (attempt < 4)
                {
                }
            }

            Thread.Sleep(20);
        }

        return null;
    }

    private static async Task StreamGrowingFileAsync(
        NetworkStream networkStream,
        FileStream fileStream,
        RecordingLiveFileHandle liveHandle,
        CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(StreamBufferSize);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var snapshot = liveHandle.GetSnapshot();
                var available = snapshot.BytesWritten - fileStream.Position;

                if (available > 0)
                {
                    var toRead = (int)Math.Min(buffer.Length, available);
                    var read = await fileStream.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken)
                        .ConfigureAwait(false);
                    if (read > 0)
                    {
                        await networkStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken)
                            .ConfigureAwait(false);
                        continue;
                    }
                }

                if (snapshot.IsClosed)
                {
                    // 終了時リネーム後の残余バイトがないか最後まで読み切る。
                    while (true)
                    {
                        var tailRead = await fileStream.ReadAsync(buffer.AsMemory(), cancellationToken)
                            .ConfigureAwait(false);
                        if (tailRead <= 0)
                        {
                            break;
                        }

                        await networkStream.WriteAsync(buffer.AsMemory(0, tailRead), cancellationToken)
                            .ConfigureAwait(false);
                    }

                    await networkStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                    return;
                }

                _ = await liveHandle.WaitForUpdateAsync(fileStream.Position, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task<(string Method, string Target, Dictionary<string, string> Headers)?> ReadRequestAsync(
        NetworkStream stream,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[MaximumRequestHeaderBytes];
        var totalRead = 0;

        while (totalRead < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(totalRead), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            totalRead += read;
            var span = buffer.AsSpan(0, totalRead);
            var headerEnd = span.IndexOf("\r\n\r\n"u8);
            if (headerEnd >= 0)
            {
                var headerText = Encoding.ASCII.GetString(span[..headerEnd]);
                var lines = headerText.Split("\r\n", StringSplitOptions.None);
                if (lines.Length == 0)
                {
                    return null;
                }

                var parts = lines[0].Split(' ');
                if (parts.Length != 3 ||
                    string.IsNullOrWhiteSpace(parts[0]) ||
                    string.IsNullOrWhiteSpace(parts[1]) ||
                    !parts[2].StartsWith("HTTP/", StringComparison.Ordinal))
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
        int listeningPort) =>
        PublishingOverlayHttpServer.IsAllowedRequestHeaders(headers, listeningPort);

    private static bool TryParseTarget(
        string target,
        out Guid sessionId,
        out RequestParseErrorKind mode,
        out uint startMs)
    {
        sessionId = Guid.Empty;
        mode = RequestParseErrorKind.NotFound;
        startMs = 0;

        if (string.IsNullOrWhiteSpace(target) || !target.StartsWith(TimeshiftPathPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var queryIndex = target.IndexOf('?');
        var path = queryIndex >= 0 ? target[..queryIndex] : target;
        var query = queryIndex >= 0 ? target[(queryIndex + 1)..] : string.Empty;

        var idPart = path.AsSpan(TimeshiftPathPrefix.Length);
        if (idPart.Length != 32 || !Guid.TryParseExact(idPart, "N", out sessionId) || sessionId == Guid.Empty)
        {
            return false;
        }

        if (queryIndex < 0)
        {
            mode = RequestParseErrorKind.FromStart;
            return true;
        }

        if (string.Equals(query, "live=1", StringComparison.Ordinal))
        {
            mode = RequestParseErrorKind.Live;
            return true;
        }

        if (query.StartsWith("startMs=", StringComparison.Ordinal) &&
            uint.TryParse(query.AsSpan("startMs=".Length), NumberStyles.None, CultureInfo.InvariantCulture, out startMs))
        {
            mode = RequestParseErrorKind.Seek;
            return true;
        }

        mode = RequestParseErrorKind.BadRequest;
        return false;
    }

    private static async Task WriteErrorResponseAsync(
        NetworkStream stream,
        int statusCode,
        string reasonPhrase,
        CancellationToken cancellationToken)
    {
        var response = string.Create(
            CultureInfo.InvariantCulture,
            $"HTTP/1.1 {statusCode} {reasonPhrase}\r\nServer: PeerCastNova\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        var bytes = Encoding.ASCII.GetBytes(response);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
    }

    private enum RequestParseErrorKind
    {
        NotFound,
        BadRequest,
        FromStart,
        Seek,
        Live,
    }
}
