using System.Buffers.Binary;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Core.Recording;

namespace PeerCast.Nova.Core.Tests;

public sealed class RecordingLiveFileHandleTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "PeerCast-Nova-RecordingLiveFileHandleTests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task WriterAllowsConcurrentReadAndFinalRenameWhileReaderIsOpen()
    {
        Directory.CreateDirectory(_directory);
        var finalPath = Path.Combine(_directory, "live.flv");
        var channelId = new ChannelId(Guid.NewGuid());
        var sessionId = new RecordingSessionId(Guid.NewGuid());
        var liveHandle = new RecordingLiveFileHandle(sessionId, channelId, finalPath);

        var chunk1 = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        var chunk2 = new byte[] { 9, 10, 11, 12, 13, 14 };
        await using var source = new ChunkedPauseStream(chunk1, chunk2);

        var writeTask = RecordingStreamFileWriter.WriteForFileSinkAsync(
            source,
            finalPath,
            static (_, _) => { },
            CancellationToken.None,
            liveHandle).AsTask();

        var firstSnapshot = await liveHandle.WaitForUpdateAsync(0, CancellationToken.None);
        Assert.False(string.IsNullOrWhiteSpace(firstSnapshot.CurrentPath));
        Assert.Equal(chunk1.Length, firstSnapshot.BytesWritten);
        Assert.False(firstSnapshot.IsFinalized);

        var received = new List<byte>();
        await using (var reader = new FileStream(
            firstSnapshot.CurrentPath!,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete))
        {
            var buf = new byte[64];
            var r1 = await reader.ReadAsync(buf);
            received.AddRange(buf.AsSpan(0, r1).ToArray());

            source.ReleaseSecondChunk();
            var outcome = await writeTask;
            Assert.NotNull(outcome.WriteResult);
            Assert.Equal(finalPath, outcome.WriteResult!.Path);

            while (true)
            {
                var r = await reader.ReadAsync(buf);
                if (r == 0)
                {
                    break;
                }

                received.AddRange(buf.AsSpan(0, r).ToArray());
            }
        }

        var closedSnapshot = liveHandle.GetSnapshot();
        Assert.True(closedSnapshot.IsFinalized);
        Assert.True(closedSnapshot.IsClosed);
        Assert.Equal(finalPath, closedSnapshot.CurrentPath);
        Assert.Equal([.. chunk1, .. chunk2], received.ToArray());
    }

    [Fact]
    public async Task NormalizingStreamRecordsBootstrapAndKeyframesInLiveHandle()
    {
        var channelId = new ChannelId(Guid.NewGuid());
        var sessionId = new RecordingSessionId(Guid.NewGuid());
        var liveHandle = new RecordingLiveFileHandle(sessionId, channelId, Path.Combine(_directory, "test.flv"));

        var flvBytes = BuildSampleFlvStream();
        await using var normalizing = new FlvRecordingTimestampNormalizingStream(
            new MemoryStream(flvBytes),
            liveHandle);

        var output = new MemoryStream();
        await normalizing.CopyToAsync(output);

        var bootstrap = liveHandle.TryBuildSeekBootstrapBytes();
        Assert.NotNull(bootstrap);
        Assert.True(bootstrap!.Length > 13);

        Assert.True(liveHandle.TryGetLatestKeyframe(out var latest));
        Assert.Equal(2000u, latest.TimestampMilliseconds);

        Assert.True(liveHandle.TryFindKeyframeAtOrBefore(1500, out var before1500));
        Assert.Equal(0u, before1500.TimestampMilliseconds);

        Assert.True(liveHandle.TryFindKeyframeAtOrBefore(2000, out var at2000));
        Assert.Equal(2000u, at2000.TimestampMilliseconds);
        Assert.True(at2000.ByteOffset > before1500.ByteOffset);
        Assert.Equal(2000u, liveHandle.GetSnapshot().LatestTimestampMilliseconds);
    }

    [Fact]
    public void TryBuildSeekBootstrapBytes_IncludesEnhancedVideoMetadataAndAudioMultichannelConfigInOrder()
    {
        var liveHandle = new RecordingLiveFileHandle(
            new RecordingSessionId(Guid.NewGuid()),
            new ChannelId(Guid.NewGuid()),
            Path.Combine(_directory, "enhanced-seek.flv"));

        byte[] header = [1, 2, 3];
        byte[] script = [4, 5];
        byte[] videoSeq = [6, 7];
        byte[] videoMeta = [8, 9];
        byte[] audioSeq = [10, 11];
        byte[] audioMultichannel = [12, 13];

        liveHandle.SetFlvHeader(header);
        liveHandle.SetScriptTag(script);
        liveHandle.SetAvcSequenceHeaderTag(videoSeq);
        liveHandle.SetVideoMetadataTag(videoMeta);
        liveHandle.SetAacSequenceHeaderTag(audioSeq);
        liveHandle.SetAudioMultichannelConfigTag(audioMultichannel);

        Assert.Equal(
            [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13],
            liveHandle.TryBuildSeekBootstrapBytes());
    }

    [Fact]
    public async Task RecordingRuntimeExposesLiveFileHandleWhileActive()
    {
        Directory.CreateDirectory(_directory);
        var channelId = new ChannelId(Guid.NewGuid());
        var path = Path.Combine(_directory, "runtime.bin");
        await using var source = new ChunkedPauseStream([1, 2, 3], [4, 5, 6]);
        var provider = new SingleSourceProvider(source);
        var pathProvider = new FixedPathProvider(path);
        await using var runtime = new RecordingRuntime(provider, pathProvider);

        var candidate = new RecordingCandidate(
            channelId,
            new ChannelMetadataSnapshot(
                name: "TestChannel",
                streamType: "FLV",
                streamExtension: ".bin"));
        var start = await runtime.StartManualAsync(candidate);
        Assert.Equal(RecordingManualStartResultKind.Started, start.Kind);

        Assert.True(runtime.TryGetLiveFileHandle(channelId, out var handle));
        Assert.NotNull(handle);
        Assert.True(runtime.TryGetLiveFileHandle(channelId, start.State.Session!.SessionId, out var sameHandle));
        Assert.Same(handle, sameHandle);

        _ = await handle!.WaitForUpdateAsync(0, CancellationToken.None);
        source.ReleaseSecondChunk();

        for (var i = 0; i < 50 && !handle.GetSnapshot().IsFinalized; i++)
        {
            await Task.Delay(20);
        }

        Assert.True(handle.GetSnapshot().IsFinalized);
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

    private static byte[] BuildSampleFlvStream()
    {
        using var ms = new MemoryStream();
        ms.Write("FLV\x01\x05\x00\x00\x00\x09\x00\x00\x00\x00"u8);
        WriteTag(ms, 18, 0, [0x02, 0x00, 0x00]); // Script
        WriteTag(ms, 9, 1000, [0x17, 0x00, 0x00, 0x00, 0x00, 0x01]); // AVC SeqHdr
        WriteTag(ms, 8, 1000, [0xAF, 0x00, 0x12, 0x10]); // AAC SeqHdr
        WriteTag(ms, 9, 1000, [0x17, 0x01, 0x00, 0x00, 0x00, 0x65]); // Keyframe @ 0ms
        WriteTag(ms, 9, 2000, [0x27, 0x01, 0x00, 0x00, 0x00, 0x41]); // Interframe @ 1000ms
        WriteTag(ms, 9, 3000, [0x17, 0x01, 0x00, 0x00, 0x00, 0x65]); // Keyframe @ 2000ms
        return ms.ToArray();
    }

    private static void WriteTag(Stream target, byte tagType, uint timestampMs, ReadOnlySpan<byte> body)
    {
        Span<byte> header = stackalloc byte[11];
        header[0] = tagType;
        header[1] = (byte)(body.Length >> 16);
        header[2] = (byte)(body.Length >> 8);
        header[3] = (byte)body.Length;
        header[4] = (byte)(timestampMs >> 16);
        header[5] = (byte)(timestampMs >> 8);
        header[6] = (byte)timestampMs;
        header[7] = (byte)(timestampMs >> 24);
        header[8] = 0;
        header[9] = 0;
        header[10] = 0;
        target.Write(header);
        target.Write(body);

        Span<byte> prevSize = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(prevSize, (uint)(11 + body.Length));
        target.Write(prevSize);
    }

    private sealed class ChunkedPauseStream(byte[] first, byte[] second) : Stream
    {
        private readonly TaskCompletionSource _releaseSecond = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _stage;

        public void ReleaseSecondChunk() => _releaseSecond.TrySetResult();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_stage == 0)
            {
                _stage = 1;
                first.CopyTo(buffer);
                return first.Length;
            }

            if (_stage == 1)
            {
                await _releaseSecond.Task.WaitAsync(cancellationToken);
                _stage = 2;
                second.CopyTo(buffer);
                return second.Length;
            }

            return 0;
        }
    }

    private sealed class SingleSourceProvider(Stream stream) : IRecordingStreamSourceProvider
    {
        public ValueTask<Stream> OpenReadAsync(RecordingSinkStartRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult(stream);
    }

    private sealed class FixedPathProvider(string path) : IRecordingFilePathProvider
    {
        public string GetPath(RecordingSinkStartRequest request, RecordingSessionId sessionId) => path;
    }
}
