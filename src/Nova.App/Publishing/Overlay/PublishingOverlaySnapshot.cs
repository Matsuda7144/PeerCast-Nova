using System.Text.Json;

namespace PeerCast.Nova.App;

internal sealed record PublishingOverlayBbsPost(
    int Number,
    string Name,
    string Timestamp,
    string Id,
    string Body);

internal sealed record PublishingOverlayBbsSnapshot(
    bool Connected,
    string ThreadTitle,
    int PostCount,
    IReadOnlyList<PublishingOverlayBbsPost> Posts);

internal sealed record PublishingOverlaySnapshot(
    bool Live,
    string State,
    string ChannelName,
    string Genre,
    string Description,
    string Comment,
    int? BitrateKbps,
    int? MeasuredBitrateKbps,
    long? Listeners,
    long? Relays,
    int LocalRelays,
    int Hosts,
    uint UptimeSeconds,
    PublishingOverlayBbsSnapshot Bbs,
    DateTimeOffset UpdatedAtUtc);

internal static class PublishingOverlaySnapshotSerializer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    internal static string SerializeJson(PublishingOverlaySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return JsonSerializer.Serialize(snapshot, JsonOptions);
    }

    internal static string SerializeComparableJson(PublishingOverlaySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var normalized = snapshot with { UpdatedAtUtc = DateTimeOffset.UnixEpoch };
        return JsonSerializer.Serialize(normalized, JsonOptions);
    }
}
