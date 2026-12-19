using PeerCast.Nova.Playback.Bbs;
using PeerCast.Nova.Windows;

namespace PeerCast.Nova.App;

internal interface ILibMpvPlaybackWindow : IAsyncDisposable
{
    uint WindowId { get; }
    LibMpvPlaybackAudioState AudioState { get; }
    LibMpvLoudnessNormalizationMode LoudnessNormalization => LibMpvLoudnessNormalizationMode.Off;
    LibMpvHardwareDecodeMode HardwareDecodeMode => LibMpvHardwareDecodeMode.AutoSafe;
    string? ScreenshotOutputDirectory => null;
    bool EffectiveMuted => AudioState.Muted;
    bool RestoredChannelVolume => false;
    PlaybackBbsSession? BbsSession => null;
    bool BbsCommentOverlayEnabled => true;
    BbsNgFilter BbsNgFilter => BbsNgFilter.Empty;
    event Action<LibMpvPlaybackAudioState>? AudioStateChanged;
    event Action<LibMpvLoudnessNormalizationMode>? LoudnessNormalizationChanged { add { } remove { } }
    event Action? ScreenshotRequested { add { } remove { } }
    event Action<bool>? PauseChanged { add { } remove { } }
    event Action<double>? SpeedChanged { add { } remove { } }
    event Action? ReloadRequested { add { } remove { } }
    event Action<double>? SeekRequested { add { } remove { } }
    event Action<double>? SeekAbsoluteRequested { add { } remove { } }
    event Action? SeekToStartRequested { add { } remove { } }
    event Action? JumpToLiveRequested { add { } remove { } }
    event Action<TimeSpan, TimeSpan>? ClipExportRequested { add { } remove { } }
    void SetClipExportInProgress(bool inProgress) { }
    Func<(IReadOnlyList<LibMpvAudioDevice> Devices, string? CurrentDevice)>? AudioDevicesProvider { get => null; set { } }
    event Action<string>? AudioDeviceSelected { add { } remove { } }
    event Action<LibMpvVideoAdjustment, string>? VideoAdjustmentChanged { add { } remove { } }
    event Action<double>? AudioDelayChanged { add { } remove { } }
    event Action<LibMpvVideoTransform, string>? VideoTransformChanged { add { } remove { } }
    event Action<LibMpvHardwareDecodeMode>? HardwareDecodeModeChanged { add { } remove { } }
    event Action? ScreenshotClipboardRequested { add { } remove { } }
    event Action<bool>? EffectiveMuteChanged { add { } remove { } }
    event Action<string, int>? OsdMessageRequested { add { } remove { } }
    void UpdateStatusStats(string? statsText) { }
    void UpdateChannelStatus(LibMpvPlaybackChannelStatus? status) { }
    void UpdateVideoStats(LibMpvPlaybackStats stats) { }
    void UpdateTimeshiftProgress(double positionSeconds, double durationSeconds, double? cacheEndSeconds, bool isRecordingActive, bool? isPaused) { }
    Task Closed { get; }
}

internal sealed class LibMpvPlaybackAudioSessionStore
{
    private readonly object _sync = new();
    private LibMpvPlaybackAudioState _state;

    public LibMpvPlaybackAudioSessionStore(LibMpvPlaybackAudioState? initialState = null)
    {
        _state = (initialState ?? LibMpvPlaybackAudioState.Default).Normalized();
    }

    public LibMpvPlaybackAudioState Current
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public void Update(LibMpvPlaybackAudioState state)
    {
        var normalized = state.Normalized();
        lock (_sync)
        {
            _state = normalized;
        }
    }
}
