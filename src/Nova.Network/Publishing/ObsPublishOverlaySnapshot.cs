using PeerCast.Nova.Core.Channels;

namespace PeerCast.Nova.Network.Publishing;

/// <summary>
/// OBS ブラウザソース向けオーバーレイ表示用の読み取り専用統計スナップショット。
/// ストリームキー・接続 URL・ピア IP などの機密情報は一切含まない。
/// </summary>
public sealed record ObsPublishOverlaySnapshot(
    bool IsLive,
    bool ListenerReady,
    bool PublisherConnected,
    ChannelSessionState State,
    ChannelMetadataSnapshot Metadata,
    int? EffectiveBitrateKbps,
    int? MeasuredBitrateKbps,
    long? Listeners,
    long? Relays,
    int LocalRelays,
    int Hosts,
    uint UptimeSeconds);
