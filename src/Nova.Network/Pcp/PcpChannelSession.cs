using System.Net;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Network.Transport;

namespace PeerCast.Nova.Network.Pcp;

/// <summary>
/// Owns one stable local channel session across a finite number of upstream
/// TCP reconnects. It retains the same Core identity, position adapter, packet
/// sequence, and consumer while each connection and PipeReader are replaced.
/// </summary>
public sealed partial class PcpChannelSession : IAsyncDisposable
{
    private const uint DataPacketType = 0x61746164;
    private readonly object _gate = new();
    private readonly IPcpChannelTransportConnector _connector;
    private readonly ChannelStatusTracker _statusTracker;
    private readonly PcpChannelStateAdapter _stateAdapter;
    internal int? DeclaredBitrateKbps => _stateAdapter.DeclaredBitrateKbps;
    private readonly IPcpChannelPacketConsumer _packetConsumer;
    private readonly PcpChannelSessionOptions _options;
    private readonly PcpPeerDirectory? _peers;
    private readonly bool _ownsPeers;
    private readonly CancellationTokenSource _stopSource = new();
    private readonly TaskCompletionSource<PcpChannelSessionNegotiationResult>
        _negotiation = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Task<PcpChannelSessionResult>? _runTask;
    private int _disposed;

    public PcpChannelSession(
        TcpTransportConnector connector,
        ChannelStatusTracker statusTracker,
        IPcpChannelPacketConsumer packetConsumer,
        PcpChannelSessionOptions? options = null)
        : this(
            new TcpTransportConnectorAdapter(connector),
            statusTracker,
            packetConsumer,
            options)
    {
    }

    internal PcpChannelSession(
        IPcpChannelTransportConnector connector,
        ChannelStatusTracker statusTracker,
        IPcpChannelPacketConsumer packetConsumer,
        PcpChannelSessionOptions? options = null,
        PcpPeerDirectory? peers = null)
    {
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(statusTracker);
        ArgumentNullException.ThrowIfNull(packetConsumer);

        if (statusTracker.Snapshot.State != ChannelSessionState.Created)
        {
            throw new ArgumentException(
                "A channel session must receive a tracker in the Created state.",
                nameof(statusTracker));
        }

        var sourceOptions = options ?? new PcpChannelSessionOptions();
        ArgumentNullException.ThrowIfNull(sourceOptions.Stream);

        _options = sourceOptions with
        {
            Stream = sourceOptions.Stream with { },
            SmartRelay = sourceOptions.SmartRelay is { } smart ? smart with { } : null,
        };
        _options.Validate();

        _connector = connector;
        _statusTracker = statusTracker;
        _stateAdapter = new PcpChannelStateAdapter(statusTracker);
        _packetConsumer = packetConsumer;
        if (peers is not null && (peers.ChannelId != statusTracker.Snapshot.ChannelId.Value ||
            peers.LocalSessionId != statusTracker.Snapshot.SessionId.Value))
            throw new ArgumentException("Peer directory must belong to this channel owner.", nameof(peers));
        _ownsPeers = peers is null && _options.SmartRelay is not null;
        _peers = peers ?? (_ownsPeers ? new PcpPeerDirectory(statusTracker.Snapshot.ChannelId.Value,
            statusTracker.Snapshot.SessionId.Value, _options.SmartRelay!.TimeProvider) : null);
        if (_options.AdvertisedSessionId is { } advertised)
        {
            _peers?.SetAdvertisedSessionId(advertised);
        }
    }

    /// <summary>
    /// Completes after the first accepted handshake enters Receiving, or after
    /// a terminal handshake rejection is recorded. It remains accepted across
    /// later reconnects. A stop, caller cancellation, or failure before that
    /// point cancels or faults the task respectively.
    /// </summary>
    public Task<PcpChannelSessionNegotiationResult> Negotiation =>
        _negotiation.Task;

    public Task<PcpChannelSessionResult> RunAsync(
        string host,
        int port,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(
            host,
            port,
            initialStreamPosition: 0,
            cancellationToken);
    }

    public Task<PcpChannelSessionResult> RunAsync(
        string host,
        int port,
        long initialStreamPosition,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(host);

        if (port is < IPEndPoint.MinPort or > IPEndPoint.MaxPort)
        {
            throw new ArgumentOutOfRangeException(
                nameof(port),
                port,
                "The TCP port is outside the valid range.");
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
            if (_stopSource.IsCancellationRequested)
            {
                throw new InvalidOperationException(
                    "The channel session has already been stopped.");
            }

            if (_runTask is not null)
            {
                throw new InvalidOperationException(
                    "A channel session instance can only be run once.");
            }

            _runTask = RunCoreAsync(
                host,
                port,
                initialStreamPosition,
                cancellationToken);
            return _runTask;
        }
    }

    /// <summary>
    /// Requests cooperative session shutdown without waiting. This is safe for
    /// a packet consumer to call from inside its callback.
    /// </summary>
    public void RequestStop()
    {
        ThrowIfDisposed();
        if (_options.SmartRelay is not null && SmartRelaySnapshot.State is not (PcpSmartRelayState.Stopped or PcpSmartRelayState.Failed))
            SmartState(PcpSmartRelayState.Stopping);
        _stopSource.Cancel();
        _negotiation.TrySetCanceled(_stopSource.Token);
    }

    public async Task StopAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        Task<PcpChannelSessionResult>? runTask;

        lock (_gate)
        {
            _stopSource.Cancel();
            runTask = _runTask;
        }

        _negotiation.TrySetCanceled(_stopSource.Token);

        if (runTask is null)
        {
            TransitionToStopped();
            return;
        }

        try
        {
            await runTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (runTask.IsCompleted)
            {
                TransitionToStopped();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Task<PcpChannelSessionResult>? runTask;

        lock (_gate)
        {
            _stopSource.Cancel();
            runTask = _runTask;
        }

        _negotiation.TrySetCanceled(_stopSource.Token);

        try
        {
            if (runTask is null)
            {
                TransitionToStopped();
            }
            else if (!runTask.IsCompleted)
            {
                await runTask.ConfigureAwait(false);
            }
            else if (runTask.IsFaulted)
            {
                _ = runTask.Exception;
            }
        }
        finally
        {
            TransitionToStopped();
            if (_ownsPeers) _peers?.Dispose();
            _stopSource.Dispose();
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposed) != 0,
            this);
    }
}
