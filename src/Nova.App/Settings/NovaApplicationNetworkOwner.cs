using PeerCast.Nova.Foundation.Configuration;
using PeerCast.Nova.Foundation.Threading;
using PeerCast.Nova.Network.PortMapping;
using PeerCast.Nova.Network.Publishing;

namespace PeerCast.Nova.App;

internal interface INovaApplicationNetworkOwner : IAsyncDisposable
{
    Task<NovaApplicationNetworkInitializationResult> InitializeAsync();
    Task<NovaApplicationNetworkPersistenceResult> SetAutoPortMappingAsync(bool enabled);
    Task<NovaPublicRelayAcquireResult> AcquirePublicRelayAsync(NovaPublicRelayRequest request, CancellationToken cancellationToken = default);
    NovaApplicationNetworkSnapshot ReadSnapshot();
}

internal interface INovaPortReachabilityCheckOwner
{
    Task<NovaPortCheckSnapshot> CheckPortReachabilityAsync(
        int port,
        string trackerEndpoint,
        CancellationToken cancellationToken = default);
}

// An ownership seam, not another NAT implementation. Only the application
// factory sees this contract; consumers of the owner cannot mutate the manager.
internal interface INovaApplicationNatRuntime : IAsyncDisposable
{
    NatPortMappingManager Manager { get; }
    NatShutdownOutcome? ShutdownOutcome { get; }
}

internal sealed class NovaApplicationNatRuntime(NatPortMappingRuntime runtime) : INovaApplicationNatRuntime
{
    public NatPortMappingManager Manager => runtime.Manager;
    public NatShutdownOutcome? ShutdownOutcome => runtime.ShutdownOutcome;
    public ValueTask DisposeAsync() => runtime.DisposeAsync();
}

internal interface INovaApplicationPortMappingControl : IDisposable
{
    Task SetEnabledAsync(bool enabled);
}

internal sealed class NovaApplicationPortMappingControl(NovaPortMappingControl control) : INovaApplicationPortMappingControl
{
    public Task SetEnabledAsync(bool enabled) => control.SetEnabledAsync(enabled);
    public void Dispose() => control.Dispose();
}

internal interface INovaPublishingPortMappingProvider
{
    NatPortMappingManager? TryGetPortMappingManager();
}

/// <summary>
/// Application lifetime for NAT desired state and field-only persistence.
/// Construction and reads are inert. Public relay acquisition is explicit and
/// separate from NAT desired state; listener details stay behind a driver.
/// </summary>
internal sealed class NovaApplicationNetworkOwner : INovaApplicationNetworkOwner, INovaSharedPublicRelayProvider, INovaPublishingPortMappingProvider, INovaPortReachabilityCheckOwner
{
    private readonly object gate = new();
    private readonly NovaSettingsStore store;
    private readonly Func<string?> readEnvironment;
    private readonly Func<NatPortMappingOptions, INovaApplicationNatRuntime> createRuntime;
    private readonly Func<NatPortMappingManager, NovaSettingsStore, NovaOptions, bool, INovaApplicationPortMappingControl> createControl;
    private readonly Func<NovaBorrowedNatManager, INovaPublicRelayDriver> createPublicRelayDriver;
    private readonly Func<string, int, Guid?, CancellationToken, Task<PcpExternalReachabilityProbeResult>> probePort;
    private readonly Guid runtimeOwnerId = Guid.NewGuid();
    private readonly Dictionary<long, Task<NovaApplicationNetworkPersistenceResult>> saves = [];
    private Task<NovaApplicationNetworkInitializationResult>? initialization;
    private Task? disposal;
    private INovaApplicationNatRuntime? runtime;
    private INovaApplicationPortMappingControl? control;
    private NovaSharedPublicRelayOwner? publicRelay;
    private Task? publicRelayShutdown;
    private GenesisSharedPublicRelay? sharedRelay;
    private GenesisGuiNextConnectionPreferences? sharedRelaySettings;
    private Func<PeerCast.Nova.Core.Channels.ChannelId, PeerCast.Nova.Network.Pcp.PcpRelayFanout,
        PeerCast.Nova.Network.Pcp.PcpRelayCoordinator?>? sharedResolver;
    private NovaPortCheckSnapshot? portCheck;
    private Task<NovaPortCheckSnapshot>? activePortCheck;
    private long portCheckToken;

    public NatPortMappingManager? TryGetPortMappingManager()
    {
        lock (gate)
        {
            return initialized && !disposing && !disposed ? runtime?.Manager : null;
        }
    }

    public void ClearPortCheckIfPortChanged(int currentPort)
    {
        lock (gate)
        {
            if (portCheck is not null && portCheck.CheckedPort != currentPort)
            {
                portCheck = null;
            }
        }
    }

    public GenesisSharedPublicRelay GetSharedRelay(GenesisGuiNextConnectionPreferences settings,
        Func<PeerCast.Nova.Core.Channels.ChannelId, PeerCast.Nova.Network.Pcp.PcpRelayFanout,
            PeerCast.Nova.Network.Pcp.PcpRelayCoordinator?> resolveOwner)
    {
        lock (gate)
        {
            if (!initialized || disposing || disposed || runtime is null) throw new GenesisPublicRelayStartException();
            var legacy = publicRelay?.ReadSnapshot();
            if (legacy?.State is NovaPublicRelayState.Starting or NovaPublicRelayState.Listening or NovaPublicRelayState.Stopping ||
                legacy?.Failure == NovaPublicRelayFailure.CleanupFailed)
                throw new GenesisPublicRelayStartException();
            if (sharedRelay is not null)
            {
                var state = sharedRelay.Snapshot.State;
                if (state == GenesisSharedPublicRelayState.Disposed)
                {
                    sharedRelay = null;
                }
                else if (sharedRelaySettings != settings)
                {
                    if (state != GenesisSharedPublicRelayState.Stopped)
                        throw new GenesisPublicRelayStartException();
                    var stale = sharedRelay;
                    sharedRelay = null;
                    BackgroundTaskRunner.Observe(stale.DisposeAsync(), "NetworkOwner.DisposeStaleSharedRelay");
                }
                else if (!Equals(sharedResolver, resolveOwner) && state != GenesisSharedPublicRelayState.Stopped)
                {
                    throw new GenesisPublicRelayStartException();
                }
            }
            sharedResolver = resolveOwner;
            sharedRelaySettings = settings;
            return sharedRelay ??= new(settings, runtime.Manager,
                (channel, fanout) => Volatile.Read(ref sharedResolver)?.Invoke(channel, fanout));
        }
    }
    private bool initialized;
    private bool initializing;
    private bool disposing;
    private bool disposed;
    private long revision;
    private long lastAcceptedRequestId;
    private long lastPersistedRequestId;
    private bool? savedEnabled;
    private bool? environmentEnabled;
    private NovaApplicationNetworkPersistenceResult? lastPersistence;
    private NovaApplicationNetworkFailure initializationFailure;
    private NovaApplicationNetworkFailure shutdownFailure;
    private NatShutdownOutcome? shutdownOutcome;

    public NovaApplicationNetworkOwner(
        NovaSettingsStore store,
        Func<string?>? readEnvironment = null,
        Func<NatPortMappingOptions, INovaApplicationNatRuntime>? createRuntime = null,
        Func<NatPortMappingManager, NovaSettingsStore, NovaOptions, bool, INovaApplicationPortMappingControl>? createControl = null,
        Func<NovaBorrowedNatManager, INovaPublicRelayDriver>? createPublicRelayDriver = null,
        Func<string, int, Guid?, CancellationToken, Task<PcpExternalReachabilityProbeResult>>? probePort = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        this.store = store;
        this.readEnvironment = readEnvironment ??
            (static () => Environment.GetEnvironmentVariable("NOVA_AUTO_PORT_MAPPING"));
        this.createRuntime = createRuntime ??
            (static options => new NovaApplicationNatRuntime(new NatPortMappingRuntime(options)));
        this.createControl = createControl ??
            (static (manager, settings, saved, overridden) => new NovaApplicationPortMappingControl(
                new NovaPortMappingControl(manager, settings, saved, overridden)));
        this.createPublicRelayDriver = createPublicRelayDriver ?? (static borrowed => new NovaBorrowedPublicRelayDriver(borrowed));
        this.probePort = probePort ??
            (static (tracker, port, sessionId, token) => PcpExternalReachabilityProbe.ProbePortWithFallbackListenerAsync(
                tracker,
                port,
                sessionId: sessionId,
                cancellationToken: token));
    }

    public Task<NovaPortCheckSnapshot> CheckPortReachabilityAsync(
        int port,
        string trackerEndpoint,
        CancellationToken cancellationToken = default)
    {
        long token;
        lock (gate)
        {
            if (disposing || disposed)
            {
                return Task.FromResult(new NovaPortCheckSnapshot(
                    NovaPortCheckState.Failed,
                    port,
                    null,
                    "終了処理中のためポート開放確認を実行できません。",
                    DateTimeOffset.UtcNow));
            }

            if (port is < 1 or > 65535)
            {
                return Task.FromResult(new NovaPortCheckSnapshot(
                    NovaPortCheckState.Failed,
                    port,
                    null,
                    "ポート番号は 1〜65535 の範囲で指定してください。",
                    DateTimeOffset.UtcNow));
            }

            if (activePortCheck is { IsCompleted: false } && portCheck?.CheckedPort == port)
            {
                return activePortCheck;
            }

            var activePingSessionId = sharedRelay is not null &&
                sharedRelay.Snapshot is { State: GenesisSharedPublicRelayState.Listening } sharedSnapshot &&
                sharedSnapshot.Port == port
                    ? sharedRelay.PingSessionId
                    : null;

            token = ++portCheckToken;
            portCheck = new(
                NovaPortCheckState.Checking,
                port,
                null,
                $"ポート {port} の開放状態を確認しています…",
                null);
            revision++;
            var task = ExecutePortCheckAsync(token, port, trackerEndpoint, activePingSessionId, cancellationToken);
            activePortCheck = task;
            return task;
        }
    }

    private async Task<NovaPortCheckSnapshot> ExecutePortCheckAsync(
        long token,
        int port,
        string trackerEndpoint,
        Guid? activePingSessionId,
        CancellationToken cancellationToken)
    {
        PcpExternalReachabilityProbeResult result;
        try
        {
            result = await probePort(trackerEndpoint, port, activePingSessionId, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            result = new(false, null, null, "ポート開放確認がキャンセルされました。");
        }
        catch (Exception exception)
        {
            result = new(false, null, null, exception.Message);
        }

        var checkedAt = DateTimeOffset.UtcNow;
        NovaPortCheckSnapshot snapshot;
        lock (gate)
        {
            if (result.PortReachable == true)
            {
                var endpointText = result.ExternalAddress is { } ip ? $"{ip}:{port}" : $"Port {port}";
                snapshot = new(
                    NovaPortCheckState.Open,
                    port,
                    result.ExternalAddress,
                    $"開放済み ({endpointText})",
                    checkedAt);
                if (!disposing && !disposed)
                {
                    _ = runtime?.Manager.ReportExternalReachability(port, NatExternalReachability.Reachable, result.ExternalAddress);
                }
            }
            else if (result.PortReachable == false)
            {
                var endpointText = result.ExternalAddress is { } ip ? $"{ip}:{port}" : $"Port {port}";
                snapshot = new(
                    NovaPortCheckState.Closed,
                    port,
                    result.ExternalAddress,
                    $"未開放 ({endpointText}) — ルーターまたはファイアウォールを確認してください",
                    checkedAt);
                if (!disposing && !disposed)
                {
                    _ = runtime?.Manager.ReportExternalReachability(port, NatExternalReachability.Unreachable, result.ExternalAddress);
                }
            }
            else
            {
                snapshot = new(
                    NovaPortCheckState.Failed,
                    port,
                    result.ExternalAddress,
                    $"確認エラー: {result.FailureReason ?? "Tracker へ接続できませんでした"}",
                    checkedAt);
            }

            if (!disposing && !disposed && token == portCheckToken)
            {
                portCheck = snapshot;
                activePortCheck = null;
                revision++;
            }
        }

        return snapshot;
    }

    public Task<NovaPublicRelayAcquireResult> AcquirePublicRelayAsync(NovaPublicRelayRequest request, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            if (sharedRelay is not null) return Task.FromResult(new NovaPublicRelayAcquireResult(null, NovaPublicRelayFailure.IncompatibleIdentity));
            if (disposing || disposed || publicRelay is null)
                return Task.FromResult(new NovaPublicRelayAcquireResult(null,
                    disposing || disposed ? NovaPublicRelayFailure.Closing : NovaPublicRelayFailure.NotInitialized));
            return publicRelay.AcquireAsync(request, cancellationToken);
        }
    }

    public Task<NovaApplicationNetworkInitializationResult> InitializeAsync()
    {
        lock (gate)
        {
            if (disposing || disposed)
                return Task.FromResult(new NovaApplicationNetworkInitializationResult(false, NovaApplicationNetworkFailure.Closing));
            if (initialization is not null)
                return initialization;

            initializing = true;
            revision++;
            initialization = Task.Run(InitializeCoreAsync);
            return initialization;
        }
    }

    public Task<NovaApplicationNetworkPersistenceResult> SetAutoPortMappingAsync(bool enabled)
    {
        lock (gate)
        {
            if (disposing || disposed || !initialized)
                return Task.FromResult(new NovaApplicationNetworkPersistenceResult(0, enabled,
                    NovaApplicationNetworkPersistenceStatus.Rejected,
                    disposing || disposed ? NovaApplicationNetworkFailure.Closing : NovaApplicationNetworkFailure.NotInitialized));

            var requestId = ++lastAcceptedRequestId;
            var completion = new TaskCompletionSource<NovaApplicationNetworkPersistenceResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            saves.Add(requestId, completion.Task);
            lastPersistence = new(requestId, enabled, NovaApplicationNetworkPersistenceStatus.Pending, NovaApplicationNetworkFailure.None);
            // Serialize calls (including the synchronous desired-state portion)
            // under the admission gate. The existing control serializes writes.
            Task save;
            try { save = control!.SetEnabledAsync(enabled); }
            catch (Exception exception) { save = Task.FromException(exception); }
            revision++;
            _ = CompleteSaveAsync(save, requestId, enabled, completion);
            return completion.Task;
        }
    }

    public NovaApplicationNetworkSnapshot ReadSnapshot()
    {
        lock (gate)
        {
            var nat = runtime is null ? null : NatPortMappingStatusProjection.Create(runtime.Manager.ReadState());
            // Projection arrays must not let a snapshot consumer mutate its DTO.
            if (nat is not null)
                nat = nat with
                {
                    RegisteredInternalPorts = Array.AsReadOnly(nat.RegisteredInternalPorts.ToArray()),
                    Diagnostics = Array.AsReadOnly(nat.Diagnostics.ToArray()),
                };
            var relay = publicRelay?.ReadSnapshot();
            var availability = relay?.State switch
            {
                NovaPublicRelayState.Starting => NovaApplicationPublicListenerAvailability.Starting,
                NovaPublicRelayState.Listening => NovaApplicationPublicListenerAvailability.Listening,
                NovaPublicRelayState.Stopping => NovaApplicationPublicListenerAvailability.Stopping,
                NovaPublicRelayState.Failed => NovaApplicationPublicListenerAvailability.Failed,
                _ => NovaApplicationPublicListenerAvailability.Unavailable,
            };
            var shared = sharedRelay?.Snapshot;
            if (shared is not null) availability = shared.State switch
            {
                GenesisSharedPublicRelayState.Starting => NovaApplicationPublicListenerAvailability.Starting,
                GenesisSharedPublicRelayState.Listening => NovaApplicationPublicListenerAvailability.Listening,
                GenesisSharedPublicRelayState.Stopping => NovaApplicationPublicListenerAvailability.Stopping,
                GenesisSharedPublicRelayState.Failed => NovaApplicationPublicListenerAvailability.Failed,
                _ => NovaApplicationPublicListenerAvailability.Unavailable,
            };
            return new(initialized, initializing, disposing, disposed, revision,
                nat?.Enabled, savedEnabled, environmentEnabled.HasValue, environmentEnabled,
                environmentEnabled ?? savedEnabled, saves.Count, lastAcceptedRequestId,
                lastPersistedRequestId, lastPersistence, initializationFailure, shutdownFailure,
                shutdownOutcome, nat, availability)
            { PublicRelay = relay, SharedPublicRelay = shared, PortCheck = portCheck };
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (disposal is null)
            {
                // Close public lease admission before publishing app closure.
                publicRelayShutdown = Task.WhenAll(
                    sharedRelay?.DisposeAsync().AsTask() ?? Task.CompletedTask,
                    publicRelay?.DisposeAsync().AsTask() ?? Task.CompletedTask);
                disposing = true;
                revision++;
                disposal = Task.Run(DisposeCoreAsync);
            }
            return new ValueTask(disposal);
        }
    }

    private async Task<NovaApplicationNetworkInitializationResult> InitializeCoreAsync()
    {
        INovaApplicationNatRuntime? pendingRuntime = null;
        INovaApplicationPortMappingControl? pendingControl = null;
        var failure = NovaApplicationNetworkFailure.SettingsLoadFailed;
        try
        {
            var saved = store.Load();
            failure = NovaApplicationNetworkFailure.InvalidEnvironment;
            var environment = readEnvironment();
            var options = SystemNovaDailyRelayControllerFactory.ReadPortMappingSetting(environment, saved);
            var overridden = !string.IsNullOrWhiteSpace(environment);
            lock (gate)
            {
                if (disposing)
                {
                    failure = NovaApplicationNetworkFailure.Closing;
                    return new(false, NovaApplicationNetworkFailure.Closing);
                }
            }

            failure = NovaApplicationNetworkFailure.RuntimeInitializationFailed;
            pendingRuntime = createRuntime(options) ?? throw new InvalidOperationException("NAT runtime factory returned no owner.");
            failure = NovaApplicationNetworkFailure.ControlInitializationFailed;
            pendingControl = createControl(pendingRuntime.Manager, store, saved, overridden) ??
                throw new InvalidOperationException("NAT control factory returned no control.");
            lock (gate)
            {
                if (!disposing)
                {
                    runtime = pendingRuntime;
                    control = pendingControl;
                    publicRelay = new NovaSharedPublicRelayOwner(
                        new NovaBorrowedNatManager(runtimeOwnerId, pendingRuntime.Manager), createPublicRelayDriver);
                    savedEnabled = saved.AutoPortMapping;
                    environmentEnabled = overridden ? options.Enabled : null;
                    initialized = true;
                    pendingRuntime = null;
                    pendingControl = null;
                    return new(true, NovaApplicationNetworkFailure.None);
                }
            }
            failure = NovaApplicationNetworkFailure.Closing;
        }
        catch (Exception)
        {
            // The stage is the safe classification. Do not expose raw exceptions,
            // environment text, settings paths or backend details to consumers.
        }
        finally
        {
            try
            {
                if (pendingRuntime is not null)
                {
                    await pendingRuntime.DisposeAsync().ConfigureAwait(false);
                    lock (gate) { shutdownOutcome = pendingRuntime.ShutdownOutcome; }
                }
            }
            catch (Exception)
            {
                failure = NovaApplicationNetworkFailure.InitializationCleanupFailed;
                lock (gate) { shutdownFailure = NovaApplicationNetworkFailure.ShutdownFailed; }
            }
            finally
            {
                try { pendingControl?.Dispose(); }
                catch (Exception)
                {
                    failure = NovaApplicationNetworkFailure.InitializationCleanupFailed;
                    lock (gate) { shutdownFailure = NovaApplicationNetworkFailure.ShutdownFailed; }
                }
                lock (gate)
                {
                    initializing = false;
                    if (!initialized && failure != NovaApplicationNetworkFailure.Closing)
                        initializationFailure = failure;
                    revision++;
                }
            }
        }
        return new(false, failure);
    }

    private async Task CompleteSaveAsync(Task save, long requestId, bool enabled,
        TaskCompletionSource<NovaApplicationNetworkPersistenceResult> completion)
    {
        var result = new NovaApplicationNetworkPersistenceResult(requestId, enabled,
            NovaApplicationNetworkPersistenceStatus.Saved, NovaApplicationNetworkFailure.None);
        try { await save.ConfigureAwait(false); }
        catch (Exception)
        {
            result = result with { Status = NovaApplicationNetworkPersistenceStatus.Failed, Failure = NovaApplicationNetworkFailure.PersistenceFailed };
        }
        lock (gate)
        {
            if (result.Status == NovaApplicationNetworkPersistenceStatus.Saved && requestId > lastPersistedRequestId)
            {
                lastPersistedRequestId = requestId;
                savedEnabled = enabled;
            }
            if (lastPersistence is null || requestId >= lastPersistence.RequestId)
                lastPersistence = result;
            saves.Remove(requestId);
            revision++;
            completion.SetResult(result);
        }
    }

    private async Task DisposeCoreAsync()
    {
        Task<NovaApplicationNetworkInitializationResult>? starting;
        lock (gate) { starting = initialization; }
        if (starting is not null)
            await starting.ConfigureAwait(false);

        var borrowerCleanupConfirmed = true;
        try
        {
            if (publicRelayShutdown is not null)
                await publicRelayShutdown.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Do not destroy the borrowed manager while a server/token may
            // still exist. Retention is explicit failure, never clean shutdown.
            borrowerCleanupConfirmed = false;
            lock (gate) { shutdownFailure = NovaApplicationNetworkFailure.ShutdownCleanupUnconfirmed; }
        }

        Task[] pending;
        lock (gate) { pending = saves.Values.Cast<Task>().ToArray(); }
        await Task.WhenAll(pending).ConfigureAwait(false);
        try
        {
            if (runtime is not null && borrowerCleanupConfirmed)
                await runtime.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            lock (gate) { shutdownFailure = NovaApplicationNetworkFailure.ShutdownFailed; }
        }
        finally
        {
            try { control?.Dispose(); }
            catch (Exception)
            {
                lock (gate) { shutdownFailure = NovaApplicationNetworkFailure.ShutdownFailed; }
            }
            lock (gate)
            {
                control = null;
                shutdownOutcome ??= runtime?.ShutdownOutcome;
                if (shutdownOutcome == NatShutdownOutcome.CleanupUnconfirmed && shutdownFailure == NovaApplicationNetworkFailure.None)
                    shutdownFailure = NovaApplicationNetworkFailure.ShutdownCleanupUnconfirmed;
                disposing = false;
                disposed = true;
                revision++;
            }
        }
        if (shutdownFailure != NovaApplicationNetworkFailure.None)
            throw new InvalidOperationException("Application NAT shutdown did not complete successfully.");
    }
}
