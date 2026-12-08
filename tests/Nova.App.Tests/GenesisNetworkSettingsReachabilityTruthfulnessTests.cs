namespace PeerCast.Nova.App.Tests;

public sealed class GenesisNetworkSettingsReachabilityTruthfulnessTests
{
    [Fact]
    public void SupportedListenerWithoutReachabilityEvidenceRemainsUnknownAndExplainsNoCheck()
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
        var controller = new StaticNetworkSettingsController(new(
            settings,
            new GenesisRelayNetworkStatusSnapshot(
                capabilities,
                GenesisRelayListenerRuntimeState.Stopped,
                activeRelayConnections: 0,
                relayConnectionLimit: 4,
                activeDirectListeners: 0)));
        var viewModel = new GenesisNetworkSettingsViewModel(controller);

        var presentation = GenesisNetworkSettingsPresentation.Create(viewModel);

        Assert.Equal("Unknown", presentation.Ipv4ReachabilityText);
        Assert.Equal("Unknown", presentation.Ipv6ReachabilityText);
        Assert.Equal("—", presentation.ExternalIpv4Text);
        Assert.Equal("—", presentation.ExternalIpv6Text);
    }

    private sealed class StaticNetworkSettingsController : IGenesisNetworkSettingsController
    {
        public StaticNetworkSettingsController(GenesisNetworkSettingsAppliedSnapshot snapshot)
        {
            Snapshot = snapshot;
        }

        public GenesisNetworkSettingsAppliedSnapshot Snapshot { get; }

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
