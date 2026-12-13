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

    [Fact]
    public async Task Remuxes_enhanced_av1_with_classic_aac_into_mp4_without_ctts()
    {
        var av1C = Av1ConfigParserTests.BuildAv1C(Av1ConfigParserTests.BuildSequenceHeaderObu(1920, 1080, reducedStillPictureHeader: true));
        var frame1 = new byte[] { 0x12, 0x00, 0x01, 0x02 };
        var frame2 = new byte[] { 0x32, 0x10, 0x03 };
        var audio1 = new byte[] { 0x21, 0x10, 0x05, 0xAA };

        var flv = BuildFlv(true, true, tags =>
        {
            tags.Add(BuildExVideoTag(0, EnhancedVideoFrameType.KeyFrame, EnhancedVideoPacketType.SequenceStart, "av01", av1C));
            tags.Add(BuildAudioSeqHeaderTag(0, AacConfig48kStereo));
            tags.Add(BuildExVideoTag(0, EnhancedVideoFrameType.KeyFrame, EnhancedVideoPacketType.CodedFramesX, "av01", frame1));
            tags.Add(BuildAudioRawTag(10, audio1));
            tags.Add(BuildExVideoTag(33, EnhancedVideoFrameType.InterFrame, EnhancedVideoPacketType.CodedFrames, "av01", frame2));
        });

        using var output = new MemoryStream();
        var result = await FlvToMp4Remuxer.RemuxStreamAsync(new MemoryStream(flv), output);

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.VideoSampleCount);
        Assert.Equal(1, result.AudioSampleCount);

        var mp4 = output.ToArray();
        var topBoxes = ParseBoxes(mp4, 0, mp4.Length);
        var ftyp = topBoxes[0];
        Assert.Equal("av01", Encoding.ASCII.GetString(mp4, ftyp.PayloadOffset + 16, 4));

        var traks = ParseBoxes(mp4, topBoxes[1].PayloadOffset, topBoxes[1].EndOffset).Where(static b => b.Type == "trak").ToArray();
        var videoTkhd = FindBox(mp4, traks[0], "tkhd");
        Assert.Equal(1920u, BinaryPrimitives.ReadUInt32BigEndian(mp4.AsSpan(videoTkhd.PayloadOffset + 76, 4)) >> 16);
        Assert.Equal(1080u, BinaryPrimitives.ReadUInt32BigEndian(mp4.AsSpan(videoTkhd.PayloadOffset + 80, 4)) >> 16);

        var videoStbl = FindDescendantBox(mp4, traks[0], "stbl");
        Assert.DoesNotContain(ParseBoxes(mp4, videoStbl.PayloadOffset, videoStbl.EndOffset), static b => b.Type == "ctts");

        var stsd = FindBox(mp4, videoStbl, "stsd");
        var sampleEntry = ParseBoxes(mp4, stsd.PayloadOffset + 8, stsd.EndOffset).Single();
        Assert.Equal("av01", sampleEntry.Type);
        var av1CBox = ParseBoxes(mp4, sampleEntry.PayloadOffset + 78, sampleEntry.EndOffset).Single();
        Assert.Equal("av1C", av1CBox.Type);
        Assert.Equal(av1C, mp4.AsSpan(av1CBox.PayloadOffset, av1CBox.EndOffset - av1CBox.PayloadOffset).ToArray());

        Assert.Equal([frame1, frame2], ExtractTrackSamples(mp4, videoStbl));
        Assert.Equal([audio1], ExtractTrackSamples(mp4, FindDescendantBox(mp4, traks[1], "stbl")));
    }

    [Fact]
    public async Task Remuxes_enhanced_hevc_with_cts_and_opus_with_mapping_families()
    {
        var hvcC = HevcSpsParserTests.BuildHvcC(HevcSpsParserTests.BuildHevcSpsNal(0, 1, 1280, 720, 0, 0, 0, 0));
        var opusHeadFamily0 = BuildOpusHead(channels: 2, preSkip: 312, inputSampleRate: 48_000, outputGain: 0, mappingFamily: 0);
        var opusHeadFamily1 = BuildOpusHead(channels: 6, preSkip: 312, inputSampleRate: 48_000, outputGain: 0, mappingFamily: 1, streamCount: 4, coupledCount: 2, mapping: [0, 4, 1, 2, 3, 5]);
        var hevc1 = new byte[] { 0x00, 0x00, 0x00, 0x03, 0x26, 0x01, 0xAF };
        var hevc2 = new byte[] { 0x00, 0x00, 0x00, 0x03, 0x02, 0x01, 0xBB };
        var opus1 = new byte[] { 0xFC, 0x11, 0x22 };

        var flv = BuildFlv(true, true, tags =>
        {
            tags.Add(BuildExVideoTag(0, EnhancedVideoFrameType.KeyFrame, EnhancedVideoPacketType.SequenceStart, "hvc1", hvcC));
            tags.Add(BuildExAudioTag(0, EnhancedAudioPacketType.SequenceStart, "Opus", opusHeadFamily0));
            tags.Add(BuildExVideoTagWithCts(0, EnhancedVideoFrameType.KeyFrame, "hvc1", ctsMs: 33, hevc1));
            tags.Add(BuildExAudioTag(0, EnhancedAudioPacketType.CodedFrames, "Opus", opus1));
            tags.Add(BuildExVideoTagWithCts(33, EnhancedVideoFrameType.InterFrame, "hvc1", ctsMs: -16, hevc2));
            tags.Add(BuildExVideoTag(66, EnhancedVideoFrameType.InterFrame, EnhancedVideoPacketType.CodedFramesX, "hvc1", hevc2));
        });

        using var output = new MemoryStream();
        var result = await FlvToMp4Remuxer.RemuxStreamAsync(new MemoryStream(flv), output);
        Assert.True(result.Succeeded);
        Assert.Equal(3, result.VideoSampleCount);
        Assert.Equal(1, result.AudioSampleCount);

        var mp4 = output.ToArray();
        var moov = ParseBoxes(mp4, 0, mp4.Length)[1];
        var traks = ParseBoxes(mp4, moov.PayloadOffset, moov.EndOffset).Where(static b => b.Type == "trak").ToArray();

        var videoStbl = FindDescendantBox(mp4, traks[0], "stbl");
        var ctts = FindBox(mp4, videoStbl, "ctts");
        Assert.Equal(1, mp4[ctts.PayloadOffset]);
        var videoStsd = FindBox(mp4, videoStbl, "stsd");
        var videoEntry = ParseBoxes(mp4, videoStsd.PayloadOffset + 8, videoStsd.EndOffset).Single();
        Assert.Equal("hvc1", videoEntry.Type);
        Assert.Equal("hvcC", ParseBoxes(mp4, videoEntry.PayloadOffset + 78, videoEntry.EndOffset).Single().Type);
        Assert.Equal([hevc1, hevc2, hevc2], ExtractTrackSamples(mp4, videoStbl));

        var audioStbl = FindDescendantBox(mp4, traks[1], "stbl");
        var audioStsd = FindBox(mp4, audioStbl, "stsd");
        var opusEntry = ParseBoxes(mp4, audioStsd.PayloadOffset + 8, audioStsd.EndOffset).Single();
        Assert.Equal("Opus", opusEntry.Type);
        Assert.Equal(48_000u, BinaryPrimitives.ReadUInt32BigEndian(mp4.AsSpan(opusEntry.PayloadOffset + 24, 4)) >> 16);
        var dOpsBox = ParseBoxes(mp4, opusEntry.PayloadOffset + 28, opusEntry.EndOffset).Single();
        Assert.Equal("dOps", dOpsBox.Type);
        Assert.Equal(0, mp4[dOpsBox.PayloadOffset]); // version 0
        Assert.Equal(2, mp4[dOpsBox.PayloadOffset + 1]);
        Assert.Equal(312, BinaryPrimitives.ReadUInt16BigEndian(mp4.AsSpan(dOpsBox.PayloadOffset + 2, 2)));
        Assert.Equal(48_000u, BinaryPrimitives.ReadUInt32BigEndian(mp4.AsSpan(dOpsBox.PayloadOffset + 4, 4)));

        // mappingFamily != 0 の OpusHead も検証
        var flvFamily1 = BuildFlv(true, false, tags =>
        {
            tags.Add(BuildExAudioTag(0, EnhancedAudioPacketType.SequenceStart, "Opus", opusHeadFamily1));
            tags.Add(BuildExAudioTag(0, EnhancedAudioPacketType.CodedFrames, "Opus", opus1));
        });
        using var outFamily1 = new MemoryStream();
        var resFamily1 = await FlvToMp4Remuxer.RemuxStreamAsync(new MemoryStream(flvFamily1), outFamily1);
        Assert.True(resFamily1.Succeeded);
        var mp4Family1 = outFamily1.ToArray();
        var moovF1 = ParseBoxes(mp4Family1, 0, mp4Family1.Length)[1];
        var audioTrakF1 = ParseBoxes(mp4Family1, moovF1.PayloadOffset, moovF1.EndOffset).Single(static b => b.Type == "trak");
        var stsdF1 = FindBox(mp4Family1, FindDescendantBox(mp4Family1, audioTrakF1, "stbl"), "stsd");
        var entryF1 = ParseBoxes(mp4Family1, stsdF1.PayloadOffset + 8, stsdF1.EndOffset).Single();
        var dOpsF1 = ParseBoxes(mp4Family1, entryF1.PayloadOffset + 28, entryF1.EndOffset).Single();
        Assert.Equal(19, dOpsF1.EndOffset - dOpsF1.PayloadOffset);
        Assert.Equal(6, mp4Family1[dOpsF1.PayloadOffset + 1]);
        Assert.Equal(1, mp4Family1[dOpsF1.PayloadOffset + 10]);
        Assert.Equal(4, mp4Family1[dOpsF1.PayloadOffset + 11]);
        Assert.Equal(2, mp4Family1[dOpsF1.PayloadOffset + 12]);
    }

    [Fact]
    public async Task Remuxes_enhanced_vp9_and_flac_with_both_config_formats()
    {
        var vpcc8 = new byte[] { 0x00, 0x1E, 0x82, 0x11, 0x01, 0x01, 0x00, 0x00 };
        byte[] vpcc12 = [0x01, 0x00, 0x00, 0x00, .. vpcc8];
        var streamInfo = BuildFlacStreamInfo(sampleRate: 48_000, channels: 2, bitsPerSample: 24);
        byte[] flacWithHeader = [(byte)'f', (byte)'L', (byte)'a', (byte)'C', 0x80, 0x00, 0x00, 0x22, .. streamInfo];
        var vp9Frame = new byte[] { 0x82, 0x49, 0x83, 0x42, 0x00 };
        var flacFrame = new byte[] { 0xFF, 0xF8, 0x69, 0x10 };

        var flv1 = BuildFlv(true, true, tags =>
        {
            tags.Add(BuildExVideoTag(0, EnhancedVideoFrameType.KeyFrame, EnhancedVideoPacketType.SequenceStart, "vp09", vpcc8));
            tags.Add(BuildExAudioTag(0, EnhancedAudioPacketType.SequenceStart, "fLaC", streamInfo));
            tags.Add(BuildExVideoTag(0, EnhancedVideoFrameType.KeyFrame, EnhancedVideoPacketType.CodedFrames, "vp09", vp9Frame));
            tags.Add(BuildExAudioTag(0, EnhancedAudioPacketType.CodedFrames, "fLaC", flacFrame));
        });

        using var out1 = new MemoryStream();
        var res1 = await FlvToMp4Remuxer.RemuxStreamAsync(new MemoryStream(flv1), out1);
        Assert.True(res1.Succeeded);

        var mp4 = out1.ToArray();
        var moov = ParseBoxes(mp4, 0, mp4.Length)[1];
        var traks = ParseBoxes(mp4, moov.PayloadOffset, moov.EndOffset).Where(static b => b.Type == "trak").ToArray();

        var vStsd = FindBox(mp4, FindDescendantBox(mp4, traks[0], "stbl"), "stsd");
        var vp9Entry = ParseBoxes(mp4, vStsd.PayloadOffset + 8, vStsd.EndOffset).Single();
        Assert.Equal("vp09", vp9Entry.Type);
        var vpcCBox = ParseBoxes(mp4, vp9Entry.PayloadOffset + 78, vp9Entry.EndOffset).Single();
        Assert.Equal("vpcC", vpcCBox.Type);
        Assert.Equal(1, mp4[vpcCBox.PayloadOffset]); // FullBox version 1
        Assert.Equal(vpcc8, mp4.AsSpan(vpcCBox.PayloadOffset + 4, vpcCBox.EndOffset - (vpcCBox.PayloadOffset + 4)).ToArray());

        var aStsd = FindBox(mp4, FindDescendantBox(mp4, traks[1], "stbl"), "stsd");
        var flacEntry = ParseBoxes(mp4, aStsd.PayloadOffset + 8, aStsd.EndOffset).Single();
        Assert.Equal("fLaC", flacEntry.Type);
        Assert.Equal((ushort)24, BinaryPrimitives.ReadUInt16BigEndian(mp4.AsSpan(flacEntry.PayloadOffset + 18, 2)));
        var dfLaBox = ParseBoxes(mp4, flacEntry.PayloadOffset + 28, flacEntry.EndOffset).Single();
        Assert.Equal("dfLa", dfLaBox.Type);
        Assert.Equal(0, mp4[dfLaBox.PayloadOffset]);
        Assert.Equal(0x80, mp4[dfLaBox.PayloadOffset + 4]);

        // FullBox 12バイト vpcC + "fLaC" 付き FLAC 設定も正常変換できる
        var flv2 = BuildFlv(true, true, tags =>
        {
            tags.Add(BuildExVideoTag(0, EnhancedVideoFrameType.KeyFrame, EnhancedVideoPacketType.SequenceStart, "vp09", vpcc12));
            tags.Add(BuildExAudioTag(0, EnhancedAudioPacketType.SequenceStart, "fLaC", flacWithHeader));
            tags.Add(BuildExVideoTag(0, EnhancedVideoFrameType.KeyFrame, EnhancedVideoPacketType.CodedFrames, "vp09", vp9Frame));
            tags.Add(BuildExAudioTag(0, EnhancedAudioPacketType.CodedFrames, "fLaC", flacFrame));
        });

        using var out2 = new MemoryStream();
        var res2 = await FlvToMp4Remuxer.RemuxStreamAsync(new MemoryStream(flv2), out2);
        Assert.True(res2.Succeeded);
    }

    [Fact]
    public async Task Remuxes_enhanced_avc_aac_with_modex_onetrack_metadata_and_sequence_end()
    {
        var avcC = AvcSpsParserTests.BuildAvcC(AvcSpsParserTests.BuildSpsNal(100, 1280, 720));
        var video1 = new byte[] { 0x00, 0x00, 0x00, 0x02, 0x65, 0x88 };
        var audio1 = new byte[] { 0x21, 0x10, 0x05 };

        var flv = BuildFlv(true, true, tags =>
        {
            tags.Add(BuildExVideoOneTrackTag(0, EnhancedVideoFrameType.KeyFrame, EnhancedVideoPacketType.SequenceStart, "avc1", trackId: 1, avcC));
            tags.Add(BuildExVideoTag(0, EnhancedVideoFrameType.KeyFrame, EnhancedVideoPacketType.Metadata, "avc1", [0x01, 0x02]));
            tags.Add(BuildExAudioOneTrackTag(0, EnhancedAudioPacketType.SequenceStart, "mp4a", trackId: 1, AacConfig48kStereo));
            tags.Add(BuildExAudioTag(0, EnhancedAudioPacketType.MultichannelConfig, "mp4a", [0x00, 0x02]));
            tags.Add(BuildExVideoModExOneTrackTag(0, EnhancedVideoFrameType.KeyFrame, "avc1", trackId: 1, ctsMs: 16, video1));
            tags.Add(BuildExAudioOneTrackTag(0, EnhancedAudioPacketType.CodedFrames, "mp4a", trackId: 1, audio1));
            tags.Add(BuildExVideoTag(33, EnhancedVideoFrameType.KeyFrame, EnhancedVideoPacketType.SequenceEnd, "avc1", []));
            tags.Add(BuildExAudioTag(33, EnhancedAudioPacketType.SequenceEnd, "mp4a", []));
        });

        using var output = new MemoryStream();
        var result = await FlvToMp4Remuxer.RemuxStreamAsync(new MemoryStream(flv), output);
        Assert.True(result.Succeeded);
        Assert.Equal(1, result.VideoSampleCount);
        Assert.Equal(1, result.AudioSampleCount);
    }

    [Fact]
    public async Task Remuxes_enhanced_mp3_without_sequence_start_and_enhanced_vvc()
    {
        var vvcC = new byte[] { 0xF8, 0x00, 0x00, 0x00, 0x00 };
        var vvcFrame = new byte[] { 0x00, 0x00, 0x00, 0x02, 0x40, 0x01 };
        var mp3Frame = new byte[] { 0xFF, 0xFB, 0x90, 0x64, 0x00, 0x11 };

        var flv = BuildFlv(true, true, tags =>
        {
            tags.Add(BuildExVideoTag(0, EnhancedVideoFrameType.KeyFrame, EnhancedVideoPacketType.SequenceStart, "vvc1", vvcC));
            tags.Add(BuildExVideoTagWithCts(0, EnhancedVideoFrameType.KeyFrame, "vvc1", ctsMs: 0, vvcFrame));
            tags.Add(BuildExAudioTag(0, EnhancedAudioPacketType.CodedFrames, ".mp3", mp3Frame));
        });

        using var output = new MemoryStream();
        var result = await FlvToMp4Remuxer.RemuxStreamAsync(new MemoryStream(flv), output);
        Assert.True(result.Succeeded);
        Assert.Equal(1, result.VideoSampleCount);
        Assert.Equal(1, result.AudioSampleCount);

        var mp4 = output.ToArray();
        var moov = ParseBoxes(mp4, 0, mp4.Length)[1];
        var videoTrak = ParseBoxes(mp4, moov.PayloadOffset, moov.EndOffset).Where(static b => b.Type == "trak").First();
        var vStsd = FindBox(mp4, FindDescendantBox(mp4, videoTrak, "stbl"), "stsd");
        var vvcEntry = ParseBoxes(mp4, vStsd.PayloadOffset + 8, vStsd.EndOffset).Single();
        Assert.Equal("vvc1", vvcEntry.Type);
        Assert.Equal("vvcC", ParseBoxes(mp4, vvcEntry.PayloadOffset + 78, vvcEntry.EndOffset).Single().Type);
    }

    [Fact]
    public async Task Returns_unsupported_codec_for_vp08_ac3_and_many_tracks()
    {
        var vp08Flv = BuildFlv(false, true, tags =>
        {
            tags.Add(BuildExVideoTag(0, EnhancedVideoFrameType.KeyFrame, EnhancedVideoPacketType.SequenceStart, "vp08", [0x01, 0x02]));
        });
        using (var outVp8 = new MemoryStream())
        {
            var res = await FlvToMp4Remuxer.RemuxStreamAsync(new MemoryStream(vp08Flv), outVp8);
            Assert.Equal(FlvToMp4RemuxStatus.UnsupportedCodec, res.Status);
        }

        var ac3Flv = BuildFlv(true, false, tags =>
        {
            tags.Add(BuildExAudioTag(0, EnhancedAudioPacketType.CodedFrames, "ac-3", [0x0B, 0x77]));
        });
        using (var outAc3 = new MemoryStream())
        {
            var res = await FlvToMp4Remuxer.RemuxStreamAsync(new MemoryStream(ac3Flv), outAc3);
            Assert.Equal(FlvToMp4RemuxStatus.UnsupportedCodec, res.Status);
        }

        byte[] manyTracksBody =
        [
            0x80 | ((byte)EnhancedVideoFrameType.KeyFrame << 4) | (byte)EnhancedVideoPacketType.Multitrack,
            ((byte)EnhancedMultitrackType.ManyTracks << 4) | (byte)EnhancedVideoPacketType.CodedFramesX,
            .. "hvc1"u8,
            0x00, 0x00, 0x00, 0x02, 0x26, 0x01,
        ];
        var manyTracksFlv = BuildFlv(false, true, tags => tags.Add(BuildFlvTag(9, 0, manyTracksBody)));
        using (var outMt = new MemoryStream())
        {
            var res = await FlvToMp4Remuxer.RemuxStreamAsync(new MemoryStream(manyTracksFlv), outMt);
            Assert.Equal(FlvToMp4RemuxStatus.UnsupportedCodec, res.Status);
        }
    }

    [Fact]
    public async Task Trims_avc_and_aac_to_requested_range_snapping_to_preceding_keyframe()
    {
        var avcC = AvcSpsParserTests.BuildAvcC(AvcSpsParserTests.BuildSpsNal(100, 1280, 720));
        var k0 = new byte[] { 0x00, 0x00, 0x00, 0x02, 0x65, 0x01 };
        var p1 = new byte[] { 0x00, 0x00, 0x00, 0x02, 0x41, 0x02 };
        var k2 = new byte[] { 0x00, 0x00, 0x00, 0x02, 0x65, 0x03 };
        var p3 = new byte[] { 0x00, 0x00, 0x00, 0x02, 0x41, 0x04 };
        var k4 = new byte[] { 0x00, 0x00, 0x00, 0x02, 0x65, 0x05 };
        var a0 = new byte[] { 0x21, 0x00, 0x01 };
        var a1 = new byte[] { 0x21, 0x00, 0x02 };
        var a2 = new byte[] { 0x21, 0x00, 0x03 };
        var a3 = new byte[] { 0x21, 0x00, 0x04 };
        var a4 = new byte[] { 0x21, 0x00, 0x05 };

        var flv = BuildFlv(true, true, tags =>
        {
            tags.Add(BuildVideoSeqHeaderTag(1000, avcC));
            tags.Add(BuildAudioSeqHeaderTag(1000, AacConfig48kStereo));
            tags.Add(BuildVideoNaluTag(1000, 0, true, k0));
            tags.Add(BuildAudioRawTag(1000, a0));
            tags.Add(BuildVideoNaluTag(2000, 0, false, p1));
            tags.Add(BuildAudioRawTag(2000, a1));
            tags.Add(BuildVideoNaluTag(3000, 0, true, k2));
            tags.Add(BuildAudioRawTag(3000, a2));
            tags.Add(BuildVideoNaluTag(4500, 0, false, p3));
            tags.Add(BuildAudioRawTag(4500, a3));
            tags.Add(BuildVideoNaluTag(7000, 0, true, k4));
            tags.Add(BuildAudioRawTag(7000, a4));
        });

        // 相対 2.5s〜5.0s 指定 → 直前のキーフレーム k2 (相対 2.0s) にスナップし、k2, p3 と a2, a3 を抽出
        var range = new FlvToMp4TrimRange(TimeSpan.FromMilliseconds(2500), TimeSpan.FromMilliseconds(5000));
        using var output = new MemoryStream();
        var result = await FlvToMp4Remuxer.RemuxStreamAsync(new MemoryStream(flv), output, range);

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.VideoSampleCount);
        Assert.Equal(2, result.AudioSampleCount);

        var mp4 = output.ToArray();
        var moov = ParseBoxes(mp4, 0, mp4.Length)[1];
        var traks = ParseBoxes(mp4, moov.PayloadOffset, moov.EndOffset).Where(static b => b.Type == "trak").ToArray();
        Assert.Equal([k2, p3], ExtractTrackSamples(mp4, FindDescendantBox(mp4, traks[0], "stbl")));
        Assert.Equal([a2, a3], ExtractTrackSamples(mp4, FindDescendantBox(mp4, traks[1], "stbl")));
    }

    [Fact]
    public async Task Trims_enhanced_av1_with_opus_and_audio_only_and_rejects_invalid_or_empty_range()
    {
        var av1C = Av1ConfigParserTests.BuildAv1C(Av1ConfigParserTests.BuildSequenceHeaderObu(1280, 720, reducedStillPictureHeader: true));
        var opusHead = BuildOpusHead(channels: 2, preSkip: 312, inputSampleRate: 48_000, outputGain: 0, mappingFamily: 0);
        var av1K0 = new byte[] { 0x10, 0x01 };
        var av1K1 = new byte[] { 0x10, 0x02 };
        var av1K2 = new byte[] { 0x10, 0x03 };
        var op0 = new byte[] { 0xFC, 0x01 };
        var op1 = new byte[] { 0xFC, 0x02 };
        var op2 = new byte[] { 0xFC, 0x03 };

        var enhancedFlv = BuildFlv(true, true, tags =>
        {
            tags.Add(BuildExVideoTag(0, EnhancedVideoFrameType.KeyFrame, EnhancedVideoPacketType.SequenceStart, "av01", av1C));
            tags.Add(BuildExAudioTag(0, EnhancedAudioPacketType.SequenceStart, "Opus", opusHead));
            tags.Add(BuildExVideoTag(0, EnhancedVideoFrameType.KeyFrame, EnhancedVideoPacketType.CodedFramesX, "av01", av1K0));
            tags.Add(BuildExAudioTag(0, EnhancedAudioPacketType.CodedFrames, "Opus", op0));
            tags.Add(BuildExVideoTag(2000, EnhancedVideoFrameType.KeyFrame, EnhancedVideoPacketType.CodedFramesX, "av01", av1K1));
            tags.Add(BuildExAudioTag(2000, EnhancedAudioPacketType.CodedFrames, "Opus", op1));
            tags.Add(BuildExVideoTag(5000, EnhancedVideoFrameType.KeyFrame, EnhancedVideoPacketType.CodedFramesX, "av01", av1K2));
            tags.Add(BuildExAudioTag(5000, EnhancedAudioPacketType.CodedFrames, "Opus", op2));
        });

        using (var outEnh = new MemoryStream())
        {
            var res = await FlvToMp4Remuxer.RemuxStreamAsync(
                new MemoryStream(enhancedFlv),
                outEnh,
                new FlvToMp4TrimRange(TimeSpan.FromMilliseconds(2000), TimeSpan.FromMilliseconds(4000)));
            Assert.True(res.Succeeded);
            Assert.Equal(1, res.VideoSampleCount);
            Assert.Equal(1, res.AudioSampleCount);
        }

        // 音声のみ FLV のトリミング
        var audioOnlyFlv = BuildFlv(true, false, tags =>
        {
            tags.Add(BuildAudioSeqHeaderTag(0, AacConfig48kStereo));
            tags.Add(BuildAudioRawTag(0, [0x21, 0x01]));
            tags.Add(BuildAudioRawTag(1500, [0x21, 0x02]));
            tags.Add(BuildAudioRawTag(3500, [0x21, 0x03]));
        });
        using (var outAudio = new MemoryStream())
        {
            var res = await FlvToMp4Remuxer.RemuxStreamAsync(
                new MemoryStream(audioOnlyFlv),
                outAudio,
                new FlvToMp4TrimRange(TimeSpan.FromMilliseconds(1000), TimeSpan.FromMilliseconds(2000)));
            Assert.True(res.Succeeded);
            Assert.Equal(0, res.VideoSampleCount);
            Assert.Equal(1, res.AudioSampleCount);
        }

        // 不正区間・範囲外
        using (var outInvalid = new MemoryStream())
        {
            var invalid = await FlvToMp4Remuxer.RemuxStreamAsync(
                new MemoryStream(enhancedFlv),
                outInvalid,
                new FlvToMp4TrimRange(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1)));
            Assert.Equal(FlvToMp4RemuxStatus.InvalidRange, invalid.Status);
        }

        using (var outEmpty = new MemoryStream())
        {
            var empty = await FlvToMp4Remuxer.RemuxStreamAsync(
                new MemoryStream(audioOnlyFlv),
                outEmpty,
                new FlvToMp4TrimRange(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20)));
            Assert.Equal(FlvToMp4RemuxStatus.NoMediaSamples, empty.Status);
        }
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

    private static byte[] BuildExVideoTag(
        uint timestampMs,
        EnhancedVideoFrameType frameType,
        EnhancedVideoPacketType packetType,
        string fourCc,
        byte[] payload)
    {
        var body = new byte[5 + payload.Length];
        body[0] = (byte)(0x80 | ((byte)frameType << 4) | (byte)packetType);
        Encoding.ASCII.GetBytes(fourCc, body.AsSpan(1, 4));
        payload.CopyTo(body, 5);
        return BuildFlvTag(9, timestampMs, body);
    }

    private static byte[] BuildExVideoTagWithCts(
        uint timestampMs,
        EnhancedVideoFrameType frameType,
        string fourCc,
        int ctsMs,
        byte[] payload)
    {
        var body = new byte[8 + payload.Length];
        body[0] = (byte)(0x80 | ((byte)frameType << 4) | (byte)EnhancedVideoPacketType.CodedFrames);
        Encoding.ASCII.GetBytes(fourCc, body.AsSpan(1, 4));
        body[5] = (byte)(ctsMs >> 16);
        body[6] = (byte)(ctsMs >> 8);
        body[7] = (byte)ctsMs;
        payload.CopyTo(body, 8);
        return BuildFlvTag(9, timestampMs, body);
    }

    private static byte[] BuildExVideoOneTrackTag(
        uint timestampMs,
        EnhancedVideoFrameType frameType,
        EnhancedVideoPacketType packetType,
        string fourCc,
        byte trackId,
        byte[] payload)
    {
        var body = new byte[7 + payload.Length];
        body[0] = (byte)(0x80 | ((byte)frameType << 4) | (byte)EnhancedVideoPacketType.Multitrack);
        body[1] = (byte)(((byte)EnhancedMultitrackType.OneTrack << 4) | (byte)packetType);
        Encoding.ASCII.GetBytes(fourCc, body.AsSpan(2, 4));
        body[6] = trackId;
        payload.CopyTo(body, 7);
        return BuildFlvTag(9, timestampMs, body);
    }

    private static byte[] BuildExVideoModExOneTrackTag(
        uint timestampMs,
        EnhancedVideoFrameType frameType,
        string fourCc,
        byte trackId,
        int ctsMs,
        byte[] payload)
    {
        var body = new byte[15 + payload.Length];
        body[0] = (byte)(0x80 | ((byte)frameType << 4) | (byte)EnhancedVideoPacketType.ModEx);
        body[1] = 2; // modExDataSize = 3
        body[5] = (byte)EnhancedVideoPacketType.Multitrack;
        body[6] = ((byte)EnhancedMultitrackType.OneTrack << 4) | (byte)EnhancedVideoPacketType.CodedFrames;
        Encoding.ASCII.GetBytes(fourCc, body.AsSpan(7, 4));
        body[11] = trackId;
        body[12] = (byte)(ctsMs >> 16);
        body[13] = (byte)(ctsMs >> 8);
        body[14] = (byte)ctsMs;
        payload.CopyTo(body, 15);
        return BuildFlvTag(9, timestampMs, body);
    }

    private static byte[] BuildExAudioTag(
        uint timestampMs,
        EnhancedAudioPacketType packetType,
        string fourCc,
        byte[] payload)
    {
        var body = new byte[5 + payload.Length];
        body[0] = (byte)(0x90 | (byte)packetType);
        Encoding.ASCII.GetBytes(fourCc, body.AsSpan(1, 4));
        payload.CopyTo(body, 5);
        return BuildFlvTag(8, timestampMs, body);
    }

    private static byte[] BuildExAudioOneTrackTag(
        uint timestampMs,
        EnhancedAudioPacketType packetType,
        string fourCc,
        byte trackId,
        byte[] payload)
    {
        var body = new byte[7 + payload.Length];
        body[0] = 0x90 | (byte)EnhancedAudioPacketType.Multitrack;
        body[1] = (byte)(((byte)EnhancedMultitrackType.OneTrack << 4) | (byte)packetType);
        Encoding.ASCII.GetBytes(fourCc, body.AsSpan(2, 4));
        body[6] = trackId;
        payload.CopyTo(body, 7);
        return BuildFlvTag(8, timestampMs, body);
    }

    private static byte[] BuildOpusHead(
        byte channels,
        ushort preSkip,
        uint inputSampleRate,
        short outputGain,
        byte mappingFamily,
        byte streamCount = 1,
        byte coupledCount = 1,
        byte[]? mapping = null)
    {
        var size = mappingFamily == 0 ? 19 : 21 + channels;
        var data = new byte[size];
        "OpusHead"u8.CopyTo(data);
        data[8] = 1;
        data[9] = channels;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(10, 2), preSkip);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12, 4), inputSampleRate);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(16, 2), outputGain);
        data[18] = mappingFamily;
        if (mappingFamily != 0 && mapping is not null)
        {
            data[19] = streamCount;
            data[20] = coupledCount;
            mapping.CopyTo(data.AsSpan(21));
        }

        return data;
    }

    private static byte[] BuildFlacStreamInfo(int sampleRate, int channels, int bitsPerSample)
    {
        var data = new byte[34];
        var packed = ((uint)sampleRate << 12) | ((uint)(channels - 1) << 9) | ((uint)(bitsPerSample - 1) << 4);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(10, 4), packed);
        return data;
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
