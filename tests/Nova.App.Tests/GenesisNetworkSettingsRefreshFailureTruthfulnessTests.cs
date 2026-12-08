using System.Net;
using System.Net.Sockets;

namespace PeerCast.Nova.App.Tests;

public sealed class GenesisNetworkSettingsRefreshFailureTruthfulnessTests
{
    [Fact]
    public void RefreshFailureMasksCachedRuntimeAndExplainsUnavailableControls()
    {
        var capabilities = new GenesisRelayNetworkCapabilities(
            SupportsSharedListener: true,
            SupportsLocalRelayPolicy: true,
            SupportsGlobalRelayPolicy: true,
            SupportsDirectPlay: true,
            SupportsAutomaticPortMapping: false,
            SupportsIpv6: true);
        var settings = new GenesisNetworkBasicSettings(
            port: 7144,
            ipv6Enabled: true,
            automaticPortMappingEnabled: false,
            allowLocalRelay: true,
            allowGlobalRelay: true);
        var runtime = new GenesisRelayNetworkStatusSnapshot(
            capabilities,
            GenesisRelayListenerRuntimeState.Listening,
            activeRelayConnections: 3,
            relayConnectionLimit: 8,
            addressFamily: AddressFamily.InterNetwork,
            boundAddress: IPAddress.Any,
            boundPort: 7144,
            allowsLocalRelay: true,
            allowsGlobalRelay: true,
            activeDirectListeners: 2);
        var controller = new FailingSnapshotController(
            new GenesisNetworkSettingsAppliedSnapshot(settings, runtime));
        var viewModel = new GenesisNetworkSettingsViewModel(controller);
        controller.FailSnapshotRead = true;

        viewModel.RefreshStatus();
        var presentation = GenesisNetworkSettingsPresentation.Create(viewModel);

        Assert.False(viewModel.IsRuntimeStatusCurrent);
        Assert.Equal("Network status refresh failed.", viewModel.ErrorMessage);
        Assert.Equal("Unknown (refresh failed)", presentation.ListenerStateText);
        Assert.Equal("—", presentation.BoundEndpointText);
        Assert.Equal("Unknown", presentation.RelayConnectionsText);
        Assert.Equal("Unknown", presentation.DirectListenersText);
        Assert.Equal("Unknown", presentation.Ipv4ReachabilityText);
        Assert.Equal("Unknown", presentation.Ipv6ReachabilityText);
        Assert.Equal("—", presentation.ExternalIpv4Text);
        Assert.Equal("—", presentation.ExternalIpv6Text);
    }

    private sealed class FailingSnapshotController : IGenesisNetworkSettingsController
    {
        private readonly GenesisNetworkSettingsAppliedSnapshot _snapshot;

        public FailingSnapshotController(GenesisNetworkSettingsAppliedSnapshot snapshot)
        {
            _snapshot = snapshot;
        }

        public bool FailSnapshotRead { get; set; }

        public GenesisNetworkSettingsAppliedSnapshot Snapshot =>
            FailSnapshotRead
                ? throw new InvalidOperationException("Injected refresh failure.")
                : _snapshot;

        public ValueTask<GenesisNetworkSettingsApplyOutcome> ApplyAsync(
            GenesisNetworkBasicSettings settings,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(settings);
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(GenesisNetworkSettingsApplyOutcome.Rejected);
        }
    }
}
