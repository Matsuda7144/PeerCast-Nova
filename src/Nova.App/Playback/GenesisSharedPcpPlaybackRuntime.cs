using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Runtime.ExceptionServices;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Core.Recording;
using PeerCast.Nova.Foundation.Threading;
using PeerCast.Nova.Network.Pcp;
using PeerCast.Nova.Network.Publishing;
using PeerCast.Nova.Network.Transport;

namespace PeerCast.Nova.App;

internal sealed record GenesisSharedPcpPlaybackAttachment(
    IOwnedPcpChannelPacketConsumer Consumer,
    PcpRelayConsumerRegistration Registration,
    Task<PcpRelayCoordinatorResult> OwnerCompletion,
    Task OwnerRetirement)
{
    internal Func<ChannelFaultSnapshot?>? ReadFault { get; init; }
    internal Func<ChannelStatusSnapshot>? ReadStatus { get; init; }
    internal Func<PcpPlayerPeerCounts>? ReadPeerCounts { get; init; }
}

internal sealed class GenesisSharedPcpRecordingOwnerAttachment : IAsyncDisposable
{
    private readonly IAsyncDisposable _ownerLease;

    public GenesisSharedPcpRecordingOwnerAttachment(
        RecordingRuntime recording,
        Task<PcpRelayCoordinatorReadinessOutcome> readiness,
        Task<PcpRelayCoordinatorResult> ownerCompletion,
        IAsyncDisposable ownerLease)
    {
        ArgumentNullException.ThrowIfNull(recording);
        ArgumentNullException.ThrowIfNull(readiness);
        ArgumentNullException.ThrowIfNull(ownerCompletion);
        ArgumentNullException.ThrowIfNull(ownerLease);
        Recording = recording;
        Readiness = readiness;
        OwnerCompletion = ownerCompletion;
        _ownerLease = ownerLease;
    }

    public RecordingRuntime Recording { get; }

    public Task<PcpRelayCoordinatorReadinessOutcome> Readiness { get; }

    public Task<PcpRelayCoordinatorResult> OwnerCompletion { get; }

    public ValueTask DisposeAsync() => _ownerLease.DisposeAsync();
}

/// <summary>
/// Application-owned bridge between GUI playback and the same PCP relay
/// composition that exposes Recording Core's fan-out source provider.
/// </summary>
internal sealed class GenesisSharedPcpPlaybackRuntime :
    IAsyncDisposable,
    IGenesisSharedPcpRecordingOwnerProvider
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _disposeGate = new();
    private readonly Dictionary<ChannelId, SharedOwner> _owners = [];
    private readonly Dictionary<ChannelId, LocalBroadcastRecordingOwner> _localBroadcastRecordings = [];
    private readonly PcpRecordingRuntimeComposition _composition;
    private readonly GenesisGuiNextPublicChannelComposition? _publicChannels;
    private Task? _disposeTask;
    private bool _disposed;

    public GenesisSharedPcpPlaybackRuntime(
        PcpRecordingRuntimeComposition composition,
        GenesisGuiNextPublicChannelComposition? publicChannels = null)
    {
        ArgumentNullException.ThrowIfNull(composition);
        _composition = composition;
        _publicChannels = publicChannels;
    }

    internal int RetainedOwnerCount
    {
        get
        {
            _gate.Wait();
            try
            {
                return _owners.Count;
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    public async Task<GenesisSharedPcpPlaybackAttachment> AttachPlaybackAsync(
        DailyPcpPlaybackSource source,
        Func<ChannelId, ChannelSessionId, IOwnedPcpChannelPacketConsumer>
            consumerFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(consumerFactory);
        while (true)
        {
            SharedOwner? staleOwner = null;
            SharedOwner? unstartedOwner = null;
            IOwnedPcpChannelPacketConsumer? consumer = null;
            PcpRelayConsumerRegistration? registration = null;
            GenesisSharedPcpPlaybackAttachment? attachment = null;
            Exception? attachFailure = null;
            var attachedLocalBroadcast = false;

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                SharedOwner? owner = null;
                if (_owners.TryGetValue(source.ChannelId, out var existing))
                {
                    if (existing.Coordinator.CanAcceptConsumers)
                    {
                        if (!existing.Matches(source))
                        {
                            throw new InvalidOperationException(
                                "The active channel owner has a different PCP source endpoint.");
                        }

                        owner = existing;
                    }
                    else
                    {
                        staleOwner = existing;
                    }
                }

                if (staleOwner is null &&
                    owner is null &&
                    TryGetActiveBroadcastHost(source.ChannelId, out var broadcastHost))
                {
                    attachedLocalBroadcast = true;
                    try
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        consumer = consumerFactory(broadcastHost.ChannelId, broadcastHost.SessionId);
                        registration = await broadcastHost
                            .AttachPlaybackConsumerAsync(consumer)
                            .ConfigureAwait(false);
                        if (registration is null)
                        {
                            throw new InvalidOperationException(
                                "The active local broadcast channel no longer accepts playback consumers.");
                        }

                        var ownerCompletion = MapBroadcastCompletionAsync(broadcastHost);
                        attachment = new(
                            consumer,
                            registration,
                            ownerCompletion,
                            ownerCompletion)
                        {
                            ReadFault = () => broadcastHost.Snapshot.Fault,
                            ReadStatus = () => broadcastHost.Snapshot,
                            ReadPeerCounts = broadcastHost.ReadPlayerPeerCounts,
                        };
                    }
                    catch (Exception exception)
                    {
                        attachFailure = exception;
                    }
                }

                if (staleOwner is null && !attachedLocalBroadcast)
                {
                    var created = owner is null;
                    owner ??= CreateOwner(source);

                    try
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        consumer = consumerFactory(source.ChannelId, owner.SessionId);
                        try
                        {
                            registration = await owner.Coordinator
                                .AttachPlaybackConsumerAsync(consumer)
                                .ConfigureAwait(false);
                        }
                        catch (ObjectDisposedException) when (!created)
                        {
                            // RetireOwnerAsync may dispose the coordinator between CanAcceptConsumers and attach.
                            registration = null;
                        }
                        if (registration is null)
                        {
                            if (created)
                            {
                                throw new InvalidOperationException(
                                    "The shared PCP channel owner no longer accepts playback consumers.");
                            }

                            staleOwner = owner;
                        }
                        else
                        {
                            if (created)
                            {
                                owner.Start(owner.Coordinator.RunAsync(
                                    source.Host,
                                    source.Port,
                                    cancellationToken: CancellationToken.None));
                                _owners.Add(source.ChannelId, owner);
                                owner.SetRetirementTask(
                                    RetireOwnerAsync(source.ChannelId, owner));
                                owner.PublicOwner?.StartPublicRouteIfEnabled();
                            }

                            attachment = new(
                                consumer,
                                registration,
                                owner.Completion ?? throw new InvalidOperationException(
                                    "The shared PCP channel owner has not started."),
                                owner.RetirementTask ?? throw new InvalidOperationException(
                                    "The shared PCP channel owner is not being observed."))
                            {
                                ReadFault = () => owner.Fault,
                                ReadStatus = () => owner.Status,
                                ReadPeerCounts = owner.Coordinator.ReadPlayerPeerCounts,
                            };
                        }
                    }
                    catch (Exception exception)
                    {
                        attachFailure = exception;
                        if (created)
                        {
                            unstartedOwner = owner;
                        }
                    }
                }
            }
            finally
            {
                _gate.Release();
            }

            if (staleOwner is not null)
            {
                if (consumer is not null)
                {
                    await consumer.DisposeAsync().ConfigureAwait(false);
                }

                await (staleOwner.RetirementTask ?? throw new InvalidOperationException(
                    "A published shared PCP owner has no retirement observer."))
                    .ConfigureAwait(false);
                continue;
            }

            if (attachFailure is not null)
            {
                List<Exception>? cleanupFailures = null;
                if (registration is not null)
                {
                    try
                    {
                        await registration.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        (cleanupFailures ??= []).Add(exception);
                    }
                }

                if (consumer is not null)
                {
                    try
                    {
                        await consumer.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        (cleanupFailures ??= []).Add(exception);
                    }
                }

                if (unstartedOwner is not null)
                {
                    try
                    {
                        await unstartedOwner.ReleaseCoordinatorOnceAsync(_composition)
                            .ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        (cleanupFailures ??= []).Add(exception);
                    }
                }

                if (cleanupFailures is { Count: > 0 })
                {
                    cleanupFailures.Insert(0, attachFailure);
                    throw new AggregateException(
                        "The playback attachment failed and cleanup was incomplete.",
                        cleanupFailures);
                }

                ExceptionDispatchInfo.Capture(attachFailure).Throw();
            }

            return attachment ?? throw new InvalidOperationException(
                "The playback attachment was not created.");
        }
    }

    /// <summary>
    /// Ensures Recording Core joins the same application-owned channel owner
    /// as playback. The returned temporary owner lease keeps the coordinator
    /// alive until RecordingRuntime has acquired its own fan-out lease.
    /// </summary>
    public async Task<GenesisSharedPcpRecordingOwnerAttachment>
        AttachRecordingOwnerAsync(
            DailyPcpPlaybackSource source,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        GenesisSharedPcpRecordingOwnerAttachment attachment;
        while (true)
        {
            SharedOwner? staleOwner = null;
            LocalBroadcastRecordingOwner? staleLocalOwner = null;
            SharedOwner? unstartedOwner = null;
            IAsyncDisposable? ownerLease = null;
            GenesisSharedPcpRecordingOwnerAttachment? candidate = null;
            Exception? attachFailure = null;
            var attachedLocalBroadcast = false;

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                SharedOwner? owner = null;
                if (_owners.TryGetValue(source.ChannelId, out var existing))
                {
                    if (existing.Coordinator.CanAcceptConsumers)
                    {
                        if (!existing.Matches(source))
                        {
                            throw new InvalidOperationException(
                                "The active channel owner has a different PCP source endpoint.");
                        }

                        owner = existing;
                    }
                    else
                    {
                        staleOwner = existing;
                    }
                }

                if (staleOwner is null &&
                    owner is null &&
                    TryGetActiveBroadcastHost(source.ChannelId, out var broadcastHost))
                {
                    attachedLocalBroadcast = true;
                    if (_localBroadcastRecordings.TryGetValue(source.ChannelId, out var existingLocal))
                    {
                        if (existingLocal.SessionId == broadcastHost.SessionId)
                        {
                            ownerLease = existingLocal.TryAcquireLease();
                            if (ownerLease is null)
                            {
                                staleLocalOwner = existingLocal;
                            }
                            else
                            {
                                candidate = new(
                                    _composition.Recording,
                                    existingLocal.Readiness,
                                    existingLocal.OwnerCompletion,
                                    ownerLease);
                                ownerLease = null;
                            }
                        }
                        else
                        {
                            staleLocalOwner = existingLocal;
                        }
                    }
                    else
                    {
                        LocalBroadcastRecordingOwner? createdLocal = null;
                        try
                        {
                            createdLocal = new LocalBroadcastRecordingOwner(
                                this,
                                broadcastHost,
                                _composition);
                            ownerLease = createdLocal.TryAcquireLease()
                                ?? throw new InvalidOperationException(
                                    "The local broadcast recording owner no longer accepts consumers.");
                            _localBroadcastRecordings.Add(source.ChannelId, createdLocal);
                            candidate = new(
                                _composition.Recording,
                                createdLocal.Readiness,
                                createdLocal.OwnerCompletion,
                                ownerLease);
                            ownerLease = null;
                        }
                        catch (Exception exception)
                        {
                            attachFailure = exception;
                            if (createdLocal is not null)
                            {
                                BackgroundTaskRunner.Observe(
                                    createdLocal.BeginRetire(terminalFault: null),
                                    "SharedPcpPlayback.RetireFailedLocalBroadcast");
                            }
                        }
                    }
                }

                if (staleOwner is null && staleLocalOwner is null && !attachedLocalBroadcast)
                {
                    var created = owner is null;
                    owner ??= CreateOwner(source);
                    ownerLease = owner.Coordinator
                        .TryAcquireApplicationConsumerLease();
                    if (ownerLease is null)
                    {
                        if (created)
                        {
                            unstartedOwner = owner;
                        }
                        else
                        {
                            staleOwner = owner;
                        }
                    }
                    else
                    {
                        try
                        {
                            if (created)
                            {
                                owner.Start(owner.Coordinator.RunAsync(
                                    source.Host,
                                    source.Port,
                                    cancellationToken: CancellationToken.None));
                                _owners.Add(source.ChannelId, owner);
                                owner.SetRetirementTask(
                                    RetireOwnerAsync(source.ChannelId, owner));
                                owner.PublicOwner?.StartPublicRouteIfEnabled();
                            }

                            candidate = new(
                                _composition.Recording,
                                owner.Coordinator.WaitForReadinessAsync(cancellationToken),
                                owner.Completion ?? throw new InvalidOperationException(
                                    "The shared PCP channel owner has not started."),
                                ownerLease);
                            ownerLease = null;
                        }
                        catch (ObjectDisposedException) when (!created)
                        {
                            // RetireOwnerAsync may dispose the coordinator before WaitForReadinessAsync runs.
                            staleOwner = owner;
                        }
                        catch (Exception exception)
                        {
                            attachFailure = exception;
                            if (created)
                            {
                                unstartedOwner = owner;
                            }
                        }
                    }
                }
            }
            finally
            {
                _gate.Release();
            }

            if (staleLocalOwner is not null)
            {
                await staleLocalOwner.RetirementTask.ConfigureAwait(false);
                continue;
            }

            if (staleOwner is not null)
            {
                if (ownerLease is not null)
                {
                    await ownerLease.DisposeAsync().ConfigureAwait(false);
                }

                await (staleOwner.RetirementTask ?? throw new InvalidOperationException(
                    "A published shared PCP owner has no retirement observer."))
                    .ConfigureAwait(false);
                continue;
            }

            if (attachFailure is not null)
            {
                List<Exception>? cleanupFailures = null;
                if (ownerLease is not null)
                {
                    try
                    {
                        await ownerLease.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        (cleanupFailures ??= []).Add(exception);
                    }
                }

                if (unstartedOwner is not null)
                {
                    try
                    {
                        await unstartedOwner.ReleaseCoordinatorOnceAsync(_composition)
                            .ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        (cleanupFailures ??= []).Add(exception);
                    }
                }

                if (cleanupFailures is { Count: > 0 })
                {
                    cleanupFailures.Insert(0, attachFailure);
                    throw new AggregateException(
                        "The Recording owner attachment failed and cleanup was incomplete.",
                        cleanupFailures);
                }

                ExceptionDispatchInfo.Capture(attachFailure).Throw();
            }

            if (unstartedOwner is not null)
            {
                await unstartedOwner.ReleaseCoordinatorOnceAsync(_composition)
                    .ConfigureAwait(false);
                throw new InvalidOperationException(
                    "The shared PCP channel owner no longer accepts Recording consumers.");
            }

            if (candidate is null)
            {
                throw new InvalidOperationException(
                    "The Recording owner attachment was not created.");
            }

            attachment = candidate;
            break;
        }

        try
        {
            var readiness = await attachment.Readiness
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
            if (readiness != PcpRelayCoordinatorReadinessOutcome.Ready)
            {
                throw new InvalidOperationException(
                    "The shared PCP channel owner did not become ready for Recording.");
            }

            return attachment;
        }
        catch
        {
            await attachment.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_disposeGate)
        {
            _disposeTask ??= DisposeCoreAsync();
            return new ValueTask(_disposeTask);
        }
    }

    private async Task DisposeCoreAsync()
    {
        SharedOwner[] owners;
        LocalBroadcastRecordingOwner[] localOwners;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _disposed = true;
            owners = [.. _owners.Values];
            _owners.Clear();
            localOwners = [.. _localBroadcastRecordings.Values];
            _localBroadcastRecordings.Clear();
        }
        finally
        {
            _gate.Release();
        }

        foreach (var owner in owners)
        {
            BackgroundTaskRunner.Observe(
                owner.ReleaseCoordinatorOnceAsync(_composition),
                "SharedPcpPlayback.ReleaseCoordinator");
        }

        foreach (var localOwner in localOwners)
        {
            BackgroundTaskRunner.Observe(
                localOwner.BeginRetire(terminalFault: null),
                "SharedPcpPlayback.RetireLocalBroadcast");
        }

        var retirementTasks = owners
            .Select(static owner => owner.RetirementTask ?? throw new InvalidOperationException(
                "A published shared PCP owner has no retirement observer."))
            .Concat(localOwners.Select(static local => local.RetirementTask))
            .ToArray();
        await Task.WhenAll(retirementTasks).ConfigureAwait(false);
    }

    private bool TryGetActiveBroadcastHost(
        ChannelId channelId,
        [NotNullWhen(true)] out ObsPublishChannelHost? host)
    {
        if (_publicChannels?.Registry.TryGetActiveBroadcastHost(channelId, out host) == true)
        {
            return true;
        }

        host = null;
        return false;
    }

    private static async Task<PcpRelayCoordinatorResult> MapBroadcastCompletionAsync(
        ObsPublishChannelHost host)
    {
        var result = await host.Completion.ConfigureAwait(false);
        var endReason = result.EndReason switch
        {
            ObsPublishChannelEndReason.PublisherStopped or
            ObsPublishChannelEndReason.Disconnected or
            ObsPublishChannelEndReason.HostCancelled or
            ObsPublishChannelEndReason.LocalTerminated => PcpRelayCoordinatorEndReason.Stopped,
            ObsPublishChannelEndReason.DownstreamFailed => PcpRelayCoordinatorEndReason.DownstreamFailed,
            ObsPublishChannelEndReason.InternalFailure => PcpRelayCoordinatorEndReason.InternalFailure,
            _ => PcpRelayCoordinatorEndReason.UpstreamFailed,
        };
        return new PcpRelayCoordinatorResult(
            endReason,
            result.RelayDrain,
            new PcpRelayIngressSnapshot(result.AcceptedPacketCount, result.AcceptedByteCount),
            Upstream: null,
            Downstream: result.Relay,
            ShutdownCompleted: result.ShutdownCompleted);
    }

    private SharedOwner CreateOwner(DailyPcpPlaybackSource source)
    {
        var sessionId = new ChannelSessionId(Guid.NewGuid());
        var tracker = new ChannelStatusTracker(source.ChannelId, sessionId);
        if (_publicChannels is null)
        {
            var coordinator = _composition.CreateCoordinator(
                new TcpTransportConnector(),
                tracker,
                new IPEndPoint(IPAddress.Loopback, 0),
                stopWhenNoConsumers: true);
            return new(source.Host, source.Port, sessionId, coordinator, tracker);
        }

        PcpRelayCoordinator? attachedCoordinator = null;
        var advertisedPort = _publicChannels.AdvertisedPublicPort;
        var advertisedSessionId = _publicChannels.AdvertisedPublicSessionId;
        var smartRelay = _publicChannels.SmartRelayRecoveryOptions;
        var coordinatorOptions = advertisedPort is not null ||
            advertisedSessionId is not null ||
            smartRelay is not null
            ? new PcpRelayCoordinatorOptions
            {
                UpstreamSession = new()
                {
                    AdvertisedListenPort = advertisedPort,
                    AdvertisedSessionId = advertisedSessionId,
                    SmartRelay = smartRelay,
                },
            }
            : null;
        var publicOwner = _publicChannels.AttachPlaybackViewing(
            source.ChannelId,
            sessionId,
            admission => attachedCoordinator = _composition.CreateCoordinator(
                new TcpTransportConnector(),
                tracker,
                new IPEndPoint(IPAddress.Loopback, 0),
                options: coordinatorOptions,
                stopWhenNoConsumers: true,
                admission: admission),
            tracker);
        return new(source.Host, source.Port, sessionId, attachedCoordinator!, tracker, publicOwner);
    }

    private async Task RetireOwnerAsync(
        ChannelId channelId,
        SharedOwner owner)
    {
        if (owner.Completion is { } completion)
        {
            try
            {
                await completion.ConfigureAwait(false);
            }
            catch
            {
                // A terminal coordinator failure still ends this owner's lifetime.
            }
        }

        await owner.ReleaseCoordinatorOnceAsync(_composition).ConfigureAwait(false);

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_owners.TryGetValue(channelId, out var current) &&
                ReferenceEquals(current, owner))
            {
                _owners.Remove(channelId);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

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
