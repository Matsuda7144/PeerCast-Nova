using System.Threading.Channels;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Playback;
using PeerCast.Nova.Playback.Bbs;
using PeerCast.Nova.Windows;

namespace PeerCast.Nova.App.Tests;

public sealed class LibMpvPlaybackPlayerLauncherTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);
    private static readonly DailyPlaybackPlayerSource Source = new(
        "http://127.0.0.1:45913/stream/531dc8dfc7fb42928ac2c0a626517a87",
        "http://127.0.0.1:45913/pls/531dc8dfc7fb42928ac2c0a626517a87.pls",
        "FLV test channel",
        null);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task WaitsForWindowAndFileLoadedThenCleansUpOnStopOrWindowClose(bool closeByUser, bool lowLatency)
    {
        using var dll = new TestLibrary();
        using var timeout = new CancellationTokenSource(TestTimeout);
        var client = new ControlledClient();
        var window = new ControlledWindow(() => Assert.Equal(1, client.DisposeCount));
        var windowReady = new TaskCompletionSource<ILibMpvPlaybackWindow>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var selectedDll = new TaskCompletionSource<string>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var launcher = new LibMpvPlaybackPlayerLauncher(dll.Path,
            path =>
            {
                selectedDll.SetResult(path);
                return client;
            },
            token => new(windowReady.Task.WaitAsync(token)),
            lowLatency: lowLatency);

        var launching = launcher.LaunchAsync(Source, timeout.Token).AsTask();
        var loadedBeforeWindow = selectedDll.Task.IsCompleted;
        windowReady.SetResult(window);
        var load = await client.Loaded.Task.WaitAsync(timeout.Token);
        var completedBeforeFileLoaded = launching.IsCompleted;
        client.Signal(LibMpvPlaybackEvent.FileLoaded);

        await using var player = await launching.WaitAsync(timeout.Token);
        Assert.False(loadedBeforeWindow);
        Assert.False(completedBeforeFileLoaded);
        Assert.Equal(dll.Path, await selectedDll.Task.WaitAsync(timeout.Token));
        Assert.Equal((Source.StreamUrl, PlaybackMediaContainer.FlashVideo, window.WindowId, lowLatency), load);

        if (closeByUser)
        {
            window.Close();
            await player.Completion.WaitAsync(timeout.Token);
        }
        else
        {
            await player.DisposeAsync().AsTask().WaitAsync(timeout.Token);
        }

        Assert.Equal(1, client.DisposeCount);
        Assert.Equal(1, window.DisposeCount);
    }

    [Fact]
    public async Task StatsPollingWaitsUntilFileLoadedBeforeReadingMpvProperties()
    {
        using var dll = new TestLibrary();
        using var timeout = new CancellationTokenSource(TestTimeout);
        var client = new ControlledClient();
        var window = new ControlledWindow(() => Assert.Equal(1, client.DisposeCount));
        var launcher = new LibMpvPlaybackPlayerLauncher(dll.Path, _ => client, _ => new(window));

        var launching = launcher.LaunchAsync(Source, timeout.Token).AsTask();
        await client.Loaded.Task.WaitAsync(timeout.Token);

        // FileLoaded 前に 250ms 待機しても同期 mpv_get_property（TryReadStats）が呼ばれないこと。
        await Task.Delay(250, timeout.Token);
        Assert.Equal(0, client.StatsReadCount);

        client.Signal(LibMpvPlaybackEvent.FileLoaded);
        await using var player = await launching.WaitAsync(timeout.Token);
        await client.StatsRead.Task.WaitAsync(timeout.Token);
        Assert.True(client.StatsReadCount >= 1);
    }

    [Fact]
    public async Task CancellationDuringStreamOpenWakesClientAndReleasesWindow()
    {
        using var dll = new TestLibrary();
        using var cancellation = new CancellationTokenSource();
        var client = new ControlledClient();
        var window = new ControlledWindow(() => Assert.Equal(1, client.DisposeCount));
        var launcher = new LibMpvPlaybackPlayerLauncher(dll.Path, _ => client, _ => new(window));

        var launching = launcher.LaunchAsync(Source, cancellation.Token).AsTask();
        try
        {
            await client.Loaded.Task.WaitAsync(TestTimeout);
        }
        finally
        {
            cancellation.Cancel();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => launching.WaitAsync(TestTimeout));
        Assert.Equal(1, client.DisposeCount);
        Assert.Equal(1, window.DisposeCount);
    }

    [Fact]
    public async Task NativeLoadFailurePropagatesAndClosesWindow()
    {
        using var dll = new TestLibrary();
        var window = new ControlledWindow(static () => { });
        var failure = new LibMpvPlaybackException("libmpv initialization failed.");
        var launcher = new LibMpvPlaybackPlayerLauncher(dll.Path, _ => throw failure, _ => new(window));

        var error = await Assert.ThrowsAsync<LibMpvPlaybackException>(
            () => launcher.LaunchAsync(Source, CancellationToken.None).AsTask().WaitAsync(TestTimeout));

        Assert.Same(failure, error);
        Assert.Equal(1, window.DisposeCount);
    }

    [Theory]
    [InlineData("http://example.test:45913/stream/531dc8dfc7fb42928ac2c0a626517a87", PlaybackMediaContainer.FlashVideo)]
    [InlineData("http://127.0.0.1:45913/pls/531dc8dfc7fb42928ac2c0a626517a87.pls", PlaybackMediaContainer.FlashVideo)]
    [InlineData("http://127.0.0.1:45913/fmp4/531dc8dfc7fb42928ac2c0a626517a87", PlaybackMediaContainer.FlashVideo)]
    [InlineData("http://127.0.0.1:45913/stream/531dc8dfc7fb42928ac2c0a626517a87", PlaybackMediaContainer.FragmentedMp4)]
    [InlineData("http://127.0.0.1:45913/fmp4/00000000000000000000000000000000", PlaybackMediaContainer.FragmentedMp4)]
    [InlineData("http://127.0.0.1:45913/fmp4/531dc8dfc7fb42928ac2c0a626517a87?start=0", PlaybackMediaContainer.FragmentedMp4)]
    [InlineData("http://127.1:45913/fmp4/531dc8dfc7fb42928ac2c0a626517a87", PlaybackMediaContainer.FragmentedMp4)]
    [InlineData("http://127.0.0.1:45913/stream/../fmp4/531dc8dfc7fb42928ac2c0a626517a87", PlaybackMediaContainer.FragmentedMp4)]
    [InlineData("http://127.0.0.1:45913/fmp4/531dc8dfc7fb42928ac2c0a626517a87", PlaybackMediaContainer.Unknown)]
    public async Task OnlyMatchingLoopbackStreamUrlsReachTheEmbeddedClient(string url, PlaybackMediaContainer container)
    {
        using var dll = new TestLibrary();
        var launcher = new LibMpvPlaybackPlayerLauncher(dll.Path,
            _ => throw new InvalidOperationException("The runtime must remain unopened."),
            _ => throw new InvalidOperationException("The window must remain unopened."));

        var error = await Assert.ThrowsAsync<LibMpvPlaybackException>(() =>
            launcher.LaunchAsync(Source with { StreamUrl = url, Container = container }, CancellationToken.None).AsTask());
        Assert.Contains("loopback HTTP stream URL", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(PlaybackMediaContainer.FlashVideo, "flv", false)]
    [InlineData(PlaybackMediaContainer.FlashVideo, "flv", true)]
    [InlineData(PlaybackMediaContainer.FragmentedMp4, "mov", false)]
    [InlineData(PlaybackMediaContainer.FragmentedMp4, "mov", true)]
    public void StartupOptionsApplyBufferSettingsOnlyInLowLatencyMode(
        PlaybackMediaContainer container, string demuxer, bool lowLatency)
    {
        var applied = new List<(string Name, string Value)>();
        LibMpvPlaybackClient.SetStartupOptions(
            (name, value) => applied.Add((name, value)), container, 42, new(75, Muted: true), lowLatency);

        var expected = new List<(string Name, string Value)>
        {
            ("config", "no"),
            ("load-scripts", "no"),
            ("input-default-bindings", "no"),
            ("wid", "42"),
            ("hwdec", "auto-safe"),
            ("demuxer", "lavf"),
            ("demuxer-lavf-format", demuxer),
            ("volume", "75"),
            ("mute", "yes"),
        };
        if (lowLatency)
        {
            expected.AddRange(
            [
                ("demuxer-readahead-secs", "0.3"),
                ("cache-secs", "0.3"),
                ("cache-pause-wait", "0.15"),
                ("cache-pause-initial", "no"),
                ("demuxer-lavf-o", "fflags=+nobuffer"),
                ("demuxer-lavf-analyzeduration", "0.25"),
                ("stream-buffer-size", "4k"),
                ("audio-buffer", "0.05"),
                ("video-latency-hacks", "yes"),
                ("vd-lavc-threads", "1"),
            ]);
        }
        Assert.Equal(expected, applied);
    }

    [Fact]
    public async Task RejectedLowLatencyOptionExplainsTheFallbackAndReleasesTheClientAndWindow()
    {
        using var dll = new TestLibrary();
        var nativeFailure = new LibMpvPlaybackException("libmpv rejected cache-secs.");
        var client = new ControlledClient((container, windowId, audio, lowLatency) =>
            LibMpvPlaybackClient.SetStartupOptions((name, _) =>
            {
                if (name == "cache-secs")
                {
                    throw nativeFailure;
                }
            }, container, windowId, audio, lowLatency));
        var window = new ControlledWindow(() => Assert.Equal(1, client.DisposeCount));
        var launcher = new LibMpvPlaybackPlayerLauncher(dll.Path, _ => client, _ => new(window), lowLatency: true);

        var error = await Assert.ThrowsAsync<LibMpvPlaybackException>(() =>
            launcher.LaunchAsync(Source, CancellationToken.None).AsTask().WaitAsync(TestTimeout));

        Assert.Contains("標準に切り替えて", error.Message, StringComparison.Ordinal);
        Assert.Same(nativeFailure, error.InnerException);
        Assert.False(client.Loaded.Task.IsCompleted);
        Assert.Equal(1, client.DisposeCount);
        Assert.Equal(1, window.DisposeCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Fmp4OptionPassesTheHostUrlAndCleansUpOnEndOrCancellation(bool cancel, bool lowLatency)
    {
        using var dll = new TestLibrary();
        using var cancellation = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TestTimeout);
        using var error = new StringWriter();
        var client = new ControlledClient();
        var window = new ControlledWindow(() => Assert.Equal(1, client.DisposeCount));
        var url = $"http://127.0.0.1:45913/fmp4/{new ChannelId(Guid.NewGuid())}";
        string[] args = ["--play-fmp4", url, "--libmpv-library", dll.Path];
        if (lowLatency)
        {
            args = [.. args, "--low-latency"];
        }

        var app = NovaApplicationEntrypoint.RunAsync(
            args,
            TextWriter.Null,
            error,
            (options, token) =>
            {
                Assert.Equal(new NovaPlaybackLaunchOptions(null, dll.Path, url, lowLatency), options);
                var launcher = new LibMpvPlaybackPlayerLauncher(
                    options.LibMpvLibraryPath!, _ => client, _ => new(window), lowLatency: options.LowLatency);
                return NovaApplicationEntrypoint.PlayFmp4Async(options.Fmp4StreamUrl!, launcher, error, token);
            },
            cancellation.Token).AsTask();

        try
        {
            var load = await client.Loaded.Task.WaitAsync(timeout.Token);
            Assert.Equal((url, PlaybackMediaContainer.FragmentedMp4, window.WindowId, lowLatency), load);
            Assert.False(app.IsCompleted);
            client.Signal(LibMpvPlaybackEvent.FileLoaded);
            if (cancel)
            {
                cancellation.Cancel();
            }
            else
            {
                client.Signal(LibMpvPlaybackEvent.Ended);
            }

            Assert.Equal(0, await app.WaitAsync(timeout.Token));
            Assert.Empty(error.ToString());
            Assert.Equal(1, client.DisposeCount);
            Assert.Equal(1, window.DisposeCount);
        }
        finally
        {
            cancellation.Cancel();
        }
    }

    [Fact]
    public void MissingLibraryIsRejectedAtConfigurationValidation()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "libmpv-2.dll");
        var launcher = new LibMpvPlaybackPlayerLauncher(path);
        var error = Assert.Throws<LibMpvPlaybackException>(launcher.ValidateConfiguration);
        Assert.Contains("--libmpv-library", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AudioControllerAdjustsVolumeFromMouseWheelAndClampsBounds()
    {
        var controller = new LibMpvPlaybackAudioController(new LibMpvPlaybackAudioState(50, Muted: false));
        var observed = new List<LibMpvPlaybackAudioState>();
        controller.StateChanged += observed.Add;

        // Fractional wheel deltas accumulate until one 120-unit notch is reached.
        Assert.False(controller.ApplyWheelDelta(60));
        Assert.True(controller.ApplyWheelDelta(60));
        Assert.Equal(55, controller.Current.Volume);

        // Reversing wheel direction discards prior remainder and steps downward.
        Assert.False(controller.ApplyWheelDelta(60));
        Assert.True(controller.ApplyWheelDelta(-120));
        Assert.Equal(50, controller.Current.Volume);

        // Clamping at 0 and 100 never emits out-of-range values.
        Assert.True(controller.ApplyWheelDelta(-120 * 20));
        Assert.Equal(0, controller.Current.Volume);
        Assert.False(controller.ApplyWheelDelta(-120));

        Assert.True(controller.ApplyWheelDelta(120 * 30));
        Assert.Equal(100, controller.Current.Volume);
        Assert.False(controller.ApplyWheelDelta(120));

        Assert.Equal(4, observed.Count);
    }

    [Fact]
    public void AudioControllerUnmutesAutomaticallyWhenRaisingVolume()
    {
        var controller = new LibMpvPlaybackAudioController(new LibMpvPlaybackAudioState(40, Muted: false));
        Assert.True(controller.ToggleMute());
        Assert.True(controller.Current.Muted);
        Assert.Equal("Unmute", controller.Current.FormatMuteButtonText());
        Assert.Equal("Muted", controller.Current.FormatVolumeLabel());

        // Lowering volume while muted keeps mute active.
        Assert.True(controller.ApplyWheelDelta(-120));
        Assert.Equal(35, controller.Current.Volume);
        Assert.True(controller.Current.Muted);

        // Raising volume via wheel unmutes automatically.
        Assert.True(controller.ApplyWheelDelta(120));
        Assert.Equal(40, controller.Current.Volume);
        Assert.False(controller.Current.Muted);
        Assert.Equal("Mute", controller.Current.FormatMuteButtonText());
        Assert.Equal("40%", controller.Current.FormatVolumeLabel());
    }

    [Fact]
    public async Task VolumeChangesPropagateToClientAndPersistAcrossSessions()
    {
        using var dll = new TestLibrary();
        using var timeout = new CancellationTokenSource(TestTimeout);
        var audioStore = new LibMpvPlaybackAudioSessionStore(new LibMpvPlaybackAudioState(75, Muted: false));

        var firstClient = new ControlledClient();
        var firstWindow = new ControlledWindow(static () => { }, new LibMpvPlaybackAudioState(75, Muted: false));
        var firstInitialAudio = default(LibMpvPlaybackAudioState);
        var firstLauncher = new LibMpvPlaybackPlayerLauncher(
            dll.Path,
            _ => firstClient,
            (_, initialAudio, _) =>
            {
                firstInitialAudio = initialAudio;
                return new(firstWindow);
            },
            audioStore);

        var firstLaunching = firstLauncher.LaunchAsync(Source, timeout.Token).AsTask();
        await firstClient.Loaded.Task.WaitAsync(timeout.Token);
        firstClient.Signal(LibMpvPlaybackEvent.FileLoaded);
        await using (var firstPlayer = await firstLaunching.WaitAsync(timeout.Token))
        {
            Assert.Equal(new LibMpvPlaybackAudioState(75, Muted: false), firstInitialAudio);
            Assert.Equal(new LibMpvPlaybackAudioState(75, Muted: false), firstClient.InitialAudio);

            firstWindow.RaiseAudioChanged(new LibMpvPlaybackAudioState(60, Muted: false));
            firstWindow.RaiseAudioChanged(new LibMpvPlaybackAudioState(60, Muted: true));

            Assert.Equal([60, 60], firstClient.Volumes);
            Assert.Equal([false, true], firstClient.Mutes);
            await firstPlayer.DisposeAsync().AsTask().WaitAsync(timeout.Token);
        }

        // Next playback session receives the last audio state from the shared session store.
        var secondClient = new ControlledClient();
        var secondInitialAudio = default(LibMpvPlaybackAudioState);
        var secondWindow = new ControlledWindow(static () => { }, audioStore.Current);
        var secondLauncher = new LibMpvPlaybackPlayerLauncher(
            dll.Path,
            _ => secondClient,
            (_, initialAudio, _) =>
            {
                secondInitialAudio = initialAudio;
                return new(secondWindow);
            },
            audioStore);

        var secondLaunching = secondLauncher.LaunchAsync(Source, timeout.Token).AsTask();
        await secondClient.Loaded.Task.WaitAsync(timeout.Token);
        secondClient.Signal(LibMpvPlaybackEvent.FileLoaded);
        await using (await secondLaunching.WaitAsync(timeout.Token))
        {
            Assert.Equal(new LibMpvPlaybackAudioState(60, Muted: true), secondInitialAudio);
            Assert.Equal(new LibMpvPlaybackAudioState(60, Muted: true), secondClient.InitialAudio);
        }
    }

    [Fact]
    public void FormatLatestPostOsdAssEscapesAssBracesAndFormatsBottomLeftOverlay()
    {
        var post = new BbsPost(901, "名無し", "sage", "2026/11/22 20:35:06", "ID1", "初心者大歓迎 {テスト}\n2行目");
        var osd = LibMpvPlaybackClient.FormatLatestPostOsdAss(post);

        Assert.StartsWith("${osd-ass-cc/0}{\\an1", osd, StringComparison.Ordinal);
        Assert.Contains(">>901 初心者大歓迎 \\{テスト\\} 2行目", osd, StringComparison.Ordinal);

        var assArgs = LibMpvPlaybackClient.BuildShowOsdTextCommandArguments(osd, 6000);
        Assert.Equal(["expand-properties", "show-text", osd, "6000"], assArgs);

        var plainArgs = LibMpvPlaybackClient.BuildShowOsdTextCommandArguments("一時停止", 1500);
        Assert.Equal(["show-text", "一時停止", "1500"], plainArgs);

        var unrelatedBraceArgs = LibMpvPlaybackClient.BuildShowOsdTextCommandArguments("${volume}", 1500);
        Assert.Equal(["show-text", "${volume}", "1500"], unrelatedBraceArgs);

        Assert.True(LibMpvPlaybackPlayerLauncher.ShouldShowBbsPostOsd(overlayEnabled: true, postCount: 1));
        Assert.False(LibMpvPlaybackPlayerLauncher.ShouldShowBbsPostOsd(overlayEnabled: false, postCount: 1));
        Assert.False(LibMpvPlaybackPlayerLauncher.ShouldShowBbsPostOsd(overlayEnabled: true, postCount: 0));
    }

    [Fact]
    public void WindowSnapClampsNearWorkAreaEdgesAndLeavesCenterUnchanged()
    {
        // Snaps top-left within 12px.
        Assert.Equal((0, 0), LibMpvPlaybackWindowState.SnapToWorkArea(9, 10, 640, 360, 0, 0, 1920, 1040));

        // Snaps bottom-right within 12px.
        Assert.Equal((1280, 680), LibMpvPlaybackWindowState.SnapToWorkArea(1271, 688, 640, 360, 0, 0, 1920, 1040));

        // Leaves middle positions untouched.
        Assert.Equal((300, 200), LibMpvPlaybackWindowState.SnapToWorkArea(300, 200, 640, 360, 0, 0, 1920, 1040));
    }

    [Fact]
    public void WindowStateStorePersistsAndReloadsNormalizedState()
    {
        var tempDir = Directory.CreateTempSubdirectory("nova-winstate-");
        try
        {
            var path = Path.Combine(tempDir.FullName, "embedded-player-window.json");
            var store = new LibMpvPlaybackWindowStateStore(path);
            store.Update(new LibMpvPlaybackWindowState(
                Left: 120,
                Top: 80,
                VideoWidth: 1280,
                VideoHeight: 720,
                Volume: 45,
                Muted: true,
                AlwaysOnTop: true,
                Borderless: true,
                BbsUseSage: false,
                BbsCommentOverlayEnabled: false));

            var reloaded = new LibMpvPlaybackWindowStateStore(path);
            Assert.Equal(120, reloaded.Current.Left);
            Assert.Equal(80, reloaded.Current.Top);
            Assert.False(reloaded.Current.BbsCommentOverlayEnabled);

            // 既存 JSON に BbsCommentOverlayEnabled がない場合はデフォルト true になる。
            File.WriteAllText(path, """{"VideoWidth":800,"VideoHeight":450}""");
            var legacyReloaded = new LibMpvPlaybackWindowStateStore(path);
            Assert.True(legacyReloaded.Current.BbsCommentOverlayEnabled);
            Assert.Equal(1280, reloaded.Current.VideoWidth);
            Assert.Equal(720, reloaded.Current.VideoHeight);
            Assert.Equal(45, reloaded.Current.Volume);
            Assert.True(reloaded.Current.Muted);
            Assert.True(reloaded.Current.AlwaysOnTop);
            Assert.True(reloaded.Current.Borderless);
            Assert.False(reloaded.Current.BbsUseSage);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void PlaybackStatsAndVideoAdjustmentFormatAndClampCleanly()
    {
        var stats = new LibMpvPlaybackStats(1280, 720, 59.94, 2_381_000, 0.25);
        Assert.Equal("1280x720 2381 kbps (60)", stats.FormatCompact());

        var partial = new LibMpvPlaybackStats(0, 0, null, null, null);
        Assert.Equal(string.Empty, partial.FormatCompact());

        var clamped = new LibMpvVideoAdjustment(Brightness: 150, Contrast: -140, Saturation: 20, Gamma: 0).Clamped();
        Assert.Equal(new LibMpvVideoAdjustment(100, -100, 20, 0), clamped);
        Assert.False(clamped.IsDefault);
        Assert.True(LibMpvVideoAdjustment.Default.IsDefault);

        var file = LibMpvScreenshotPaths.CreateFilePath(@"C:\Shots", new DateTimeOffset(2026, 11, 22, 22, 30, 5, 123, TimeSpan.Zero));
        Assert.EndsWith("Nova_20261122_223005_123.png", file, StringComparison.Ordinal);
    }

    [Fact]
    public void CaptionOverlayHitTestsMinimizeMaximizeCloseRegions()
    {
        Assert.Equal(LibMpvCaptionOverlayButton.Minimize, LibMpvPlaybackCaptionOverlay.HitTestButton(5, 10));
        Assert.Equal(LibMpvCaptionOverlayButton.Maximize, LibMpvPlaybackCaptionOverlay.HitTestButton(35, 10));
        Assert.Equal(LibMpvCaptionOverlayButton.Close, LibMpvPlaybackCaptionOverlay.HitTestButton(75, 10));
        Assert.Equal(LibMpvCaptionOverlayButton.None, LibMpvPlaybackCaptionOverlay.HitTestButton(-1, 10));
        Assert.Equal(LibMpvCaptionOverlayButton.None, LibMpvPlaybackCaptionOverlay.HitTestButton(95, 10));
        Assert.Equal(LibMpvCaptionOverlayButton.None, LibMpvPlaybackCaptionOverlay.HitTestButton(10, 30));
    }

    [Fact]
    public void CaptionOverlayHotZoneMatchesOnlyTopRightCornerAndClampsSmallWindows()
    {
        var rect = new Win32WindowNativeMethods.WindowRectangle { Left = 100, Top = 200, Right = 740, Bottom = 560 };

        // ボタン領域とホットゾーン余白内
        Assert.True(LibMpvPlaybackCaptionOverlay.IsScreenPointInHotZone(rect, 736, 204));
        Assert.True(LibMpvPlaybackCaptionOverlay.IsScreenPointInHotZone(rect, 740 - LibMpvPlaybackCaptionOverlay.HotZoneWidth, 200));
        Assert.True(LibMpvPlaybackCaptionOverlay.IsScreenPointInHotZone(rect, 740, 200 + LibMpvPlaybackCaptionOverlay.HotZoneHeight));

        // 境界外・中央・左下・右下・上部中央・ウィンドウ外
        Assert.False(LibMpvPlaybackCaptionOverlay.IsScreenPointInHotZone(rect, 740 - LibMpvPlaybackCaptionOverlay.HotZoneWidth - 1, 204));
        Assert.False(LibMpvPlaybackCaptionOverlay.IsScreenPointInHotZone(rect, 736, 200 + LibMpvPlaybackCaptionOverlay.HotZoneHeight + 1));
        Assert.False(LibMpvPlaybackCaptionOverlay.IsScreenPointInHotZone(rect, 420, 380));
        Assert.False(LibMpvPlaybackCaptionOverlay.IsScreenPointInHotZone(rect, 110, 550));
        Assert.False(LibMpvPlaybackCaptionOverlay.IsScreenPointInHotZone(rect, 730, 550));
        Assert.False(LibMpvPlaybackCaptionOverlay.IsScreenPointInHotZone(rect, 420, 210));
        Assert.False(LibMpvPlaybackCaptionOverlay.IsScreenPointInHotZone(rect, 741, 204));
        Assert.False(LibMpvPlaybackCaptionOverlay.IsScreenPointInHotZone(rect, 736, 199));

        // ホットゾーンより小さい極小ウィンドウはウィンドウ内へクランプされる
        var tiny = new Win32WindowNativeMethods.WindowRectangle { Left = 10, Top = 20, Right = 60, Bottom = 45 };
        Assert.True(LibMpvPlaybackCaptionOverlay.IsScreenPointInHotZone(tiny, 10, 20));
        Assert.True(LibMpvPlaybackCaptionOverlay.IsScreenPointInHotZone(tiny, 60, 45));
        Assert.False(LibMpvPlaybackCaptionOverlay.IsScreenPointInHotZone(tiny, 9, 20));
        Assert.False(LibMpvPlaybackCaptionOverlay.IsScreenPointInHotZone(tiny, 60, 46));

        // 空／不正矩形
        Assert.False(LibMpvPlaybackCaptionOverlay.IsScreenPointInHotZone(default, 0, 0));
        Assert.False(LibMpvPlaybackCaptionOverlay.IsScreenPointInHotZone(new Win32WindowNativeMethods.WindowRectangle { Left = 100, Top = 100, Right = 100, Bottom = 200 }, 100, 150));
        Assert.False(LibMpvPlaybackCaptionOverlay.IsScreenPointInHotZone(new Win32WindowNativeMethods.WindowRectangle { Left = 100, Top = 200, Right = 200, Bottom = 100 }, 150, 150));
    }

    [Fact]
    public void ScaleVideoSizeComputesPresetsAndAutoResizePersists()
    {
        Assert.Equal((320, 180), LibMpvPlaybackWindowState.ScaleVideoSize(1280, 720, 25));
        Assert.Equal((640, 360), LibMpvPlaybackWindowState.ScaleVideoSize(1280, 720, 50));
        Assert.Equal((960, 540), LibMpvPlaybackWindowState.ScaleVideoSize(1280, 720, 75));
        Assert.Equal((1280, 720), LibMpvPlaybackWindowState.ScaleVideoSize(1280, 720, 100));
        Assert.Equal((1600, 900), LibMpvPlaybackWindowState.ScaleVideoSize(1280, 720, 125));
        Assert.Equal((1920, 1080), LibMpvPlaybackWindowState.ScaleVideoSize(1280, 720, 150));
        Assert.Equal((2560, 1440), LibMpvPlaybackWindowState.ScaleVideoSize(1280, 720, 200));
        Assert.Equal((160, 90), LibMpvPlaybackWindowState.ScaleVideoSize(320, 180, 25));

        var tempDir = Directory.CreateTempSubdirectory("nova-scale-");
        try
        {
            var path = Path.Combine(tempDir.FullName, "embedded-player-window.json");
            var store = new LibMpvPlaybackWindowStateStore(path);
            Assert.False(store.Current.AutoResizeTo100PercentOnStart);

            store.Update(store.Current with { AutoResizeTo100PercentOnStart = true });
            var reloaded = new LibMpvPlaybackWindowStateStore(path);
            Assert.True(reloaded.Current.AutoResizeTo100PercentOnStart);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task PauseAndSpeedChangesPropagateToClientAndDisplayOsd()
    {
        using var dll = new TestLibrary();
        using var timeout = new CancellationTokenSource(TestTimeout);
        var client = new ControlledClient();
        var window = new ControlledWindow(static () => { });
        var launcher = new LibMpvPlaybackPlayerLauncher(dll.Path, _ => client, _ => new(window));

        var launching = launcher.LaunchAsync(Source, timeout.Token).AsTask();
        await client.Loaded.Task.WaitAsync(timeout.Token);
        client.Signal(LibMpvPlaybackEvent.FileLoaded);
        await using var player = await launching.WaitAsync(timeout.Token);

        window.RaisePauseChanged(true);
        window.RaisePauseChanged(false);
        window.RaiseSpeedChanged(1.25);
        window.RaiseSpeedChanged(5.0);
        window.RaiseSpeedChanged(1.0);

        Assert.Equal([true, false], client.Pauses);
        Assert.Equal([1.25, 4.0, 1.0], client.Speeds);
        Assert.Contains(client.OsdMessages, message => message.Text == "一時停止");
        Assert.Contains(client.OsdMessages, message => message.Text == "再生再開");
        Assert.Contains(client.OsdMessages, message => message.Text == "再生速度: 1.25x");
        Assert.Contains(client.OsdMessages, message => message.Text == "再生速度: 4x");
        Assert.Contains(client.OsdMessages, message => message.Text == "再生速度: 1x");
    }

    [Fact]
    public void MouseGestureTrackerRecognizesDirectionsSuppressesMenuAndCancelsCleanly()
    {
        var tracker = new LibMpvMouseGestureTracker(strokeThreshold: 20);
        tracker.Begin(100, 100);
        Assert.True(tracker.IsActive);
        Assert.False(tracker.Update(110, 105));
        var noStroke = tracker.End();
        Assert.False(noStroke.SuppressContextMenu);
        Assert.Equal(string.Empty, noStroke.Sequence);
        Assert.False(tracker.IsActive);

        tracker.Begin(100, 100);
        Assert.True(tracker.Update(102, 75)); // U
        Assert.False(tracker.Update(102, 50)); // 連続同方向は無視
        Assert.True(tracker.Update(103, 85)); // D
        Assert.True(tracker.Update(135, 85)); // R
        Assert.Equal("UDR", tracker.Sequence);
        var completed = tracker.End();
        Assert.True(completed.SuppressContextMenu);
        Assert.Equal("UDR", completed.Sequence);
        Assert.False(tracker.IsActive);

        tracker.Begin(200, 200);
        Assert.True(tracker.Update(230, 200)); // R
        tracker.MarkWheelUsed();
        Assert.False(tracker.Update(230, 240));
        var wheeled = tracker.End();
        Assert.True(wheeled.SuppressContextMenu);
        Assert.Equal(string.Empty, wheeled.Sequence);

        tracker.Begin(50, 50);
        Assert.True(tracker.Update(50, 80)); // D
        Assert.True(tracker.Cancel());
        Assert.False(tracker.IsActive);
        Assert.Equal(string.Empty, tracker.Sequence);
    }

    [Fact]
    public void MouseGestureCatalogNormalizesResolvesOverridesAndFormatsHelp()
    {
        Assert.Equal("UDLR", LibMpvMouseGestureCatalog.NormalizeSequence("↑↓←→"));
        Assert.Equal("UD", LibMpvMouseGestureCatalog.NormalizeSequence(" u u d "));
        Assert.Null(LibMpvMouseGestureCatalog.NormalizeSequence("UX"));
        Assert.Null(LibMpvMouseGestureCatalog.NormalizeSequence("UDUDUDU")); // 7ステップ超過
        Assert.Equal("↑↓", LibMpvMouseGestureCatalog.FormatArrows("UD"));

        Assert.Equal(LibMpvMouseGestureAction.Reload, LibMpvMouseGestureCatalog.ResolveAction("UD", null));
        Assert.Equal(LibMpvMouseGestureAction.Close, LibMpvMouseGestureCatalog.ResolveAction("DR", null));
        Assert.Equal(LibMpvMouseGestureAction.ToggleMute, LibMpvMouseGestureCatalog.ResolveAction("DL", null));
        Assert.Equal(LibMpvMouseGestureAction.Screenshot, LibMpvMouseGestureCatalog.ResolveAction("RD", null));

        var normalizedOverrides = LibMpvMouseGestureCatalog.NormalizeOverrides(new Dictionary<string, string>
        {
            ["↑↓"] = "ToggleMute",
            ["invalid!"] = "Reload",
            ["UR"] = "NotAnAction",
        });
        Assert.NotNull(normalizedOverrides);
        Assert.Single(normalizedOverrides);
        Assert.Equal(LibMpvMouseGestureAction.ToggleMute, LibMpvMouseGestureCatalog.ResolveAction("UD", normalizedOverrides));

        var preview = LibMpvMouseGestureCatalog.FormatOsdPreview("UD", LibMpvMouseGestureAction.Reload);
        Assert.Equal("ジェスチャー: ↑↓  再読込", preview);

        var help = LibMpvMouseGestureCatalog.FormatHelpText(
            enabled: true,
            LibMpvRightWheelAction.WindowScale,
            LibMpvMouseGestureAction.ToggleMute,
            overrides: null);
        Assert.Contains("右ドラッグ マウスジェスチャー: 有効", help);
        Assert.Contains("↑↓", help);
        Assert.Contains("再読込", help);
    }

    [Fact]
    public void StepVideoSizePreservesAspectRatioAndGestureSettingsPersistStructurally()
    {
        Assert.Equal((1056, 594), LibMpvPlaybackWindowState.StepVideoSize(960, 540, 1280, 720, 1));
        Assert.Equal((960, 540), LibMpvPlaybackWindowState.StepVideoSize(1056, 594, 1280, 720, -1));
        Assert.Equal((873, 491), LibMpvPlaybackWindowState.StepVideoSize(960, 540, 1280, 720, -1));
        Assert.Equal((160, 90), LibMpvPlaybackWindowState.StepVideoSize(160, 90, 1280, 720, -5));

        var first = new LibMpvPlaybackWindowState(
            MouseGestureBindings: new Dictionary<string, string> { ["ud"] = "ToggleMute" }).Normalized();
        var second = new LibMpvPlaybackWindowState(
            MouseGestureBindings: new Dictionary<string, string> { ["UD"] = "ToggleMute" }).Normalized();
        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());

        var tempDir = Directory.CreateTempSubdirectory("nova-gesture-state-");
        try
        {
            var path = Path.Combine(tempDir.FullName, "embedded-player-window.json");
            var store = new LibMpvPlaybackWindowStateStore(path);
            store.Update(store.Current with
            {
                MouseGesturesEnabled = false,
                RightWheelAction = LibMpvRightWheelAction.Seek,
                MiddleClickAction = LibMpvMouseGestureAction.TogglePause,
                MouseGestureBindings = new Dictionary<string, string> { ["UD"] = "Close" },
            });

            var reloaded = new LibMpvPlaybackWindowStateStore(path);
            Assert.False(reloaded.Current.MouseGesturesEnabled);
            Assert.Equal(LibMpvRightWheelAction.Seek, reloaded.Current.RightWheelAction);
            Assert.Equal(LibMpvMouseGestureAction.TogglePause, reloaded.Current.MiddleClickAction);
            Assert.Equal("Close", reloaded.Current.MouseGestureBindings!["UD"]);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void BbsPopupScrollAndBoundsHelpersComputeOffsetsAndSkipRedundantUpdates()
    {
        // ホイールスクロール計算（通常ノッチ・連続回転・高精細±60・上下限クランプ・無変更）
        Assert.Equal(2, LibMpvPlaybackBbsPopup.ComputeNextScrollOffset(0, 10, 120));
        Assert.Equal(4, LibMpvPlaybackBbsPopup.ComputeNextScrollOffset(2, 10, 120));
        Assert.Equal(2, LibMpvPlaybackBbsPopup.ComputeNextScrollOffset(4, 10, -120));
        Assert.Equal(2, LibMpvPlaybackBbsPopup.ComputeNextScrollOffset(0, 10, 60));
        Assert.Equal(0, LibMpvPlaybackBbsPopup.ComputeNextScrollOffset(2, 10, -60));
        Assert.Equal(9, LibMpvPlaybackBbsPopup.ComputeNextScrollOffset(8, 10, 120));
        Assert.Equal(0, LibMpvPlaybackBbsPopup.ComputeNextScrollOffset(1, 10, -120));
        Assert.Equal(0, LibMpvPlaybackBbsPopup.ComputeNextScrollOffset(0, 1, 120));
        Assert.Equal(3, LibMpvPlaybackBbsPopup.ComputeNextScrollOffset(3, 10, 0));

        // レス追記時のスクロール位置維持
        Assert.Equal(0, LibMpvPlaybackBbsPopup.AdjustScrollOffsetForPostUpdate(0, 10, 13));
        Assert.Equal(7, LibMpvPlaybackBbsPopup.AdjustScrollOffsetForPostUpdate(4, 10, 13));
        Assert.Equal(9, LibMpvPlaybackBbsPopup.AdjustScrollOffsetForPostUpdate(8, 9, 10));

        // ウィンドウ位置・サイズ変更判定（初回のみ true、同値ホバーは false）
        Assert.True(LibMpvPlaybackBbsPopup.HasBoundsChanged(false, 0, 0, 0, 0, 100, 200, 400, 300));
        Assert.False(LibMpvPlaybackBbsPopup.HasBoundsChanged(true, 100, 200, 400, 300, 100, 200, 400, 300));
        Assert.True(LibMpvPlaybackBbsPopup.HasBoundsChanged(true, 100, 200, 400, 300, 101, 200, 400, 300));
        Assert.True(LibMpvPlaybackBbsPopup.HasBoundsChanged(true, 100, 200, 400, 300, 100, 200, 401, 300));

        // 投稿一覧の差分判定（同一内容なら再描画スキップ）
        var posts1 = new[]
        {
            new BbsPost(1, "名無し", "sage", "2026/12/01", "abc", "hello"),
            new BbsPost(2, "名無し", "sage", "2026/12/01", "def", "world"),
        };
        var postsSame = new[]
        {
            new BbsPost(1, "名無し", "sage", "2026/12/01", "abc", "hello"),
            new BbsPost(2, "名無し", "sage", "2026/12/01", "def", "world"),
        };
        var postsAdded = new[]
        {
            posts1[0],
            posts1[1],
            new BbsPost(3, "名無し", "sage", "2026/12/01", "ghi", "new"),
        };
        var postsEdited = new[]
        {
            posts1[0],
            new BbsPost(2, "名無し", "sage", "2026/12/01", "def", "edited"),
        };

        Assert.False(LibMpvPlaybackBbsPopup.HasPostsChanged(posts1, null, postsSame, null));
        Assert.True(LibMpvPlaybackBbsPopup.HasPostsChanged(posts1, null, postsAdded, null));
        Assert.True(LibMpvPlaybackBbsPopup.HasPostsChanged(posts1, null, postsEdited, null));
        Assert.True(LibMpvPlaybackBbsPopup.HasPostsChanged([], "読込中...", [], "エラー"));
    }

    [Fact]
    public void BbsPopupScrollbarColorsGeometryAndBrushDisposalMatchSpecification()
    {
        // 低彩度スレートネイビーのつまみ色とダークトラック色
        Assert.Equal(0x00664D2E, LibMpvPlaybackBbsPopup.ColorScrollbarThumb);
        Assert.Equal(0x00382613, LibMpvPlaybackBbsPopup.ColorScrollbarTrack);
        Assert.Equal(24, LibMpvPlaybackBbsPopup.MinimumScrollbarThumbHeight);

        // 1 件以下およびトラック高さ 24px 未満（旧ガード境界の 23px を含む）は描画せず例外も投げない
        Assert.False(LibMpvPlaybackBbsPopup.TryComputeScrollbarGeometry(420, 320, 1, 0, out _));
        Assert.False(LibMpvPlaybackBbsPopup.TryComputeScrollbarGeometry(420, 35, 10, 0, out _));
        Assert.False(LibMpvPlaybackBbsPopup.TryComputeScrollbarGeometry(5, 320, 10, 0, out _));

        // ちょうど 24px の最小トラック高さで例外なく最小つまみ高さ 24px・幅 4px を算出
        Assert.True(LibMpvPlaybackBbsPopup.TryComputeScrollbarGeometry(420, 36, 100, 0, out var minHeightGeometry));
        Assert.Equal(414, minHeightGeometry.Left);
        Assert.Equal(418, minHeightGeometry.Right);
        Assert.Equal(4, minHeightGeometry.Right - minHeightGeometry.Left);
        Assert.Equal(24, minHeightGeometry.ThumbBottom - minHeightGeometry.ThumbTop);

        // 大量投稿でも最小つまみ高さ 24px にクランプされ、offset=0 で最下部・offset=max で最上部に配置される
        Assert.True(LibMpvPlaybackBbsPopup.TryComputeScrollbarGeometry(420, 300, 500, 0, out var bottomGeometry));
        Assert.Equal(414, bottomGeometry.Left);
        Assert.Equal(418, bottomGeometry.Right);
        Assert.Equal(24, bottomGeometry.ThumbBottom - bottomGeometry.ThumbTop);
        Assert.Equal(bottomGeometry.TrackBottom, bottomGeometry.ThumbBottom);

        Assert.True(LibMpvPlaybackBbsPopup.TryComputeScrollbarGeometry(420, 300, 500, 499, out var topGeometry));
        Assert.Equal(topGeometry.TrackTop, topGeometry.ThumbTop);

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var popup = new LibMpvPlaybackBbsPopup(0, 0);
        Assert.True(popup.HasScrollbarTrackBrush);
        Assert.True(popup.HasScrollbarThumbBrush);
        Assert.True(popup.HasLiveGdiBrushes);

        popup.Dispose();
        Assert.False(popup.HasScrollbarTrackBrush);
        Assert.False(popup.HasScrollbarThumbBrush);
        Assert.False(popup.HasLiveGdiBrushes);

        // 二重 Dispose も安全に完了すること
        popup.Dispose();
    }

    [Fact]
    public async Task WindowOsdMessageRequestedForwardsToClientShowOsdText()
    {
        using var dll = new TestLibrary();
        using var timeout = new CancellationTokenSource(TestTimeout);
        var client = new ControlledClient();
        var window = new ControlledWindow(static () => { });
        var launcher = new LibMpvPlaybackPlayerLauncher(dll.Path, _ => client, _ => new(window));

        var launching = launcher.LaunchAsync(Source, timeout.Token).AsTask();
        await client.Loaded.Task.WaitAsync(timeout.Token);
        client.Signal(LibMpvPlaybackEvent.FileLoaded);
        await using var player = await launching.WaitAsync(timeout.Token);

        window.RaiseOsdMessageRequested("ジェスチャー: ↑↓  再読込", 1200);
        Assert.Contains(client.OsdMessages, message =>
            message.Text == "ジェスチャー: ↑↓  再読込" && message.DurationMs == 1200);
    }

    [Fact]
    public void SpeedClampingAndPresetSteppingStayWithinBounds()
    {
        Assert.Equal(1.0, LibMpvPlaybackClient.ClampSpeed(double.NaN));
        Assert.Equal(1.0, LibMpvPlaybackClient.ClampSpeed(double.PositiveInfinity));
        Assert.Equal(LibMpvPlaybackClient.MinSpeed, LibMpvPlaybackClient.ClampSpeed(0.1));
        Assert.Equal(LibMpvPlaybackClient.MaxSpeed, LibMpvPlaybackClient.ClampSpeed(8.0));

        Assert.Equal(1.25, LibMpvPlaybackClient.StepSpeed(1.0, +1));
        Assert.Equal(1.5, LibMpvPlaybackClient.StepSpeed(1.25, +1));
        Assert.Equal(2.0, LibMpvPlaybackClient.StepSpeed(2.0, +1));
        Assert.Equal(0.75, LibMpvPlaybackClient.StepSpeed(1.0, -1));
        Assert.Equal(0.5, LibMpvPlaybackClient.StepSpeed(0.5, -1));
        Assert.Equal("1.25x", LibMpvPlaybackClient.FormatSpeedLabel(1.25));
        Assert.Equal("1x", LibMpvPlaybackClient.FormatSpeedLabel(1.0));
    }

    [Fact]
    public async Task WindowReloadRequest_ResetsPauseAndSpeedReloadsClientAndShowsOsd()
    {
        using var dll = new TestLibrary();
        using var timeout = new CancellationTokenSource(TestTimeout);
        var client = new ControlledClient();
        var window = new ControlledWindow(static () => { });
        var launcher = new LibMpvPlaybackPlayerLauncher(dll.Path, _ => client, _ => new(window));

        var launching = launcher.LaunchAsync(Source, timeout.Token).AsTask();
        await client.Loaded.Task.WaitAsync(timeout.Token);
        client.Signal(LibMpvPlaybackEvent.FileLoaded);
        await using var player = await launching.WaitAsync(timeout.Token);

        window.RaisePauseChanged(true);
        window.RaiseSpeedChanged(1.5);
        window.RaiseReloadRequested();

        Assert.Equal([true, false], client.Pauses);
        Assert.Equal([1.5, 1.0], client.Speeds);
        Assert.Equal(1, client.ReloadCount);
        Assert.Contains(client.OsdMessages, message => message.Text == "ストリームを再読込しました");
    }

    [Fact]
    public void LibMpvPlaybackClient_ReloadEndFileSuppression_HandlesStopEofQuitAndError()
    {
        var pending = 1;
        Assert.True(LibMpvPlaybackClient.ShouldSuppressEndFileForReload(LibMpvPlaybackClient.EndFileStop, ref pending));
        Assert.Equal(0, pending);
        Assert.False(LibMpvPlaybackClient.ShouldSuppressEndFileForReload(LibMpvPlaybackClient.EndFileStop, ref pending));

        pending = 1;
        Assert.True(LibMpvPlaybackClient.ShouldSuppressEndFileForReload(0, ref pending));
        Assert.Equal(0, pending);

        pending = 1;
        Assert.False(LibMpvPlaybackClient.ShouldSuppressEndFileForReload(LibMpvPlaybackClient.EndFileQuit, ref pending));
        Assert.Equal(1, pending);

        Assert.False(LibMpvPlaybackClient.ShouldSuppressEndFileForReload(LibMpvPlaybackClient.EndFileError, ref pending));
        Assert.Equal(1, pending);
    }

    [Fact]
    public async Task WindowSeekRequest_ClampsPropagatesToClientAndShowsOsd()
    {
        using var dll = new TestLibrary();
        using var timeout = new CancellationTokenSource(TestTimeout);
        var client = new ControlledClient();
        var window = new ControlledWindow(static () => { });
        var launcher = new LibMpvPlaybackPlayerLauncher(dll.Path, _ => client, _ => new(window));

        var launching = launcher.LaunchAsync(Source, timeout.Token).AsTask();
        await client.Loaded.Task.WaitAsync(timeout.Token);
        client.Signal(LibMpvPlaybackEvent.FileLoaded);
        await using var player = await launching.WaitAsync(timeout.Token);

        window.RaiseSeekRequested(-5);
        window.RaiseSeekRequested(30);
        window.RaiseSeekRequested(999);
        window.RaiseSeekRequested(0);
        window.RaiseSeekRequested(double.NaN);

        Assert.Equal([-5.0, 30.0, 300.0], client.Seeks);
        Assert.Contains(client.OsdMessages, message => message.Text == "シーク: -5秒");
        Assert.Contains(client.OsdMessages, message => message.Text == "シーク: +30秒");
        Assert.Contains(client.OsdMessages, message => message.Text == "シーク: +300秒");
    }

    [Fact]
    public void LibMpvPlaybackClient_UserConfigParserAndLoader_AppliesSafeOptionsAndSkipsReservedOptions()
    {
        const string config = """
            # 先頭コメント
            [high-quality]
            hwdec=d3d11va
            --scale=ewa_lanczossharp # 行末コメント
            profile="gpu-hq"
            deband
            no-audio-display
            wid=12345
            demuxer=lavf
            load-scripts=yes
            scripts-append=C:\evil\plugin.lua
            script-opts-add=foo=bar
            input-ipc-server=\\.\pipe\mpv
            log-file=C:\evil\mpv.log
            stream-record=C:\evil\dump.mkv
            ytdl-path=C:\evil\ytdl.exe
            include=C:\evil\extra.conf
            keep-open=always
            """;

        var parsed = LibMpvPlaybackClient.ParseUserConfig(config);
        Assert.Equal(
        [
            ("hwdec", "d3d11va"),
            ("scale", "ewa_lanczossharp"),
            ("profile", "gpu-hq"),
            ("deband", "yes"),
            ("audio-display", "no"),
        ], parsed);

        var tempDir = Directory.CreateTempSubdirectory("nova-mpv-conf-");
        try
        {
            var missingPath = Path.Combine(tempDir.FullName, "missing.conf");
            var applied = new List<(string Name, string Value)>();
            Assert.Equal(0, LibMpvPlaybackClient.ApplyUserConfigIfPresent((k, v) => applied.Add((k, v)), missingPath));
            Assert.Empty(applied);

            var confPath = Path.Combine(tempDir.FullName, "mpv.conf");
            File.WriteAllText(confPath, config);
            Assert.Equal(5, LibMpvPlaybackClient.ApplyUserConfigIfPresent((k, v) => applied.Add((k, v)), confPath));
            Assert.Equal(parsed, applied);
            Assert.EndsWith(Path.Combine("PeerCast Nova", "mpv.conf"), LibMpvPlaybackClient.ResolveUserConfigPath(tempDir.FullName), StringComparison.Ordinal);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void LibMpvPlaybackClient_AudioDeviceListParser_ParsesDeduplicatesAndHandlesInvalidJson()
    {
        const string json = """
            [
              {"name": "auto", "description": "Autoselect device"},
              {"name": "wasapi/{1111}", "description": "Speakers (Realtek)"},
              {"name": "wasapi/{1111}", "description": "Duplicate"},
              {"name": "wasapi/{2222}", "description": ""}
            ]
            """;

        var devices = LibMpvPlaybackClient.ParseAudioDeviceList(json);
        Assert.Equal(
        [
            new LibMpvAudioDevice("auto", "Autoselect device"),
            new LibMpvAudioDevice("wasapi/{1111}", "Speakers (Realtek)"),
            new LibMpvAudioDevice("wasapi/{2222}", "wasapi/{2222}"),
        ], devices);

        Assert.Empty(LibMpvPlaybackClient.ParseAudioDeviceList(null));
        Assert.Empty(LibMpvPlaybackClient.ParseAudioDeviceList("not json"));
        Assert.Empty(LibMpvPlaybackClient.ParseAudioDeviceList("{}"));
    }

    [Fact]
    public async Task WindowAudioDeviceSelection_PropagatesToClientAndShowsOsd()
    {
        using var dll = new TestLibrary();
        using var timeout = new CancellationTokenSource(TestTimeout);
        var client = new ControlledClient
        {
            AudioDevices =
            [
                new LibMpvAudioDevice("auto", "Autoselect device"),
                new LibMpvAudioDevice("wasapi/{1111}", "ヘッドホン (USB DAC)"),
            ],
            CurrentAudioDevice = "auto",
        };
        var window = new ControlledWindow(static () => { });
        var launcher = new LibMpvPlaybackPlayerLauncher(dll.Path, _ => client, _ => new(window));

        var launching = launcher.LaunchAsync(Source, timeout.Token).AsTask();
        await client.Loaded.Task.WaitAsync(timeout.Token);
        client.Signal(LibMpvPlaybackEvent.FileLoaded);
        await using var player = await launching.WaitAsync(timeout.Token);

        Assert.NotNull(window.AudioDevicesProvider);
        var offered = window.AudioDevicesProvider!();
        Assert.Equal(2, offered.Devices.Count);
        Assert.Equal("auto", offered.CurrentDevice);

        window.RaiseAudioDeviceSelected("wasapi/{1111}");
        window.RaiseAudioDeviceSelected("auto");

        Assert.Equal(["wasapi/{1111}", "auto"], client.SelectedAudioDevices);
        Assert.Equal("auto", client.CurrentAudioDevice);
        Assert.Contains(client.OsdMessages, message => message.Text == "音声出力: ヘッドホン (USB DAC)");
        Assert.Contains(client.OsdMessages, message => message.Text == "音声出力: 自動選択");
    }

    [Fact]
    public void ChannelVolumeMemoryNormalizesResolvesClampsEnforcesLimitAndResets()
    {
        Assert.Equal("test ch", LibMpvPlaybackWindowState.NormalizeChannelVolumeKey("  TeSt Ch  "));
        Assert.Null(LibMpvPlaybackWindowState.NormalizeChannelVolumeKey(null));
        Assert.Null(LibMpvPlaybackWindowState.NormalizeChannelVolumeKey("   "));
        Assert.Null(LibMpvPlaybackWindowState.NormalizeChannelVolumeKey("ch\n1"));
        Assert.Null(LibMpvPlaybackWindowState.NormalizeChannelVolumeKey(new string('a', LibMpvPlaybackWindowState.MaxChannelVolumeKeyLength + 1)));

        var state = LibMpvPlaybackWindowState.Default with { Volume = 80, Muted = true };
        state = state.WithChannelVolume("  Alpha Ch ", 150);
        Assert.True(state.TryGetChannelVolume("alpha ch", out var alphaVol));
        Assert.Equal(100, alphaVol);

        var resolved = state.ResolveInitialAudioState("ALPHA CH", out var restored);
        Assert.True(restored);
        Assert.Equal(new LibMpvPlaybackAudioState(100, Muted: true), resolved);

        var unknownResolved = state.ResolveInitialAudioState("Unknown Ch", out var unknownRestored);
        Assert.False(unknownRestored);
        Assert.Equal(new LibMpvPlaybackAudioState(80, Muted: true), unknownResolved);

        var disabledResolved = (state with { PerChannelVolumeEnabled = false }).ResolveInitialAudioState("alpha ch", out var disabledRestored);
        Assert.False(disabledRestored);
        Assert.Equal(new LibMpvPlaybackAudioState(80, Muted: true), disabledResolved);

        // LRU 上限（256件）と再更新による順序維持
        var lruState = LibMpvPlaybackWindowState.Default;
        for (var i = 0; i < LibMpvPlaybackWindowState.MaxChannelVolumeEntries; i++)
        {
            lruState = lruState.WithChannelVolume($"ch-{i}", 50);
        }

        // ch-0 を再更新して最新化し、ch-new を追加すると ch-1 が追い出される
        lruState = lruState.WithChannelVolume("ch-0", 65);
        lruState = lruState.WithChannelVolume("ch-new", 70);
        Assert.Equal(LibMpvPlaybackWindowState.MaxChannelVolumeEntries, lruState.RememberedChannelVolumeCount);
        Assert.True(lruState.TryGetChannelVolume("ch-0", out var ch0Vol));
        Assert.Equal(65, ch0Vol);
        Assert.False(lruState.TryGetChannelVolume("ch-1", out _));
        Assert.True(lruState.TryGetChannelVolume("ch-new", out var chNewVol));
        Assert.Equal(70, chNewVol);

        // 単体解除と全消去
        var afterSingleRemove = lruState.WithoutChannelVolume("CH-0");
        Assert.False(afterSingleRemove.TryGetChannelVolume("ch-0", out _));
        Assert.Equal(LibMpvPlaybackWindowState.MaxChannelVolumeEntries - 1, afterSingleRemove.RememberedChannelVolumeCount);

        var cleared = afterSingleRemove.WithoutAllChannelVolumes();
        Assert.Null(cleared.ChannelVolumes);
        Assert.Equal(0, cleared.RememberedChannelVolumeCount);

        // Equals と GetHashCode の一貫性
        var eq1 = LibMpvPlaybackWindowState.Default.WithChannelVolume("A", 30).WithChannelVolume("B", 40);
        var eq2 = LibMpvPlaybackWindowState.Default.WithChannelVolume("b", 40).WithChannelVolume("a", 30);
        Assert.Equal(eq1, eq2);
        Assert.Equal(eq1.GetHashCode(), eq2.GetHashCode());
    }

    [Fact]
    public void WindowStateStorePersistsAudioEnhancementsSupportsLegacyJsonAndMergesConcurrentChannelUpdates()
    {
        var tempDir = Directory.CreateTempSubdirectory("nova-chvol-");
        try
        {
            var path = Path.Combine(tempDir.FullName, "embedded-player-window.json");
            var store = new LibMpvPlaybackWindowStateStore(path);
            store.Update(s => s
                .WithChannelVolume("Channel A", 35)
                with
            {
                PerChannelVolumeEnabled = false,
                LoudnessNormalization = LibMpvLoudnessNormalizationMode.Strong,
            });
            store.Update(s => s.WithChannelVolume("Channel B", 75));

            var reloaded = new LibMpvPlaybackWindowStateStore(path);
            Assert.False(reloaded.Current.PerChannelVolumeEnabled);
            Assert.Equal(LibMpvLoudnessNormalizationMode.Strong, reloaded.Current.LoudnessNormalization);
            Assert.True(reloaded.Current.TryGetChannelVolume("channel a", out var volA));
            Assert.Equal(35, volA);
            Assert.True(reloaded.Current.TryGetChannelVolume("channel b", out var volB));
            Assert.Equal(75, volB);

            // 旧形式 JSON では既定値（記憶有効・自動調整オフ・マップ null）になること
            File.WriteAllText(path, """{"VideoWidth":800,"VideoHeight":450,"Volume":65}""");
            var legacy = new LibMpvPlaybackWindowStateStore(path);
            Assert.True(legacy.Current.PerChannelVolumeEnabled);
            Assert.Equal(LibMpvLoudnessNormalizationMode.Off, legacy.Current.LoudnessNormalization);
            Assert.Null(legacy.Current.ChannelVolumes);
            Assert.Equal(65, legacy.Current.Volume);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void LoudnessNormalizationFilterSpecCommandsLabelsAndStatusBadgeAreValid()
    {
        Assert.Null(LibMpvPlaybackClient.GetLoudnessNormalizationFilterSpec(LibMpvLoudnessNormalizationMode.Off));
        var standardSpec = LibMpvPlaybackClient.GetLoudnessNormalizationFilterSpec(LibMpvLoudnessNormalizationMode.Standard);
        var strongSpec = LibMpvPlaybackClient.GetLoudnessNormalizationFilterSpec(LibMpvLoudnessNormalizationMode.Strong);

        Assert.NotNull(standardSpec);
        Assert.NotNull(strongSpec);
        Assert.StartsWith($"@{LibMpvPlaybackClient.LoudnessNormalizationFilterLabel}:lavfi=[dynaudnorm=", standardSpec, StringComparison.Ordinal);
        Assert.StartsWith($"@{LibMpvPlaybackClient.LoudnessNormalizationFilterLabel}:lavfi=[dynaudnorm=", strongSpec, StringComparison.Ordinal);
        Assert.Contains(":g=15:", standardSpec, StringComparison.Ordinal);
        Assert.Contains(":g=11:", strongSpec, StringComparison.Ordinal);

        var offCmds = LibMpvPlaybackClient.BuildLoudnessNormalizationCommands(LibMpvLoudnessNormalizationMode.Off);
        Assert.Single(offCmds);
        Assert.Equal(["af", "remove", $"@{LibMpvPlaybackClient.LoudnessNormalizationFilterLabel}"], offCmds[0]);

        var stdCmds = LibMpvPlaybackClient.BuildLoudnessNormalizationCommands(LibMpvLoudnessNormalizationMode.Standard);
        Assert.Equal(2, stdCmds.Count);
        Assert.Equal(["af", "remove", $"@{LibMpvPlaybackClient.LoudnessNormalizationFilterLabel}"], stdCmds[0]);
        Assert.Equal(["af", "add", standardSpec], stdCmds[1]);

        Assert.Equal("オフ", LibMpvPlaybackClient.FormatLoudnessNormalizationModeLabel(LibMpvLoudnessNormalizationMode.Off));
        Assert.Equal("標準", LibMpvPlaybackClient.FormatLoudnessNormalizationModeLabel(LibMpvLoudnessNormalizationMode.Standard));
        Assert.Equal("強め", LibMpvPlaybackClient.FormatLoudnessNormalizationModeLabel(LibMpvLoudnessNormalizationMode.Strong));

        Assert.Null(LibMpvPlaybackWindowHost.FormatLoudnessNormalizationBadge(LibMpvLoudnessNormalizationMode.Off));
        Assert.Equal("[自動音量]", LibMpvPlaybackWindowHost.FormatLoudnessNormalizationBadge(LibMpvLoudnessNormalizationMode.Standard));
        Assert.Equal("[自動音量:強]", LibMpvPlaybackWindowHost.FormatLoudnessNormalizationBadge(LibMpvLoudnessNormalizationMode.Strong));
    }

    [Fact]
    public async Task LauncherAppliesInitialAndRuntimeLoudnessNormalizationAndDisplaysRestoredChannelVolumeOsd()
    {
        using var dll = new TestLibrary();
        using var timeout = new CancellationTokenSource(TestTimeout);

        // 初期状態が Off のときは LoadFile 後に SetLoudnessNormalization が呼ばれない
        var offClient = new ControlledClient();
        var offWindow = new ControlledWindow(static () => { }, new LibMpvPlaybackAudioState(50, Muted: false))
        {
            LoudnessNormalization = LibMpvLoudnessNormalizationMode.Off,
            RestoredChannelVolume = false,
        };
        var offLauncher = new LibMpvPlaybackPlayerLauncher(dll.Path, _ => offClient, _ => new(offWindow));
        var offLaunch = offLauncher.LaunchAsync(Source, timeout.Token).AsTask();
        await offClient.Loaded.Task.WaitAsync(timeout.Token);
        offClient.Signal(LibMpvPlaybackEvent.FileLoaded);
        await using (await offLaunch.WaitAsync(timeout.Token))
        {
            Assert.Empty(offClient.LoudnessModes);
            Assert.DoesNotContain(offClient.OsdMessages, m => m.Text.Contains("チャンネル音量を復元", StringComparison.Ordinal));
        }

        // 初期状態が Standard かつ RestoredChannelVolume = true の場合
        var client = new ControlledClient { LoudnessApplyResult = true };
        var window = new ControlledWindow(static () => { }, new LibMpvPlaybackAudioState(45, Muted: false))
        {
            LoudnessNormalization = LibMpvLoudnessNormalizationMode.Standard,
            RestoredChannelVolume = true,
        };
        var launcher = new LibMpvPlaybackPlayerLauncher(dll.Path, _ => client, _ => new(window));
        var launching = launcher.LaunchAsync(Source, timeout.Token).AsTask();
        await client.Loaded.Task.WaitAsync(timeout.Token);
        client.Signal(LibMpvPlaybackEvent.FileLoaded);
        // 2 回目の FileLoaded（再読込など）では復元 OSD を重複表示しない
        client.Signal(LibMpvPlaybackEvent.FileLoaded);
        await using var player = await launching.WaitAsync(timeout.Token);

        Assert.Equal([LibMpvLoudnessNormalizationMode.Standard], client.LoudnessModes);
        Assert.Single(client.OsdMessages, m => m.Text == "チャンネル音量を復元: 45%");

        window.RaiseLoudnessNormalizationChanged(LibMpvLoudnessNormalizationMode.Strong);
        window.RaiseLoudnessNormalizationChanged(LibMpvLoudnessNormalizationMode.Off);
        client.LoudnessApplyResult = false;
        window.RaiseLoudnessNormalizationChanged(LibMpvLoudnessNormalizationMode.Standard);

        Assert.Equal(
        [
            LibMpvLoudnessNormalizationMode.Standard,
            LibMpvLoudnessNormalizationMode.Strong,
            LibMpvLoudnessNormalizationMode.Off,
            LibMpvLoudnessNormalizationMode.Standard,
        ], client.LoudnessModes);
        Assert.Contains(client.OsdMessages, m => m.Text == "音量自動調整: 強め");
        Assert.Contains(client.OsdMessages, m => m.Text == "音量自動調整: オフ");
        Assert.Contains(client.OsdMessages, m => m.Text == "音量自動調整: この libmpv では利用できません");
    }

    private sealed class ControlledClient(
        Action<PlaybackMediaContainer, uint, LibMpvPlaybackAudioState, bool>? setStartupOptions = null) : ILibMpvPlaybackClient
    {
        private readonly Channel<LibMpvPlaybackEvent> _events = Channel.CreateUnbounded<LibMpvPlaybackEvent>();
        public TaskCompletionSource<(string StreamUrl, PlaybackMediaContainer Container, uint WindowId, bool LowLatency)> Loaded { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public LibMpvPlaybackAudioState InitialAudio { get; private set; }
        public List<int> Volumes { get; } = [];
        public List<bool> Mutes { get; } = [];
        public List<LibMpvLoudnessNormalizationMode> LoudnessModes { get; } = [];
        public bool LoudnessApplyResult { get; set; } = true;
        public List<bool> Pauses { get; } = [];
        public List<double> Speeds { get; } = [];
        public List<(string Text, int DurationMs)> OsdMessages { get; } = [];
        public List<double> Seeks { get; } = [];
        public List<string> SelectedAudioDevices { get; } = [];
        public IReadOnlyList<LibMpvAudioDevice> AudioDevices { get; init; } = [];
        public string? CurrentAudioDevice { get; set; }
        public int ReloadCount { get; private set; }
        public int DisposeCount { get; private set; }
        private int _statsReadCount;
        public int StatsReadCount => Volatile.Read(ref _statsReadCount);
        public TaskCompletionSource StatsRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void LoadFile(
            string streamUrl, PlaybackMediaContainer container, uint windowId, LibMpvPlaybackAudioState initialAudio, bool lowLatency)
        {
            setStartupOptions?.Invoke(container, windowId, initialAudio, lowLatency);
            InitialAudio = initialAudio;
            Loaded.SetResult((streamUrl, container, windowId, lowLatency));
        }

        public void SetVolume(int volume) => Volumes.Add(volume);
        public void SetMuted(bool muted) => Mutes.Add(muted);
        public bool SetLoudnessNormalization(LibMpvLoudnessNormalizationMode mode)
        {
            LoudnessModes.Add(mode);
            return LoudnessApplyResult;
        }
        public void SetPaused(bool paused) => Pauses.Add(paused);
        public void SetSpeed(double speed) => Speeds.Add(speed);
        public void Reload() => ReloadCount++;
        public void SeekRelative(double seconds) => Seeks.Add(seconds);
        public IReadOnlyList<LibMpvAudioDevice> GetAudioDevices() => AudioDevices;
        public string? GetCurrentAudioDevice() => CurrentAudioDevice;
        public void SetAudioDevice(string deviceName)
        {
            CurrentAudioDevice = deviceName;
            SelectedAudioDevices.Add(deviceName);
        }
        public void ShowOsdText(string text, int durationMs) => OsdMessages.Add((text, durationMs));
        public bool SaveScreenshot(string filePath) => true;
        public void SetVideoAdjustment(LibMpvVideoAdjustment adjustment) { }
        public LibMpvPlaybackStats? TryReadStats()
        {
            Interlocked.Increment(ref _statsReadCount);
            StatsRead.TrySetResult();
            return null;
        }
        public LibMpvPlaybackEvent WaitForEvent() => _events.Reader.ReadAsync().AsTask().GetAwaiter().GetResult();
        public void Wakeup() => Signal(LibMpvPlaybackEvent.Other);
        public void Dispose() => DisposeCount++;

        public void Signal(LibMpvPlaybackEvent notification) => _events.Writer.TryWrite(notification);
    }

    private sealed class ControlledWindow(
        Action verifyShutdownOrder,
        LibMpvPlaybackAudioState? initialAudio = null) : ILibMpvPlaybackWindow
    {
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private LibMpvPlaybackAudioState _audioState = (initialAudio ?? LibMpvPlaybackAudioState.Default).Normalized();
        public uint WindowId => 0x8001_0223;
        public LibMpvPlaybackAudioState AudioState => _audioState;
        public LibMpvLoudnessNormalizationMode LoudnessNormalization { get; set; }
        public bool RestoredChannelVolume { get; set; }
        public event Action<LibMpvPlaybackAudioState>? AudioStateChanged;
        public event Action<LibMpvLoudnessNormalizationMode>? LoudnessNormalizationChanged;
        public event Action<bool>? PauseChanged;
        public event Action<double>? SpeedChanged;
        public event Action? ReloadRequested;
        public event Action<double>? SeekRequested;
        public Func<(IReadOnlyList<LibMpvAudioDevice> Devices, string? CurrentDevice)>? AudioDevicesProvider { get; set; }
        public event Action<string>? AudioDeviceSelected;
        public event Action<string, int>? OsdMessageRequested;
        public Task Closed => _closed.Task;
        public int DisposeCount { get; private set; }

        public void RaiseAudioChanged(LibMpvPlaybackAudioState state)
        {
            _audioState = state.Normalized();
            AudioStateChanged?.Invoke(_audioState);
        }

        public void RaiseLoudnessNormalizationChanged(LibMpvLoudnessNormalizationMode mode)
        {
            LoudnessNormalization = mode;
            LoudnessNormalizationChanged?.Invoke(mode);
        }

        public void RaisePauseChanged(bool paused) => PauseChanged?.Invoke(paused);

        public void RaiseSpeedChanged(double speed) => SpeedChanged?.Invoke(speed);

        public void RaiseReloadRequested() => ReloadRequested?.Invoke();

        public void RaiseSeekRequested(double seconds) => SeekRequested?.Invoke(seconds);

        public void RaiseAudioDeviceSelected(string deviceName) => AudioDeviceSelected?.Invoke(deviceName);

        public void RaiseOsdMessageRequested(string text, int durationMs) => OsdMessageRequested?.Invoke(text, durationMs);

        public void Close() => _closed.TrySetResult();

        public ValueTask DisposeAsync()
        {
            verifyShutdownOrder();
            DisposeCount++;
            Close();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TestLibrary : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("nova-libmpv-");

        public TestLibrary()
        {
            Path = System.IO.Path.Combine(_directory.FullName, "libmpv-2.dll");
            File.WriteAllBytes(Path, []);
        }

        public string Path { get; }

        public void Dispose()
        {
            File.Delete(Path);
            _directory.Delete();
        }
    }

    [Theory]
    [InlineData("https://example.com/path", "https://example.com/path")]
    [InlineData("http://example.com", "http://example.com/")]
    [InlineData("file:///C:/Windows/System32/calc.exe", null)]
    [InlineData("\\\\attacker\\share\\evil.exe", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("ms-msdt:/id", null)]
    [InlineData("https://user:pass@example.com", null)]
    [InlineData("https://example.com/\r\nbad", null)]
    public void NormalizeExternalWebUrl_OnlyAllowsSafeHttpAndHttpsUrls(string input, string? expected)
    {
        Assert.Equal(expected, PeerCast.Nova.Windows.LibMpvPlaybackWindowHost.NormalizeExternalWebUrl(input));
    }

    [Fact]
    public void BbsSidePanelWindowStatePersistsClampsAndDefaultsForLegacyJson()
    {
        var tempDir = Directory.CreateTempSubdirectory("nova-bbsside-");
        try
        {
            var path = Path.Combine(tempDir.FullName, "embedded-player-window.json");
            var store = new LibMpvPlaybackWindowStateStore(path);
            store.Update(new LibMpvPlaybackWindowState(
                BbsSidePanelEnabled: true,
                BbsSidePanelWidth: 420));

            var reloaded = new LibMpvPlaybackWindowStateStore(path);
            Assert.True(reloaded.Current.BbsSidePanelEnabled);
            Assert.Equal(420, reloaded.Current.BbsSidePanelWidth);

            // 範囲外の幅は最小・最大値へクランプされる。
            store.Update(s => s with { BbsSidePanelWidth = 50 });
            Assert.Equal(LibMpvPlaybackWindowState.MinBbsSidePanelWidth, store.Current.BbsSidePanelWidth);
            store.Update(s => s with { BbsSidePanelWidth = 2000 });
            Assert.Equal(LibMpvPlaybackWindowState.MaxBbsSidePanelWidth, store.Current.BbsSidePanelWidth);

            // Equals / GetHashCode がサイドパネル設定の差異を検出する。
            var stateA = LibMpvPlaybackWindowState.Default with { BbsSidePanelEnabled = true, BbsSidePanelWidth = 360 };
            var stateB = LibMpvPlaybackWindowState.Default with { BbsSidePanelEnabled = false, BbsSidePanelWidth = 360 };
            var stateC = LibMpvPlaybackWindowState.Default with { BbsSidePanelEnabled = true, BbsSidePanelWidth = 400 };
            Assert.NotEqual(stateA, stateB);
            Assert.NotEqual(stateA, stateC);
            Assert.NotEqual(stateA.GetHashCode(), stateB.GetHashCode());

            // 既存 JSON に新フィールドがない場合はデフォルト値（OFF / 340px）になる。
            File.WriteAllText(path, """{"VideoWidth":960,"VideoHeight":540}""");
            var legacyReloaded = new LibMpvPlaybackWindowStateStore(path);
            Assert.False(legacyReloaded.Current.BbsSidePanelEnabled);
            Assert.Equal(LibMpvPlaybackWindowState.DefaultBbsSidePanelWidth, legacyReloaded.Current.BbsSidePanelWidth);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void BbsSidePanelLayoutComputesDockedLegacyTimeshiftAndFullscreenRects()
    {
        // 1. サイドパネル ON（通常視聴）
        var docked = LibMpvPlaybackWindowHost.ComputeClientLayout(
            clientWidth: 960 + 340 + LibMpvPlaybackWindowHost.BbsSidePanelSplitterWidth,
            clientHeight: 540 + 20,
            hasBbs: true,
            bbsSidePanelActive: true,
            preferredSidePanelWidth: 340,
            isTimeshift: false,
            fullscreen: false);
        Assert.Equal(0, docked.VideoRect.Left);
        Assert.Equal(960, docked.VideoRect.Right);
        Assert.Equal(540, docked.VideoRect.Bottom);
        Assert.Equal(960, docked.SplitterRect.Left);
        Assert.Equal(964, docked.SplitterRect.Right);
        Assert.Equal(964, docked.BbsThreadBarRect.Left);
        Assert.Equal(1304, docked.BbsThreadBarRect.Right);
        Assert.Equal(20, docked.BbsThreadBarRect.Bottom);
        Assert.Equal(20, docked.BbsSidePanelRect.Top);
        Assert.Equal(518, docked.BbsSidePanelRect.Bottom);
        Assert.Equal(518, docked.BbsInputAreaRect.Top);
        Assert.Equal(540, docked.BbsInputAreaRect.Bottom);
        Assert.Equal(540, docked.StatusBarTop);

        Assert.True(LibMpvPlaybackWindowHost.IsClientPointInVideoAreaRect(docked, 100, 100));
        Assert.False(LibMpvPlaybackWindowHost.IsClientPointInVideoAreaRect(docked, 962, 100));
        Assert.False(LibMpvPlaybackWindowHost.IsClientPointInVideoAreaRect(docked, 1000, 100));
        Assert.False(LibMpvPlaybackWindowHost.IsClientPointInVideoAreaRect(docked, 100, 545));

        // 2. サイドパネル ON + タイムシフトバー併用（タイムシフトバーは映像幅のみ）
        var timeshift = LibMpvPlaybackWindowHost.ComputeClientLayout(
            clientWidth: 1304,
            clientHeight: 588,
            hasBbs: true,
            bbsSidePanelActive: true,
            preferredSidePanelWidth: 340,
            isTimeshift: true,
            fullscreen: false);
        Assert.Equal(540, timeshift.VideoRect.Bottom);
        Assert.Equal(0, timeshift.TimeshiftBarRect.Left);
        Assert.Equal(960, timeshift.TimeshiftBarRect.Right);
        Assert.Equal(540, timeshift.TimeshiftBarRect.Top);
        Assert.Equal(568, timeshift.TimeshiftBarRect.Bottom);
        Assert.Equal(568, timeshift.StatusBarTop);

        // 3. サイドパネル OFF（従来の縦配置）
        var legacy = LibMpvPlaybackWindowHost.ComputeClientLayout(
            clientWidth: 960,
            clientHeight: 540 + 20 + 22 + 20,
            hasBbs: true,
            bbsSidePanelActive: false,
            preferredSidePanelWidth: 340,
            isTimeshift: false,
            fullscreen: false);
        Assert.Equal(960, legacy.VideoRect.Right);
        Assert.Equal(540, legacy.VideoRect.Bottom);
        Assert.Equal(0, legacy.SplitterRect.Right);
        Assert.Equal(0, legacy.BbsSidePanelRect.Right);
        Assert.Equal(540, legacy.BbsThreadBarRect.Top);
        Assert.Equal(560, legacy.BbsInputAreaRect.Top);

        // 4. フルスクリーン時は全面映像・サイドパネル非表示
        var fs = LibMpvPlaybackWindowHost.ComputeClientLayout(
            clientWidth: 1920,
            clientHeight: 1080,
            hasBbs: true,
            bbsSidePanelActive: false,
            preferredSidePanelWidth: 340,
            isTimeshift: true,
            fullscreen: true);
        Assert.Equal(1920, fs.VideoRect.Right);
        Assert.Equal(1080, fs.VideoRect.Bottom);
        Assert.Equal(0, fs.BbsSidePanelRect.Right);

        // 5. 狭いウィンドウ時は映像最小幅を維持しつつパネル幅を縮小
        var narrow = LibMpvPlaybackWindowHost.ComputeClientLayout(
            clientWidth: 320,
            clientHeight: 300,
            hasBbs: true,
            bbsSidePanelActive: true,
            preferredSidePanelWidth: 340,
            isTimeshift: false,
            fullscreen: false);
        Assert.True(narrow.VideoRect.Right - narrow.VideoRect.Left >= LibMpvPlaybackWindowState.MinVideoWidth);

        // 6. スプリッター幅クランプとトグル時モニタークランプ
        Assert.Equal(LibMpvPlaybackWindowState.MinBbsSidePanelWidth, LibMpvPlaybackWindowHost.ClampSidePanelWidthFromSplitterX(1200, 1180));
        Assert.Equal(LibMpvPlaybackWindowState.MaxBbsSidePanelWidth, LibMpvPlaybackWindowHost.ClampSidePanelWidthFromSplitterX(1200, 100));

        var currentOuter = new Win32WindowNativeMethods.WindowRectangle { Left = 800, Top = 100, Right = 1776, Bottom = 740 };
        var workArea = new Win32WindowNativeMethods.WindowRectangle { Left = 0, Top = 0, Right = 1920, Bottom = 1040 };
        var toggledOn = LibMpvPlaybackWindowHost.ComputeToggledSidePanelOuterRect(
            currentOuter,
            currentClientWidth: 960,
            currentClientHeight: 602,
            targetClientWidth: 960 + 344,
            targetClientHeight: 560,
            workArea);
        Assert.True(toggledOn.Right <= workArea.Right);
        Assert.True(toggledOn.Left < currentOuter.Left);
        Assert.Equal(960 + 344 + 16, toggledOn.Right - toggledOn.Left);
    }

    [Fact]
    public void MiniPlayerWindowStatePersistsClampsComputesBoundsAndDefaultsForLegacyJson()
    {
        var tempDir = Directory.CreateTempSubdirectory("nova-miniplayer-");
        try
        {
            var path = Path.Combine(tempDir.FullName, "embedded-player-window.json");
            var store = new LibMpvPlaybackWindowStateStore(path);
            store.Update(new LibMpvPlaybackWindowState(
                MiniPlayerLeft: 1400,
                MiniPlayerTop: 720,
                MiniPlayerWidth: 480,
                MiniPlayerHeight: 270));

            var reloaded = new LibMpvPlaybackWindowStateStore(path);
            Assert.Equal(1400, reloaded.Current.MiniPlayerLeft);
            Assert.Equal(720, reloaded.Current.MiniPlayerTop);
            Assert.Equal(480, reloaded.Current.MiniPlayerWidth);
            Assert.Equal(270, reloaded.Current.MiniPlayerHeight);

            // 範囲外のサイズは最小・最大値へクランプされる。
            store.Update(s => s with { MiniPlayerWidth = 100, MiniPlayerHeight = 50 });
            Assert.Equal(LibMpvPlaybackWindowState.MinMiniPlayerWidth, store.Current.MiniPlayerWidth);
            Assert.Equal(LibMpvPlaybackWindowState.MinMiniPlayerHeight, store.Current.MiniPlayerHeight);
            store.Update(s => s with { MiniPlayerWidth = 4000, MiniPlayerHeight = 2000 });
            Assert.Equal(LibMpvPlaybackWindowState.MaxMiniPlayerWidth, store.Current.MiniPlayerWidth);
            Assert.Equal(LibMpvPlaybackWindowState.MaxMiniPlayerHeight, store.Current.MiniPlayerHeight);

            // Equals / GetHashCode がミニプレイヤー設定の差異を検出する。
            var stateA = LibMpvPlaybackWindowState.Default with { MiniPlayerLeft = 100, MiniPlayerTop = 200, MiniPlayerWidth = 400, MiniPlayerHeight = 225 };
            var stateB = LibMpvPlaybackWindowState.Default with { MiniPlayerLeft = 150, MiniPlayerTop = 200, MiniPlayerWidth = 400, MiniPlayerHeight = 225 };
            var stateC = LibMpvPlaybackWindowState.Default with { MiniPlayerLeft = 100, MiniPlayerTop = 200, MiniPlayerWidth = 480, MiniPlayerHeight = 270 };
            Assert.NotEqual(stateA, stateB);
            Assert.NotEqual(stateA, stateC);
            Assert.NotEqual(stateA.GetHashCode(), stateB.GetHashCode());

            // 既存 JSON に新フィールドがない場合は既定サイズ（400×225 / 位置未指定）になる。
            File.WriteAllText(path, """{"VideoWidth":960,"VideoHeight":540}""");
            var legacyReloaded = new LibMpvPlaybackWindowStateStore(path);
            Assert.Null(legacyReloaded.Current.MiniPlayerLeft);
            Assert.Null(legacyReloaded.Current.MiniPlayerTop);
            Assert.Equal(LibMpvPlaybackWindowState.DefaultMiniPlayerWidth, legacyReloaded.Current.MiniPlayerWidth);
            Assert.Equal(LibMpvPlaybackWindowState.DefaultMiniPlayerHeight, legacyReloaded.Current.MiniPlayerHeight);

            // 初回（位置未保存）は作業領域の右下隅へ配置される。
            var defaultBounds = LibMpvPlaybackWindowState.ComputeMiniPlayerBounds(
                savedLeft: null,
                savedTop: null,
                savedWidth: 400,
                savedHeight: 225,
                workLeft: 0,
                workTop: 0,
                workRight: 1920,
                workBottom: 1040);
            Assert.Equal((1920 - 400 - LibMpvPlaybackWindowState.MiniPlayerEdgeMargin, 1040 - 225 - LibMpvPlaybackWindowState.MiniPlayerEdgeMargin, 400, 225), defaultBounds);

            // 作業領域内の保存位置はそのまま復元され、はみ出しはクランプされる。
            var restoredBounds = LibMpvPlaybackWindowState.ComputeMiniPlayerBounds(
                savedLeft: 1600,
                savedTop: 900,
                savedWidth: 400,
                savedHeight: 225,
                workLeft: 0,
                workTop: 0,
                workRight: 1920,
                workBottom: 1040);
            Assert.Equal((1520, 815, 400, 225), restoredBounds);

            // 完全に画面外の保存位置は既定の右下隅へフォールバックする。
            var offscreenFallback = LibMpvPlaybackWindowState.ComputeMiniPlayerBounds(
                savedLeft: 4000,
                savedTop: 3000,
                savedWidth: 400,
                savedHeight: 225,
                workLeft: 0,
                workTop: 0,
                workRight: 1920,
                workBottom: 1040);
            Assert.Equal(defaultBounds, offscreenFallback);

            // マルチモニタ環境で他モニタ上に可視な保存位置はそのまま維持される。
            var multiMonitor = LibMpvPlaybackWindowState.ComputeMiniPlayerBounds(
                savedLeft: 2100,
                savedTop: 120,
                savedWidth: 480,
                savedHeight: 270,
                workLeft: 0,
                workTop: 0,
                workRight: 1920,
                workBottom: 1040,
                savedPositionVisibleOnAnyMonitor: true);
            Assert.Equal((2100, 120, 480, 270), multiMonitor);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void MiniPlayerLayoutUsesFullVideoAreaAndExposesMouseGestureAction()
    {
        var miniLayout = LibMpvPlaybackWindowHost.ComputeClientLayout(
            clientWidth: 400,
            clientHeight: 225,
            hasBbs: true,
            bbsSidePanelActive: false,
            preferredSidePanelWidth: 340,
            isTimeshift: true,
            fullscreen: false,
            miniPlayer: true);

        Assert.Equal(0, miniLayout.VideoRect.Left);
        Assert.Equal(0, miniLayout.VideoRect.Top);
        Assert.Equal(400, miniLayout.VideoRect.Right);
        Assert.Equal(225, miniLayout.VideoRect.Bottom);
        Assert.Equal(0, miniLayout.BbsSidePanelRect.Right);
        Assert.Equal(0, miniLayout.BbsThreadBarRect.Bottom);
        Assert.Equal(0, miniLayout.TimeshiftBarRect.Bottom);
        Assert.Equal(225, miniLayout.StatusBarTop);
        Assert.True(LibMpvPlaybackWindowHost.IsClientPointInVideoAreaRect(miniLayout, 200, 220));

        Assert.Contains(LibMpvMouseGestureAction.ToggleMiniPlayer, LibMpvMouseGestureCatalog.MiddleClickOptions);
        Assert.Equal("ミニプレイヤー切替", LibMpvMouseGestureCatalog.GetActionLabel(LibMpvMouseGestureAction.ToggleMiniPlayer));
    }

    [Theory]
    [InlineData(false, false, false, false, false, true)]
    [InlineData(true, false, false, false, false, false)]
    [InlineData(false, true, false, false, false, false)]
    [InlineData(false, false, true, false, false, false)]
    [InlineData(false, false, false, true, false, false)]
    [InlineData(false, false, false, false, true, false)]
    public void ShouldCaptureNormalWindowBoundsRejectsMaximizedAndNonNormalStates(
        bool isFullscreen,
        bool isMiniPlayer,
        bool isBorderlessMaximized,
        bool isZoomed,
        bool isIconic,
        bool expected)
    {
        var actual = LibMpvPlaybackWindowHost.ShouldCaptureNormalWindowBounds(
            isFullscreen,
            isMiniPlayer,
            isBorderlessMaximized,
            isZoomed,
            isIconic);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(@"\\attacker.example\share\libmpv-2.dll")]
    [InlineData(@"\\?\C:\mpv\libmpv-2.dll")]
    [InlineData(@"C:\mpv\libmpv-2.dll:ads.dll")]
    public void IsLibraryPathAndRecordedFilePathRejectUncAndAdsPaths(string unsafePath)
    {
        Assert.False(LibMpvPlaybackPlayerLauncher.IsLibraryPath(unsafePath));
        Assert.False(LibMpvPlaybackPlayerLauncher.IsLocalRecordedFilePath(unsafePath.Replace(".dll", ".flv", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(false, false, false, "ToBorderlessNormal")]
    [InlineData(false, false, true, "ToBorderlessMaximized")]
    [InlineData(true, false, false, "ToOverlappedNormal")]
    [InlineData(true, true, false, "ToOverlappedMaximized")]
    public void ResolveBorderlessTransitionPreservesMaximizedStateAcrossToggle(
        bool currentlyBorderless,
        bool currentlyBorderlessMaximized,
        bool currentlyZoomed,
        string expected)
    {
        var actual = LibMpvPlaybackWindowHost.ResolveBorderlessTransition(
            currentlyBorderless,
            currentlyBorderlessMaximized,
            currentlyZoomed);
        Assert.Equal(expected, actual.ToString());
    }
}
