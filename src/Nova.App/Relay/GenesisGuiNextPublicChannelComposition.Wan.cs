using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Foundation.Logging;
using PeerCast.Nova.Network.Pcp;
using PeerCast.Nova.Network.Policies;

namespace PeerCast.Nova.App;

internal sealed class GenesisPublicRelayStartException() : IOException("WAN Relayの待受を開始できません。設定を確認してください。");

internal sealed partial class GenesisGuiNextPublicChannelComposition
{
    private readonly SemaphoreSlim _publicApplyGate = new(1, 1);
    private GenesisGuiNextConnectionPreferences _publicSettings = GenesisGuiNextConnectionPreferences.Default;
    private INovaSharedPublicRelayProvider? _publicProvider;
    private GenesisSharedPublicRelay? _publicHost;
    private PcpSmartRelayOptions? _environmentSmartRelayRecovery;

    internal ushort? AdvertisedPublicPort =>
        _publicSettings.WanRelayEnabled && !_publicSettings.UseIpv6 && _publicSettings.ListenPort is >= 1 and <= 65535
            ? (ushort)_publicSettings.ListenPort
            : null;

    internal Guid? AdvertisedPublicSessionId
    {
        get
        {
            lock (_gate)
            {
                return AdvertisedPublicPort is not null ? _publicHost?.PingSessionId : null;
            }
        }
    }

    internal PcpSmartRelayOptions? SmartRelayRecoveryOptions
    {
        get
        {
            lock (_gate)
            {
                if (_environmentSmartRelayRecovery is { } envPolicy)
                {
                    return envPolicy;
                }

                return _publicSettings.SmartRelayRecoveryEnabled
                    ? new PcpSmartRelayOptions { Mode = PcpSmartRelayMode.Limited }
                    : null;
            }
        }
    }

    internal void ConfigureSmartRelayEnvironment(PcpSmartRelayOptions? policy)
    {
        lock (_gate)
        {
            _environmentSmartRelayRecovery = policy;
        }
    }
    internal async Task<bool> StartPublicAsync()
    {
        lock (_gate)
        {
            if (_disposeTask is not null) return false;
            if (!_publicSettings.WanRelayEnabled) return true;
        }
        try
        {
            await GetPublicHost().StartAsync().ConfigureAwait(false);
            return true;
        }
        catch (Exception)
        {
            // A bind failure is retained in the shared host's safe snapshot.
            // Catalog, settings and private playback remain available.
            return false;
        }
    }
    internal async Task<bool> ApplyLivePublicSettingsAsync(GenesisGuiNextConnectionPreferences settings)
    {
        settings.Validate();
        await _publicApplyGate.WaitAsync().ConfigureAwait(false);
        try
        {
            GenesisSharedPublicRelay? hostToDispose = null;
            Owner[] currentOwners;
            bool stopExistingRoutes;
            lock (_gate)
            {
                if (_disposeTask is not null) return false;
                if (!settings.WanRelayEnabled && !_publicSettings.WanRelayEnabled && _publicHost is null)
                {
                    _publicSettings = settings;
                    return true;
                }
                stopExistingRoutes = !settings.WanRelayEnabled ||
                    settings.ListenPort != _publicSettings.ListenPort ||
                    settings.UseIpv6 != _publicSettings.UseIpv6;
                if (_publicHost is not null && stopExistingRoutes)
                {
                    hostToDispose = _publicHost;
                    _publicHost = null;
                }
                _publicSettings = settings;
                currentOwners = [.. _owners];
            }

            if (stopExistingRoutes)
            {
                foreach (var owner in currentOwners)
                    await owner.StopPublicRouteAsync().ConfigureAwait(false);
            }

            if (hostToDispose is not null)
                await hostToDispose.DisposeAsync().ConfigureAwait(false);

            if (!settings.WanRelayEnabled) return true;

            var started = await StartPublicAsync().ConfigureAwait(false);
            lock (_gate)
            {
                if (_disposeTask is not null) return false;
                currentOwners = [.. _owners];
            }

            foreach (var owner in currentOwners)
                owner.StartPublicRouteIfEnabled();

            return started;
        }
        finally
        {
            _publicApplyGate.Release();
        }
    }
    internal void ConfigurePublic(GenesisGuiNextConnectionPreferences settings, INovaSharedPublicRelayProvider? provider = null)
    {
        settings.Validate();
        lock (_gate)
        {
            if (_publicProvider is not null && ReferenceEquals(_publicProvider, provider))
            {
                _publicSettings = settings;
                return;
            }
            if (_owners.Any(o => o.ActivationStarted)) throw new InvalidOperationException("Public settings are captured before activation.");
            _publicSettings = settings;
            _publicProvider = provider;
        }
    }
    private GenesisSharedPublicRelay GetPublicHost()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposeTask is not null, this);
            return _publicHost ??= (_publicProvider ?? throw new GenesisPublicRelayStartException())
                .GetSharedRelay(_publicSettings, ResolvePublicOwner);
        }
    }
    private PcpRelayCoordinator? ResolvePublicOwner(ChannelId channel, PcpRelayFanout fanout)
    {
        lock (_gate) return _current.TryGetValue(channel, out var owner) && ReferenceEquals(owner.Fanout, fanout) &&
            owner.IsCurrent && owner.ActivationStarted ? owner.ViewingRuntime : null;
    }
    internal string PublicStatusText
    {
        get
        {
            var snapshot = _publicHost?.Snapshot;
            if (!_publicSettings.WanRelayEnabled) return "WAN Relay: OFF";
            if (snapshot is null) return "WAN Relay: 開始待ち";
            var baseText = $"WAN Relay: {snapshot.ListenerText} / port {snapshot.Port} / {snapshot.MappingText} / {snapshot.Reachability}";
            return snapshot.State == GenesisSharedPublicRelayState.Failed && !string.IsNullOrWhiteSpace(snapshot.Error)
                ? $"{baseText} ({snapshot.Error})"
                : baseText;
        }
    }
    internal GenesisSharedPublicRelaySnapshot? PublicSnapshot => _publicHost?.Snapshot;

    internal sealed partial class Owner
    {
        private IAsyncDisposable? _publicRoute;
        private GenesisSharedPublicRelay.Lease? _publicLease;
        private Task<GenesisSharedPublicRelay.Lease?>? _publicAcquisition;
        private CancellationTokenSource _publicStop = new();
        private Task? _publicCancellation;
        private TaskCompletionSource _publicReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool PublicRequired => Kind == RelayChannelKind.Viewing && _composition._publicSettings.WanRelayEnabled;
        internal Task PublicReady => PublicRequired ? _publicReady.Task : Task.CompletedTask;

        internal void StartPublicRouteIfEnabled()
        {
            if (!PublicRequired || ViewingRuntime is null) return;
            lock (_gate)
            {
                if (_retired || _disposeTask is not null || _publicAcquisition is not null) return;
                _publicAcquisition = AcquirePublicRouteAsync(_publicStop.Token);
            }
        }

        internal async Task StopPublicRouteAsync()
        {
            CancellationTokenSource? previousStop;
            Task<GenesisSharedPublicRelay.Lease?>? acquiring;
            GenesisSharedPublicRelay.Lease? lease;
            IAsyncDisposable? route;
            lock (_gate)
            {
                acquiring = _publicAcquisition;
                lease = _publicLease;
                route = _publicRoute;
                if (acquiring is null && lease is null && route is null) return;
                _publicAcquisition = null;
                _publicLease = null;
                _publicRoute = null;
                previousStop = _publicStop;
                _publicStop = new CancellationTokenSource();
                _publicReady.TrySetCanceled(CancellationToken.None);
                _publicReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            if (previousStop is not null)
            {
                await previousStop.CancelAsync().ConfigureAwait(false);
            }

            if (route is not null)
            {
                try { await route.DisposeAsync().ConfigureAwait(false); }
                catch (Exception exception)
                {
                    FileNovaLogger.Default.Log(LogLevel.Debug, "WAN public relay route disposal failed during cleanup.", exception);
                }
            }

            if (acquiring is not null)
            {
                try
                {
                    if (await acquiring.ConfigureAwait(false) is { } acquired && !ReferenceEquals(acquired, lease))
                        await acquired.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    FileNovaLogger.Default.Log(LogLevel.Debug, "Pending WAN public relay lease cleanup failed.", exception);
                }
            }

            previousStop?.Dispose();

            if (lease is not null)
            {
                try { await lease.DisposeAsync().ConfigureAwait(false); }
                catch (Exception exception)
                {
                    FileNovaLogger.Default.Log(LogLevel.Debug, "WAN public relay lease disposal failed during cleanup.", exception);
                }
            }
        }

        private async Task<GenesisSharedPublicRelay.Lease?> AcquirePublicRouteAsync(CancellationToken stopToken)
        {
            try
            {
                if (await ViewingRuntime!.WaitForReadinessAsync(stopToken).ConfigureAwait(false) !=
                    PcpRelayCoordinatorReadinessOutcome.Ready)
                {
                    ClearFailedAcquisition();
                    return null;
                }

                var lease = await _composition.GetPublicHost()
                    .AcquireAsync(routes => BindPublicRoute(routes, stopToken), stopToken).ConfigureAwait(false);
                lock (_gate)
                {
                    if (_retired || stopToken.IsCancellationRequested)
                    {
                        _publicReady.TrySetCanceled(CancellationToken.None);
                        return lease;
                    }

                    _publicLease = lease;
                    _publicReady.TrySetResult();
                }

                return lease;
            }
            catch (OperationCanceledException)
            {
                _publicReady.TrySetCanceled(CancellationToken.None);
                ClearFailedAcquisition();
                return null;
            }
            catch (Exception)
            {
                // WAN 公開に失敗してもローカルの視聴・録画自体は継続する。
                _publicReady.TrySetCanceled(CancellationToken.None);
                ClearFailedAcquisition();
                return null;
            }
        }

        private void ClearFailedAcquisition()
        {
            lock (_gate)
            {
                if (_publicLease is null && _publicRoute is null)
                {
                    _publicAcquisition = null;
                }
            }
        }

        private IAsyncDisposable BindPublicRoute(PcpSharedDownstreamRelayListener routes, CancellationToken stopToken)
        {
            lock (_gate)
            {
                if (stopToken.IsCancellationRequested || _retired || _registration?.IsCurrent != true)
                {
                    throw new OperationCanceledException(stopToken);
                }

                return _publicRoute = routes.Register(ChannelId, Fanout);
            }
        }
    }
}
