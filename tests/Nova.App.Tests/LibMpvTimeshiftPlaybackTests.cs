using System.Threading.Channels;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Playback;
using PeerCast.Nova.Windows;

namespace PeerCast.Nova.App.Tests;

public sealed class LibMpvTimeshiftPlaybackTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "PeerCast-Nova-LibMpvTimeshiftPlaybackTests",
        Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("http://127.0.0.1:45913/timeshift/531dc8dfc7fb42928ac2c0a626517a87", PlaybackMediaContainer.FlashVideo, true)]
    [InlineData("http://127.0.0.1:45913/timeshift/531dc8dfc7fb42928ac2c0a626517a87?startMs=12000", PlaybackMediaContainer.FlashVideo, true)]
    [InlineData("http://127.0.0.1:45913/timeshift/531dc8dfc7fb42928ac2c0a626517a87?live=1", PlaybackMediaContainer.FlashVideo, true)]
    [InlineData("http://127.0.0.1:45913/timeshift/531dc8dfc7fb42928ac2c0a626517a87?startMs=-1", PlaybackMediaContainer.FlashVideo, false)]
    [InlineData("http://127.0.0.1:45913/timeshift/531dc8dfc7fb42928ac2c0a626517a87?other=1", PlaybackMediaContainer.FlashVideo, false)]
    [InlineData("http://127.0.0.1:45913/timeshift/00000000000000000000000000000000", PlaybackMediaContainer.FlashVideo, false)]
    [InlineData("http://example.test:45913/timeshift/531dc8dfc7fb42928ac2c0a626517a87", PlaybackMediaContainer.FlashVideo, false)]
    [InlineData("http://127.0.0.1:45913/timeshift/531dc8dfc7fb42928ac2c0a626517a87", PlaybackMediaContainer.FragmentedMp4, false)]
    public void IsTimeshiftLoopbackStreamValidatesUrlAndContainer(string url, PlaybackMediaContainer container, bool expected)
    {
        Assert.Equal(expected, LibMpvPlaybackPlayerLauncher.IsTimeshiftLoopbackStream(url, container));
    }

    [Fact]
    public void StartupOptionsEnableLargeSeekableCacheInTimeshiftMode()
    {
        var applied = new List<(string Name, string Value)>();
        LibMpvPlaybackClient.SetStartupOptions(
            (name, value) => applied.Add((name, value)),
            PlaybackMediaContainer.FlashVideo,
            42,
            new(80, Muted: false),
            lowLatency: true,
            isTimeshift: true);

        Assert.Contains(("cache", "yes"), applied);
        Assert.Contains(("force-seekable", "yes"), applied);
        Assert.Contains(("demuxer-max-bytes", "256MiB"), applied);
        Assert.Contains(("demuxer-max-back-bytes", "256MiB"), applied);
        Assert.Contains(("demuxer-readahead-secs", "3600"), applied);
        Assert.Contains(("keep-open", "yes"), applied);
        Assert.DoesNotContain(applied, pair => pair.Name == "cache-secs");
    }

    [Fact]
    public void TimeshiftWindowHelpersFormatClockAndConvertSeekCoordinates()
    {
        Assert.Equal("0:00", LibMpvPlaybackWindowHost.FormatTimeshiftClock(0));
        Assert.Equal("3:05", LibMpvPlaybackWindowHost.FormatTimeshiftClock(185));
        Assert.Equal("1:02:03", LibMpvPlaybackWindowHost.FormatTimeshiftClock(3723));
        Assert.Equal("0:00", LibMpvPlaybackWindowHost.FormatTimeshiftClock(double.NaN));

        Assert.Equal(0.0, LibMpvPlaybackWindowHost.CalculateSeekSecondsFromX(50, 100, 300, 120));
        Assert.Equal(60.0, LibMpvPlaybackWindowHost.CalculateSeekSecondsFromX(200, 100, 300, 120));
        Assert.Equal(120.0, LibMpvPlaybackWindowHost.CalculateSeekSecondsFromX(400, 100, 300, 120));
    }

    [Fact]
    public async Task LauncherRoutesTimeshiftSeekStartAndLiveCommandsToClient()
    {
        Directory.CreateDirectory(_directory);
        var dllPath = Path.Combine(_directory, "libmpv-2.dll");
        await File.WriteAllBytesAsync(dllPath, [0x4D, 0x5A]);

        var client = new MockTimeshiftClient { Stats = new(1280, 720, 30, 2000_000, 10, TimePositionSeconds: 15, CacheEndSeconds: 60, IsPaused: false) };
        var window = new MockTimeshiftWindow();
        var launcher = new LibMpvPlaybackPlayerLauncher(
            dllPath,
            _ => client,
            (_, _, _) => new ValueTask<ILibMpvPlaybackWindow>(window));

        var sid = Guid.NewGuid();
        var baseUrl = $"http://127.0.0.1:45913/timeshift/{sid:N}";
        var source = new DailyPlaybackPlayerSource(
            baseUrl,
            string.Empty,
            "TimeshiftTest",
            null)
        {
            IsTimeshift = true,
            TimeshiftDurationSecondsProvider = () => 120.0,
            TimeshiftRecordingActiveProvider = () => true,
            TimeshiftSeekUrlBuilder = ms => $"{baseUrl}?startMs={ms}",
            TimeshiftLiveUrlBuilder = () => $"{baseUrl}?live=1",
        };

        var launchTask = launcher.LaunchAsync(source, CancellationToken.None).AsTask();
        await client.Loaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
        client.Signal(LibMpvPlaybackEvent.FileLoaded);
        await using var lifetime = await launchTask.WaitAsync(TimeSpan.FromSeconds(5));

        // Stats 更新で CacheEndSeconds=60 が取り込まれるのを待つ
        for (var i = 0; i < 20 && window.ProgressUpdates == 0; i++)
        {
            await Task.Delay(50);
        }

        // キャッシュ範囲内 (30秒) → SeekAbsolute
        window.RaiseSeekAbsolute(30.0);
        Assert.Contains(30.0, client.AbsoluteSeeks);

        // キャッシュ範囲外 (95秒) → ReloadUrl(?startMs=95000)
        window.RaiseSeekAbsolute(95.0);
        Assert.Contains($"{baseUrl}?startMs=95000", client.ReloadUrls);

        // 頭出し (streamBaseSeconds が 95秒になっているので ?startMs=0 へリロード)
        window.RaiseSeekToStart();
        Assert.Contains($"{baseUrl}?startMs=0", client.ReloadUrls);

        // 最新位置へ移動
        window.RaiseJumpToLive();
        Assert.Contains($"{baseUrl}?live=1", client.ReloadUrls);
        Assert.Contains(false, client.PausedCalls);
        Assert.Contains(1.0, client.SpeedCalls);
    }

    [Fact]
    public async Task LauncherSupportsLocalRecordedFilePlaybackWithObservedDuration()
    {
        Directory.CreateDirectory(_directory);
        var dllPath = Path.Combine(_directory, "libmpv-2.dll");
        await File.WriteAllBytesAsync(dllPath, [0x4D, 0x5A]);
        var recordedFile = Path.Combine(_directory, "recorded.flv");
        await File.WriteAllBytesAsync(recordedFile, [0x46, 0x4C, 0x56]);
        var recordedMp4File = Path.Combine(_directory, "recorded.mp4");
        await File.WriteAllBytesAsync(recordedMp4File, [0x00, 0x00, 0x00, 0x18]);

        Assert.True(LibMpvPlaybackPlayerLauncher.IsLocalRecordedFilePath(recordedFile));
        Assert.True(LibMpvPlaybackPlayerLauncher.IsLocalRecordedFilePath(recordedMp4File));
        Assert.False(LibMpvPlaybackPlayerLauncher.IsLocalRecordedFilePath(Path.Combine(_directory, "recorded.txt")));
        Assert.False(LibMpvPlaybackPlayerLauncher.IsLocalRecordedFilePath(Path.Combine(_directory, "missing.flv")));

        var client = new MockTimeshiftClient
        {
            Stats = new(1280, 720, 30, 2000_000, 10, TimePositionSeconds: 12, CacheEndSeconds: 180, IsPaused: false, DurationSeconds: 180.0),
        };
        var window = new MockTimeshiftWindow();
        var launcher = new LibMpvPlaybackPlayerLauncher(
            dllPath,
            _ => client,
            (_, _, _) => new ValueTask<ILibMpvPlaybackWindow>(window));

        var source = new DailyPlaybackPlayerSource(
            recordedFile,
            string.Empty,
            "RecordedShow",
            null)
        {
            IsLocalRecordedFile = true,
            TimeshiftRecordingActiveProvider = static () => false,
        };

        var launchTask = launcher.LaunchAsync(source, CancellationToken.None).AsTask();
        await client.Loaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
        client.Signal(LibMpvPlaybackEvent.FileLoaded);
        await using var lifetime = await launchTask.WaitAsync(TimeSpan.FromSeconds(5));

        for (var i = 0; i < 20 && window.ProgressUpdates == 0; i++)
        {
            await Task.Delay(50);
        }

        Assert.True(window.ProgressUpdates > 0);
        Assert.Equal(180.0, window.LastDurationSeconds);
        window.RaiseSeekAbsolute(45.0);
        Assert.Contains(45.0, client.AbsoluteSeeks);
    }

    [Fact]
    public async Task ControllerHandlesUnavailableLibMpvMissingAndActiveTimeshiftSession()
    {
        Directory.CreateDirectory(_directory);
        var recordingPath = Path.Combine(_directory, "active.flv");
        var channelId = new ChannelId(Guid.NewGuid());
        await using var composition = new PcpRecordingRuntimeComposition(_directory);
        var sharedRuntime = new GenesisSharedPcpPlaybackRuntime(composition);

        var controllerNoMpv = new NovaDailyHttpFlvPlaybackController(
            () => new FakeLauncher(),
            static _ => { },
            static _ => { },
            composition,
            sharedRuntime,
            createTimeshiftPlayerLauncher: () => null);

        Assert.False(controllerNoMpv.CanStartTimeshift(channelId));
        var unavailable = await controllerNoMpv.StartTimeshiftAsync(channelId, "Ch1", null);
        Assert.Equal(GenesisTimeshiftPlaybackCommandKind.Unavailable, unavailable.Kind);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch
            {
            }
        }

        GC.SuppressFinalize(this);
    }

    private sealed class FakeLauncher : IDailyPlaybackPlayerLauncher
    {
        public void ValidateConfiguration() { }
        public ValueTask<IDailyPlaybackPlayerLifetime> LaunchAsync(DailyPlaybackPlayerSource source, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class MockTimeshiftClient : ILibMpvPlaybackClient
    {
        private readonly Channel<LibMpvPlaybackEvent> _events = Channel.CreateUnbounded<LibMpvPlaybackEvent>();
        public TaskCompletionSource Loaded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public LibMpvPlaybackStats? Stats { get; set; }
        public List<double> AbsoluteSeeks { get; } = [];
        public List<string> ReloadUrls { get; } = [];
        public List<bool> PausedCalls { get; } = [];
        public List<double> SpeedCalls { get; } = [];

        public void Signal(LibMpvPlaybackEvent evt) => _events.Writer.TryWrite(evt);
        public void LoadFile(string streamUrl, PlaybackMediaContainer container, uint windowId, LibMpvPlaybackAudioState initialAudio, bool lowLatency) =>
            Loaded.TrySetResult();
        public void LoadFile(string streamUrl, PlaybackMediaContainer container, uint windowId, LibMpvPlaybackAudioState initialAudio, bool lowLatency, bool isTimeshift) =>
            Loaded.TrySetResult();
        public void SetVolume(int volume) { }
        public void SetMuted(bool muted) { }
        public void SetPaused(bool paused) => PausedCalls.Add(paused);
        public void SetSpeed(double speed) => SpeedCalls.Add(speed);
        public void SeekAbsolute(double seconds) => AbsoluteSeeks.Add(seconds);
        public void ReloadUrl(string streamUrl) => ReloadUrls.Add(streamUrl);
        public void ShowOsdText(string text, int durationMs) { }
        public bool SaveScreenshot(string filePath) => false;
        public void SetVideoAdjustment(LibMpvVideoAdjustment adjustment) { }
        public LibMpvPlaybackStats? TryReadStats() => Stats;
        public LibMpvPlaybackEvent WaitForEvent()
        {
            try
            {
                return _events.Reader.ReadAsync().AsTask().GetAwaiter().GetResult();
            }
            catch (ChannelClosedException)
            {
                return LibMpvPlaybackEvent.Ended;
            }
        }
        public void Wakeup() => _events.Writer.TryWrite(LibMpvPlaybackEvent.Ended);
        public void Dispose() => _events.Writer.TryComplete();
    }

    private sealed class MockTimeshiftWindow : ILibMpvPlaybackWindow
    {
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public uint WindowId => 123;
        public LibMpvPlaybackAudioState AudioState => LibMpvPlaybackAudioState.Default;
        public int ProgressUpdates { get; private set; }
        public double LastDurationSeconds { get; private set; }
        public event Action<LibMpvPlaybackAudioState>? AudioStateChanged { add { } remove { } }
        public event Action<double>? SeekAbsoluteRequested;
        public event Action? SeekToStartRequested;
        public event Action? JumpToLiveRequested;
        public Task Closed => _closed.Task;

        public void RaiseSeekAbsolute(double seconds) => SeekAbsoluteRequested?.Invoke(seconds);
        public void RaiseSeekToStart() => SeekToStartRequested?.Invoke();
        public void RaiseJumpToLive() => JumpToLiveRequested?.Invoke();

        public void UpdateTimeshiftProgress(double positionSeconds, double durationSeconds, double? cacheEndSeconds, bool isRecordingActive, bool? isPaused)
        {
            ProgressUpdates++;
            LastDurationSeconds = durationSeconds;
        }

        public ValueTask DisposeAsync()
        {
            _closed.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }
}
