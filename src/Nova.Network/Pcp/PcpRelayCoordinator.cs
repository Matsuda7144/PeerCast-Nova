using System.Net;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Core.Recording;
using PeerCast.Nova.Network.PortMapping;
using PeerCast.Nova.Network.Transport;

namespace PeerCast.Nova.Network.Pcp;

/// <summary>
/// Owns one upstream channel session, its bounded relay fan-out, and one
/// downstream relay server. The caller owns the Core tracker and connector.
/// </summary>
/// <remarks>
/// When a recording source registry is injected, this coordinator owns only
/// its identity-bound registration token. The registry and shared fan-out
/// remain owned by their runtime composition; existing recording leases are
/// completed during owner shutdown.
/// </remarks>
public sealed partial class PcpRelayCoordinator : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly PcpRelayFanout _fanout;
    private readonly PcpRelayFanoutRecordingStreamSourceLeaseFactory
        _recordingSourceLeaseFactory;
    private readonly RecordingStreamSourceLeaseRegistry?
        _recordingSourceLeaseRegistry;
    private readonly RelayIngressConsumer _ingress;
    private readonly PcpChannelSession _upstreamSession;
    private readonly PcpDownstreamRelayServer _downstreamServer;
    private readonly ChannelStatusTracker _statusTracker;
    private readonly CancellationTokenSource _stopSource = new();
    private readonly bool _stopWhenNoConsumers;
    private readonly HashSet<Guid> _consumerLeases = [];
    private readonly TaskCompletionSource<PcpRelayCoordinatorReadinessOutcome>
        _readinessSource = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _firstPacketAcceptedSource = new(
        TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TimeSpan _drainTimeout;

    private Task<PcpRelayCoordinatorResult>? _runTask;
    private IDisposable? _recordingSourceRegistration;
    private PcpRelayCoordinatorState _state = PcpRelayCoordinatorState.Created;
    private bool _consumerLeaseAdmissionClosed;
    private int _stopRequested;
    private int _callerCanceled;
    private int _disposed;

    /// <summary>Positive CHAN bitrate from this upstream attempt; not measured traffic.</summary>
    public int? DeclaredBitrateKbps => _upstreamSession.DeclaredBitrateKbps;

    public PcpRelayCoordinator(
        TcpTransportConnector upstreamConnector,
        ChannelStatusTracker statusTracker,
        IPEndPoint downstreamEndPoint,
        PcpRelayCoordinatorOptions? options = null,
        RecordingStreamSourceLeaseRegistry? recordingSourceLeaseRegistry = null,
        bool stopWhenNoConsumers = false,
        NatPortMappingManager? portMapping = null,
        IPcpDownstreamRelayAdmission? admission = null)
    {
        ArgumentNullException.ThrowIfNull(upstreamConnector);
        ArgumentNullException.ThrowIfNull(statusTracker);
        ArgumentNullException.ThrowIfNull(downstreamEndPoint);
        if (admission is not null && admission.ChannelId != statusTracker.Snapshot.ChannelId)
            throw new ArgumentException("Admission must belong to this channel.", nameof(admission));

        var sourceOptions = options ?? new PcpRelayCoordinatorOptions();
        ArgumentNullException.ThrowIfNull(sourceOptions.UpstreamSession);
        ArgumentNullException.ThrowIfNull(sourceOptions.UpstreamSession.Stream);
        ArgumentNullException.ThrowIfNull(sourceOptions.DownstreamTransport);
        ArgumentNullException.ThrowIfNull(sourceOptions.Fanout);
        ArgumentNullException.ThrowIfNull(sourceOptions.DownstreamChild);

        var copiedOptions = sourceOptions with
        {
            UpstreamSession = sourceOptions.UpstreamSession with
            {
                Stream = sourceOptions.UpstreamSession.Stream with { },
            },
            DownstreamTransport = sourceOptions.DownstreamTransport with { },
            Fanout = sourceOptions.Fanout with { },
            DownstreamChild = sourceOptions.DownstreamChild with { },
        };
        copiedOptions.Validate();

        _drainTimeout = copiedOptions.DrainTimeout;
        _statusTracker = statusTracker;
        _stopWhenNoConsumers = stopWhenNoConsumers;
        _recordingSourceLeaseRegistry = recordingSourceLeaseRegistry;
        _fanout = new PcpRelayFanout(
            copiedOptions.Fanout,
            replayHeadForNewChildren: true);
        _recordingSourceLeaseFactory =
            new PcpRelayFanoutRecordingStreamSourceLeaseFactory(
                statusTracker.Snapshot.ChannelId,
                statusTracker.Snapshot.SessionId,
                _fanout,
                acquireOwnerLease: stopWhenNoConsumers
                    ? TryAcquireConsumerLease
                    : null);
        _ingress = new RelayIngressConsumer(_fanout, _firstPacketAcceptedSource);
        _downstreamServer = new PcpDownstreamRelayServer(
            downstreamEndPoint,
            _fanout,
            statusTracker.Snapshot.ChannelId,
            statusTracker.Snapshot.SessionId.Value,
            copiedOptions.DownstreamTransport,
            copiedOptions.DownstreamChild,
            portMapping,
            admission,
            initialMetadataProvider: () => PcpInitialChannelMetadata.TryEncode(
                statusTracker.Snapshot.ChannelId.Value,
                statusTracker.Snapshot.Metadata));
        _upstreamSession = new PcpChannelSession(
            new TcpTransportConnectorAdapter(upstreamConnector),
            statusTracker,
            _ingress,
            copiedOptions.UpstreamSession,
            _downstreamServer.Peers)
        {
            RecoveryReset = copiedOptions.UpstreamSession.SmartRelay is { } recovery ? async token =>
            {
                await _fanout.SuspendForRecoveryAsync(recovery.CleanupTimeout, recovery.TimeProvider, token).ConfigureAwait(false);
                await _downstreamServer.WaitForRecoveryCleanupAsync(recovery.CleanupTimeout, recovery.TimeProvider, token).ConfigureAwait(false);
            }
            : null,
            RecoveryResume = _fanout.ResumeAfterRecovery,
            RecoveryOwnerIsCurrent = () => admission is null || admission is IPcpDownstreamRelayCapacity { IsCurrent: true },
            RecoveryStateChanged = _downstreamServer.ObserveRecoveryForDisconnect,
        };
    }

    public PcpRelayCoordinatorState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    /// <summary>
    /// Gets the number of application consumers that currently keep this
    /// owner alive when idle shutdown is enabled.
    /// </summary>
    public int ActiveConsumerCount
    {
        get
        {
            lock (_gate)
            {
                return _consumerLeases.Count;
            }
        }
    }

    public bool CanAcceptConsumers
    {
        get
        {
            lock (_gate)
            {
                return !_consumerLeaseAdmissionClosed &&
                    Volatile.Read(ref _disposed) == 0 &&
                    !_stopSource.IsCancellationRequested &&
                    _state is PcpRelayCoordinatorState.Created or
                        PcpRelayCoordinatorState.Running;
            }
        }
    }

    public Task<PcpRelayCoordinatorResult>? Completion
    {
        get
        {
            lock (_gate)
            {
                return _runTask;
            }
        }
    }

    public IPEndPoint LocalEndPoint => _downstreamServer.LocalEndPoint;

    public PcpDownstreamRelayServerSnapshot DownstreamSnapshot =>
        _downstreamServer.Snapshot;

    /// <summary>
    /// Non-owning identity for application admission registration. This
    /// coordinator retains exclusive fan-out disposal ownership.
    /// </summary>
    public PcpRelayFanout DownstreamFanout => _fanout;
    internal PcpDownstreamRelayServer DownstreamServer => _downstreamServer;

    public PcpRelayIngressSnapshot IngressSnapshot => _ingress.Snapshot;

    public PcpSmartRelaySnapshot SmartRelaySnapshot => _upstreamSession.SmartRelaySnapshot;
    public bool SmartRelayEnabled => _upstreamSession.SmartRelayEnabled;
    public Task FirstSmartMediaProgress => _upstreamSession.FirstSmartMediaProgress;

    /// <summary>
    /// Recording reader leases from this coordinator's existing upstream
    /// channel fan-out. The factory is available only while the owner runs.
    /// </summary>
    public IRecordingStreamSourceLeaseFactory RecordingStreamSourceLeaseFactory =>
        _recordingSourceLeaseFactory;

    internal RecordingStreamSourceLeaseRegistry? RecordingSourceLeaseRegistry =>
        _recordingSourceLeaseRegistry;

    /// <summary>
    /// Completes after the first upstream packet has been accepted by the
    /// bounded relay fan-out.
    /// </summary>
    public Task FirstPacketAccepted => _firstPacketAcceptedSource.Task;

    /// <summary>Existing upstream handshake observation, separate from listener bind and packet ingress.</summary>
    public Task<PcpChannelSessionNegotiationResult> UpstreamNegotiation => _upstreamSession.Negotiation;

    /// <summary>
    /// Attaches a playback packet consumer directly to this owner's bounded
    /// fan-out. The adapter restores this coordinator's channel/session identity
    /// and forwards callback-scoped payloads without opening another PCP link.
    /// </summary>
    public async ValueTask<PcpRelayConsumerRegistration?> AttachPlaybackConsumerAsync(
        IPcpChannelPacketConsumer consumer)
    {
        ArgumentNullException.ThrowIfNull(consumer);
        ThrowIfDisposed();

        ConsumerLease? ownerLease = null;
        if (_stopWhenNoConsumers)
        {
            ownerLease = TryAcquireConsumerLease();
            if (ownerLease is null)
            {
                return null;
            }
        }

        PcpRelayChildRegistration? childRegistration = null;
        try
        {
            var identity = _statusTracker.Snapshot;
            var sink = new PlaybackPacketChildSink(
                identity.ChannelId,
                identity.SessionId,
                consumer);
            if (!_fanout.TryAddChild(sink, out childRegistration, surviveRecovery: true) ||
                childRegistration is null)
            {
                return null;
            }

            var registration = new PcpRelayConsumerRegistration(
                childRegistration,
                ownerLease);
            childRegistration = null;
            ownerLease = null;
            return registration;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
        finally
        {
            if (childRegistration is not null)
            {
                await childRegistration.DisposeAsync().ConfigureAwait(false);
            }

            if (ownerLease is not null)
            {
                await ownerLease.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Waits until the downstream listener has bound successfully or the
    /// coordinator reaches a fixed failure/stopped outcome before readiness.
    /// Waiting cancellation does not stop the coordinator.
    /// </summary>
    public Task<PcpRelayCoordinatorReadinessOutcome> WaitForReadinessAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        return _readinessSource.Task.WaitAsync(cancellationToken);
    }

    public Task<PcpRelayCoordinatorResult> RunAsync(
        string upstreamHost,
        int upstreamPort,
        long initialStreamPosition = 0,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(upstreamHost);

        if (upstreamPort is < IPEndPoint.MinPort or > IPEndPoint.MaxPort)
        {
            throw new ArgumentOutOfRangeException(
                nameof(upstreamPort),
                upstreamPort,
                "The upstream TCP port is outside the valid range.");
        }

        if (initialStreamPosition < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(initialStreamPosition),
                initialStreamPosition,
                "The initial stream position cannot be negative.");
        }

        lock (_gate)
        {
            if (_runTask is not null)
            {
                throw new InvalidOperationException(
                    "A relay coordinator can run only once.");
            }

            if (_stopSource.IsCancellationRequested)
            {
                throw new InvalidOperationException(
                    "A stopped relay coordinator cannot run.");
            }

            _state = PcpRelayCoordinatorState.Running;
            _runTask = RunCoreAsync(
                upstreamHost,
                upstreamPort,
                initialStreamPosition,
                cancellationToken);
            return _runTask;
        }
    }

    public void RequestStop()
    {
        ThrowIfDisposed();
        CloseConsumerLeaseAdmission();
        RemoveRecordingSourceRegistration();
        Interlocked.Exchange(ref _stopRequested, 1);
        _readinessSource.TrySetResult(
            PcpRelayCoordinatorReadinessOutcome.Stopped);
        SetStoppingState();
        CancelBestEffort(_stopSource);
        RequestOwnedStopBestEffort();
    }

    public async Task StopAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        RequestStop();

        Task<PcpRelayCoordinatorResult>? runTask;

        lock (_gate)
        {
            runTask = _runTask;
        }

        if (runTask is null)
        {
            await StopUnstartedOwnedAsync(
                cancellationToken).ConfigureAwait(false);

            lock (_gate)
            {
                _state = PcpRelayCoordinatorState.Stopped;
            }

            return;
        }

        await runTask.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        RemoveRecordingSourceRegistration();
        CloseConsumerLeaseAdmission();
        Interlocked.Exchange(ref _stopRequested, 1);
        _readinessSource.TrySetResult(
            PcpRelayCoordinatorReadinessOutcome.Stopped);
        SetStoppingState();
        CancelBestEffort(_stopSource);
        RequestOwnedStopBestEffort();

        Task<PcpRelayCoordinatorResult>? runTask;

        lock (_gate)
        {
            runTask = _runTask;
        }

        try
        {
            if (runTask is null)
            {
                await StopUnstartedOwnedAsync(
                    CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                await runTask.ConfigureAwait(false);
            }
        }
        finally
        {
            try
            {
                await _upstreamSession.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    await _downstreamServer.DisposeAsync().ConfigureAwait(false);
                }
                finally
                {
                    await _fanout.DisposeAsync().ConfigureAwait(false);
                    _stopSource.Dispose();

                    lock (_gate)
                    {
                        _state = PcpRelayCoordinatorState.Stopped;
                    }
                }
            }
        }
    }
}
