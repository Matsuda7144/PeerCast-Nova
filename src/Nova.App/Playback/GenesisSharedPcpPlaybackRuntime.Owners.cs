using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Foundation.Threading;
using PeerCast.Nova.Network.Pcp;
using PeerCast.Nova.Network.Publishing;

namespace PeerCast.Nova.App;

internal sealed partial class GenesisSharedPcpPlaybackRuntime
{
    private sealed class SharedOwner(
        string host,
        int port,
        ChannelSessionId sessionId,
        PcpRelayCoordinator coordinator,
        ChannelStatusTracker tracker,
        GenesisGuiNextPublicChannelComposition.Owner? publicOwner = null)
    {
        private readonly object _releaseGate = new();
        private Task? _releaseTask;

        public string Host { get; } = host;

        public int Port { get; } = port;

        public ChannelSessionId SessionId { get; } = sessionId;

        public PcpRelayCoordinator Coordinator { get; } = coordinator;

        public GenesisGuiNextPublicChannelComposition.Owner? PublicOwner { get; } = publicOwner;

        public ChannelFaultSnapshot? Fault => tracker.Snapshot.Fault;
        public ChannelStatusSnapshot Status => tracker.Snapshot;

        public Task<PcpRelayCoordinatorResult>? Completion { get; private set; }

        public Task? RetirementTask { get; private set; }

        public void Start(Task<PcpRelayCoordinatorResult> completion) =>
            Completion = completion;

        public void SetRetirementTask(Task retirementTask) =>
            RetirementTask = retirementTask;

        public Task ReleaseCoordinatorOnceAsync(
            PcpRecordingRuntimeComposition composition)
        {
            lock (_releaseGate)
            {
                return _releaseTask ??= ReleaseCoreAsync(composition);
            }
        }

        private async Task ReleaseCoreAsync(PcpRecordingRuntimeComposition composition)
        {
            PublicOwner?.Retire();
            try
            {
                await composition.ReleaseCoordinatorAsync(Coordinator).ConfigureAwait(false);
            }
            finally
            {
                if (PublicOwner is not null)
                {
                    await PublicOwner.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        public bool Matches(DailyPcpPlaybackSource source) =>
            Port == source.Port &&
            string.Equals(Host, source.Host, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class LocalBroadcastRecordingOwner
    {
        private readonly object _gate = new();
        private readonly GenesisSharedPcpPlaybackRuntime _runtime;
        private readonly ChannelId _channelId;
        private readonly ObsPublishChannelHost _host;
        private readonly PcpRelayFanoutRecordingStreamSourceLeaseFactory _factory;
        private readonly IDisposable _registryRegistration;
        private readonly TaskCompletionSource _retirementTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _leaseCount;
        private bool _retiring;
        private Task? _retireTask;

        public LocalBroadcastRecordingOwner(
            GenesisSharedPcpPlaybackRuntime runtime,
            ObsPublishChannelHost host,
            PcpRecordingRuntimeComposition composition)
        {
            _runtime = runtime;
            _channelId = host.ChannelId;
            SessionId = host.SessionId;
            _host = host;

            _factory = host.CreateRecordingSourceLeaseFactory(TryAcquireLease)
                ?? throw new InvalidOperationException(
                    "The active local broadcast channel no longer accepts recording consumers.");

            if (!composition.RelayRuntime.RecordingStreamSourceLeaseRegistry.TryRegister(
                    host.ChannelId,
                    _factory,
                    out var registryRegistration))
            {
                BackgroundTaskRunner.Observe(
                    _factory.CompleteAsync(null),
                    "SharedPcpPlayback.DisposeUnregisteredLocalRecordingFactory");
                throw new InvalidOperationException(
                    "The local broadcast channel recording source is already registered.");
            }

            _registryRegistration = registryRegistration;
            OwnerCompletion = MapBroadcastCompletionAsync(host);
            Readiness = WaitForReadinessAsync();
            RetirementTask = _retirementTcs.Task;
            BackgroundTaskRunner.Observe(
                ObserveBroadcastCompletionAsync(),
                "SharedPcpPlayback.ObserveLocalBroadcastCompletion");
        }

        public ChannelSessionId SessionId { get; }

        public Task<PcpRelayCoordinatorReadinessOutcome> Readiness { get; }

        public Task<PcpRelayCoordinatorResult> OwnerCompletion { get; }

        public Task RetirementTask { get; }

        public IAsyncDisposable? TryAcquireLease()
        {
            lock (_gate)
            {
                if (_retiring)
                {
                    return null;
                }

                _leaseCount++;
                return new Lease(this);
            }
        }

        public Task BeginRetire(Exception? terminalFault)
        {
            lock (_gate)
            {
                return BeginRetireLocked(terminalFault);
            }
        }

        private Task BeginRetireLocked(Exception? terminalFault)
        {
            if (_retireTask is not null)
            {
                return _retireTask;
            }

            _retiring = true;
            _factory.StopAccepting();
            _registryRegistration.Dispose();
            return _retireTask = RetireCoreAsync(terminalFault);
        }

        private async Task RetireCoreAsync(Exception? terminalFault)
        {
            try
            {
                await _factory.CompleteAsync(terminalFault).ConfigureAwait(false);
            }
            finally
            {
                await _runtime._gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (_runtime._localBroadcastRecordings.TryGetValue(_channelId, out var current) &&
                        ReferenceEquals(current, this))
                    {
                        _runtime._localBroadcastRecordings.Remove(_channelId);
                    }
                }
                finally
                {
                    _runtime._gate.Release();
                }

                _retirementTcs.TrySetResult();
            }
        }

        private async Task<PcpRelayCoordinatorReadinessOutcome> WaitForReadinessAsync()
        {
            if (_host.HeadAvailable.IsCompletedSuccessfully && _host.HeadAvailable.Result)
            {
                lock (_gate)
                {
                    if (_retiring)
                    {
                        return PcpRelayCoordinatorReadinessOutcome.Stopped;
                    }

                    _factory.StartAccepting();
                }

                return PcpRelayCoordinatorReadinessOutcome.Ready;
            }

            var first = await Task.WhenAny(_host.HeadAvailable, _host.Completion).ConfigureAwait(false);
            if (ReferenceEquals(first, _host.HeadAvailable) &&
                _host.HeadAvailable.IsCompletedSuccessfully &&
                _host.HeadAvailable.Result)
            {
                lock (_gate)
                {
                    if (_retiring)
                    {
                        return PcpRelayCoordinatorReadinessOutcome.Stopped;
                    }

                    _factory.StartAccepting();
                }

                return PcpRelayCoordinatorReadinessOutcome.Ready;
            }

            return PcpRelayCoordinatorReadinessOutcome.Stopped;
        }

        private async Task ObserveBroadcastCompletionAsync()
        {
            Exception? terminalFault = null;
            try
            {
                var result = await _host.Completion.ConfigureAwait(false);
                if (result.EndReason is not (
                    ObsPublishChannelEndReason.PublisherStopped or
                    ObsPublishChannelEndReason.Disconnected or
                    ObsPublishChannelEndReason.HostCancelled or
                    ObsPublishChannelEndReason.LocalTerminated))
                {
                    terminalFault = new IOException($"Local broadcast ended ({result.EndReason}).");
                }
            }
            catch (Exception exception)
            {
                terminalFault = exception;
            }

            await BeginRetire(terminalFault).ConfigureAwait(false);
        }

        private async ValueTask ReleaseLeaseAsync()
        {
            Task? retire = null;
            lock (_gate)
            {
                if (_leaseCount <= 0)
                {
                    return;
                }

                _leaseCount--;
                if (_leaseCount == 0)
                {
                    retire = BeginRetireLocked(terminalFault: null);
                }
            }

            if (retire is not null)
            {
                await retire.ConfigureAwait(false);
            }
        }

        private sealed class Lease(LocalBroadcastRecordingOwner owner) : IAsyncDisposable
        {
            private readonly object _gate = new();
            private Task? _disposeTask;

            public ValueTask DisposeAsync()
            {
                lock (_gate)
                {
                    _disposeTask ??= owner.ReleaseLeaseAsync().AsTask();
                    return new ValueTask(_disposeTask);
                }
            }
        }
    }
}
