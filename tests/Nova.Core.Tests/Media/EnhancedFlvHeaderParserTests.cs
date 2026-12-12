using System.Buffers.Binary;
using System.Text;
using PeerCast.Nova.Core.Media;

namespace PeerCast.Nova.Core.Tests.Media;

public sealed class EnhancedFlvHeaderParserTests
{
    [Theory]
    [InlineData("vp08", EnhancedFlvHeaderParser.FourCcVp08, false)]
    [InlineData("vp09", EnhancedFlvHeaderParser.FourCcVp09, false)]
    [InlineData("av01", EnhancedFlvHeaderParser.FourCcAv01, false)]
    [InlineData("avc1", EnhancedFlvHeaderParser.FourCcAvc1, true)]
    [InlineData("hvc1", EnhancedFlvHeaderParser.FourCcHvc1, true)]
    [InlineData("vvc1", EnhancedFlvHeaderParser.FourCcVvc1, true)]
    public void ExVideo_SequenceStart_and_CodedFrames_parse_known_FourCcs(
        string fourCcText,
        uint expectedFourCc,
        bool expectedCts)
    {
        var fourCcBytes = Encoding.ASCII.GetBytes(fourCcText);
        byte[] seqStart = [0x90, .. fourCcBytes, 0x01, 0x02];
        Assert.True(EnhancedFlvHeaderParser.IsExVideoHeader(seqStart));
        Assert.True(EnhancedFlvHeaderParser.TryParseExVideoHeader(seqStart, out var seqInfo));
        Assert.Equal(EnhancedVideoFrameType.KeyFrame, seqInfo.FrameType);
        Assert.Equal(EnhancedVideoPacketType.SequenceStart, seqInfo.PacketType);
        Assert.True(seqInfo.IsSequenceHeader);
        Assert.False(seqInfo.IsMediaFrame);
        Assert.Equal(expectedFourCc, seqInfo.FourCc);
        Assert.Equal(5, seqInfo.PayloadOffset);
        Assert.True(EnhancedFlvHeaderParser.TryValidateMultitrackVideoFourCcs(seqStart, seqInfo));
        Assert.Equal(expectedCts, EnhancedFlvHeaderParser.VideoFourCcUsesCompositionTimeOffset(seqInfo.FourCc));

        byte[] codedFramesX = [0xA3, .. fourCcBytes, 0xAA, 0xBB];
        Assert.True(EnhancedFlvHeaderParser.TryParseExVideoHeader(codedFramesX, out var frameInfo));
        Assert.Equal(EnhancedVideoFrameType.InterFrame, frameInfo.FrameType);
        Assert.Equal(EnhancedVideoPacketType.CodedFramesX, frameInfo.PacketType);
        Assert.True(frameInfo.IsMediaFrame);
        Assert.False(frameInfo.IsKeyFrame);
    }

    [Fact]
    public void ExVideo_Metadata_ignores_FrameType_and_Command_sets_IsCommand()
    {
        // FrameType=0 でも VideoPacketType.Metadata は有効
        byte[] metadata = [0x84, .. "av01"u8, 0x02, 0x00, 0x01, 0x61];
        Assert.True(EnhancedFlvHeaderParser.TryParseExVideoHeader(metadata, out var metaInfo));
        Assert.True(metaInfo.IsMetadata);
        Assert.False(metaInfo.IsMediaFrame);
        Assert.Equal(EnhancedFlvHeaderParser.FourCcAv01, metaInfo.FourCc);
        Assert.Equal(5, metaInfo.PayloadOffset);

        // VideoFrameType.Command (5) -> 0x80 | (5 << 4) | 0 = 0xD0
        byte[] command = [0xD0, 0x01];
        Assert.True(EnhancedFlvHeaderParser.TryParseExVideoHeader(command, out var cmdInfo));
        Assert.True(cmdInfo.IsCommand);
        Assert.False(cmdInfo.IsSequenceHeader);
        Assert.True(EnhancedFlvHeaderParser.TryValidateMultitrackVideoFourCcs(command, cmdInfo));
    }

    [Fact]
    public void ExVideo_ModEx_single_chain_and_extended_UI16_length_are_parsed()
    {
        // ModEx (3 bytes TimestampOffsetNano) -> KeyFrame CodedFramesX (0x03) hvc1
        byte[] singleModEx = [0x97, 0x02, 0x01, 0x02, 0x03, 0x03, .. "hvc1"u8, 0xAA];
        Assert.True(EnhancedFlvHeaderParser.TryParseExVideoHeader(singleModEx, out var singleInfo));
        Assert.True(singleInfo.HasModEx);
        Assert.Equal(EnhancedVideoPacketType.CodedFramesX, singleInfo.PacketType);
        Assert.True(singleInfo.IsKeyFrame);
        Assert.Equal(EnhancedFlvHeaderParser.FourCcHvc1, singleInfo.FourCc);
        Assert.Equal(10, singleInfo.PayloadOffset);

        // ModEx (UI16 拡張: byte=255 -> UI16=260 => dataSize=261) -> ModEx (1 byte) -> SequenceStart av01
        var extModEx = new List<byte> { 0x97, 255, 0x01, 0x04 };
        extModEx.AddRange(new byte[261]);
        extModEx.Add(0x07); // 2つ目の ModEx
        extModEx.Add(0x00); // dataSize = 1
        extModEx.Add(0x99);
        extModEx.Add(0x00); // SequenceStart
        extModEx.AddRange("av01"u8.ToArray());
        extModEx.Add(0x81);
        var bytes = extModEx.ToArray();
        Assert.True(EnhancedFlvHeaderParser.TryParseExVideoHeader(bytes, out var extInfo));
        Assert.True(extInfo.HasModEx);
        Assert.True(extInfo.IsSequenceHeader);
        Assert.Equal(EnhancedFlvHeaderParser.FourCcAv01, extInfo.FourCc);
        Assert.Equal(bytes.Length - 1, extInfo.PayloadOffset);
    }

    [Fact]
    public void ExVideo_Multitrack_OneTrack_ManyTracks_and_ManyTracksManyCodecs_are_parsed()
    {
        // OneTrack (0x06 -> mt=0x03: OneTrack + CodedFramesX)
        byte[] oneTrack = [0x96, 0x03, .. "hvc1"u8, 0x02, 0xAA, 0xBB];
        Assert.True(EnhancedFlvHeaderParser.TryParseExVideoHeader(oneTrack, out var oneInfo));
        Assert.True(oneInfo.IsMultitrack);
        Assert.Equal(EnhancedMultitrackType.OneTrack, oneInfo.MultitrackType);
        Assert.Equal(EnhancedVideoPacketType.CodedFramesX, oneInfo.PacketType);
        Assert.Equal((byte)2, oneInfo.TrackId);
        Assert.Equal(7, oneInfo.PayloadOffset);
        Assert.True(EnhancedFlvHeaderParser.TryValidateMultitrackVideoFourCcs(oneTrack, oneInfo));

        // ManyTracks (mt=0x13: ManyTracks + CodedFramesX, track 0 size=2, track 1 size=1)
        byte[] manyTracks = [0x96, 0x13, .. "av01"u8, 0x00, 0x00, 0x00, 0x02, 0x11, 0x22, 0x01, 0x00, 0x00, 0x01, 0x33];
        Assert.True(EnhancedFlvHeaderParser.TryParseExVideoHeader(manyTracks, out var manyInfo));
        Assert.Equal(EnhancedMultitrackType.ManyTracks, manyInfo.MultitrackType);
        Assert.True(EnhancedFlvHeaderParser.TryValidateMultitrackVideoFourCcs(manyTracks, manyInfo));

        // ManyTracksManyCodecs (mt=0x23: hvc1 + av01)
        byte[] manyCodecs =
        [
            0x96, 0x23,
            .. "hvc1"u8, 0x00, 0x00, 0x00, 0x01, 0x11,
            .. "av01"u8, 0x01, 0x00, 0x00, 0x01, 0x22,
        ];
        Assert.True(EnhancedFlvHeaderParser.TryParseExVideoHeader(manyCodecs, out var manyCodecsInfo));
        Assert.Equal(EnhancedMultitrackType.ManyTracksManyCodecs, manyCodecsInfo.MultitrackType);
        Assert.True(EnhancedFlvHeaderParser.TryValidateMultitrackVideoFourCcs(manyCodecs, manyCodecsInfo));

        // 2 トラック目が未知 FourCC なら検証失敗
        byte[] badManyCodecs =
        [
            0x96, 0x23,
            .. "hvc1"u8, 0x00, 0x00, 0x00, 0x01, 0x11,
            .. "xxxx"u8, 0x01, 0x00, 0x00, 0x01, 0x22,
        ];
        Assert.True(EnhancedFlvHeaderParser.TryParseExVideoHeader(badManyCodecs, out var badInfo));
        Assert.False(EnhancedFlvHeaderParser.TryValidateMultitrackVideoFourCcs(badManyCodecs, badInfo));
    }

    [Theory]
    [InlineData("ac-3", EnhancedFlvHeaderParser.FourCcAc3, true)]
    [InlineData("ec-3", EnhancedFlvHeaderParser.FourCcEc3, true)]
    [InlineData("Opus", EnhancedFlvHeaderParser.FourCcOpus, false)]
    [InlineData(".mp3", EnhancedFlvHeaderParser.FourCcMp3, true)]
    [InlineData("fLaC", EnhancedFlvHeaderParser.FourCcFlac, false)]
    [InlineData("mp4a", EnhancedFlvHeaderParser.FourCcMp4a, false)]
    public void ExAudio_parses_known_FourCcs_and_packet_types(
        string fourCcText,
        uint expectedFourCc,
        bool allowsImplicitSequenceStart)
    {
        var fourCcBytes = Encoding.ASCII.GetBytes(fourCcText);
        byte[] seqStart = [0x90, .. fourCcBytes, 0x01];
        Assert.True(EnhancedFlvHeaderParser.IsExAudioHeader(seqStart));
        Assert.True(EnhancedFlvHeaderParser.TryParseExAudioHeader(seqStart, out var seqInfo));
        Assert.True(seqInfo.IsSequenceHeader);
        Assert.Equal(expectedFourCc, seqInfo.FourCc);
        Assert.True(EnhancedFlvHeaderParser.TryValidateMultitrackAudioFourCcs(seqStart, seqInfo));
        Assert.Equal(allowsImplicitSequenceStart, EnhancedFlvHeaderParser.AudioFourCcAllowsImplicitSequenceStart(seqInfo.FourCc));

        byte[] coded = [0x91, .. fourCcBytes, 0x55];
        Assert.True(EnhancedFlvHeaderParser.TryParseExAudioHeader(coded, out var codedInfo));
        Assert.True(codedInfo.IsMediaFrame);

        byte[] multiChannel = [0x94, .. fourCcBytes, 0x01, 0x02];
        Assert.True(EnhancedFlvHeaderParser.TryParseExAudioHeader(multiChannel, out var mcInfo));
        Assert.True(mcInfo.IsMultichannelConfig);

        // ModEx + Multitrack OneTrack
        byte[] modExMultitrack = [0x97, 0x02, 0x00, 0x00, 0x01, 0x05, 0x01, .. fourCcBytes, 0x03, 0x77];
        Assert.True(EnhancedFlvHeaderParser.TryParseExAudioHeader(modExMultitrack, out var mtInfo));
        Assert.True(mtInfo.HasModEx);
        Assert.True(mtInfo.IsMultitrack);
        Assert.Equal((byte)3, mtInfo.TrackId);
        Assert.True(mtInfo.IsMediaFrame);
    }

    [Fact]
    public void Malformed_headers_are_rejected()
    {
        Assert.False(EnhancedFlvHeaderParser.IsExVideoHeader([0x17, 0x00]));
        Assert.False(EnhancedFlvHeaderParser.TryParseExVideoHeader([0x17, 0x00, 0x00, 0x00, 0x00], out _));
        Assert.False(EnhancedFlvHeaderParser.TryParseExVideoHeader([0x90, 0x61, 0x76], out _)); // 短い FourCC
        Assert.False(EnhancedFlvHeaderParser.TryParseExVideoHeader([0x96, 0x06, .. "hvc1"u8, 0x00], out _)); // ネスト Multitrack
        Assert.False(EnhancedFlvHeaderParser.TryParseExVideoHeader([0x96, 0x13, .. "av01"u8, 0x00, 0x00, 0x00, 0x05, 0x01], out _)); // スライス長不足

        // ModEx 連鎖上限超過 (17 段)
        var tooManyModEx = new List<byte> { 0x97 };
        for (var i = 0; i < 17; i++)
        {
            tooManyModEx.Add(0x00);
            tooManyModEx.Add(0xAA);
            tooManyModEx.Add(0x07);
        }
        tooManyModEx[^1] = 0x00;
        tooManyModEx.AddRange("av01"u8.ToArray());
        Assert.False(EnhancedFlvHeaderParser.TryParseExVideoHeader(tooManyModEx.ToArray(), out _));

        Assert.False(EnhancedFlvHeaderParser.IsExAudioHeader([0xAF, 0x00]));
        Assert.False(EnhancedFlvHeaderParser.TryParseExAudioHeader([0x93, .. "Opus"u8], out _)); // reserved PacketType=3
        Assert.False(EnhancedFlvHeaderParser.TryParseExAudioHeader([0x95, 0x05, .. "Opus"u8, 0x00], out _)); // ネスト Multitrack
    }

    [Fact]
    public void FourCc_big_endian_constants_match_ascii()
    {
        Assert.Equal(EnhancedFlvHeaderParser.FourCcHvc1, BinaryPrimitives.ReadUInt32BigEndian("hvc1"u8));
        Assert.Equal(EnhancedFlvHeaderParser.FourCcOpus, BinaryPrimitives.ReadUInt32BigEndian("Opus"u8));
        Assert.Equal(EnhancedFlvHeaderParser.FourCcMp3, BinaryPrimitives.ReadUInt32BigEndian(".mp3"u8));
    }
}
