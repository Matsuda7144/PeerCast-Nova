using System.Diagnostics;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Network.Pcp;
using PeerCast.Nova.Playback;
using PeerCast.Nova.Windows;

namespace PeerCast.Nova.App;

internal static class GenesisPlayerChannelInfo
{
    private static readonly TimeSpan UptimeResetThreshold = TimeSpan.FromMinutes(2);

    internal readonly record struct BroadcastUptimeAnchor(TimeSpan BaseUptime, long AnchorTimestamp);

    internal static BroadcastUptimeAnchor? ReconcileUptimeAnchor(
        BroadcastUptimeAnchor? current,
        TimeSpan? updatedUptime,
        long nowTimestamp)
    {
        if (updatedUptime is not { } candidate || candidate < TimeSpan.Zero)
        {
            return current;
        }

        if (current is not { } existing)
        {
            return new BroadcastUptimeAnchor(candidate, nowTimestamp);
        }

        var elapsed = Stopwatch.GetElapsedTime(existing.AnchorTimestamp, nowTimestamp);
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        var estimated = existing.BaseUptime + elapsed;
        if (candidate > estimated || estimated - candidate >= UptimeResetThreshold)
        {
            return new BroadcastUptimeAnchor(candidate, nowTimestamp);
        }

        // YP index.txt は分単位（秒切り捨て）のため、軽微な逆行では秒アンカーを維持して巻き戻りを防ぐ。
        return existing;
    }

    internal static TimeSpan? ResolveElapsedUptime(BroadcastUptimeAnchor? anchor, long nowTimestamp)
    {
        if (anchor is not { } existing || existing.BaseUptime < TimeSpan.Zero)
        {
            return null;
        }

        var elapsed = Stopwatch.GetElapsedTime(existing.AnchorTimestamp, nowTimestamp);
        return existing.BaseUptime + (elapsed > TimeSpan.Zero ? elapsed : TimeSpan.Zero);
    }

    internal static PcpPlayerChannelInfo Create(GenesisChannelItem catalog, ChannelStatusSnapshot? status,
        PcpPlayerPeerCounts? peers, TimeSpan uptime, TimeSpan catalogAge, TimeSpan? broadcastUptime = null)
    {
        var m = status?.Metadata ?? ChannelMetadataSnapshot.Empty;
        var track = m.Track ?? CreateCatalogTrack(catalog);
        var fallbackDescription = HasStructuredCatalogFields(catalog) ? catalog.Detail : catalog.Description;
        var metadata = new ChannelMetadataSnapshot(
            m.Name ?? catalog.Name,
            m.Genre ?? catalog.Genre,
            m.Description ?? fallbackDescription,
            GenesisContactUrl.Normalize(m.ContactUrl ?? catalog.ContactUrl),
            m.ContentType ?? catalog.Type,
            m.BitrateKbps ?? (catalog.BitrateKbps is >= 0 ? catalog.BitrateKbps : null),
            m.StreamType,
            m.Comment ?? catalog.Comment,
            m.StreamExtension,
            track is null ? null : track with { ContactUrl = GenesisContactUrl.Normalize(track.ContactUrl) });
        var effectiveUptime = broadcastUptime is { } resolved && resolved >= TimeSpan.Zero
            ? resolved
            : catalog.Uptime is { } rawBroadcastUptime && rawBroadcastUptime >= TimeSpan.Zero
                ? rawBroadcastUptime + (catalogAge > TimeSpan.Zero ? catalogAge : TimeSpan.Zero)
                : uptime;
        var freshCatalog = catalogAge <= TimeSpan.FromMinutes(2);
        return new(metadata)
        {
            Uptime = effectiveUptime,
            State = status?.State ?? ChannelSessionState.Connecting,
            Hosts = peers?.Hosts ?? 0,
            Listeners = peers?.Listeners ?? (freshCatalog && catalog.Listeners is >= 0 ? catalog.Listeners : null),
            Relays = peers?.Relays ?? (freshCatalog && catalog.Relays is >= 0 ? catalog.Relays : null),
            LocalRelays = peers?.LocalRelays ?? 0,
        };
    }

    private static bool HasStructuredCatalogFields(GenesisChannelItem catalog) =>
        !string.IsNullOrWhiteSpace(catalog.Genre) ||
        !string.IsNullOrWhiteSpace(catalog.Detail) ||
        !string.IsNullOrWhiteSpace(catalog.Comment) ||
        !string.IsNullOrWhiteSpace(catalog.TrackArtist) ||
        !string.IsNullOrWhiteSpace(catalog.TrackTitle) ||
        !string.IsNullOrWhiteSpace(catalog.TrackAlbum) ||
        !string.IsNullOrWhiteSpace(catalog.TrackContactUrl);

    internal static LibMpvPlaybackChannelStatus ToLibMpvChannelStatus(
        PcpPlayerChannelInfo info,
        PlaybackMediaContainer container)
    {
        ArgumentNullException.ThrowIfNull(info);
        var m = info.Metadata;
        var format = !string.IsNullOrWhiteSpace(m.ContentType)
            ? m.ContentType.Trim().ToUpperInvariant()
            : container == PlaybackMediaContainer.FragmentedMp4
                ? "fMP4"
                : "FLV";
        var trackSummary = BuildTrackSummary(m.Track);
        return new LibMpvPlaybackChannelStatus(
            ChannelName: m.Name,
            Format: format,
            Genre: m.Genre,
            Description: m.Description,
            Comment: m.Comment,
            TrackSummary: trackSummary,
            Listeners: info.Listeners,
            Relays: info.Relays,
            LocalRelays: info.LocalRelays,
            BitrateKbps: m.BitrateKbps,
            Uptime: info.Uptime);
    }

    private static ChannelTrackMetadataSnapshot? CreateCatalogTrack(GenesisChannelItem catalog)
    {
        if (string.IsNullOrWhiteSpace(catalog.TrackTitle) &&
            string.IsNullOrWhiteSpace(catalog.TrackArtist) &&
            string.IsNullOrWhiteSpace(catalog.TrackAlbum) &&
            string.IsNullOrWhiteSpace(catalog.TrackContactUrl))
        {
            return null;
        }

        return new ChannelTrackMetadataSnapshot(
            catalog.TrackTitle,
            null,
            catalog.TrackAlbum,
            catalog.TrackArtist,
            catalog.TrackContactUrl);
    }

    private static string? BuildTrackSummary(ChannelTrackMetadataSnapshot? track)
    {
        if (track is null)
        {
            return null;
        }

        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(track.Creator))
        {
            parts.Add(track.Creator.Trim());
        }

        if (!string.IsNullOrWhiteSpace(track.Title))
        {
            parts.Add(track.Title.Trim());
        }

        if (!string.IsNullOrWhiteSpace(track.Album))
        {
            parts.Add(track.Album.Trim());
        }

        return parts.Count == 0 ? null : string.Join(" / ", parts);
    }
}
