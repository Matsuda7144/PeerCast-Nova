using System.Runtime.InteropServices;

namespace PeerCast.Nova.App.Tests;

public sealed class GenesisCustomNotificationSoundTests : IDisposable
{
    private readonly string _root;

    public GenesisCustomNotificationSoundTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"PeerCast-Nova-CustomSound-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    [Fact]
    public void ValidateHandlesEmptyQuotedRelativeDirectoryMissingAndExistingPaths()
    {
        var (emptyPath, emptyError) = GenesisNotificationSoundPath.Validate("   ");
        Assert.Null(emptyPath);
        Assert.Null(emptyError);

        var (illegalPath, illegalError) = GenesisNotificationSoundPath.Validate("C:\\temp\\bad\"name.wav");
        Assert.Null(illegalPath);
        Assert.NotNull(illegalError);

        var (relativePath, relativeError) = GenesisNotificationSoundPath.Validate("sounds\\notify.wav");
        Assert.Null(relativePath);
        Assert.NotNull(relativeError);

        var (dirPath, dirError) = GenesisNotificationSoundPath.Validate(_root);
        Assert.Null(dirPath);
        Assert.NotNull(dirError);

        var missing = Path.Combine(_root, "missing.mp3");
        var (missingPath, missingError) = GenesisNotificationSoundPath.Validate(missing);
        Assert.Null(missingPath);
        Assert.NotNull(missingError);

        var existing = Path.Combine(_root, "notify.wav");
        File.WriteAllBytes(existing, []);
        var (validPath, validError) = GenesisNotificationSoundPath.Validate($"  \"{existing}\"  ");
        Assert.Equal(existing, validPath);
        Assert.Null(validError);
    }

    [Fact]
    public async Task SettingsAndDispatcherPropagateCustomSoundFilePath()
    {
        var soundPath = Path.Combine(_root, "alert.mp3");
        var player = new RecordingCustomSoundPlayer();
        GenesisChannelNotificationPreferences? saved = null;
        var settings = new GenesisChannelNotificationSettings(
            GenesisChannelNotificationPreferences.Default,
            player);
        settings.BindPersistence(next =>
        {
            saved = next;
            return true;
        });

        Assert.Equal(
            GenesisChannelNotificationSettingsMutationResult.Changed,
            settings.SetCustomSoundFilePath($"  \"{soundPath}\"  "));
        Assert.Equal(soundPath, settings.Current.CustomSoundFilePath);
        Assert.Equal(soundPath, saved?.CustomSoundFilePath);

        await settings.TestSoundAsync();
        Assert.Equal([soundPath], player.PlayedPaths);

        var channel = new GenesisChannelItem("TestCh", "pcp://example/1", ChannelId: "0123456789ABCDEF0123456789ABCDEF");
        var entry = new GenesisChannelPresenceEntry(
            GenesisChannelIdentity.GetStableKey(channel),
            channel,
            GenesisChannelPresenceState.Active,
            IsCurrentlyObserved: true,
            IsNew: true,
            ConsecutiveMissingSuccessfulRefreshes: 0,
            KnownYellowPageIds: []);
        var snapshot = new GenesisChannelPresenceSnapshot(
            [entry],
            [new GenesisChannelPresenceTransition(
                GenesisChannelPresenceTransitionKind.BecameActive,
                entry)]);
        var notifications = GenesisChannelNotificationProjection.Create(snapshot, [], settings.Current);
        var notification = Assert.Single(notifications);
        Assert.Equal(soundPath, notification.CustomSoundFilePath);

        var dispatcher = new GenesisChannelNotificationDispatcher(new NoopPresenter(), player);
        await dispatcher.DispatchAsync(notification);
        Assert.Equal([soundPath, soundPath], player.PlayedPaths);

        Assert.Equal(
            GenesisChannelNotificationSettingsMutationResult.Changed,
            settings.SetCustomSoundFilePath(null));
        Assert.Null(settings.Current.CustomSoundFilePath);
        await settings.TestSoundAsync();
        Assert.Equal([soundPath, soundPath, null], player.PlayedPaths);
    }

    [Fact]
    public async Task PlayCoreRoutesSystemWavMediaFoundationAndMciCorrectly()
    {
        var wavPath = Path.Combine(_root, "chime.wav");
        var mp3Path = Path.Combine(_root, "chime.mp3");
        var m4aPath = Path.Combine(_root, "chime.m4a");
        File.WriteAllBytes(wavPath, []);
        File.WriteAllBytes(mp3Path, []);
        File.WriteAllBytes(m4aPath, []);

        var playCalls = new List<(string? Sound, uint Flags)>();
        var mfCalls = new List<string>();
        var mciCalls = new List<string>();
        var mfStops = 0;

        // 1. null -> MF/MCI 停止＋既定システム音
        await SystemGenesisSystemNotificationSoundPlayer.PlayCoreAsync(
            null,
            (s, f) => { playCalls.Add((s, f)); return true; },
            p => { mfCalls.Add(p); return true; },
            () => mfStops++,
            cmd => { mciCalls.Add(cmd); return 0; },
            p => p,
            File.Exists,
            Directory.Exists);
        Assert.Equal("SystemAsterisk", Assert.Single(playCalls).Sound);
        Assert.Equal(1, mfStops);
        Assert.Contains("close peercast_nova_notify", mciCalls);

        // 2. .wav 成功 -> PlaySoundW のみで再生
        playCalls.Clear();
        mfCalls.Clear();
        mciCalls.Clear();
        await SystemGenesisSystemNotificationSoundPlayer.PlayCoreAsync(
            wavPath,
            (s, f) => { playCalls.Add((s, f)); return true; },
            p => { mfCalls.Add(p); return true; },
            () => mfStops++,
            cmd => { mciCalls.Add(cmd); return 0; },
            p => p,
            File.Exists,
            Directory.Exists);
        Assert.Equal(wavPath, Assert.Single(playCalls).Sound);
        Assert.Empty(mfCalls);
        Assert.DoesNotContain(mciCalls, c => c.StartsWith("play ", StringComparison.Ordinal));

        // 3. .wav で PlaySoundW 失敗 -> Media Foundation 成功なら MF で再生完了
        playCalls.Clear();
        mfCalls.Clear();
        mciCalls.Clear();
        await SystemGenesisSystemNotificationSoundPlayer.PlayCoreAsync(
            wavPath,
            (s, f) => { playCalls.Add((s, f)); return false; },
            p => { mfCalls.Add(p); return true; },
            () => mfStops++,
            cmd => { mciCalls.Add(cmd); return 0; },
            p => p,
            File.Exists,
            Directory.Exists);
        Assert.Equal(wavPath, Assert.Single(mfCalls));
        Assert.DoesNotContain(mciCalls, c => c.StartsWith("play ", StringComparison.Ordinal));

        // 4. .mp3 / .m4a -> WAV/MCI 停止後に Media Foundation で再生
        playCalls.Clear();
        mfCalls.Clear();
        mciCalls.Clear();
        await SystemGenesisSystemNotificationSoundPlayer.PlayCoreAsync(
            m4aPath,
            (s, f) => { playCalls.Add((s, f)); return true; },
            p => { mfCalls.Add(p); return true; },
            () => mfStops++,
            cmd => { mciCalls.Add(cmd); return 0; },
            p => p,
            File.Exists,
            Directory.Exists);
        Assert.Null(Assert.Single(playCalls).Sound);
        Assert.Equal(m4aPath, Assert.Single(mfCalls));
        Assert.DoesNotContain(mciCalls, c => c.StartsWith("play ", StringComparison.Ordinal));

        // 5. Media Foundation 失敗時のみ MCI へフォールバック
        playCalls.Clear();
        mfCalls.Clear();
        mciCalls.Clear();
        await SystemGenesisSystemNotificationSoundPlayer.PlayCoreAsync(
            mp3Path,
            (s, f) => { playCalls.Add((s, f)); return true; },
            p => { mfCalls.Add(p); return false; },
            () => mfStops++,
            cmd => { mciCalls.Add(cmd); return 0; },
            p => p,
            File.Exists,
            Directory.Exists);
        Assert.Equal(mp3Path, Assert.Single(mfCalls));
        Assert.Contains(mciCalls, c => c == $"open \"{mp3Path}\" type mpegvideo alias peercast_nova_notify");
        Assert.Contains(mciCalls, c => c == "play peercast_nova_notify from 0");

        // 6. Media Foundation / MCI 双方失敗時は InvalidOperationException
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await SystemGenesisSystemNotificationSoundPlayer.PlayCoreAsync(
                mp3Path,
                (_, _) => true,
                _ => false,
                () => { },
                cmd => cmd.StartsWith("open ", StringComparison.Ordinal) ? 277u : 0u,
                p => p,
                File.Exists,
                Directory.Exists));

        // 7. 存在しないファイルは InvalidOperationException
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await SystemGenesisSystemNotificationSoundPlayer.PlayCoreAsync(
                Path.Combine(_root, "absent.mp3"),
                (_, _) => true,
                _ => true,
                () => { },
                _ => 0u,
                p => p,
                File.Exists,
                Directory.Exists));
    }

    [Fact]
    public void BrowseForNotificationSoundFileHandlesSelectionCancelAndErrors()
    {
        var chosen = Path.Combine(_root, "custom.mp3");
        string? observedFilter = null;
        var okResult = GenesisGuiNextPlaybackSettingsWindow.BrowseForNotificationSoundFile(
            0,
            null,
            (ref GenesisGuiNextPlaybackSettingsWindow.OpenFileName dialog) =>
            {
                observedFilter = dialog.Filter;
                var chars = (chosen + '\0').ToCharArray();
                Marshal.Copy(chars, 0, dialog.File, chars.Length);
                return true;
            },
            () => 0,
            Marshal.FreeHGlobal,
            _ => { });
        Assert.False(okResult.Failed);
        Assert.Equal(chosen, okResult.SelectedPath);
        Assert.Contains("*.wav;*.mp3", observedFilter, StringComparison.Ordinal);
        Assert.Contains("*.m4a", observedFilter, StringComparison.Ordinal);
        Assert.Contains("*.flac", observedFilter, StringComparison.Ordinal);

        var cancelResult = GenesisGuiNextPlaybackSettingsWindow.BrowseForNotificationSoundFile(
            0,
            null,
            (ref GenesisGuiNextPlaybackSettingsWindow.OpenFileName dialog) => false,
            () => 0,
            Marshal.FreeHGlobal,
            _ => { });
        Assert.False(cancelResult.Failed);
        Assert.Null(cancelResult.SelectedPath);

        string? logged = null;
        var errorResult = GenesisGuiNextPlaybackSettingsWindow.BrowseForNotificationSoundFile(
            0,
            null,
            (ref GenesisGuiNextPlaybackSettingsWindow.OpenFileName dialog) => false,
            () => 0x3002,
            Marshal.FreeHGlobal,
            msg => logged = msg);
        Assert.True(errorResult.Failed);
        Assert.Null(errorResult.SelectedPath);
        Assert.Contains("0x00003002", logged, StringComparison.Ordinal);
    }

    [Fact]
    public void MciWorkerThreadUsesStaApartmentOnWindows()
    {
        var thread = SystemGenesisSystemNotificationSoundPlayer.CreateMciWorkerThread(() => { });
        Assert.True(thread.IsBackground);
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(ApartmentState.STA, thread.GetApartmentState());
        }
    }

    [Fact]
    public async Task MediaFoundationPlayerStartsStreamsAndStopsOnSameThreadWithoutCrashing()
    {
        var emptyPath = Path.Combine(_root, "empty.mp3");
        File.WriteAllBytes(emptyPath, []);
        Assert.False(WindowsMediaFoundationNotificationSoundPlayer.TryStartPlayback(emptyPath, out _));

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // 0.2 秒間の無音 16-bit PCM WAV (8000 Hz, mono) を生成して実スレッド再生・停止を検証する。
        var wavPath = Path.Combine(_root, "silence.wav");
        const int sampleRate = 8000;
        const int dataBytes = sampleRate / 5 * 2;
        using (var fs = File.Create(wavPath))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write("RIFF"u8);
            bw.Write(36 + dataBytes);
            bw.Write("WAVE"u8);
            bw.Write("fmt "u8);
            bw.Write(16);
            bw.Write((short)1);
            bw.Write((short)1);
            bw.Write(sampleRate);
            bw.Write(sampleRate * 2);
            bw.Write((short)2);
            bw.Write((short)16);
            bw.Write("data"u8);
            bw.Write(dataBytes);
            bw.Write(new byte[dataBytes]);
        }

        var started = WindowsMediaFoundationNotificationSoundPlayer.TryStartPlayback(wavPath, out var diagnostic);
        if (!started && diagnostic is not null && diagnostic.StartsWith("waveOutOpen=", StringComparison.Ordinal))
        {
            return;
        }

        Assert.True(started, $"Media Foundation playback failed: {diagnostic}");
        await Task.Delay(100);
        WindowsMediaFoundationNotificationSoundPlayer.Stop();
    }

    private sealed class RecordingCustomSoundPlayer : IGenesisSystemNotificationSoundPlayer
    {
        public List<string?> PlayedPaths { get; } = [];

        public ValueTask PlayAsync(CancellationToken cancellationToken = default) =>
            PlayAsync(null, cancellationToken);

        public ValueTask PlayAsync(string? customSoundFilePath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PlayedPaths.Add(customSoundFilePath);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class NoopPresenter : IGenesisChannelNotificationPresenter
    {
        public ValueTask PresentAsync(GenesisChannelNotification notification, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }
}
