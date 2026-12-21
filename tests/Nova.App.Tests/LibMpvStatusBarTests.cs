using System.Collections.Concurrent;
using System.Text.Json;
using PeerCast.Nova.Playback;
using PeerCast.Nova.Windows;

namespace PeerCast.Nova.App.Tests;

public sealed class LibMpvStatusBarTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"peercast-nova-statusbar-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public void FormatLeftText_FormatsPcrPlayerStyleWithStatsAndFallback()
    {
        var channel = new LibMpvPlaybackChannelStatus(
            ChannelName: "あくえり",
            Format: "FLV",
            Genre: "game",
            Description: "steam-スーパードリフトブレード",
            Comment: "コメント",
            Listeners: 1,
            Relays: 0,
            BitrateKbps: 800,
            Uptime: new TimeSpan(3, 48, 44));
        var videoStats = new LibMpvPlaybackStats(
            VideoWidth: 1280,
            VideoHeight: 720,
            VideoFps: 30.8,
            TotalBitrateBps: 894_000,
            CacheDurationSeconds: 2.0);

        var formatted = LibMpvPlaybackStatusBarFormatter.FormatLeftText(
            "あくえり (FLV)",
            string.Empty,
            channel,
            videoStats,
            fallbackStatsText: null,
            LibMpvLoudnessNormalizationMode.Off);

        Assert.Equal("あくえり (FLV) [game - steam-スーパードリフトブレード] コメント [1/0]  894 kbps (31) 1280x720", formatted);

        var withoutComment = channel with { Comment = null };
        var joinedBrackets = LibMpvPlaybackStatusBarFormatter.FormatLeftText(
            "あくえり (FLV)",
            string.Empty,
            withoutComment,
            videoStats,
            fallbackStatsText: null,
            LibMpvLoudnessNormalizationMode.Off);
        Assert.Equal("あくえり (FLV) [game - steam-スーパードリフトブレード][1/0]  894 kbps (31) 1280x720", joinedBrackets);

        var alreadyBracketed = withoutComment with { Description = "[game - steam]" };
        var noDoubleBracket = LibMpvPlaybackStatusBarFormatter.FormatLeftText(
            "あくえり (FLV)",
            string.Empty,
            alreadyBracketed,
            videoStats: null,
            fallbackStatsText: null,
            LibMpvLoudnessNormalizationMode.Standard);
        Assert.Equal("あくえり (FLV) [game - steam][1/0] [自動音量]  800 kbps", noDoubleBracket);
    }

    [Fact]
    public void FormatLeftText_SanitizesControlCharsDeduplicatesCommentAndPreservesNullChannelFallback()
    {
        var channel = new LibMpvPlaybackChannelStatus(
            ChannelName: "Test\r\nCh",
            Format: "flv",
            Genre: "talk\t",
            Description: "雑談\n配信",
            Comment: "雑談 配信",
            Listeners: 12,
            Relays: null);
        var formatted = LibMpvPlaybackStatusBarFormatter.FormatLeftText(
            "fallback",
            "[追っかけ] ",
            channel,
            new LibMpvPlaybackStats(0, 0, null, null, null),
            fallbackStatsText: null,
            LibMpvLoudnessNormalizationMode.Off);
        Assert.Equal("[追っかけ] Test Ch (flv) [talk - 雑談 配信][12/?]", formatted);

        var legacyFallback = LibMpvPlaybackStatusBarFormatter.FormatLeftText(
            "[録画再生] rec (FLV)",
            "[録画再生] ",
            channel: null,
            videoStats: new LibMpvPlaybackStats(1920, 1080, 60, 4500_000, 1),
            fallbackStatsText: null,
            LibMpvLoudnessNormalizationMode.Strong);
        Assert.Equal("[録画再生] rec (FLV) [自動音量:強]  1920x1080 4500 kbps (60)", legacyFallback);
    }

    [Fact]
    public void FormatRightTimeText_DisplaysUptimeOrClock()
    {
        var now = new DateTime(2026, 12, 20, 2, 45, 10);
        var channel = new LibMpvPlaybackChannelStatus(Uptime: new TimeSpan(3, 48, 44));

        Assert.Equal("03:48:44", LibMpvPlaybackStatusBarFormatter.FormatRightTimeText(channel, preferClock: false, now));
        Assert.Equal("02:45", LibMpvPlaybackStatusBarFormatter.FormatRightTimeText(channel, preferClock: true, now));
        Assert.Equal("02:45", LibMpvPlaybackStatusBarFormatter.FormatRightTimeText(channel: null, preferClock: false, now));
        Assert.Equal("105:02:09", LibMpvPlaybackStatusBarFormatter.FormatUptime(new TimeSpan(105, 2, 9)));
        Assert.Equal("00:00:00", LibMpvPlaybackStatusBarFormatter.FormatUptime(TimeSpan.FromSeconds(-5)));
    }

    [Fact]
    public void FormatTooltipText_ContainsFullDetailsWithoutDynamicSeconds()
    {
        var channel = new LibMpvPlaybackChannelStatus(
            ChannelName: "あくえり",
            Format: "FLV",
            Genre: "game",
            Description: "steam-スーパードリフトブレード",
            Comment: "初見歓迎",
            TrackSummary: "Artist / Song / Album",
            Listeners: 10,
            Relays: 3,
            LocalRelays: 2,
            BitrateKbps: 894,
            Uptime: new TimeSpan(3, 48, 44));
        var tooltip = LibMpvPlaybackStatusBarFormatter.FormatTooltipText(
            "あくえり (FLV)",
            channel,
            new LibMpvPlaybackStats(1280, 720, 30.2, 912_000, 1.5));

        Assert.Contains("あくえり (FLV)", tooltip, StringComparison.Ordinal);
        Assert.Contains("ジャンル: game", tooltip, StringComparison.Ordinal);
        Assert.Contains("詳細: steam-スーパードリフトブレード", tooltip, StringComparison.Ordinal);
        Assert.Contains("コメント: 初見歓迎", tooltip, StringComparison.Ordinal);
        Assert.Contains("トラック: Artist / Song / Album", tooltip, StringComparison.Ordinal);
        Assert.Contains("リスナー / リレー: 10 / 3（ローカルリレー: 2）", tooltip, StringComparison.Ordinal);
        Assert.Contains("映像 / ビットレート: 1280x720 / 894 kbps", tooltip, StringComparison.Ordinal);
        Assert.Contains("時間表示をクリック", tooltip, StringComparison.Ordinal);
        Assert.DoesNotContain("03:48:44", tooltip, StringComparison.Ordinal);
        Assert.DoesNotContain("912", tooltip, StringComparison.Ordinal);
    }

    [Fact]
    public void StatusBarRects_DoNotOverlapAndHideWhenCollapsed()
    {
        var label = LibMpvPlaybackWindowHost.ComputeStatusBarLabelRect(clientWidth: 640, clientHeight: 400, statusTop: 380);
        var clock = LibMpvPlaybackWindowHost.ComputeStatusBarClockRect(clientWidth: 640, clientHeight: 400, statusTop: 380);
        var tip = LibMpvPlaybackWindowHost.ComputeStatusBarTooltipRect(clientWidth: 640, clientHeight: 400, statusTop: 380, hidden: false);

        Assert.True(label.Right > label.Left);
        Assert.True(clock.Right - clock.Left >= 60);
        Assert.True(label.Right <= clock.Left);
        Assert.Equal(380, tip.Top);
        Assert.Equal(400, tip.Bottom);
        Assert.True(tip.Right >= clock.Right);

        var hiddenTip = LibMpvPlaybackWindowHost.ComputeStatusBarTooltipRect(clientWidth: 640, clientHeight: 400, statusTop: 400, hidden: true);
        Assert.Equal(0, hiddenTip.Right);
        Assert.Equal(0, hiddenTip.Bottom);
    }

    [Fact]
    public void WindowState_PersistsStatusBarShowClockWithLegacyFallback()
    {
        var legacy = JsonSerializer.Deserialize<LibMpvPlaybackWindowState>("""{"Volume":75}""")!.Normalized();
        Assert.False(legacy.StatusBarShowClock);

        var defaultState = LibMpvPlaybackWindowState.Default;
        var clockState = defaultState with { StatusBarShowClock = true };
        Assert.NotEqual(defaultState, clockState);
        Assert.NotEqual(defaultState.GetHashCode(), clockState.GetHashCode());

        var json = JsonSerializer.Serialize(clockState);
        var restored = JsonSerializer.Deserialize<LibMpvPlaybackWindowState>(json)!.Normalized();
        Assert.True(restored.StatusBarShowClock);
        Assert.Equal(clockState, restored);
    }

    [Fact]
    public void StatusTooltip_RegistersUpdatesAndMovesOnComCtl32Window()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var icc = new Win32WindowNativeMethods.InitCommonControlsExData
        {
            Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Win32WindowNativeMethods.InitCommonControlsExData>(),
            Icc = 0x000000FF,
        };
        _ = Win32WindowNativeMethods.InitCommonControlsEx(ref icc);

        var owner = Win32WindowNativeMethods.CreateWindowExW(
            0,
            "STATIC",
            string.Empty,
            0x80000000u,
            0,
            0,
            320,
            180,
            0,
            0,
            0,
            0);
        Assert.NotEqual(0, owner);

        nint tooltip = 0;
        try
        {
            tooltip = LibMpvPlaybackWindowHost.CreateConfiguredStatusTooltip(
                instance: 0,
                owner,
                initialText: "初期ツールチップ",
                out var registered);
            Assert.True(registered);
            Assert.NotEqual(0, tooltip);

            var count = Win32WindowNativeMethods.SendMessageW(
                tooltip,
                LibMpvPlaybackWindowHost.TtmGetToolCount,
                0,
                0);
            Assert.Equal(1, count.ToInt32());

            Assert.True(LibMpvPlaybackWindowHost.UpdateStatusTooltipToolRect(
                tooltip,
                owner,
                new Win32WindowNativeMethods.WindowRectangle { Left = 0, Top = 160, Right = 260, Bottom = 180 }));
            Assert.True(LibMpvPlaybackWindowHost.UpdateStatusTooltipTipText(
                tooltip,
                owner,
                "更新後ツールチップ"));
        }
        finally
        {
            if (tooltip != 0 && Win32WindowNativeMethods.IsWindow(tooltip))
            {
                _ = Win32WindowNativeMethods.DestroyWindow(tooltip);
            }

            if (Win32WindowNativeMethods.IsWindow(owner))
            {
                _ = Win32WindowNativeMethods.DestroyWindow(owner);
            }
        }
    }

    [Fact]
    public async Task Launcher_PollsChannelStatusProviderAndForwardsUpdatesToWindow()
    {
        Directory.CreateDirectory(_directory);
        var dllPath = Path.Combine(_directory, "libmpv-2.dll");
        await File.WriteAllBytesAsync(dllPath, [0x4D, 0x5A]);

        var first = new LibMpvPlaybackChannelStatus(ChannelName: "Ch", Format: "FLV", Description: "初期詳細", Listeners: 1, Relays: 0, Uptime: TimeSpan.FromSeconds(10));
        var second = first with { Description = "更新後詳細", Listeners = 5, Relays = 2, Uptime = TimeSpan.FromSeconds(12) };
        var current = first;
        var callCount = 0;

        var client = new FakeStatsClient();
        var window = new FakeStatusWindow();
        var launcher = new LibMpvPlaybackPlayerLauncher(
            dllPath,
            _ => client,
            (_, _, _) => new ValueTask<ILibMpvPlaybackWindow>(window));

        var source = new DailyPlaybackPlayerSource(
            $"http://127.0.0.1:45913/stream/{Guid.NewGuid():N}",
            string.Empty,
            "Ch",
            null,
            PlaybackMediaContainer.FlashVideo)
        {
            ChannelStatusProvider = () =>
            {
                if (Interlocked.Increment(ref callCount) >= 2)
                {
                    return second;
                }

                return current;
            },
        };

        var launchTask = launcher.LaunchAsync(source, CancellationToken.None).AsTask();
        await client.Loaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
        client.Signal(LibMpvPlaybackEvent.FileLoaded);
        await using var lifetime = await launchTask.WaitAsync(TimeSpan.FromSeconds(5));

        for (var i = 0; i < 30 && !window.ReceivedStatuses.Any(s => s?.Description == "更新後詳細"); i++)
        {
            await Task.Delay(50);
        }

        Assert.Contains(window.ReceivedStatuses, s => s?.Description == "初期詳細" && s.Listeners == 1);
        Assert.Contains(window.ReceivedStatuses, s => s?.Description == "更新後詳細" && s.Listeners == 5 && s.Relays == 2);
    }

    private sealed class FakeStatusWindow : ILibMpvPlaybackWindow
    {
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<LibMpvPlaybackChannelStatus?> ReceivedStatuses { get; } = new();
        public uint WindowId => 1;
        public LibMpvPlaybackAudioState AudioState => LibMpvPlaybackAudioState.Default;
        public event Action<LibMpvPlaybackAudioState>? AudioStateChanged { add { } remove { } }
        public Task Closed => _closed.Task;
        public void UpdateChannelStatus(LibMpvPlaybackChannelStatus? status) => ReceivedStatuses.Enqueue(status);

        public ValueTask DisposeAsync()
        {
            _closed.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeStatsClient : ILibMpvPlaybackClient
    {
        private readonly BlockingCollection<LibMpvPlaybackEvent> _events = new();
        public TaskCompletionSource Loaded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Signal(LibMpvPlaybackEvent @event) => _events.Add(@event);

        public void LoadFile(string url, PlaybackMediaContainer container, uint windowId, LibMpvPlaybackAudioState audio, bool lowLatency) =>
            Loaded.TrySetResult();

        public LibMpvPlaybackEvent WaitForEvent() => _events.Take();
        public LibMpvPlaybackStats? TryReadStats() => null;
        public void SetVolume(int volume) { }
        public void SetMuted(bool muted) { }
        public void SetPaused(bool paused) { }
        public void SetSpeed(double speed) { }
        public void ShowOsdText(string text, int durationMs) { }
        public bool SaveScreenshot(string filePath) => false;
        public void SetVideoAdjustment(LibMpvVideoAdjustment adjustment) { }
        public void Wakeup() => _events.Add(LibMpvPlaybackEvent.Ended);
        public void Dispose() => _events.Dispose();
    }
}
