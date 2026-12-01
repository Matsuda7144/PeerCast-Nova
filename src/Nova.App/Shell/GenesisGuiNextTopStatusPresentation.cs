using PeerCast.Nova.Network.PortMapping;

namespace PeerCast.Nova.App;

internal sealed record GenesisGuiNextTopStatusValue(string Text, string Compact, int Color);
internal sealed record GenesisGuiNextTopStatusValues(GenesisGuiNextTopStatusValue Connection, GenesisGuiNextTopStatusValue Port)
{
    internal GenesisGuiNextTrafficValues Traffic { get; init; } = GenesisGuiNextTrafficValues.Unknown;
    internal GenesisGuiNextTopStatusValue Value(int index) => index switch
    {
        0 => Connection,
        1 => Traffic.Connections,
        2 => Traffic.Up,
        3 => Traffic.Down,
        4 => Port,
        _ => GenesisGuiNextTopStatusPresentation.Unknown,
    };
    // The native STATIC retains scope and the full, unabridged diagnostics for accessibility.
    internal string AccessibleText => $"PCP Relay接続: {Connection.Text} | PCP接続数 {Traffic.Connections.Text} | PCP上り {Traffic.Up.Text} | PCP下り {Traffic.Down.Text} | Port {Port.Text}。" +
        "Port セルをクリックするとポート開放確認を実行できます。" +
        "接続対象は明示Relayのみ。再生・録画・OBS・YPの接続状態ではありません。計測範囲は成立済みPCPメディア接続のTransport成功Read/Writeのみ。固有Peer数や物理ワイヤ量ではありません。OBS・YP Announce・HTTP等の全体計測未対応。";
}

internal static class GenesisGuiNextTopStatusPresentation
{
    internal const string UnknownValue = "—";
    internal static GenesisGuiNextTopStatusValue Unknown { get; } = new(UnknownValue, UnknownValue, GenesisGuiNextDesign.SecondaryText);

    internal static string Label(int index, bool compact) => index switch
    {
        0 => compact ? "Relay" : "PCP Relay",
        1 => "PCP",
        2 => "↑",
        3 => "↓",
        4 => "Port",
        _ => throw new ArgumentOutOfRangeException(nameof(index)),
    };

    // Classic's text and drawing route remain unchanged.
    public static string FormatUnavailable() =>
        $"接続 {UnknownValue} | P2Pノード数 {UnknownValue} | 上り {UnknownValue} | 下り {UnknownValue} | ポート開放 {UnknownValue}";

    internal static GenesisGuiNextTopStatusValues Create(GenesisRelayActivationSnapshot? relay, NovaApplicationNetworkSnapshot? network,
        GenesisGuiNextTrafficValues? traffic = null, bool hasActiveViewingRelay = false) =>
        new(Connection(relay, hasActiveViewingRelay), Port(network)) { Traffic = traffic ?? GenesisGuiNextTrafficValues.Unknown };

    private static GenesisGuiNextTopStatusValue Value(string text, string compact, bool failure = false, bool confirmed = false) =>
        new(text, compact, failure ? GenesisGuiNextDesign.Warning : confirmed ? GenesisGuiNextDesign.Success : GenesisGuiNextDesign.SecondaryText);

    private static GenesisGuiNextTopStatusValue PortValue(string text, string compact, int color) =>
        new(text, compact, color);

    internal static string ResolvePortCheckTrackerEndpoint(GenesisMainViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        var entries = viewModel.YellowPageSettings?.Entries;
        if (entries is not null)
        {
            foreach (var entry in entries)
            {
                if (entry.IsEnabled && entry.FallbackTrackerUri is { } tracker)
                {
                    return tracker.AbsoluteUri;
                }
            }
        }

        return SpGenesisChannelCatalog.TrackerUri.AbsoluteUri;
    }

    internal static int ResolvePortCheckTargetPort(GenesisMainViewModel viewModel, int? inputPort = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        if (inputPort is >= 1 and <= 65535)
        {
            return inputPort.Value;
        }

        if (viewModel.ConnectionSettings?.Active.ListenPort is >= 1 and <= 65535 and var configuredPort)
        {
            return configuredPort;
        }

        try
        {
            if (viewModel.NetworkSettingsAdapter?.ReadSnapshot().SharedPublicRelay?.Port is >= 1 and <= 65535 and var relayPort)
            {
                return relayPort;
            }
        }
        catch
        {
            // アダプター読み取り失敗時は既定ポートへフォールバックする。
        }

        return 7144;
    }

    private static GenesisGuiNextTopStatusValue Connection(GenesisRelayActivationSnapshot? relay, bool hasActiveViewingRelay)
    {
        if (relay is null)
        {
            return hasActiveViewingRelay ? Value("接続中", "接続", confirmed: true) : Unknown;
        }

        if (!relay.CleanupConfirmed && relay.State is GenesisRelayActivationState.Stopped or GenesisRelayActivationState.Failed)
            return Value("解除未確認", "異常", failure: true);
        if (relay.State == GenesisRelayActivationState.Failed)
            return Value("エラー", "異常", failure: true);
        return relay.State switch
        {
            GenesisRelayActivationState.Running when relay.ListenerBound && relay.UpstreamReady && relay.ReceivingReady => Value("接続中", "接続", confirmed: true),
            GenesisRelayActivationState.Preparing or GenesisRelayActivationState.Starting => Value("準備中", "準備"),
            GenesisRelayActivationState.Stopping => Value("停止中", "停止"),
            GenesisRelayActivationState.Stopped when hasActiveViewingRelay => Value("接続中", "接続", confirmed: true),
            GenesisRelayActivationState.Stopped when relay.CleanupConfirmed && !relay.ListenerBound => Value("未接続", "未接"),
            _ => Unknown,
        };
    }

    private static GenesisGuiNextTopStatusValue Port(NovaApplicationNetworkSnapshot? network)
    {
        if (network is null) return Unknown;
        if (network.ShutdownFailure == NovaApplicationNetworkFailure.ShutdownCleanupUnconfirmed ||
            network.Nat?.State == NatDisplayState.UnmapUnconfirmed)
            return PortValue("解除未確認", "解除?", GenesisGuiNextDesign.Recording);
        if (network.ShutdownFailure != NovaApplicationNetworkFailure.None ||
            network.InitializationFailure is not (NovaApplicationNetworkFailure.None or NovaApplicationNetworkFailure.NotInitialized or NovaApplicationNetworkFailure.Closing))
            return PortValue("エラー", "エラー", GenesisGuiNextDesign.Recording);
        if (network.Nat?.State == NatDisplayState.ResultUnknown)
            return PortValue("処理結果未確認", "結果?", GenesisGuiNextDesign.Recording);
        if (network.Disposed) return Value("未待受", "未待");
        if (network.Disposing) return Value("停止中", "停止");
        if (network.Initializing) return PortValue("準備中", "準備", GenesisGuiNextDesign.Warning);
        if (!network.Initialized) return Unknown;
        if (network.PublicListenerAvailability == NovaApplicationPublicListenerAvailability.Failed)
            return PortValue("エラー", "エラー", GenesisGuiNextDesign.Recording);
        int? boundPort = network.SharedPublicRelay is { State: GenesisSharedPublicRelayState.Listening } shared
            ? shared.Port : network.PublicRelay is { State: NovaPublicRelayState.Listening, Endpoint: { } endpoint }
                ? endpoint.Port : null;
        if (network.PortCheck is { } check &&
            check.State != NovaPortCheckState.NotChecked &&
            (boundPort is null || check.CheckedPort == boundPort))
        {
            return check.State switch
            {
                NovaPortCheckState.Checking => PortValue("開放確認中", "確認", GenesisGuiNextDesign.Warning),
                NovaPortCheckState.Open => PortValue("外部到達確認済み", "開放", GenesisGuiNextDesign.Success),
                NovaPortCheckState.Closed => PortValue("外部到達不可", "不可", GenesisGuiNextDesign.Recording),
                NovaPortCheckState.Failed => PortValue("確認エラー", "失敗", GenesisGuiNextDesign.Recording),
                _ => Value("未待受", "未待"),
            };
        }
        if (network.PublicListenerAvailability == NovaApplicationPublicListenerAvailability.Starting)
            return PortValue("準備中", "準備", GenesisGuiNextDesign.Warning);
        if (network.PublicListenerAvailability == NovaApplicationPublicListenerAvailability.Stopping)
            return Value("停止中", "停止");
        if (network.PublicListenerAvailability != NovaApplicationPublicListenerAvailability.Listening)
            return Value("未待受", "未待");
        var nat = network.Nat;
        // A mapping for another listener must not be borrowed as evidence for this one.
        if (boundPort is null || nat is null ||
            nat.InternalPort != boundPort || !nat.RegisteredInternalPorts.Contains(boundPort.Value))
            return Value("待受中・到達未確認", "待受");
        if (nat.State is NatDisplayState.Mapped or NatDisplayState.Renewing &&
            nat.LeaseEvidence is NatLeaseEvidenceKind.RouterConfirmedWithEstimatedExpiry or NatLeaseEvidenceKind.RouterConfirmedPermanent)
        {
            return nat.ExternalReachability switch
            {
                NatDisplayReachability.Reachable => PortValue("外部到達確認済み", "到達済", GenesisGuiNextDesign.Success),
                NatDisplayReachability.Unreachable => PortValue("外部到達不可", "到達NG", GenesisGuiNextDesign.Recording),
                _ => Value("マッピング済み・外部到達未確認", "割当?"),
            };
        }
        return nat.State switch
        {
            NatDisplayState.Discovering => PortValue("ルーター検出中", "検出中", GenesisGuiNextDesign.Warning),
            NatDisplayState.Mapping or NatDisplayState.Unmapping => PortValue("開放・解除処理中", "処理中", GenesisGuiNextDesign.Warning),
            NatDisplayState.ResultUnknown => PortValue("処理結果未確認", "結果?", GenesisGuiNextDesign.Recording),
            NatDisplayState.Rejected or NatDisplayState.RouterNotFound or NatDisplayState.PortConflict => PortValue("マッピングエラー", "エラー", GenesisGuiNextDesign.Recording),
            _ => Value("待受中・到達未確認", "待受"),
        };
    }

    // The full accessible text above keeps distinctions that cannot fit in the compact toolbar.
    internal static string Display(GenesisGuiNextTopStatusValue value, bool compact) => compact ? value.Compact : value.Text switch
    {
        "マッピング済み・外部到達未確認" => "割当済/未確認",
        "待受中・到達未確認" => "待受中/未確認",
        "外部到達確認済み" => "開放済",
        "外部到達不可" => "未開放",
        "開放確認中" => "確認中",
        "マッピングエラー" => "未開放/エラー",
        "開放・解除処理中" => "処理中",
        _ => value.Text,
    };
}
