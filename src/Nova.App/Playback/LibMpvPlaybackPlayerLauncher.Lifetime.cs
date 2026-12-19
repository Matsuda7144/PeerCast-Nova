using PeerCast.Nova.Playback.Bbs;
using PeerCast.Nova.Windows;

namespace PeerCast.Nova.App;

internal sealed partial class LibMpvPlaybackPlayerLauncher
{
    private sealed class Lifetime : IDailyPlaybackPlayerLifetime
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly TaskCompletionSource _fileLoaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly LibMpvPlaybackAudioSessionStore _audioStore;
        private readonly bool _lowLatency;
        private int _disposed;

        public Lifetime(
            ILibMpvPlaybackWindow window,
            Func<ILibMpvPlaybackClient> openClient,
            DailyPlaybackPlayerSource source,
            LibMpvPlaybackAudioSessionStore audioStore,
            bool lowLatency)
        {
            _audioStore = audioStore;
            _lowLatency = lowLatency;
            Completion = RunAsync(window, openClient, source);
        }

        public Task Completion { get; }

        public async Task WaitUntilReadyAsync(CancellationToken cancellationToken)
        {
            try
            {
                await Task.WhenAny(_fileLoaded.Task, Completion)
                    .WaitAsync(OpenTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw new LibMpvPlaybackException("libmpv timed out opening the loopback HTTP stream.");
            }

            if (Completion.IsCompleted)
            {
                await Completion.ConfigureAwait(false);
                if (!_fileLoaded.Task.IsCompletedSuccessfully)
                {
                    throw new LibMpvPlaybackException("Embedded playback ended before the loopback HTTP stream opened.");
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            var ownsStop = Interlocked.Exchange(ref _disposed, 1) == 0;
            if (ownsStop)
            {
                _stop.Cancel();
            }
            try
            {
                await Completion.ConfigureAwait(false);
            }
            catch (LibMpvPlaybackException)
            {
                // Startup and playback observers receive this failure from Completion.
            }
            finally
            {
                if (ownsStop)
                {
                    _stop.Dispose();
                }
            }
        }

        private async Task RunAsync(
            ILibMpvPlaybackWindow window, Func<ILibMpvPlaybackClient> openClient, DailyPlaybackPlayerSource source)
        {
            try
            {
                var player = Task.Factory.StartNew(() => RunPlayer(window, openClient, source),
                    CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                if (await Task.WhenAny(player, window.Closed).ConfigureAwait(false) == window.Closed)
                {
                    _stop.Cancel();
                }
                await player.ConfigureAwait(false);
            }
            finally
            {
                await window.DisposeAsync().ConfigureAwait(false);
            }

            await window.Closed.ConfigureAwait(false);
        }

        private void RunPlayer(
            ILibMpvPlaybackWindow window, Func<ILibMpvPlaybackClient> openClient, DailyPlaybackPlayerSource source)
        {
            if (_stop.IsCancellationRequested)
            {
                return;
            }

            using var client = openClient();
            if (_stop.IsCancellationRequested)
            {
                return;
            }

            void OnAudioStateChanged(LibMpvPlaybackAudioState state)
            {
                var normalized = state.Normalized();
                _audioStore.Update(normalized);
                client.SetVolume(normalized.Volume);
                client.SetMuted(window.EffectiveMuted);
            }

            void OnEffectiveMuteChanged(bool effectiveMuted) =>
                client.SetMuted(effectiveMuted);

            void OnAudioDelayChanged(double seconds)
            {
                client.SetAudioDelay(seconds);
            }

            void OnVideoTransformChanged(LibMpvVideoTransform transform, string summary)
            {
                client.SetVideoTransform(transform);
                client.ShowOsdText(summary, 2000);
            }

            void OnHardwareDecodeModeChanged(LibMpvHardwareDecodeMode mode)
            {
                client.SetHardwareDecodeMode(mode);
                client.ShowOsdText($"ハードウェアデコード: {LibMpvHardwareDecodeModes.FormatLabel(mode)}", 2000);
            }

            void OnLoudnessNormalizationChanged(LibMpvLoudnessNormalizationMode mode)
            {
                var applied = client.SetLoudnessNormalization(mode);
                var label = LibMpvPlaybackClient.FormatLoudnessNormalizationModeLabel(mode);
                client.ShowOsdText(
                    applied || mode == LibMpvLoudnessNormalizationMode.Off
                        ? $"音量自動調整: {label}"
                        : "音量自動調整: この libmpv では利用できません",
                    1500);
            }

            void OnBbsNewPostsReceived(IReadOnlyList<BbsPost> posts)
            {
                if (SelectBbsPostForOsd(window.BbsCommentOverlayEnabled, posts, window.BbsNgFilter) is { } post)
                {
                    client.ShowOsdText(LibMpvPlaybackClient.FormatLatestPostOsdAss(post), 6000);
                }
            }

            void OnScreenshotRequested()
            {
                try
                {
                    var directory = LibMpvScreenshotPaths.ResolveDirectory(window.ScreenshotOutputDirectory);
                    Directory.CreateDirectory(directory);
                    var filePath = LibMpvScreenshotPaths.CreateFilePath(directory, DateTimeOffset.Now);
                    if (client.SaveScreenshot(filePath))
                    {
                        client.ShowOsdText($"スナップショット保存: {Path.GetFileName(filePath)}", 2500);
                    }
                }
                catch
                {
                }
            }

            using var sessionStop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            var sessionToken = sessionStop.Token;

            void OnScreenshotClipboardRequested()
            {
                async Task CopyToClipboardAsync()
                {
                    var tempPath = Path.Combine(
                        Path.GetTempPath(),
                        $"peercast_nova_clip_{Guid.NewGuid():N}.bmp");
                    try
                    {
                        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
                        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
                        var saved = await client.SaveScreenshotAsync(tempPath, timeoutCts.Token).ConfigureAwait(false);
                        if (saved && LibMpvClipboardImageHelper.TryCopyBmpFileToClipboard(tempPath))
                        {
                            client.ShowOsdText("スナップショットをクリップボードにコピーしました", 2500);
                        }
                        else if (!sessionToken.IsCancellationRequested)
                        {
                            client.ShowOsdText("スナップショットのクリップボードコピーに失敗しました", 2500);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                    catch
                    {
                        if (!sessionToken.IsCancellationRequested)
                        {
                            client.ShowOsdText("スナップショットのクリップボードコピーに失敗しました", 2500);
                        }
                    }
                    finally
                    {
                        try
                        {
                            if (File.Exists(tempPath))
                            {
                                File.Delete(tempPath);
                            }
                        }
                        catch
                        {
                        }
                    }
                }

                PeerCast.Nova.Foundation.Threading.BackgroundTaskRunner.Observe(
                    CopyToClipboardAsync(),
                    "LibMpv.ScreenshotClipboard");
            }

            void OnVideoAdjustmentChanged(LibMpvVideoAdjustment adjustment, string summary)
            {
                client.SetVideoAdjustment(adjustment);
                client.ShowOsdText(summary, 2500);
            }

            void OnOsdMessageRequested(string text, int durationMs)
            {
                if (!string.IsNullOrWhiteSpace(text))
                {
                    client.ShowOsdText(text, Math.Max(300, durationMs));
                }
            }

            void OnPauseChanged(bool paused)
            {
                client.SetPaused(paused);
                client.ShowOsdText(paused ? "一時停止" : "再生再開", 1500);
            }

            void OnSpeedChanged(double speed)
            {
                var clamped = LibMpvPlaybackClient.ClampSpeed(speed);
                client.SetSpeed(clamped);
                client.ShowOsdText($"再生速度: {LibMpvPlaybackClient.FormatSpeedLabel(clamped)}", 1500);
            }

            void OnReloadRequested()
            {
                client.SetPaused(false);
                client.SetSpeed(1.0);
                client.Reload();
                client.ShowOsdText("ストリームを再読込しました", 1500);
            }

            void OnSeekRequested(double seconds)
            {
                var clamped = LibMpvPlaybackClient.ClampSeekDelta(seconds);
                if (Math.Abs(clamped) < 0.01)
                {
                    return;
                }

                client.SeekRelative(clamped);
                client.ShowOsdText($"シーク: {LibMpvPlaybackClient.FormatSeekOsd(clamped)}", 1500);
            }

            var timeshiftGate = new object();
            var streamBaseSeconds = 0.0;
            double? lastCacheEndSeconds = null;
            double? lastObservedDurationSeconds = null;

            void OnSeekAbsoluteRequested(double targetSeconds)
            {
                if (!double.IsFinite(targetSeconds))
                {
                    return;
                }

                double? observedDuration;
                lock (timeshiftGate)
                {
                    observedDuration = lastObservedDurationSeconds;
                }

                var duration = source.TimeshiftDurationSecondsProvider?.Invoke() ?? observedDuration ?? 0.0;
                var clampedTarget = duration > 0.0
                    ? Math.Clamp(targetSeconds, 0.0, duration)
                    : Math.Max(0.0, targetSeconds);

                bool canSeekInCache;
                lock (timeshiftGate)
                {
                    canSeekInCache = clampedTarget >= streamBaseSeconds &&
                        lastCacheEndSeconds is { } cacheEnd &&
                        clampedTarget <= cacheEnd + 0.5;
                }

                if (canSeekInCache || source.TimeshiftSeekUrlBuilder is null)
                {
                    client.SeekAbsolute(clampedTarget);
                }
                else
                {
                    var targetMs = (uint)Math.Max(0, Math.Round(clampedTarget * 1000.0));
                    var seekUrl = source.TimeshiftSeekUrlBuilder(targetMs);
                    lock (timeshiftGate)
                    {
                        streamBaseSeconds = clampedTarget;
                        lastCacheEndSeconds = null;
                    }

                    client.ReloadUrl(seekUrl);
                }

                client.ShowOsdText($"シーク: {LibMpvPlaybackWindowHost.FormatTimeshiftClock(clampedTarget)}", 1500);
            }

            void OnSeekToStartRequested()
            {
                bool canSeekInCache;
                lock (timeshiftGate)
                {
                    canSeekInCache = streamBaseSeconds <= 0.1 && lastCacheEndSeconds is not null;
                }

                if (canSeekInCache || source.TimeshiftSeekUrlBuilder is null)
                {
                    client.SeekAbsolute(0.0);
                }
                else
                {
                    var startUrl = source.TimeshiftSeekUrlBuilder(0);
                    lock (timeshiftGate)
                    {
                        streamBaseSeconds = 0.0;
                        lastCacheEndSeconds = null;
                    }

                    client.ReloadUrl(startUrl);
                }

                client.ShowOsdText("先頭から再生", 1500);
            }

            void OnJumpToLiveRequested()
            {
                client.SetPaused(false);
                client.SetSpeed(1.0);
                if (source.TimeshiftLiveUrlBuilder is { } buildLiveUrl)
                {
                    var liveUrl = buildLiveUrl();
                    var dur = source.TimeshiftDurationSecondsProvider?.Invoke() ?? 0.0;
                    lock (timeshiftGate)
                    {
                        streamBaseSeconds = Math.Max(0.0, dur - 2.0);
                        lastCacheEndSeconds = null;
                    }

                    client.ReloadUrl(liveUrl);
                }
                else
                {
                    var dur = source.TimeshiftDurationSecondsProvider?.Invoke() ?? 0.0;
                    client.SeekAbsolute(Math.Max(0.0, dur - 1.5));
                }

                client.ShowOsdText("最新位置へ移動", 1500);
            }

            void OnAudioDeviceSelected(string deviceName)
            {
                if (string.IsNullOrWhiteSpace(deviceName))
                {
                    return;
                }

                var trimmed = deviceName.Trim();
                client.SetAudioDevice(trimmed);
                var label = string.Equals(trimmed, "auto", StringComparison.Ordinal)
                    ? "自動選択"
                    : client.GetAudioDevices().FirstOrDefault(d => string.Equals(d.Name, trimmed, StringComparison.Ordinal))?.Description ?? trimmed;
                client.ShowOsdText($"音声出力: {label}", 2000);
            }

            void OnClipExportRequested(TimeSpan start, TimeSpan end)
            {
                if (source.ClipExportHandler is not { } handler)
                {
                    return;
                }

                async Task RunExportAsync()
                {
                    window.SetClipExportInProgress(true);
                    client.ShowOsdText(
                        $"クリップ書き出し中 ({LibMpvPlaybackWindowHost.FormatTimeshiftClock(start.TotalSeconds)} - {LibMpvPlaybackWindowHost.FormatTimeshiftClock(end.TotalSeconds)})...",
                        3000);
                    try
                    {
                        var result = await handler(start, end, sessionToken).ConfigureAwait(false);
                        if (result.Succeeded && !string.IsNullOrWhiteSpace(result.OutputPath))
                        {
                            client.ShowOsdText(
                                $"クリップ保存: {Path.GetFileName(result.OutputPath)} ({LibMpvPlaybackWindowHost.FormatTimeshiftClock(result.Duration.TotalSeconds)})",
                                4000);
                        }
                        else
                        {
                            client.ShowOsdText($"クリップ失敗: {result.Message ?? "書き出しに失敗しました。"}", 4000);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (Exception exception)
                    {
                        client.ShowOsdText($"クリップ失敗: {exception.Message}", 4000);
                    }
                    finally
                    {
                        window.SetClipExportInProgress(false);
                    }
                }

                PeerCast.Nova.Foundation.Threading.BackgroundTaskRunner.Observe(RunExportAsync(), "LibMpv.ClipExport");
            }

            window.AudioDevicesProvider = () => (client.GetAudioDevices(), client.GetCurrentAudioDevice());
            window.AudioStateChanged += OnAudioStateChanged;
            window.EffectiveMuteChanged += OnEffectiveMuteChanged;
            window.LoudnessNormalizationChanged += OnLoudnessNormalizationChanged;
            window.ScreenshotRequested += OnScreenshotRequested;
            window.ScreenshotClipboardRequested += OnScreenshotClipboardRequested;
            window.PauseChanged += OnPauseChanged;
            window.SpeedChanged += OnSpeedChanged;
            window.ReloadRequested += OnReloadRequested;
            window.SeekRequested += OnSeekRequested;
            window.SeekAbsoluteRequested += OnSeekAbsoluteRequested;
            window.SeekToStartRequested += OnSeekToStartRequested;
            window.JumpToLiveRequested += OnJumpToLiveRequested;
            window.ClipExportRequested += OnClipExportRequested;
            window.AudioDeviceSelected += OnAudioDeviceSelected;
            window.VideoAdjustmentChanged += OnVideoAdjustmentChanged;
            window.AudioDelayChanged += OnAudioDelayChanged;
            window.VideoTransformChanged += OnVideoTransformChanged;
            window.HardwareDecodeModeChanged += OnHardwareDecodeModeChanged;
            window.OsdMessageRequested += OnOsdMessageRequested;
            if (window.BbsSession is { } bbsSession)
            {
                bbsSession.NewPostsReceived += OnBbsNewPostsReceived;
            }

            using var statsStop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            var statsTask = PollStatsAsync(
                client,
                window,
                source,
                _fileLoaded.Task,
                (cacheEnd, observedDuration) =>
                {
                    lock (timeshiftGate)
                    {
                        lastCacheEndSeconds = cacheEnd;
                        if (observedDuration is > 0)
                        {
                            lastObservedDurationSeconds = observedDuration;
                        }
                    }
                },
                statsStop.Token);
            try
            {
                var initialAudio = window.AudioState.Normalized();
                _audioStore.Update(initialAudio);
                var startupAudio = initialAudio with { Muted = window.EffectiveMuted };
                var hwdecMode = window.HardwareDecodeMode;
                if (source.IsTimeshift || source.IsLocalRecordedFile)
                {
                    client.LoadFile(source.StreamUrl, source.Container, window.WindowId, startupAudio, lowLatency: false, isTimeshift: true, hwdecMode);
                }
                else
                {
                    client.LoadFile(source.StreamUrl, source.Container, window.WindowId, startupAudio, _lowLatency, isTimeshift: false, hwdecMode);
                }
                var currentAudio = window.AudioState.Normalized();
                var currentEffectiveMuted = window.EffectiveMuted;
                if (currentAudio != initialAudio)
                {
                    OnAudioStateChanged(currentAudio);
                }
                else if (currentEffectiveMuted != startupAudio.Muted)
                {
                    client.SetMuted(currentEffectiveMuted);
                }

                var initialLoudnessMode = window.LoudnessNormalization;
                if (initialLoudnessMode != LibMpvLoudnessNormalizationMode.Off)
                {
                    _ = client.SetLoudnessNormalization(initialLoudnessMode);
                }

                var showedRestoredChannelVolumeOsd = false;

                // Unregister and join any in-flight wakeup before releasing the mpv handle.
                using var wakeup = _stop.Token.UnsafeRegister(
                    static state => ((ILibMpvPlaybackClient)state!).Wakeup(), client);
                while (!_stop.IsCancellationRequested)
                {
                    var notification = client.WaitForEvent();
                    if (notification == LibMpvPlaybackEvent.Ended)
                    {
                        return;
                    }
                    if (notification == LibMpvPlaybackEvent.FileLoaded)
                    {
                        if (!showedRestoredChannelVolumeOsd && window.RestoredChannelVolume)
                        {
                            showedRestoredChannelVolumeOsd = true;
                            client.ShowOsdText($"チャンネル音量を復元: {window.AudioState.Normalized().FormatVolumeLabel()}", 1500);
                        }

                        _fileLoaded.TrySetResult();
                    }
                }
            }
            finally
            {
                sessionStop.Cancel();
                statsStop.Cancel();
                try
                {
                    // 専用プレイヤーウィンドウ終了時のバックグラウンド統計ループ回収（ConfigureAwait(false) 完結のためデッドロックしない）。
                    statsTask.GetAwaiter().GetResult();
                }
                catch
                {
                    // 統計ループの例外で後続のイベント購読解除をスキップさせない。
                }

                if (window.BbsSession is { } session)
                {
                    session.NewPostsReceived -= OnBbsNewPostsReceived;
                }

                window.OsdMessageRequested -= OnOsdMessageRequested;
                window.HardwareDecodeModeChanged -= OnHardwareDecodeModeChanged;
                window.VideoTransformChanged -= OnVideoTransformChanged;
                window.AudioDelayChanged -= OnAudioDelayChanged;
                window.VideoAdjustmentChanged -= OnVideoAdjustmentChanged;
                window.AudioDeviceSelected -= OnAudioDeviceSelected;
                window.AudioDevicesProvider = null;
                window.ClipExportRequested -= OnClipExportRequested;
                window.JumpToLiveRequested -= OnJumpToLiveRequested;
                window.SeekToStartRequested -= OnSeekToStartRequested;
                window.SeekAbsoluteRequested -= OnSeekAbsoluteRequested;
                window.SeekRequested -= OnSeekRequested;
                window.ReloadRequested -= OnReloadRequested;
                window.SpeedChanged -= OnSpeedChanged;
                window.PauseChanged -= OnPauseChanged;
                window.ScreenshotClipboardRequested -= OnScreenshotClipboardRequested;
                window.ScreenshotRequested -= OnScreenshotRequested;
                window.LoudnessNormalizationChanged -= OnLoudnessNormalizationChanged;
                window.EffectiveMuteChanged -= OnEffectiveMuteChanged;
                window.AudioStateChanged -= OnAudioStateChanged;
            }
        }

        private static async Task PollStatsAsync(
            ILibMpvPlaybackClient client,
            ILibMpvPlaybackWindow window,
            DailyPlaybackPlayerSource source,
            Task fileLoadedTask,
            Action<double?, double?> updateProgressState,
            CancellationToken cancellationToken)
        {
            await fileLoadedTask.WaitAsync(cancellationToken).ConfigureAwait(false);

            static void PublishChannelStatus(
                ILibMpvPlaybackWindow targetWindow,
                DailyPlaybackPlayerSource playbackSource)
            {
                if (playbackSource.ChannelStatusProvider is { } provider)
                {
                    targetWindow.UpdateChannelStatus(provider());
                }
            }

            static void PublishStats(
                ILibMpvPlaybackWindow targetWindow,
                LibMpvPlaybackStats stats,
                DailyPlaybackPlayerSource playbackSource,
                Action<double?, double?> onProgressState)
            {
                targetWindow.UpdateVideoStats(stats);
                if (!playbackSource.IsTimeshift && !playbackSource.IsLocalRecordedFile)
                {
                    return;
                }

                onProgressState(stats.CacheEndSeconds, stats.DurationSeconds);
                var pos = stats.TimePositionSeconds ?? 0.0;
                var dur = playbackSource.TimeshiftDurationSecondsProvider?.Invoke() ?? stats.DurationSeconds ?? 0.0;
                var active = playbackSource.TimeshiftRecordingActiveProvider?.Invoke() ?? false;
                targetWindow.UpdateTimeshiftProgress(pos, dur, stats.CacheEndSeconds, active, stats.IsPaused);
            }

            PublishChannelStatus(window, source);

            // Poll quickly at startup so 100% auto-resize triggers immediately when native video dimensions arrive.
            for (var i = 0; i < 15; i++)
            {
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
                PublishChannelStatus(window, source);
                var initialStats = client.TryReadStats();
                if (initialStats is not null)
                {
                    PublishStats(window, initialStats, source, updateProgressState);
                    if (initialStats.VideoWidth > 0 && initialStats.VideoHeight > 0)
                    {
                        break;
                    }
                }
            }

            var interval = (source.IsTimeshift || source.IsLocalRecordedFile) ? TimeSpan.FromMilliseconds(250) : TimeSpan.FromSeconds(1);
            using var timer = new PeriodicTimer(interval);
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                PublishChannelStatus(window, source);
                var stats = client.TryReadStats();
                if (stats is not null)
                {
                    PublishStats(window, stats, source, updateProgressState);
                }
                else if (source.IsTimeshift || source.IsLocalRecordedFile)
                {
                    var dur = source.TimeshiftDurationSecondsProvider?.Invoke() ?? 0.0;
                    var active = source.TimeshiftRecordingActiveProvider?.Invoke() ?? false;
                    window.UpdateTimeshiftProgress(0.0, dur, null, active, null);
                }
            }
        }
    }
}
