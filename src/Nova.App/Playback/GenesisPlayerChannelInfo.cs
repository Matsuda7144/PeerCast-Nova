using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Network.Pcp;
using PeerCast.Nova.Playback;
using PeerCast.Nova.Windows;

namespace PeerCast.Nova.App;

internal static class GenesisPlayerChannelInfo
{
    internal static PcpPlayerChannelInfo Create(GenesisChannelItem catalog, ChannelStatusSnapshot? status,
        PcpPlayerPeerCounts? peers, TimeSpan uptime, TimeSpan catalogAge)
    {
        var m = status?.Metadata ?? ChannelMetadataSnapshot.Empty;
        var track = m.Track ?? CreateCatalogTrack(catalog);
        var metadata = new ChannelMetadataSnapshot(
            m.Name ?? catalog.Name,
            m.Genre ?? catalog.Genre,
            m.Description ?? catalog.Detail ?? catalog.Description,
            GenesisContactUrl.Normalize(m.ContactUrl ?? catalog.ContactUrl),
            m.ContentType ?? catalog.Type,
            m.BitrateKbps ?? (catalog.BitrateKbps is >= 0 ? catalog.BitrateKbps : null),
            m.StreamType,
            m.Comment ?? catalog.Comment,
            m.StreamExtension,
            track is null ? null : track with { ContactUrl = GenesisContactUrl.Normalize(track.ContactUrl) });
        var effectiveUptime = catalog.Uptime is { } broadcastUptime && broadcastUptime >= TimeSpan.Zero
            ? broadcastUptime + (catalogAge > TimeSpan.Zero ? catalogAge : TimeSpan.Zero)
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
