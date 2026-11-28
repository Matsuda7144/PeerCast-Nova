namespace PeerCast.Nova.App;

/// <summary>
/// Borrowed typed settings boundary. No initialization, disposal, listener,
/// manager mutation or backend capability is exposed to a window.
/// </summary>
internal interface IGuiNextNetworkSettingsAdapter
{
    NovaApplicationNetworkSnapshot ReadSnapshot();
    Task<NovaApplicationNetworkPersistenceResult> SetAutoPortMappingAsync(bool enabled);
}

internal interface IGuiNextPortReachabilityCheckAdapter
{
    Task<NovaPortCheckSnapshot> CheckPortReachabilityAsync(
        int port,
        string trackerEndpoint,
        CancellationToken cancellationToken = default);
}

internal sealed class GuiNextNetworkSettingsAdapter : IGuiNextNetworkSettingsAdapter, IGuiNextPortReachabilityCheckAdapter
{
    private readonly INovaApplicationNetworkOwner owner;

    public GuiNextNetworkSettingsAdapter(INovaApplicationNetworkOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        this.owner = owner;
    }

    public NovaApplicationNetworkSnapshot ReadSnapshot() => owner.ReadSnapshot();

    public Task<NovaApplicationNetworkPersistenceResult> SetAutoPortMappingAsync(bool enabled) =>
        owner.SetAutoPortMappingAsync(enabled);

    public Task<NovaPortCheckSnapshot> CheckPortReachabilityAsync(
        int port,
        string trackerEndpoint,
        CancellationToken cancellationToken = default) =>
        owner is INovaPortReachabilityCheckOwner checker
            ? checker.CheckPortReachabilityAsync(port, trackerEndpoint, cancellationToken)
            : Task.FromResult(new NovaPortCheckSnapshot(
                NovaPortCheckState.Failed,
                port,
                null,
                "ポート開放確認機能を利用できません。",
                DateTimeOffset.UtcNow));

    internal void ConfigurePublicRelay(GenesisGuiNextPublicChannelComposition channels,
        GenesisGuiNextConnectionPreferences settings) => channels.ConfigurePublic(settings, owner as INovaSharedPublicRelayProvider);
}
