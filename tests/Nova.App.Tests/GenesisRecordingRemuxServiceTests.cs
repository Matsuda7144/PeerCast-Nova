using System.Buffers.Binary;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Core.Media;
using PeerCast.Nova.Core.Recording;
using PeerCast.Nova.Windows;

namespace PeerCast.Nova.App.Tests;

public sealed class GenesisRecordingRemuxServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "PeerCast-Nova-GenesisRecordingRemuxServiceTests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Remuxes_real_flv_and_resolves_unique_destination_when_mp4_already_exists()
    {
        Directory.CreateDirectory(_directory);
        var flvPath = Path.Combine(_directory, "sample.flv");
        await File.WriteAllBytesAsync(flvPath, BuildMinimalValidFlv());

        await using var service = new GenesisRecordingRemuxService(static () => []);
        var first = await service.RemuxToMp4Async(flvPath);
        Assert.True(first.Succeeded);
        Assert.Equal(Path.Combine(_directory, "sample.mp4"), first.DestinationPath);
        Assert.True(File.Exists(first.DestinationPath));

        var second = await service.RemuxToMp4Async(flvPath);
        Assert.True(second.Succeeded);
        Assert.Equal(Path.Combine(_directory, "sample_1.mp4"), second.DestinationPath);
        Assert.True(File.Exists(second.DestinationPath));
    }

    [Fact]
    public async Task Rejects_active_recording_concurrent_remux_already_mp4_invalid_ext_and_missing()
    {
        Directory.CreateDirectory(_directory);
        var flvPath = Path.Combine(_directory, "recording.flv");
        var mp4Path = Path.Combine(_directory, "recording.mp4");
        var binPath = Path.Combine(_directory, "recording.bin");
        await File.WriteAllBytesAsync(flvPath, BuildMinimalValidFlv());
        await File.WriteAllBytesAsync(mp4Path, [0x00, 0x00, 0x00, 0x18]);
        await File.WriteAllBytesAsync(binPath, [0x01, 0x02]);

        var activeHandle = new RecordingLiveFileHandle(
            new RecordingSessionId(Guid.NewGuid()),
            new ChannelId(Guid.NewGuid()),
            flvPath);

        await using var activeGuardService = new GenesisRecordingRemuxService(() => [activeHandle]);
        var activeRes = await activeGuardService.RemuxToMp4Async(flvPath);
        Assert.Equal(GenesisRecordingRemuxStatus.InUse, activeRes.Status);

        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var concurrentService = new GenesisRecordingRemuxService(
            static () => [],
            async (_, dest, _, token) =>
            {
                started.TrySetResult(true);
                await release.Task.WaitAsync(token);
                return new FlvToMp4RemuxResult(FlvToMp4RemuxStatus.Succeeded, dest, 1, 1, TimeSpan.FromSeconds(1), 100);
            });

        var inFlight = concurrentService.RemuxToMp4Async(flvPath).AsTask();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var duplicateRes = await concurrentService.RemuxToMp4Async(flvPath);
        Assert.Equal(GenesisRecordingRemuxStatus.InUse, duplicateRes.Status);

        release.TrySetResult(true);
        var completed = await inFlight;
        Assert.True(completed.Succeeded);

        Assert.Equal(GenesisRecordingRemuxStatus.AlreadyMp4, (await concurrentService.RemuxToMp4Async(mp4Path)).Status);
        Assert.Equal(GenesisRecordingRemuxStatus.InvalidTarget, (await concurrentService.RemuxToMp4Async(binPath)).Status);
        Assert.Equal(GenesisRecordingRemuxStatus.NotFound, (await concurrentService.RemuxToMp4Async(Path.Combine(_directory, "missing.flv"))).Status);
        Assert.Equal(GenesisRecordingRemuxStatus.InvalidTarget, (await concurrentService.RemuxToMp4Async("relative.flv")).Status);
    }

    [Fact]
    public async Task Remux_with_delete_source_removes_flv_only_after_successful_mp4_output()
    {
        Directory.CreateDirectory(_directory);
        var flvPath = Path.Combine(_directory, "auto_delete.flv");
        await File.WriteAllBytesAsync(flvPath, BuildMinimalValidFlv());

        await using var service = new GenesisRecordingRemuxService(static () => []);
        var result = await service.RemuxToMp4Async(flvPath, deleteSourceOnSuccess: true);

        Assert.True(result.Succeeded);
        Assert.True(result.SourceDeleted);
        Assert.NotNull(result.DestinationPath);
        Assert.True(File.Exists(result.DestinationPath));
        Assert.False(File.Exists(flvPath));
    }

    [Fact]
    public async Task Remux_with_delete_source_preserves_flv_when_protected_by_playback_or_remux_fails()
    {
        Directory.CreateDirectory(_directory);
        var protectedFlv = Path.Combine(_directory, "playing.flv");
        var brokenFlv = Path.Combine(_directory, "broken.flv");
        await File.WriteAllBytesAsync(protectedFlv, BuildMinimalValidFlv());
        await File.WriteAllBytesAsync(brokenFlv, [0x00, 0x01, 0x02, 0x03]);

        await using var service = new GenesisRecordingRemuxService(
            static () => [],
            getProtectedPlaybackPaths: () => [protectedFlv]);

        var protectedResult = await service.RemuxToMp4Async(protectedFlv, deleteSourceOnSuccess: true);
        Assert.True(protectedResult.Succeeded);
        Assert.False(protectedResult.SourceDeleted);
        Assert.True(File.Exists(protectedResult.DestinationPath));
        Assert.True(File.Exists(protectedFlv));

        var failedResult = await service.RemuxToMp4Async(brokenFlv, deleteSourceOnSuccess: true);
        Assert.False(failedResult.Succeeded);
        Assert.False(failedResult.SourceDeleted);
        Assert.True(File.Exists(brokenFlv));
    }

    [Fact]
    public async Task Composition_auto_remuxes_completed_recording_when_enabled_and_skips_hydrated_entries()
    {
        Directory.CreateDirectory(_directory);
        var settingsPath = Path.Combine(_directory, "settings.json");
        var store = new NovaSettingsStore(settingsPath);
        var outputSettings = new GenesisRecordingOutputDirectorySettings(store, _directory);
        Assert.Equal(
            GenesisRecordingOutputDirectorySaveResult.Saved,
            outputSettings.SaveRecordingSettings(
                directoryValue: null,
                updateDirectory: false,
                retentionHours: null,
                maxTotalGigabytes: null,
                autoRemuxToMp4: true,
                deleteFlvAfterAutoRemux: true));

        var hydratedFlv = Path.Combine(_directory, "hydrated.flv");
        var completedFlv = Path.Combine(_directory, "completed.flv");
        await File.WriteAllBytesAsync(hydratedFlv, BuildMinimalValidFlv());
        await File.WriteAllBytesAsync(completedFlv, BuildMinimalValidFlv());

        await using var composition = new PcpRecordingRuntimeComposition(
            () => _directory,
            historyStore: null,
            outputDirectorySettings: outputSettings);

        var tcs = new TaskCompletionSource<GenesisRecordingRemuxResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        composition.RemuxService.AutoRemuxCompleted += result => tcs.TrySetResult(result);

        var now = DateTimeOffset.UtcNow;
        var hydratedFact = CreateCompletedFact(hydratedFlv, now.AddMinutes(-10));
        composition.RecordingHistory.Hydrate(new GenesisRecordingHistorySnapshot(1, [hydratedFact], 0, 0));

        // Hydrate では自動変換されないこと
        Assert.False(tcs.Task.IsCompleted);
        Assert.True(File.Exists(hydratedFlv));
        Assert.False(File.Exists(Path.ChangeExtension(hydratedFlv, ".mp4")));

        var completedFact = CreateCompletedFact(completedFlv, now);
        composition.RecordingHistory.ObserveTerminal(completedFact);

        var autoResult = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(autoResult.Succeeded);
        Assert.True(autoResult.SourceDeleted);
        Assert.Equal(Path.ChangeExtension(completedFlv, ".mp4"), autoResult.DestinationPath);
        Assert.True(File.Exists(autoResult.DestinationPath));
        Assert.False(File.Exists(completedFlv));
        // Hydrate 側の FLV は手付かずのまま
        Assert.True(File.Exists(hydratedFlv));
        Assert.False(File.Exists(Path.ChangeExtension(hydratedFlv, ".mp4")));
    }

    private static RecordingSessionTerminalFact CreateCompletedFact(string flvPath, DateTimeOffset observedAtUtc)
    {
        var session = RecordingSinkSession.Manual(
            new RecordingSessionId(Guid.NewGuid()),
            new ChannelId(Guid.NewGuid()));
        var writeResult = RecordingFileWriteResult.FromFinalizedFacts(
            flvPath,
            new FileInfo(flvPath).Length,
            RecordingFileWriteCompletionKind.Stopped);
        return new RecordingSessionTerminalFact(
            session,
            channelName: "TestChannel",
            streamType: "FLV",
            requestedFileExtension: ".flv",
            admissionObservedAtUtc: observedAtUtc.AddMinutes(-1),
            terminalObservedAtUtc: observedAtUtc,
            kind: RecordingSinkSessionLifecycleKind.Completed,
            writeResult: writeResult);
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
    }

    private static byte[] BuildMinimalValidFlv()
    {
        // Minimal H.264 640x360 avcC + 1 keyframe
        byte[] avcC = [1, 66, 0, 30, 0xFF, 0xE1, 0, 7, 0x67, 0x42, 0x00, 0x1E, 0x9A, 0x74, 0x05, 1, 0, 4, 0x68, 0xEE, 0x3C, 0x80];
        byte[] nalu = [0x00, 0x00, 0x00, 0x02, 0x65, 0x88];

        using var ms = new MemoryStream();
        ms.Write([(byte)'F', (byte)'L', (byte)'V', 1, 0x01, 0, 0, 0, 9, 0, 0, 0, 0]);
        WriteVideoTag(ms, 0, 0x17, 0x00, avcC);
        WriteVideoTag(ms, 0, 0x17, 0x01, nalu);
        return ms.ToArray();
    }

    private static void WriteVideoTag(Stream stream, uint timestampMs, byte headerByte, byte avcPacketType, byte[] payload)
    {
        var bodyLen = 5 + payload.Length;
        var tag = new byte[11 + bodyLen + 4];
        tag[0] = 9;
        tag[1] = (byte)(bodyLen >> 16);
        tag[2] = (byte)(bodyLen >> 8);
        tag[3] = (byte)bodyLen;
        tag[4] = (byte)(timestampMs >> 16);
        tag[5] = (byte)(timestampMs >> 8);
        tag[6] = (byte)timestampMs;
        tag[7] = (byte)(timestampMs >> 24);
        tag[11] = headerByte;
        tag[12] = avcPacketType;
        payload.CopyTo(tag, 16);
        BinaryPrimitives.WriteUInt32BigEndian(tag.AsSpan(11 + bodyLen, 4), (uint)(11 + bodyLen));
        stream.Write(tag);
    }

    [Fact]
    public async Task RemuxToMp4Async_LogsWarningToInjectedLoggerWhenRemuxThrowsIoException()
    {
        Directory.CreateDirectory(_directory);
        var source = Path.Combine(_directory, "io-error.flv");
        await File.WriteAllBytesAsync(source, BuildMinimalValidFlv());
        var logger = new TestNovaLogger();
        await using var service = new GenesisRecordingRemuxService(
            static () => [],
            static (_, _, _, _) => Task.FromException<FlvToMp4RemuxResult>(new IOException("disk full")),
            logger: logger);

        var result = await service.RemuxToMp4Async(source);
        Assert.Equal(GenesisRecordingRemuxStatus.Failed, result.Status);
        var entry = Assert.Single(logger.Entries, e => e.Level == PeerCast.Nova.Foundation.Logging.LogLevel.Warning);
        Assert.IsType<IOException>(entry.Exception);
    }

    [Fact]
    public async Task ExportClipToMp4Async_exports_to_parent_from_timeshift_and_avoids_name_collisions()
    {
        Directory.CreateDirectory(_directory);
        var timeshiftDir = Path.Combine(_directory, "Timeshift");
        Directory.CreateDirectory(timeshiftDir);
        var logicalFlv = Path.Combine(timeshiftDir, "channel_rec.flv");
        var partialFile = logicalFlv + ".partial";
        await File.WriteAllBytesAsync(partialFile, BuildMinimalValidFlv());

        await using var service = new GenesisRecordingRemuxService(static () => []);
        var range = new FlvToMp4TrimRange(TimeSpan.FromSeconds(0), TimeSpan.FromSeconds(5));

        var first = await service.ExportClipToMp4Async(() => partialFile, logicalFlv, range);
        Assert.True(first.Succeeded);
        Assert.Equal(Path.Combine(_directory, "channel_rec_clip_00m00s-00m05s.mp4"), first.DestinationPath);
        Assert.True(File.Exists(first.DestinationPath));
        Assert.True(File.Exists(partialFile));

        // 同一区間の再書き出しでは _1.mp4 に連番回避される
        var second = await service.ExportClipToMp4Async(() => partialFile, logicalFlv, range);
        Assert.True(second.Succeeded);
        Assert.Equal(Path.Combine(_directory, "channel_rec_clip_00m00s-00m05s_1.mp4"), second.DestinationPath);
        Assert.True(File.Exists(second.DestinationPath));
    }

    [Fact]
    public void LibMpv_clip_point_helpers_update_start_and_end_safely()
    {
        var s1 = LibMpvPlaybackWindowHost.ApplyClipStartPoint(12.0, null);
        Assert.Equal(12.0, s1.Start);
        Assert.Null(s1.End);

        var e1 = LibMpvPlaybackWindowHost.ApplyClipEndPoint(25.0, s1.Start, s1.End);
        Assert.Equal(12.0, e1.Start);
        Assert.Equal(25.0, e1.End);

        // 終了点が開始点以前の場合は既存終了点を上書きしない
        var eInvalid = LibMpvPlaybackWindowHost.ApplyClipEndPoint(10.0, e1.Start, e1.End);
        Assert.Equal(12.0, eInvalid.Start);
        Assert.Equal(25.0, eInvalid.End);
        Assert.Contains("より後", eInvalid.OsdText);

        // 開始点未設定で終了点を押した場合は 0:00 から開始する
        var eAutoStart = LibMpvPlaybackWindowHost.ApplyClipEndPoint(30.0, null, null);
        Assert.Equal(0.0, eAutoStart.Start);
        Assert.Equal(30.0, eAutoStart.End);

        // 開始点を既存終了点より後に設定した場合は終了点をクリアする
        var sLater = LibMpvPlaybackWindowHost.ApplyClipStartPoint(40.0, 25.0);
        Assert.Equal(40.0, sLater.Start);
        Assert.Null(sLater.End);
    }

    private sealed class TestNovaLogger : PeerCast.Nova.Foundation.Logging.INovaLogger
    {
        public List<(PeerCast.Nova.Foundation.Logging.LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

        public void Log(
            PeerCast.Nova.Foundation.Logging.LogLevel level,
            string message,
            Exception? exception = null) =>
            Entries.Add((level, message, exception));
    }
}
