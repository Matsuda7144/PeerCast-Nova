using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using PeerCast.Nova.Playback;
using PeerCast.Nova.Windows;

namespace PeerCast.Nova.App.Tests;

public sealed class LibMpvVideoControlsTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData(0.0, 0.0, "0ms")]
    [InlineData(0.05, 0.05, "+50ms")]
    [InlineData(-0.15, -0.15, "-150ms")]
    [InlineData(10.0, 5.0, "+5000ms")]
    [InlineData(-10.0, -5.0, "-5000ms")]
    [InlineData(double.NaN, 0.0, "0ms")]
    [InlineData(double.PositiveInfinity, 0.0, "0ms")]
    public void AudioDelay_ClampsAndFormatsCorrectly(double input, double expectedSeconds, string expectedLabel)
    {
        Assert.Equal(expectedSeconds, LibMpvAudioDelay.Clamp(input));
        Assert.Equal(expectedLabel, LibMpvAudioDelay.FormatLabel(input));
        Assert.Equal(0.0, LibMpvAudioDelay.Clamp(-0.0));
        Assert.False(double.IsNegative(LibMpvAudioDelay.Clamp(-0.0)));
    }

    [Fact]
    public void VideoTransform_SupportsAspectCycleZoomClampAndReset()
    {
        var t = LibMpvVideoTransform.Default;
        Assert.True(t.IsDefault);
        Assert.Equal("-1", t.ToAspectRatioOption());
        Assert.Equal("自動", t.FormatAspectRatioLabel());
        Assert.Equal("100%", t.FormatZoomPercent());

        var cycled = t.CycleAspectRatio();
        Assert.Equal(LibMpvAspectRatioMode.Ratio16x9, cycled.AspectRatio);
        Assert.Equal("16:9", cycled.ToAspectRatioOption());
        cycled = cycled.CycleAspectRatio();
        Assert.Equal("4:3", cycled.ToAspectRatioOption());
        cycled = cycled.CycleAspectRatio();
        Assert.Equal("21:9", cycled.ToAspectRatioOption());
        cycled = cycled.CycleAspectRatio();
        Assert.Equal("1:1", cycled.ToAspectRatioOption());
        cycled = cycled.CycleAspectRatio();
        Assert.Equal("-1", cycled.ToAspectRatioOption());

        var zoomed = new LibMpvVideoTransform(LibMpvAspectRatioMode.Ratio16x9, 5.0, CropBlackBars: true).Clamped();
        Assert.Equal(LibMpvVideoTransform.MaxZoom, zoomed.Zoom);
        Assert.Equal("200%", zoomed.FormatZoomPercent());
        Assert.False(zoomed.IsDefault);

        var invalidAspect = new LibMpvVideoTransform((LibMpvAspectRatioMode)999, double.NaN, false).Clamped();
        Assert.True(invalidAspect.IsDefault);
    }

    [Theory]
    [InlineData((int)LibMpvHardwareDecodeMode.AutoSafe, "auto-safe", "自動（推奨）")]
    [InlineData((int)LibMpvHardwareDecodeMode.AutoCopy, "auto-copy", "自動・コピーバック")]
    [InlineData((int)LibMpvHardwareDecodeMode.D3d11va, "d3d11va", "Direct3D 11")]
    [InlineData((int)LibMpvHardwareDecodeMode.Software, "no", "オフ（ソフトウェア）")]
    [InlineData(99, "auto-safe", "自動（推奨）")]
    public void HardwareDecodeMode_MapsOptionsAndAppliesAtStartup(
        int modeValue, string expectedOption, string expectedLabel)
    {
        var mode = (LibMpvHardwareDecodeMode)modeValue;
        Assert.Equal(expectedOption, LibMpvHardwareDecodeModes.ToMpvOption(mode));
        Assert.Equal(expectedLabel, LibMpvHardwareDecodeModes.FormatLabel(mode));

        var applied = new Dictionary<string, string>(StringComparer.Ordinal);
        LibMpvPlaybackClient.SetStartupOptions(
            (k, v) => applied[k] = v,
            PlaybackMediaContainer.FlashVideo,
            10,
            LibMpvPlaybackAudioState.Default,
            lowLatency: false,
            isTimeshift: false,
            forceDemuxerFormat: true,
            hardwareDecodeMode: mode);
        Assert.Equal(expectedOption, applied["hwdec"]);
    }

    [Fact]
    public void ScreenshotPaths_NormalizesValidPathsAndRejectsUnsafePaths()
    {
        var validInput = OperatingSystem.IsWindows() ? @"C:\NovaShots\Sub\" : "/tmp/NovaShots/Sub/";
        var expectedValid = OperatingSystem.IsWindows() ? @"C:\NovaShots\Sub" : "/tmp/NovaShots/Sub";
        Assert.Equal(expectedValid, LibMpvScreenshotPaths.NormalizeCustomDirectory(validInput));
        Assert.Equal(expectedValid, LibMpvScreenshotPaths.ResolveDirectory(validInput));
        Assert.False(LibMpvScreenshotPaths.IsUnsafeDirectoryPath(validInput));

        Assert.Null(LibMpvScreenshotPaths.NormalizeCustomDirectory("   "));
        Assert.False(LibMpvScreenshotPaths.IsUnsafeDirectoryPath("   "));
        Assert.Equal(LibMpvScreenshotPaths.ResolveDefaultDirectory(), LibMpvScreenshotPaths.ResolveDirectory(null));

        string[] unsafePaths =
        [
            @"\\server\share\shots",
            @"\\?\C:\shots",
            "//server/share/shots",
            @"C:\shots:stream",
            "relative/shots",
            "C:\\shots\0bad",
        ];
        foreach (var bad in unsafePaths)
        {
            Assert.Null(LibMpvScreenshotPaths.NormalizeCustomDirectory(bad));
            Assert.True(LibMpvScreenshotPaths.IsUnsafeDirectoryPath(bad));
        }
    }

    [Fact]
    public void ClipboardImageHelper_ExtractsDibFromValidBmpAndRejectsInvalidData()
    {
        var bmp = new byte[64];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(2), 64);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(10), 54);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18), 2);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bmp.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bmp.AsSpan(28), 32);
        bmp[54] = 0xAA;

        Assert.True(LibMpvClipboardImageHelper.TryExtractDibBytes(bmp, out var dib));
        Assert.Equal(50, dib.Length);
        Assert.Equal(0xAA, dib[40]);

        Assert.False(LibMpvClipboardImageHelper.TryExtractDibBytes(new byte[20], out _));

        var badMagic = (byte[])bmp.Clone();
        badMagic[0] = (byte)'P';
        Assert.False(LibMpvClipboardImageHelper.TryExtractDibBytes(badMagic, out _));

        var badOffset = (byte[])bmp.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(badOffset.AsSpan(10), 999);
        Assert.False(LibMpvClipboardImageHelper.TryExtractDibBytes(badOffset, out _));
    }

    [Fact]
    public void ExclusiveAudioFocusCoordinator_MutesInactiveWindowsAndRestoresOnCloseOrDisable()
    {
        var coordinator = new LibMpvExclusiveAudioFocusCoordinator();
        var w1 = Guid.NewGuid();
        var w2 = Guid.NewGuid();
        var w3 = Guid.NewGuid();
        bool m1 = false, m2 = false, m3 = false;

        coordinator.Register(w1, m => m1 = m, initialEnabled: true);
        Assert.False(m1);

        coordinator.Register(w2, m => m2 = m, initialEnabled: true);
        Assert.True(m1);
        Assert.False(m2);

        coordinator.Register(w3, m => m3 = m, initialEnabled: true);
        Assert.True(m1);
        Assert.True(m2);
        Assert.False(m3);

        coordinator.NotifyActivated(w1);
        Assert.False(m1);
        Assert.True(m2);
        Assert.True(m3);

        // アクティブ窓 w1 を閉じると残存する最後の窓 w3 が復帰する。
        coordinator.Unregister(w1);
        Assert.True(m2);
        Assert.False(m3);

        // 機能を無効化すると全窓が解除される。
        coordinator.SetEnabled(false);
        Assert.False(coordinator.IsEnabled);
        Assert.False(m2);
        Assert.False(m3);

        coordinator.Unregister(w2);
        coordinator.Unregister(w3);
    }

    [Fact]
    public void ScreenshotPaths_RejectMixedSlashUncDeviceAndInvalidChars()
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (var bad in new[] { @"\/attacker\share", @"/\attacker\share", @"\/.\pipe\test", @"\\.\pipe\test", @"C:\bad*dir", @"C:\bad?dir", @"C:\dir:ads" })
        {
            Assert.Null(LibMpvScreenshotPaths.NormalizeCustomDirectory(bad));
            Assert.True(LibMpvScreenshotPaths.IsUnsafeDirectoryPath(bad));
        }
    }

    [Fact]
    public void ClipboardImageHelper_RejectsTruncatedBmpAndPacksGapBeforePixels()
    {
        // 2x2 24bpp BMP: stride = ((2*24+31)/32)*4 = 8 bytes, pixels = 16 bytes
        var gap = 8;
        var pixelOffset = 14 + 40 + gap;
        var bmp = new byte[pixelOffset + 16];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(2), (uint)bmp.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(10), (uint)pixelOffset);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(14), 40); // biSize
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18), 2);   // biWidth
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22), 2);   // biHeight
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bmp.AsSpan(26), 1);  // biPlanes
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bmp.AsSpan(28), 24); // biBitCount
        bmp[pixelOffset] = 0xAB;

        Assert.True(LibMpvClipboardImageHelper.TryExtractDibBytes(bmp, out var dib));
        Assert.Equal(40 + 16, dib.Length);
        Assert.Equal(0xAB, dib[40]);

        // 切り詰め BMP は拒否すること。
        var truncated = bmp[..^4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(truncated.AsSpan(2), (uint)truncated.Length);
        Assert.False(LibMpvClipboardImageHelper.TryExtractDibBytes(truncated, out _));
    }

    [Fact]
    public void MenuCommandIds_AudioDevicesDoNotCollideWithOtherMenuCommands()
    {
        var type = typeof(LibMpvPlaybackWindowHost);
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var audioBase = (uint)type.GetField("MenuCmdAudioDeviceBase", flags)!.GetRawConstantValue()!;
        var maxAudio = (int)type.GetField("MaxAudioDeviceMenuItems", flags)!.GetRawConstantValue()!;
        var audioEnd = audioBase + (uint)maxAudio;

        var otherCommands = type.GetFields(flags)
            .Where(f => f.IsLiteral && f.Name.StartsWith("MenuCmd", StringComparison.Ordinal) && f.Name != "MenuCmdAudioDeviceBase")
            .Select(f => (f.Name, Value: (uint)f.GetRawConstantValue()!))
            .ToArray();

        foreach (var (name, value) in otherCommands)
        {
            Assert.False(value >= audioBase && value < audioEnd, $"{name}={value} が MenuCmdAudioDeviceBase ({audioBase}..{audioEnd - 1}) と衝突しています。");
        }
    }

    [Fact]
    public void WindowState_PersistsAndNormalizesNewVideoControlsProperties()
    {
        var customDir = OperatingSystem.IsWindows() ? @"C:\NovaShots\" : "/tmp/NovaShots/";
        var expectedDir = OperatingSystem.IsWindows() ? @"C:\NovaShots" : "/tmp/NovaShots";
        var state = new LibMpvPlaybackWindowState(
            HardwareDecodeMode: LibMpvHardwareDecodeMode.D3d11va,
            ScreenshotOutputDirectory: customDir,
            ExclusiveAudioFocusEnabled: true).Normalized();

        Assert.Equal(LibMpvHardwareDecodeMode.D3d11va, state.HardwareDecodeMode);
        Assert.Equal(expectedDir, state.ScreenshotOutputDirectory);
        Assert.True(state.ExclusiveAudioFocusEnabled);

        var json = JsonSerializer.Serialize(state);
        var roundTripped = JsonSerializer.Deserialize<LibMpvPlaybackWindowState>(json)!.Normalized();
        Assert.Equal(state, roundTripped);

        // 旧バージョンの JSON でも既定値へ安全にフォールバックする。
        var legacy = JsonSerializer.Deserialize<LibMpvPlaybackWindowState>("""{"Volume":80,"Muted":false}""")!.Normalized();
        Assert.Equal(LibMpvHardwareDecodeMode.AutoSafe, legacy.HardwareDecodeMode);
        Assert.Null(legacy.ScreenshotOutputDirectory);
        Assert.False(legacy.ExclusiveAudioFocusEnabled);
    }

    [Fact]
    public async Task Launcher_ForwardsVideoControlsAudioDelayAndExclusiveMuteToClient()
    {
        var tempDir = Directory.CreateTempSubdirectory("peercast-nova-vctrl-");
        try
        {
            var dllPath = Path.Combine(tempDir.FullName, "libmpv-2.dll");
            await File.WriteAllBytesAsync(dllPath, [0x4D, 0x5A]);
            var shotDir = Path.Combine(tempDir.FullName, "shots");

            var client = new StubClient();
            var window = new StubWindow
            {
                HardwareDecodeMode = LibMpvHardwareDecodeMode.AutoCopy,
                ScreenshotOutputDirectory = shotDir,
            };
            var launcher = new LibMpvPlaybackPlayerLauncher(dllPath, _ => client, _ => new ValueTask<ILibMpvPlaybackWindow>(window));

            var source = new DailyPlaybackPlayerSource(
                "http://127.0.0.1:45913/stream/531dc8dfc7fb42928ac2c0a626517a87",
                "http://127.0.0.1:45913/pls/531dc8dfc7fb42928ac2c0a626517a87.pls",
                "Test Channel",
                null);

            var launchTask = launcher.LaunchAsync(source, CancellationToken.None).AsTask();
            await client.Loaded.Task.WaitAsync(TestTimeout);
            client.Signal(LibMpvPlaybackEvent.FileLoaded);
            await using var lifetime = await launchTask.WaitAsync(TestTimeout);

            Assert.Equal(LibMpvHardwareDecodeMode.AutoCopy, client.StartupHwdec);

            window.RaiseAudioDelayChanged(0.15);
            Assert.Equal(0.15, client.LastAudioDelay);

            var transform = new LibMpvVideoTransform(LibMpvAspectRatioMode.Ratio21x9, 0.2, CropBlackBars: true);
            window.RaiseVideoTransformChanged(transform, "アスペクト比: 21:9");
            Assert.Equal(transform, client.LastVideoTransform);

            window.RaiseHardwareDecodeModeChanged(LibMpvHardwareDecodeMode.Software);
            Assert.Equal(LibMpvHardwareDecodeMode.Software, client.LastHardwareDecodeMode);

            window.RaiseEffectiveMuteChanged(true);
            Assert.True(client.LastMuted);

            window.RaiseScreenshotRequested();
            Assert.NotNull(client.LastScreenshotPath);
            Assert.StartsWith(shotDir, client.LastScreenshotPath!, StringComparison.OrdinalIgnoreCase);
            Assert.True(Directory.Exists(shotDir));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task BackupArchive_RejectsUnsafeScreenshotOutputDirectory()
    {
        var tempDir = Directory.CreateTempSubdirectory("peercast-nova-backup-shot-");
        try
        {
            var zipPath = Path.Combine(tempDir.FullName, "bad-shot.zip");
            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                WriteZipEntry(archive, NovaBackupArchive.ManifestEntryName,
                    JsonSerializer.Serialize(new NovaBackupManifest(1, "v0.7.3", DateTimeOffset.UtcNow, [NovaBackupArchive.EmbeddedPlayerWindowEntryName])));
                WriteZipEntry(archive, NovaBackupArchive.EmbeddedPlayerWindowEntryName,
                    """{"Volume":100,"ScreenshotOutputDirectory":"\\\\attacker\\share\\shots"}""");
            }

            var error = await Assert.ThrowsAsync<InvalidDataException>(async () =>
                await NovaBackupArchive.ReadAndValidateAsync(zipPath, CancellationToken.None));
            Assert.Contains("スナップショット保存先", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    private static void WriteZipEntry(ZipArchive archive, string name, string content)
    {
        var entry = archive.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }

    private sealed class StubClient : ILibMpvPlaybackClient
    {
        private readonly System.Threading.Channels.Channel<LibMpvPlaybackEvent> _events =
            System.Threading.Channels.Channel.CreateUnbounded<LibMpvPlaybackEvent>();

        public TaskCompletionSource Loaded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public LibMpvHardwareDecodeMode StartupHwdec { get; private set; }
        public double? LastAudioDelay { get; private set; }
        public LibMpvVideoTransform? LastVideoTransform { get; private set; }
        public LibMpvHardwareDecodeMode? LastHardwareDecodeMode { get; private set; }
        public bool LastMuted { get; private set; }
        public string? LastScreenshotPath { get; private set; }

        public void LoadFile(string streamUrl, PlaybackMediaContainer container, uint windowId, LibMpvPlaybackAudioState initialAudio, bool lowLatency) =>
            LoadFile(streamUrl, container, windowId, initialAudio, lowLatency, isTimeshift: false, LibMpvHardwareDecodeMode.AutoSafe);

        public void LoadFile(string streamUrl, PlaybackMediaContainer container, uint windowId, LibMpvPlaybackAudioState initialAudio, bool lowLatency, bool isTimeshift, LibMpvHardwareDecodeMode hardwareDecodeMode)
        {
            StartupHwdec = hardwareDecodeMode;
            LastMuted = initialAudio.Muted;
            Loaded.TrySetResult();
        }

        public void SetVolume(int volume) { }
        public void SetMuted(bool muted) => LastMuted = muted;
        public void SetAudioDelay(double seconds) => LastAudioDelay = seconds;
        public void SetPaused(bool paused) { }
        public void SetSpeed(double speed) { }
        public void ShowOsdText(string text, int durationMs) { }
        public bool SaveScreenshot(string filePath) { LastScreenshotPath = filePath; return true; }
        public void SetVideoAdjustment(LibMpvVideoAdjustment adjustment) { }
        public void SetVideoTransform(LibMpvVideoTransform transform) => LastVideoTransform = transform;
        public void SetHardwareDecodeMode(LibMpvHardwareDecodeMode mode) => LastHardwareDecodeMode = mode;
        public LibMpvPlaybackStats? TryReadStats() => null;
        public void Signal(LibMpvPlaybackEvent ev) => _events.Writer.TryWrite(ev);
        public LibMpvPlaybackEvent WaitForEvent() => _events.Reader.ReadAsync().AsTask().GetAwaiter().GetResult();
        public void Wakeup() => _events.Writer.TryWrite(LibMpvPlaybackEvent.Ended);
        public void Dispose() => _events.Writer.TryComplete();
    }

    private sealed class StubWindow : ILibMpvPlaybackWindow
    {
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public uint WindowId => 1;
        public LibMpvPlaybackAudioState AudioState => LibMpvPlaybackAudioState.Default;
        public LibMpvHardwareDecodeMode HardwareDecodeMode { get; init; } = LibMpvHardwareDecodeMode.AutoSafe;
        public string? ScreenshotOutputDirectory { get; init; }
        public event Action<LibMpvPlaybackAudioState>? AudioStateChanged;
        public event Action? ScreenshotRequested;
        public event Action<double>? AudioDelayChanged;
        public event Action<LibMpvVideoTransform, string>? VideoTransformChanged;
        public event Action<LibMpvHardwareDecodeMode>? HardwareDecodeModeChanged;
        public event Action<bool>? EffectiveMuteChanged;
        public Task Closed => _closed.Task;

        public void RaiseAudioDelayChanged(double seconds) => AudioDelayChanged?.Invoke(seconds);
        public void RaiseVideoTransformChanged(LibMpvVideoTransform transform, string summary) => VideoTransformChanged?.Invoke(transform, summary);
        public void RaiseHardwareDecodeModeChanged(LibMpvHardwareDecodeMode mode) => HardwareDecodeModeChanged?.Invoke(mode);
        public void RaiseEffectiveMuteChanged(bool muted) => EffectiveMuteChanged?.Invoke(muted);
        public void RaiseScreenshotRequested() => ScreenshotRequested?.Invoke();

        public ValueTask DisposeAsync()
        {
            _ = AudioStateChanged;
            _closed.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }
}
