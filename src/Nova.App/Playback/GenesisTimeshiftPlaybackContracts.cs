using PeerCast.Nova.Core.Channels;

namespace PeerCast.Nova.App;

internal enum GenesisTimeshiftPlaybackCommandKind
{
    Started,
    Unavailable,
    LibMpvUnavailable,
    Failed,
}

internal sealed record GenesisTimeshiftPlaybackCommandOutcome(
    GenesisTimeshiftPlaybackCommandKind Kind,
    string? ErrorMessage = null);

internal interface IGenesisTimeshiftPlaybackController
{
    bool CanStartTimeshift(ChannelId channelId);

    ValueTask<GenesisTimeshiftPlaybackCommandOutcome> StartTimeshiftAsync(
        ChannelId channelId,
        string? channelName,
        string? contactUrl,
        CancellationToken cancellationToken = default);
}
