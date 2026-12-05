using System.Buffers.Binary;
using System.Text;
using PeerCast.Nova.Core.Media;

namespace PeerCast.Nova.Core.Tests.Media;

public sealed class FlvToMp4RemuxerTests : IDisposable
{
    private static readonly byte[] AacConfig48kStereo = [0x11, 0x90];

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "PeerCast-Nova-FlvToMp4RemuxerTests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Remuxes_avc_and_aac_flv_into_faststart_mp4_with_exact_lossless_payloads()
    {
        var avcC = AvcSpsParserTests.BuildAvcC(AvcSpsParserTests.BuildSpsNal(100, 1920, 1080));
        var video1 = new byte[] { 0x00, 0x00, 0x00, 0x04, 0x65, 0x88, 0x84, 0x21 };
        var video2 = new byte[] { 0x00, 0x00, 0x00, 0x03, 0x41, 0x9A, 0x01 };
        var video3 = new byte[] { 0x00, 0x00, 0x00, 0x03, 0x01, 0x9E, 0x02 };
        var audio1 = new byte[] { 0x21, 0x10, 0x05, 0xAA, 0xBB };
        var audio2 = new byte[] { 0x21, 0x10, 0x05, 0xCC, 0xDD };

        var flv = BuildFlv(
            hasAudio: true,
            hasVideo: true,
            tags =>
            {
                // 開始時刻 1000ms、音声が 50ms 先行、B フレームの正・負 CTS あり
                tags.Add(BuildVideoSeqHeaderTag(1000, avcC));
                tags.Add(BuildAudioSeqHeaderTag(1000, AacConfig48kStereo));
                tags.Add(BuildAudioRawTag(1000, audio1));
                tags.Add(BuildVideoNaluTag(1050, ctsMs: 33, isKeyFrame: true, video1));
                tags.Add(BuildAudioRawTag(1021, audio2));
                tags.Add(BuildVideoNaluTag(1083, ctsMs: -16, isKeyFrame: false, video2));
                tags.Add(BuildVideoNaluTag(1116, ctsMs: 0, isKeyFrame: false, video3));
            });

        using var input = new MemoryStream(flv);
        using var output = new MemoryStream();
        var result = await FlvToMp4Remuxer.RemuxStreamAsync(input, output);

        Assert.True(result.Succeeded);
        Assert.Equal(3, result.VideoSampleCount);
        Assert.Equal(2, result.AudioSampleCount);
        Assert.True(result.Duration > TimeSpan.Zero);

        var mp4 = output.ToArray();
        var topBoxes = ParseBoxes(mp4, 0, mp4.Length);
        Assert.Equal(["ftyp", "moov", "mdat"], topBoxes.Select(static b => b.Type).ToArray());

        var moov = topBoxes[1];
        var moovChildren = ParseBoxes(mp4, moov.PayloadOffset, moov.EndOffset);
        var traks = moovChildren.Where(static b => b.Type == "trak").ToArray();
        Assert.Equal(2, traks.Length);

        var videoTrak = traks[0];
        var videoTkhd = FindBox(mp4, videoTrak, "tkhd");
        Assert.Equal(1920u, BinaryPrimitives.ReadUInt32BigEndian(mp4.AsSpan(videoTkhd.PayloadOffset + 76, 4)) >> 16);
        Assert.Equal(1080u, BinaryPrimitives.ReadUInt32BigEndian(mp4.AsSpan(videoTkhd.PayloadOffset + 80, 4)) >> 16);

        var videoEdts = FindBox(mp4, videoTrak, "edts");
        Assert.Equal("edts", videoEdts.Type);

        var videoStbl = FindDescendantBox(mp4, videoTrak, "stbl");
        var videoCtts = FindBox(mp4, videoStbl, "ctts");
        Assert.Equal(1, mp4[videoCtts.PayloadOffset]); // 負の CTS を含むため version 1

        var videoStss = FindBox(mp4, videoStbl, "stss");
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32BigEndian(mp4.AsSpan(videoStss.PayloadOffset + 4, 4)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32BigEndian(mp4.AsSpan(videoStss.PayloadOffset + 8, 4)));

        var extractedVideo = ExtractTrackSamples(mp4, videoStbl);
        Assert.Equal([video1, video2, video3], extractedVideo);

        var audioStbl = FindDescendantBox(mp4, traks[1], "stbl");
        var extractedAudio = ExtractTrackSamples(mp4, audioStbl);
        Assert.Equal([audio1, audio2], extractedAudio);
    }

    [Fact]
    public async Task Remuxes_video_only_audio_only_and_mp3_flv()
    {
        var avcC = AvcSpsParserTests.BuildAvcC(AvcSpsParserTests.BuildSpsNal(66, 640, 360));
        var videoPayload = new byte[] { 0x00, 0x00, 0x00, 0x02, 0x65, 0x01 };
        var audioPayload = new byte[] { 0x21, 0x00, 0x49, 0x90 };
        var mp3Payload = new byte[] { 0xFF, 0xFB, 0x90, 0x64, 0x00, 0x11, 0x22 };

        var videoOnly = BuildFlv(false, true, tags =>
        {
            tags.Add(BuildVideoSeqHeaderTag(0, avcC));
            tags.Add(BuildVideoNaluTag(0, 0, true, videoPayload));
        });
        var audioOnly = BuildFlv(true, false, tags =>
        {
            tags.Add(BuildAudioSeqHeaderTag(0, AacConfig48kStereo));
            tags.Add(BuildAudioRawTag(0, audioPayload));
        });
        var mp3Flv = BuildFlv(true, false, tags =>
        {
            tags.Add(BuildMp3AudioTag(0, mp3Payload));
        });

        using (var outV = new MemoryStream())
        {
            var resV = await FlvToMp4Remuxer.RemuxStreamAsync(new MemoryStream(videoOnly), outV);
            Assert.True(resV.Succeeded);
            Assert.Equal(1, resV.VideoSampleCount);
            Assert.Equal(0, resV.AudioSampleCount);
        }

        using (var outA = new MemoryStream())
        {
            var resA = await FlvToMp4Remuxer.RemuxStreamAsync(new MemoryStream(audioOnly), outA);
            Assert.True(resA.Succeeded);
            Assert.Equal(0, resA.VideoSampleCount);
            Assert.Equal(1, resA.AudioSampleCount);
        }

        using (var outM = new MemoryStream())
        {
            var resM = await FlvToMp4Remuxer.RemuxStreamAsync(new MemoryStream(mp3Flv), outM);
            Assert.True(resM.Succeeded);
            Assert.Equal(0, resM.VideoSampleCount);
            Assert.Equal(1, resM.AudioSampleCount);
        }
    }

    [Fact]
    public async Task Remuxes_truncated_tail_flv_keeping_complete_samples()
    {
        var avcC = AvcSpsParserTests.BuildAvcC(AvcSpsParserTests.BuildSpsNal(66, 640, 360));
        var sample = new byte[] { 0x00, 0x00, 0x00, 0x02, 0x65, 0x77 };
        var flv = BuildFlv(false, true, tags =>
        {
            tags.Add(BuildVideoSeqHeaderTag(0, avcC));
            tags.Add(BuildVideoNaluTag(0, 0, true, sample));
            tags.Add(BuildVideoNaluTag(33, 0, false, sample));
        });

        // 末尾のタグを途中で切り詰める
        var truncated = flv[..^5];
        using var output = new MemoryStream();
        var result = await FlvToMp4Remuxer.RemuxStreamAsync(new MemoryStream(truncated), output);

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.VideoSampleCount);
    }

    [Fact]
    public async Task Returns_typed_errors_for_invalid_unsupported_empty_and_cancelled()
    {
        using var invalidOut = new MemoryStream();
        var invalidRes = await FlvToMp4Remuxer.RemuxStreamAsync(new MemoryStream("NOTFLV1234567890"u8.ToArray()), invalidOut);
        Assert.Equal(FlvToMp4RemuxStatus.InvalidFlv, invalidRes.Status);

        var vp6Flv = BuildFlv(false, true, tags =>
        {
            tags.Add(BuildFlvTag(9, 0, [0x14, 0x00, 0x11, 0x22]));
        });
        using var vp6Out = new MemoryStream();
        var vp6Res = await FlvToMp4Remuxer.RemuxStreamAsync(new MemoryStream(vp6Flv), vp6Out);
        Assert.Equal(FlvToMp4RemuxStatus.UnsupportedCodec, vp6Res.Status);

        var emptyFlv = BuildFlv(false, false, _ => { });
        using var emptyOut = new MemoryStream();
        var emptyRes = await FlvToMp4Remuxer.RemuxStreamAsync(new MemoryStream(emptyFlv), emptyOut);
        Assert.Equal(FlvToMp4RemuxStatus.NoMediaSamples, emptyRes.Status);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var cancelOut = new MemoryStream();
        var cancelRes = await FlvToMp4Remuxer.RemuxStreamAsync(new MemoryStream(emptyFlv), cancelOut, cancellationToken: cts.Token);
        Assert.Equal(FlvToMp4RemuxStatus.Cancelled, cancelRes.Status);
    }

    [Fact]
    public async Task RemuxFileAsync_writes_atomic_mp4_without_leaving_partial_or_touching_source()
    {
        Directory.CreateDirectory(_directory);
        var sourcePath = Path.Combine(_directory, "recorded.flv");
        var destPath = Path.Combine(_directory, "recorded.mp4");

        var avcC = AvcSpsParserTests.BuildAvcC(AvcSpsParserTests.BuildSpsNal(66, 1280, 720));
        var flv = BuildFlv(true, true, tags =>
        {
            tags.Add(BuildVideoSeqHeaderTag(0, avcC));
            tags.Add(BuildAudioSeqHeaderTag(0, AacConfig48kStereo));
            tags.Add(BuildVideoNaluTag(0, 0, true, [0x00, 0x00, 0x00, 0x02, 0x65, 0x10]));
            tags.Add(BuildAudioRawTag(0, [0x21, 0x10, 0x05]));
        });
        await File.WriteAllBytesAsync(sourcePath, flv);

        var progressReports = new List<FlvToMp4RemuxProgress>();
        var progress = new SyncProgress(progressReports.Add);
        var result = await FlvToMp4Remuxer.RemuxFileAsync(sourcePath, destPath, progress);

        Assert.True(result.Succeeded);
        Assert.Equal(destPath, result.OutputPath);
        Assert.True(File.Exists(sourcePath));
        Assert.True(File.Exists(destPath));
        Assert.False(File.Exists(destPath + ".partial"));
        Assert.Equal(flv, await File.ReadAllBytesAsync(sourcePath));
        Assert.NotEmpty(progressReports);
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

    private static byte[] BuildFlv(bool hasAudio, bool hasVideo, Action<List<byte[]>> addTags)
    {
        var tags = new List<byte[]>();
        addTags(tags);
        using var ms = new MemoryStream();
        var flags = (byte)((hasAudio ? 0x04 : 0x00) | (hasVideo ? 0x01 : 0x00));
        ms.Write([(byte)'F', (byte)'L', (byte)'V', 1, flags, 0, 0, 0, 9, 0, 0, 0, 0]);
        foreach (var tag in tags)
        {
            ms.Write(tag);
        }

        return ms.ToArray();
    }

    private static byte[] BuildVideoSeqHeaderTag(uint timestampMs, byte[] avcC)
    {
        var body = new byte[5 + avcC.Length];
        body[0] = 0x17;
        body[1] = 0x00;
        avcC.CopyTo(body, 5);
        return BuildFlvTag(9, timestampMs, body);
    }

    private static byte[] BuildVideoNaluTag(uint timestampMs, int ctsMs, bool isKeyFrame, byte[] naluPayload)
    {
        var body = new byte[5 + naluPayload.Length];
        body[0] = (byte)((isKeyFrame ? 1 : 2) << 4 | 7);
        body[1] = 0x01;
        body[2] = (byte)(ctsMs >> 16);
        body[3] = (byte)(ctsMs >> 8);
        body[4] = (byte)ctsMs;
        naluPayload.CopyTo(body, 5);
        return BuildFlvTag(9, timestampMs, body);
    }

    private static byte[] BuildAudioSeqHeaderTag(uint timestampMs, byte[] asc)
    {
        var body = new byte[2 + asc.Length];
        body[0] = 0xAF;
        body[1] = 0x00;
        asc.CopyTo(body, 2);
        return BuildFlvTag(8, timestampMs, body);
    }

    private static byte[] BuildAudioRawTag(uint timestampMs, byte[] aacRaw)
    {
        var body = new byte[2 + aacRaw.Length];
        body[0] = 0xAF;
        body[1] = 0x01;
        aacRaw.CopyTo(body, 2);
        return BuildFlvTag(8, timestampMs, body);
    }

    private static byte[] BuildMp3AudioTag(uint timestampMs, byte[] mp3Frame)
    {
        var body = new byte[1 + mp3Frame.Length];
        body[0] = 0x2F;
        mp3Frame.CopyTo(body, 1);
        return BuildFlvTag(8, timestampMs, body);
    }

    private static byte[] BuildFlvTag(byte type, uint timestampMs, byte[] body)
    {
        var tag = new byte[11 + body.Length + 4];
        tag[0] = type;
        tag[1] = (byte)(body.Length >> 16);
        tag[2] = (byte)(body.Length >> 8);
        tag[3] = (byte)body.Length;
        tag[4] = (byte)(timestampMs >> 16);
        tag[5] = (byte)(timestampMs >> 8);
        tag[6] = (byte)timestampMs;
        tag[7] = (byte)(timestampMs >> 24);
        body.CopyTo(tag, 11);
        BinaryPrimitives.WriteUInt32BigEndian(tag.AsSpan(11 + body.Length, 4), (uint)(11 + body.Length));
        return tag;
    }

    private static List<Mp4Box> ParseBoxes(byte[] data, int start, int end)
    {
        var list = new List<Mp4Box>();
        var cursor = start;
        while (cursor + 8 <= end)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(cursor, 4));
            var type = Encoding.ASCII.GetString(data, cursor + 4, 4);
            Assert.True(size >= 8);
            var boxEnd = cursor + size;
            Assert.True(boxEnd <= end);
            list.Add(new Mp4Box(type, cursor, cursor + 8, boxEnd));
            cursor = boxEnd;
        }

        Assert.Equal(end, cursor);
        return list;
    }

    private static Mp4Box FindBox(byte[] data, Mp4Box parent, string type) =>
        ParseBoxes(data, parent.PayloadOffset, parent.EndOffset).Single(b => b.Type == type);

    private static Mp4Box FindDescendantBox(byte[] data, Mp4Box trak, string targetType)
    {
        var mdia = FindBox(data, trak, "mdia");
        var minf = FindBox(data, mdia, "minf");
        return targetType == "stbl" ? FindBox(data, minf, "stbl") : throw new NotSupportedException();
    }

    private static byte[][] ExtractTrackSamples(byte[] mp4, Mp4Box stbl)
    {
        var stsz = FindBox(mp4, stbl, "stsz");
        var stco = FindBox(mp4, stbl, "stco");
        var count = (int)BinaryPrimitives.ReadUInt32BigEndian(mp4.AsSpan(stsz.PayloadOffset + 8, 4));
        var offsetCount = (int)BinaryPrimitives.ReadUInt32BigEndian(mp4.AsSpan(stco.PayloadOffset + 4, 4));
        Assert.Equal(count, offsetCount);

        var result = new byte[count][];
        for (var i = 0; i < count; i++)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(mp4.AsSpan(stsz.PayloadOffset + 12 + i * 4, 4));
            var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(mp4.AsSpan(stco.PayloadOffset + 8 + i * 4, 4));
            result[i] = mp4.AsSpan(offset, size).ToArray();
        }

        return result;
    }

    private readonly record struct Mp4Box(string Type, int StartOffset, int PayloadOffset, int EndOffset);

    private sealed class SyncProgress(Action<FlvToMp4RemuxProgress> onReport) : IProgress<FlvToMp4RemuxProgress>
    {
        public void Report(FlvToMp4RemuxProgress value) => onReport(value);
    }
}
