using System.Buffers;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using PeerCast.Nova.Foundation.Logging;
using PeerCast.Nova.Network.Pcp;
using PeerCast.Nova.Protocol.Pcp;

namespace PeerCast.Nova.Network.Publishing;

public sealed record PcpExternalReachabilityProbeResult(
    bool Succeeded,
    string? ExternalAddress,
    bool? PortReachable,
    string? FailureReason);

/// <summary>
/// Tracker への PCP HELO / OLEH ハンドシェイクを使って公開 IPv4 アドレスと待受ポートの外部到達性を検証する。
/// </summary>
public static class PcpExternalReachabilityProbe
{
    public static Task<PcpExternalReachabilityProbeResult> ProbeAsync(
        string trackerEndpoint,
        int listenPort,
        Guid? sessionId = null,
        Guid? broadcastId = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default) =>
        ProbeAsync(
            trackerEndpoint,
            listenPort,
            sessionId,
            broadcastId,
            timeout,
            logger: null,
            cancellationToken);

    public static Task<PcpExternalReachabilityProbeResult> ProbeAsync(
        string trackerEndpoint,
        int listenPort,
        Guid? sessionId,
        Guid? broadcastId,
        TimeSpan? timeout,
        INovaLogger? logger,
        CancellationToken cancellationToken = default) =>
        ProbeInternalAsync(
            trackerEndpoint,
            listenPort,
            sessionId,
            broadcastId,
            new PcpAnnounceProductionConnector(),
            timeout,
            logger,
            cancellationToken);

    private static async Task<PcpExternalReachabilityProbeResult> ProbeInternalAsync(
        string trackerEndpoint,
        int listenPort,
        Guid? sessionId,
        Guid? broadcastId,
        IPcpAnnounceConnector connector,
        TimeSpan? timeout,
        INovaLogger? logger,
        CancellationToken cancellationToken)
    {
        if (!TryParseEndpoint(trackerEndpoint, out var parsed) || parsed is null)
        {
            return new(false, null, null, "Tracker Endpoint が無効です。");
        }

        if (listenPort is < 0 or > 65535)
        {
            return new(false, null, null, "ポート番号が無効です。");
        }

        var sid = sessionId is { } s && s != Guid.Empty ? s : Guid.NewGuid();
        var bcid = PcpAnnounceOwner.NormalizeOrCreateBroadcastId(broadcastId);
        return await ProbeCoreAsync(
            parsed,
            listenPort,
            sid,
            bcid,
            connector,
            static (host, token) => Dns.GetHostAddressesAsync(host, token),
            timeout ?? TimeSpan.FromSeconds(5),
            logger,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// まだ対象ポートを待受していない場合でもテストできるよう、プローブ中のみ一時的な PCP ping 応答リスナーを起動して検証する。
    /// 既に同じポートが待受中の場合は既存リスナーをそのまま利用し、指定されたセッション ID を HELO に使用する。
    /// </summary>
    public static Task<PcpExternalReachabilityProbeResult> ProbePortWithFallbackListenerAsync(
        string trackerEndpoint,
        int listenPort,
        Guid? sessionId = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default) =>
        ProbePortWithFallbackListenerAsync(
            trackerEndpoint,
            listenPort,
            sessionId,
            timeout,
            logger: null,
            cancellationToken);

    public static Task<PcpExternalReachabilityProbeResult> ProbePortWithFallbackListenerAsync(
        string trackerEndpoint,
        int listenPort,
        Guid? sessionId,
        TimeSpan? timeout,
        INovaLogger? logger,
        CancellationToken cancellationToken = default) =>
        ProbePortWithFallbackListenerCoreAsync(
            trackerEndpoint,
            listenPort,
            new PcpAnnounceProductionConnector(),
            sessionId,
            timeout,
            logger,
            cancellationToken);

    internal static Task<PcpExternalReachabilityProbeResult> ProbePortWithFallbackListenerCoreAsync(
        string trackerEndpoint,
        int listenPort,
        IPcpAnnounceConnector connector,
        Guid? sessionId = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default) =>
        ProbePortWithFallbackListenerCoreAsync(
            trackerEndpoint,
            listenPort,
            connector,
            sessionId,
            timeout,
            logger: null,
            cancellationToken);

    internal static async Task<PcpExternalReachabilityProbeResult> ProbePortWithFallbackListenerCoreAsync(
        string trackerEndpoint,
        int listenPort,
        IPcpAnnounceConnector connector,
        Guid? sessionId,
        TimeSpan? timeout,
        INovaLogger? logger,
        CancellationToken cancellationToken = default)
    {
        var effectiveLogger = logger ?? FileNovaLogger.Default;
        if (listenPort is < 1 or > 65535)
        {
            return new(false, null, null, "ポート番号が無効です。");
        }

        var probeSessionId = sessionId is { } explicitSessionId && explicitSessionId != Guid.Empty
            ? explicitSessionId
            : Guid.NewGuid();
        TcpListener? temporaryListener = null;
        CancellationTokenSource? listenerStop = null;
        Task? acceptLoop = null;
        try
        {
            try
            {
                temporaryListener = new TcpListener(IPAddress.Any, listenPort);
                temporaryListener.Start();
                listenerStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                acceptLoop = AcceptTemporaryPingLoopAsync(temporaryListener, probeSessionId, effectiveLogger, listenerStop.Token);
            }
            catch (SocketException exception)
            {
                // 既に共有リスナー等で同じポートを待受中の場合は、一時リスナーを使わずにそのまま確認する。
                effectiveLogger.Log(LogLevel.Debug, $"Temporary reachability listener could not bind port {listenPort}; probing without temporary listener.", exception);
                try { temporaryListener?.Stop(); }
                catch (Exception stopException)
                {
                    effectiveLogger.Log(LogLevel.Debug, "Failed to stop temporary reachability listener after bind failure.", stopException);
                }
                temporaryListener = null;
                listenerStop?.Dispose();
                listenerStop = null;
            }

            return await ProbeInternalAsync(
                trackerEndpoint,
                listenPort,
                sessionId: probeSessionId,
                broadcastId: null,
                connector: connector,
                timeout: timeout,
                logger: effectiveLogger,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (listenerStop is not null)
            {
                try { listenerStop.Cancel(); }
                catch (Exception exception)
                {
                    effectiveLogger.Log(LogLevel.Debug, "Failed to cancel temporary reachability listener token.", exception);
                }
            }

            if (temporaryListener is not null)
            {
                try { temporaryListener.Stop(); }
                catch (Exception exception)
                {
                    effectiveLogger.Log(LogLevel.Debug, "Failed to stop temporary reachability listener.", exception);
                }
            }

            if (acceptLoop is not null)
            {
                try { _ = await Task.WhenAny(acceptLoop, Task.Delay(TimeSpan.FromMilliseconds(200), CancellationToken.None)).ConfigureAwait(false); }
                catch (Exception exception)
                {
                    effectiveLogger.Log(LogLevel.Debug, "Temporary reachability accept loop did not drain cleanly.", exception);
                }
            }

            listenerStop?.Dispose();
        }
    }

    private static async Task AcceptTemporaryPingLoopAsync(
        TcpListener listener,
        Guid sessionId,
        INovaLogger logger,
        CancellationToken cancellationToken)
    {
        const int maxConnections = 8;
        var handlers = new List<Task>(maxConnections);
        try
        {
            for (var count = 0; count < maxConnections && !cancellationToken.IsCancellationRequested; count++)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException)
                {
                    break;
                }

                handlers.Add(HandleTemporaryPingClientAsync(client, sessionId, logger, cancellationToken));
            }

            if (handlers.Count > 0)
            {
                await Task.WhenAll(handlers).ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            // 一時リスナー停止時の例外はデバッグ記録のみ行う。
            logger.Log(LogLevel.Debug, "Temporary reachability accept loop ended with an exception.", exception);
        }
    }

    private static async Task HandleTemporaryPingClientAsync(
        TcpClient client,
        Guid sessionId,
        INovaLogger logger,
        CancellationToken cancellationToken)
    {
        using var owned = client;
        using var clientTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        clientTimeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var stream = owned.GetStream();
            _ = await HandleTemporaryPingStreamAsync(stream, sessionId, logger, clientTimeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // 外部スキャナや不正入力に対してはデバッグ記録して静かに閉じる。
            logger.Log(LogLevel.Debug, "Temporary reachability ping client handling failed.", exception);
        }
    }

    internal static Task<bool> HandleTemporaryPingStreamAsync(
        Stream stream,
        Guid sessionId,
        CancellationToken cancellationToken) =>
        HandleTemporaryPingStreamAsync(stream, sessionId, logger: null, cancellationToken);

    internal static async Task<bool> HandleTemporaryPingStreamAsync(
        Stream stream,
        Guid sessionId,
        INovaLogger? logger,
        CancellationToken cancellationToken)
    {
        var pipeReader = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        try
        {
            await using var atomReader = new PcpAtomPipeMessageReader(
                pipeReader,
                new PcpProtocolLimits { MaxContentLength = 4096, MaxChildCount = 32, MaxNestingDepth = 4 },
                4096);
            if (!await PcpWanProtocolIngress.IsDirectPcpAsync(pipeReader, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            var atom = await atomReader.ReadNextAsync(cancellationToken).ConfigureAwait(false);
            if (atom.Name == PcpKnownAtomNames.Quit)
            {
                return false;
            }

            var helo = PcpHeloCodec.ParseHelo(atom);
            if (helo.SessionId == Guid.Empty)
            {
                return false;
            }

            var writer = new ArrayBufferWriter<byte>();
            PcpAtomTreeCodec.Write(writer, PcpHeloCodec.CreateOleh("PeerCastNova", sessionId));
            await stream.WriteAsync(writer.WrittenMemory, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            try { await pipeReader.CompleteAsync().ConfigureAwait(false); }
            catch (Exception exception)
            {
                (logger ?? FileNovaLogger.Default).Log(LogLevel.Debug, "Failed to complete temporary reachability pipe reader.", exception);
            }
        }
    }

    internal static Task<PcpExternalReachabilityProbeResult> ProbeCoreAsync(
        PcpAnnounceEndpoint trackerEndpoint,
        int listenPort,
        Guid sessionId,
        Guid broadcastId,
        IPcpAnnounceConnector connector,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        TimeSpan timeout,
        CancellationToken cancellationToken) =>
        ProbeCoreAsync(
            trackerEndpoint,
            listenPort,
            sessionId,
            broadcastId,
            connector,
            resolve,
            timeout,
            logger: null,
            cancellationToken);

    internal static async Task<PcpExternalReachabilityProbeResult> ProbeCoreAsync(
        PcpAnnounceEndpoint trackerEndpoint,
        int listenPort,
        Guid sessionId,
        Guid broadcastId,
        IPcpAnnounceConnector connector,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        TimeSpan timeout,
        INovaLogger? logger,
        CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(timeout);

        IPcpAnnounceConnection? connection = null;
        try
        {
            var resolved = await ResolveEndpointAsync(trackerEndpoint, resolve, budget.Token).ConfigureAwait(false);
            connection = await connector.ConnectAsync(resolved, budget.Token).ConfigureAwait(false);

            var preamble = new byte[PcpPreamble.Size];
            PcpPreamble.Write(preamble);
            var helo = CreateProbeHelo(listenPort, sessionId, broadcastId);
            var payload = preamble.Concat(PcpAnnounceDocument.EncodeAtom(helo)).ToArray();
            await connection.WriteAsync(payload, budget.Token).ConfigureAwait(false);

            var atom = await connection.ReadAsync(budget.Token).ConfigureAwait(false);
            if (atom.Name == PcpKnownAtomNames.Quit)
            {
                return new(false, null, null, "Tracker から切断されました。");
            }

            var oleh = PcpAnnounceCodec.ParseOleh(atom);
            var externalText = oleh.RemoteAddress?.ToString();
            var externalAddress = PublishingIpv4.IsPublicAddress(externalText) ? externalText : null;
            bool? portReachable = listenPort > 0
                ? oleh.RemotePort is > 0
                : null;

            try
            {
                await connection.WriteAsync(PcpAnnounceDocument.EncodeAtom(PcpAnnounceCodec.CreateQuit()), budget.Token)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // 正常結果を取得済みなら QUIT 送信失敗はデバッグ記録のみ行う。
                (logger ?? FileNovaLogger.Default).Log(LogLevel.Debug, "Failed to send QUIT after reachability probe succeeded.", exception);
            }

            return new(externalAddress is not null || portReachable is not null, externalAddress, portReachable, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (PcpAnnounceBannedException)
        {
            return new(false, null, null, "Tracker により拒否されました。");
        }
        catch (TimeoutException)
        {
            return new(false, null, null, "Tracker への接続がタイムアウトしました。");
        }
        catch (OperationCanceledException)
        {
            return new(false, null, null, "Tracker への接続がタイムアウトしました。");
        }
        catch (Exception exception)
        {
            return new(false, null, null, exception.Message);
        }
        finally
        {
            if (connection is not null)
            {
                try { await connection.CloseAsync().ConfigureAwait(false); }
                catch { connection.Abort(); }
            }
        }
    }

    private static bool TryParseEndpoint(string value, out PcpAnnounceEndpoint? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        try
        {
            parsed = PcpAnnounceEndpoint.Parse(value.Trim());
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<IPEndPoint> ResolveEndpointAsync(
        PcpAnnounceEndpoint endpoint,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(endpoint.Uri.Host, out var literal))
        {
            return new IPEndPoint(new IPAddress(literal.GetAddressBytes()), endpoint.Port);
        }

        var addresses = await resolve(endpoint.Uri.DnsSafeHost, cancellationToken).ConfigureAwait(false);
        var ipv4 = addresses.Where(static a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).ToArray();
        if (ipv4.Length == 0)
        {
            throw new InvalidDataException("Tracker の IPv4 アドレスを解決できませんでした。");
        }

        return new IPEndPoint(new IPAddress(ipv4[0].GetAddressBytes()), endpoint.Port);
    }

    private static PcpAtom CreateProbeHelo(int listenPort, Guid sessionId, Guid broadcastId)
    {
        if (listenPort > 0)
        {
            return PcpAnnounceCodec.CreateHelo(
                "PeerCastNova/ReachabilityProbe",
                sessionId,
                broadcastId,
                checked((ushort)listenPort),
                requestPing: true);
        }

        var helo = PcpHeloCodec.CreateHelo("PeerCastNova/ReachabilityProbe", sessionId, openPort: null, pingPort: null);
        return PcpAtom.Parent(
            helo.Name,
            [.. helo.Children, PcpAtom.Leaf(PcpAnnounceCodec.BroadcastId, PcpWireValueCodec.EncodeGuid(broadcastId))]);
    }
}
