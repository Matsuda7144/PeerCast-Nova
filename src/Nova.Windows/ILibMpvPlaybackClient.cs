using PeerCast.Nova.Playback;

namespace PeerCast.Nova.Windows;

internal sealed record LibMpvAudioDevice(string Name, string Description);

internal enum LibMpvPlaybackEvent
{
    Other,
    FileLoaded,
    Ended,
}

internal interface ILibMpvPlaybackClient : IDisposable
{
    void LoadFile(string streamUrl, PlaybackMediaContainer container, uint windowId, LibMpvPlaybackAudioState initialAudio, bool lowLatency);
    void LoadFile(string streamUrl, PlaybackMediaContainer container, uint windowId, LibMpvPlaybackAudioState initialAudio, bool lowLatency, bool isTimeshift) =>
        LoadFile(streamUrl, container, windowId, initialAudio, lowLatency);
    void SetVolume(int volume);
    void SetMuted(bool muted);
    bool SetLoudnessNormalization(LibMpvLoudnessNormalizationMode mode) => false;
    void SetPaused(bool paused);
    void SetSpeed(double speed);
    void Reload() { }
    void ReloadUrl(string streamUrl) { }
    void SeekRelative(double seconds) { }
    void SeekAbsolute(double seconds) { }
    IReadOnlyList<LibMpvAudioDevice> GetAudioDevices() => [];
    string? GetCurrentAudioDevice() => null;
    void SetAudioDevice(string deviceName) { }
    void ShowOsdText(string text, int durationMs);
    bool SaveScreenshot(string filePath);
    void SetVideoAdjustment(LibMpvVideoAdjustment adjustment);
    LibMpvPlaybackStats? TryReadStats();
    LibMpvPlaybackEvent WaitForEvent();
    void Wakeup();
}

internal sealed class LibMpvPlaybackException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);
