using PeerCast.Nova.Playback;
using PeerCast.Nova.Windows;

namespace PeerCast.Nova.App;

internal sealed record DailyPlaybackPlayerSource(
    string StreamUrl,
    string PlaylistUrl,
    string? ChannelName,
    string? ContactUrl,
    PlaybackMediaContainer Container = PlaybackMediaContainer.FlashVideo)
{
    public bool IsTimeshift { get; init; }
    public bool IsLocalRecordedFile { get; init; }
    public Func<double>? TimeshiftDurationSecondsProvider { get; init; }
    public Func<bool>? TimeshiftRecordingActiveProvider { get; init; }
    public Func<uint, string>? TimeshiftSeekUrlBuilder { get; init; }
    public Func<string>? TimeshiftLiveUrlBuilder { get; init; }
    public Func<TimeSpan, TimeSpan, CancellationToken, ValueTask<LibMpvClipExportResult>>? ClipExportHandler { get; init; }
    public string? ClipOutputDirectory { get; init; }
    public Func<LibMpvPlaybackChannelStatus?>? ChannelStatusProvider { get; init; }
}

internal interface IDailyPlaybackPlayerLauncher
{
    void ValidateConfiguration();

    ValueTask<IDailyPlaybackPlayerLifetime> LaunchAsync(
        DailyPlaybackPlayerSource source,
        CancellationToken cancellationToken);
}

internal interface IDailyPlaybackPlayerLifetime : IAsyncDisposable
{
    Task Completion { get; }
}
