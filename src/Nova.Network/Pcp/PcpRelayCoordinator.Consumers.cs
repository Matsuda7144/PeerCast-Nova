using PeerCast.Nova.Core.Channels;

namespace PeerCast.Nova.Network.Pcp;

public sealed partial class PcpRelayCoordinator
{
    private sealed class RelayIngressConsumer : IPcpChannelPacketConsumer
    {
        private readonly object _gate = new();
        private readonly IPcpChannelPacketConsumer _inner;
        private readonly TaskCompletionSource _firstPacketAccepted;
        private long _acceptedPacketCount;
        private long _acceptedPayloadByteCount;

        public RelayIngressConsumer(
            IPcpChannelPacketConsumer inner,
            TaskCompletionSource firstPacketAccepted)
        {
            _inner = inner;
            _firstPacketAccepted = firstPacketAccepted;
        }

        public PcpRelayIngressSnapshot Snapshot
        {
            get
            {
                lock (_gate)
                {
                    return new PcpRelayIngressSnapshot(
                        _acceptedPacketCount,
                        _acceptedPayloadByteCount);
                }
            }
        }

        public async ValueTask ConsumeAsync(
            PcpChannelPacket packet,
            CancellationToken cancellationToken)
        {
            await _inner.ConsumeAsync(
                packet,
                cancellationToken).ConfigureAwait(false);

            lock (_gate)
            {
                _acceptedPacketCount = checked(
                    _acceptedPacketCount + 1);
                _acceptedPayloadByteCount = checked(
                    _acceptedPayloadByteCount + packet.Payload.Length);
            }

            _firstPacketAccepted.TrySetResult();
        }
    }

    private ConsumerLease? TryAcquireConsumerLease()
    {
        lock (_gate)
        {
            if (_consumerLeaseAdmissionClosed ||
                Volatile.Read(ref _disposed) != 0 ||
                _stopSource.IsCancellationRequested ||
                _state is not (PcpRelayCoordinatorState.Created or
                    PcpRelayCoordinatorState.Running))
            {
                return null;
            }

            var leaseId = Guid.NewGuid();
            _consumerLeases.Add(leaseId);
            return new ConsumerLease(this, leaseId);
        }
    }

    /// <summary>
    /// Acquires a temporary application owner lease when this coordinator is
    /// configured to stop after its consumers detach. Returns <see langword="null"/>
    /// when the owner is stopping or does not use consumer-counted lifetime.
    /// </summary>
    public IAsyncDisposable? TryAcquireApplicationConsumerLease() =>
        _stopWhenNoConsumers
            ? TryAcquireConsumerLease()
            : null;

    private async ValueTask ReleaseConsumerLeaseAsync(Guid leaseId)
    {
        var stopWhenIdle = false;
        lock (_gate)
        {
            if (!_consumerLeases.Remove(leaseId))
            {
                return;
            }

            if (_stopWhenNoConsumers && _consumerLeases.Count == 0 &&
                !_consumerLeaseAdmissionClosed)
            {
                _consumerLeaseAdmissionClosed = true;
                stopWhenIdle = true;
            }
        }

        if (stopWhenIdle)
        {
            try
            {
                RequestStop();
            }
            catch (ObjectDisposedException)
            {
                // Runtime disposal already owns the final shutdown path.
            }

            Task<PcpRelayCoordinatorResult>? runTask;
            lock (_gate)
            {
                runTask = _runTask;
            }

            if (runTask is not null)
            {
                await runTask.ConfigureAwait(false);
            }
            else if (Volatile.Read(ref _disposed) == 0)
            {
                await StopAsync().ConfigureAwait(false);
            }
        }
    }

    private void CloseConsumerLeaseAdmission()
    {
        lock (_gate)
        {
            _consumerLeaseAdmissionClosed = true;
        }
    }

    private sealed class ConsumerLease(
        PcpRelayCoordinator owner,
        Guid leaseId) : IAsyncDisposable
    {
        private readonly object _gate = new();
        private Task? _disposeTask;

        public ValueTask DisposeAsync()
        {
            lock (_gate)
            {
                _disposeTask ??= owner.ReleaseConsumerLeaseAsync(leaseId).AsTask();
                return new ValueTask(_disposeTask);
            }
        }
    }

    private sealed class PlaybackPacketChildSink(
        ChannelId channelId,
        ChannelSessionId sessionId,
        IPcpChannelPacketConsumer consumer) : IPcpRelayChildSink
    {
        public ValueTask SendAsync(
            PcpRelayPacket packet,
            CancellationToken cancellationToken) =>
            consumer.ConsumeAsync(
                new PcpChannelPacket(
                    channelId,
                    sessionId,
                    packet.Sequence,
                    packet.Type,
                    packet.WirePosition,
                    packet.StreamPosition,
                    packet.Payload,
                    packet.Discontinuity),
                cancellationToken);
    }
}
