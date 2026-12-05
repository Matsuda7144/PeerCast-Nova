using System.Buffers.Binary;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Core.Media;
using PeerCast.Nova.Core.Recording;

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
}
