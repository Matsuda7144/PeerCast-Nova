using System.IO.Pipelines;
using System.Net.Sockets;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Network.Transport;
using PeerCast.Nova.Protocol.Pcp;

namespace PeerCast.Nova.Network.Pcp;

// Internal writer observation boundary, used only by deterministic managed tests.
// Called on the worker send path, outside server/registration/fanout locks.
internal interface IPcpDownstreamWorkerLifetimeObserver
{
    void ObserveWorkerLifetime(CancellationToken cancellationToken);
}


/// <summary>
/// Runs one downstream PCP child from HTTP relay entry through negotiation,
/// bounded CHAN delivery, remote control monitoring, and cleanup. Standalone
/// sessions own their connection and PipeReader; routed sessions borrow both
/// from the shared listener for the duration of the run. The fan-out remains
/// caller-owned in either mode.
/// </summary>
public sealed partial class PcpDownstreamChildSession :
    IPcpRelayChildSink,
    IAsyncDisposable
{
    private const uint AcceptedCode = 1;
    private const uint GenericQuitCode = 0;

    private readonly object _lifecycleGate = new();
    private readonly TcpTransportConnection _connection;
    private readonly PcpRelayFanout _fanout;
    private readonly IPcpDownstreamPacketWriter _packetWriter;
    private readonly ChannelId _channelId;
    private readonly Guid _localSessionId;
    private readonly PcpDownstreamChildOptions _options;
    private readonly PipeReader? _borrowedPipeReader;
    private readonly PcpDownstreamRelayRequest? _preRoutedRequest;
    private readonly bool _ownsTransport;
    private readonly IPcpDownstreamRelayAdmission? _admission;
    private readonly PcpDownstreamTrafficMeter _trafficScope;
    private PcpDownstreamTrafficMeter? _traffic;
    public PcpDownstreamTrafficSnapshot? TrafficSnapshot => _traffic?.Snapshot;
    private readonly ReadOnlyMemory<byte> _initialMetadata;
    private readonly PcpLiveMetadataState? _liveMetadata;
    private long _sentMetadataVersion;
    private readonly PcpRelayChildAdmission? _childAdmission;
    private readonly PcpRelayQuiescenceObserver? _quiescenceObserver;
    private readonly PcpWanIngressPolicy.Lease? _wanIngress;
    private readonly PcpPeerDirectory? _peers;
    private readonly bool _isPushSession;
    private PcpRelayPeerIdentity? _remotePeer;
    private IDisposable? _peerLease;
    private int _packetWriteIncomplete;
    private IDisposable? _admissionReservation;
    private Task<bool> _admissionCleanup = Task.FromResult(true);
    private Task? _pingWrite;
    private readonly CancellationTokenSource _lifetimeSource = new();
    private readonly TaskCompletionSource _handshakeReady = new(
        TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly byte[] _packetPrefix =
        new byte[PcpChannelPacketWireWriter.PrefixLength];

    private Task<PcpDownstreamChildResult>? _runTask;
    private PcpQuitInfo? _remoteQuit;
    private PcpRelayChildRegistration? _registration;
    private CancellationToken _operationToken;
    private int _httpStatusCode;
    private int _handshakeAccepted;
    private int _relayActive;
    internal bool IsEstablishedRelay => Volatile.Read(ref _relayActive) != 0 && _registration?.Completion.IsCompleted == false;
    private int _writeTimedOut;
    private int _writeFailed;
    private bool _disposed;

    public PcpDownstreamChildSession(
        TcpTransportConnection connection,
        PcpRelayFanout fanout,
        ChannelId channelId,
        Guid localSessionId,
        PcpDownstreamChildOptions? options = null)
        : this(
            connection,
            fanout,
            channelId,
            localSessionId,
            options,
            packetWriter: null,
            admission: null)
    {
    }

    internal PcpDownstreamChildSession(
        TcpTransportConnection connection,
        PcpRelayFanout fanout,
        ChannelId channelId,
        Guid localSessionId,
        PcpDownstreamChildOptions? options,
        IPcpDownstreamPacketWriter? packetWriter,
        IPcpDownstreamRelayAdmission? admission = null,
        PcpRelayChildAdmission? childAdmission = null,
        PcpRelayQuiescenceObserver? quiescenceObserver = null,
        ReadOnlyMemory<byte> initialMetadata = default,
        PcpWanIngressPolicy.Lease? wanIngress = null,
        PcpPeerDirectory? peers = null,
        PcpDownstreamTrafficMeter? traffic = null,
        bool isPushSession = false,
        PcpLiveMetadataState? liveMetadata = null)
        : this(
            connection,
            fanout,
            channelId,
            localSessionId,
            options,
            packetWriter,
            borrowedPipeReader: null,
            preRoutedRequest: null,
            ownsTransport: true,
            admission,
            traffic: traffic,
            isPushSession: isPushSession,
            liveMetadata: liveMetadata)
    {
        _childAdmission = childAdmission;
        _quiescenceObserver = quiescenceObserver;
        _initialMetadata = initialMetadata;
        _wanIngress = wanIngress;
        _peers = peers;
    }

    private PcpDownstreamChildSession(
        TcpTransportConnection connection,
        PcpRelayFanout fanout,
        ChannelId channelId,
        Guid localSessionId,
        PcpDownstreamChildOptions? options,
        IPcpDownstreamPacketWriter? packetWriter,
        PipeReader? borrowedPipeReader,
        PcpDownstreamRelayRequest? preRoutedRequest,
        bool ownsTransport,
        IPcpDownstreamRelayAdmission? admission,
        PcpRelayChildAdmission? childAdmission = null,
        PcpPeerDirectory? peers = null,
        PcpWanIngressPolicy.Lease? wanIngress = null,
        ReadOnlyMemory<byte> initialMetadata = default,
        PcpDownstreamTrafficMeter? traffic = null,
        bool isPushSession = false,
        PcpLiveMetadataState? liveMetadata = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(fanout);
        ArgumentNullException.ThrowIfNull(channelId);
        if (admission is not null && admission.ChannelId != channelId)
            throw new ArgumentException("Admission must belong to this channel.", nameof(admission));

        if (localSessionId == Guid.Empty)
        {
            throw new ArgumentException(
                "The local session identifier cannot be empty.",
                nameof(localSessionId));
        }

        if ((borrowedPipeReader is null) != (preRoutedRequest is null))
        {
            throw new ArgumentException(
                "A routed downstream child requires both a PipeReader and a routed request.");
        }

        if (ownsTransport == (borrowedPipeReader is not null))
        {
            throw new ArgumentException(
                "Transport ownership must match the downstream child input mode.",
                nameof(ownsTransport));
        }

        if (preRoutedRequest is not null &&
            preRoutedRequest.ChannelId != channelId.Value)
        {
            throw new ArgumentException(
                "The routed request channel must match the downstream child channel.",
                nameof(preRoutedRequest));
        }

        _connection = connection;
        _fanout = fanout;
        _packetWriter = packetWriter ??
            new TcpDownstreamPacketWriter(connection);
        _channelId = channelId;
        _localSessionId = localSessionId;
        _options = options is null
            ? new PcpDownstreamChildOptions()
            : options with { };
        _options.Validate();
        _borrowedPipeReader = borrowedPipeReader;
        _preRoutedRequest = preRoutedRequest;
        _ownsTransport = ownsTransport;
        _admission = admission;
        _pacing = connection.RemoteEndPoint.AddressFamily == AddressFamily.InterNetwork || connection.RemoteEndPoint.Address.IsIPv4MappedToIPv6
            ? (admission as IPcpDownstreamRelayPacing)?.Pacing : null;
        _trafficScope = traffic ?? (admission as IPcpDownstreamRelayTraffic)?.Traffic ?? new();
        _childAdmission = childAdmission;
        _peers = peers;
        _wanIngress = wanIngress;
        _initialMetadata = initialMetadata;
        _liveMetadata = liveMetadata;
        _isPushSession = isPushSession;
    }

    internal static PcpDownstreamChildSession CreateRouted(
        TcpTransportConnection connection,
        PipeReader reader,
        PcpDownstreamRelayRequest request,
        PcpRelayFanout fanout,
        Guid localSessionId,
        PcpDownstreamChildOptions? options = null,
        IPcpDownstreamPacketWriter? packetWriter = null,
        IPcpDownstreamRelayAdmission? admission = null,
        PcpRelayChildAdmission? childAdmission = null,
        PcpPeerDirectory? peers = null,
        PcpWanIngressPolicy.Lease? wanIngress = null,
        ReadOnlyMemory<byte> initialMetadata = default,
        PcpDownstreamTrafficMeter? traffic = null,
        bool isPushSession = false,
        PcpLiveMetadataState? liveMetadata = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(request);

        return new PcpDownstreamChildSession(
            connection,
            fanout,
            new ChannelId(request.ChannelId),
            localSessionId,
            options,
            packetWriter,
            reader,
            request,
            ownsTransport: false,
            admission, childAdmission, peers, wanIngress, initialMetadata, traffic,
            isPushSession: isPushSession,
            liveMetadata: liveMetadata);
    }

    internal Task<bool> AdmissionCleanupCompletion => _admissionCleanup;

    public Task<PcpDownstreamChildResult> RunAsync(
        CancellationToken cancellationToken = default)
    {
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_runTask is not null)
            {
                throw new InvalidOperationException(
                    "A downstream child session can run only once.");
            }

            _traffic = _connection.Traffic.ObserveDownstream(_trafficScope);
            _runTask = RunCoreAsync(cancellationToken);
            return _runTask;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task<PcpDownstreamChildResult>? runTask;

        lock (_lifecycleGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CancelBestEffort(_lifetimeSource);
            runTask = _runTask;
        }

        try
        {
            if (runTask is null)
            {
                if (_ownsTransport)
                {
                    await _connection.DisposeAsync().ConfigureAwait(false);
                }
            }
            else
            {
                await runTask.ConfigureAwait(false);
            }
        }
        finally
        {
            _lifetimeSource.Dispose();
        }
    }

    async ValueTask IPcpRelayChildSink.SendAsync(
        PcpRelayPacket packet,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(packet);

        if (_packetWriter is IPcpDownstreamWorkerLifetimeObserver observer)
            observer.ObserveWorkerLifetime(cancellationToken);
        if (_pacing is { MediaKbps: not null })
        {
            await SendPacedAsync(packet, cancellationToken).ConfigureAwait(false);
            return;
        }
        using var timeoutSource = new CancellationTokenSource(
            _options.WriteTimeout);
        using var linkedSource =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _operationToken,
                timeoutSource.Token);

        try
        {
            await _handshakeReady.Task.WaitAsync(
                linkedSource.Token).ConfigureAwait(false);

            if (_liveMetadata is not null)
            {
                var (version, payload) = _liveMetadata.Current;
                if (version > _sentMetadataVersion && !payload.IsEmpty)
                {
                    Volatile.Write(ref _packetWriteIncomplete, 1);
                    await _packetWriter.WriteAsync(
                        payload,
                        linkedSource.Token).ConfigureAwait(false);
                    Volatile.Write(ref _packetWriteIncomplete, 0);
                    _sentMetadataVersion = version;
                }
            }

            var prefixLength = PcpChannelPacketWireWriter.WritePrefix(
                _packetPrefix,
                _channelId.Value,
                packet,
                _options.MaxPacketBytes);

            Volatile.Write(ref _packetWriteIncomplete, 1);
            await _packetWriter.WriteAsync(
                _packetPrefix.AsMemory(0, prefixLength),
                linkedSource.Token).ConfigureAwait(false);

            if (!packet.Payload.IsEmpty)
            {
                await _packetWriter.WriteAsync(
                    packet.Payload,
                    linkedSource.Token).ConfigureAwait(false);
            }
            Volatile.Write(ref _packetWriteIncomplete, 0);
        }
        catch (OperationCanceledException exception)
            when (timeoutSource.IsCancellationRequested &&
                !cancellationToken.IsCancellationRequested &&
                !_operationToken.IsCancellationRequested)
        {
            Interlocked.Exchange(ref _writeTimedOut, 1);
            throw new TimeoutException(
                "The bounded downstream packet write timed out.",
                exception);
        }
        catch (Exception)
            when (!cancellationToken.IsCancellationRequested &&
                !_operationToken.IsCancellationRequested)
        {
            Interlocked.Exchange(ref _writeFailed, 1);
            throw;
        }
    }
}
