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

internal interface IGenesisRecordedFileOperationsController
{
    bool CanPlayRecordedFileInInternalPlayer();

    ValueTask<GenesisTimeshiftPlaybackCommandOutcome> StartRecordedFilePlaybackAsync(
        string filePath,
        string? displayTitle,
        CancellationToken cancellationToken = default);

    ValueTask<GenesisRecordingPromoteResult> PromoteTimeshiftToPermanentAsync(
        string filePath,
        CancellationToken cancellationToken = default);

    ValueTask<GenesisRecordingLibraryExcludeResult> RemoveFromLibraryAsync(
        string filePath,
        CancellationToken cancellationToken = default);

    ValueTask<GenesisRecordingRemuxResult> RemuxRecordedFileToMp4Async(
        string filePath,
        CancellationToken cancellationToken = default);
}
