using System.Buffers.Binary;
using PeerCast.Nova.Core.Media;

namespace PeerCast.Nova.Core.Tests.Media;

public sealed class HevcSpsParserTests
{
    [Fact]
    public void Parses_1080p_with_conformance_window_and_720p_without_cropping_from_hvcC()
    {
        var sps1080 = BuildHevcSpsNal(
            maxSubLayersMinus1: 0,
            chromaFormatIdc: 1,
            rawWidth: 1920,
            rawHeight: 1088,
            confLeft: 0,
            confRight: 0,
            confTop: 0,
            confBottom: 4);
        var hvcC1080 = BuildHvcC(sps1080);

        Assert.True(HevcSpsParser.TryParseDimensionsFromHvcC(hvcC1080, out var w1080, out var h1080));
        Assert.Equal(1920, w1080);
        Assert.Equal(1080, h1080);

        var sps720 = BuildHevcSpsNal(
            maxSubLayersMinus1: 0,
            chromaFormatIdc: 1,
            rawWidth: 1280,
            rawHeight: 720,
            confLeft: 0,
            confRight: 0,
            confTop: 0,
            confBottom: 0);
        Assert.True(HevcSpsParser.TryParseDimensionsFromSpsNal(sps720, out var w720, out var h720));
        Assert.Equal(1280, w720);
        Assert.Equal(720, h720);
    }

    [Fact]
    public void Parses_hevc_sps_with_sub_layers_from_hvcC()
    {
        var sps = BuildHevcSpsNal(
            maxSubLayersMinus1: 2,
            chromaFormatIdc: 1,
            rawWidth: 2560,
            rawHeight: 1440,
            confLeft: 0,
            confRight: 0,
            confTop: 0,
            confBottom: 0,
            subLayerProfilePresent: [true, false],
            subLayerLevelPresent: [false, true]);
        var hvcC = BuildHvcC(sps);

        Assert.True(HevcSpsParser.TryParseDimensionsFromHvcC(hvcC, out var width, out var height));
        Assert.Equal(2560, width);
        Assert.Equal(1440, height);
    }

    [Fact]
    public void Rejects_invalid_version_missing_sps_and_truncated_hvcC()
    {
        Assert.False(HevcSpsParser.TryParseDimensionsFromHvcC([], out _, out _));

        var invalidVersion = BuildHvcC(BuildHevcSpsNal(0, 1, 1280, 720, 0, 0, 0, 0));
        invalidVersion[0] = 2;
        Assert.False(HevcSpsParser.TryParseDimensionsFromHvcC(invalidVersion, out _, out _));

        var noArrays = new byte[23];
        noArrays[0] = 1;
        Assert.False(HevcSpsParser.TryParseDimensionsFromHvcC(noArrays, out _, out _));

        var valid = BuildHvcC(BuildHevcSpsNal(0, 1, 1280, 720, 0, 0, 0, 0));
        Assert.False(HevcSpsParser.TryParseDimensionsFromHvcC(valid.AsSpan(..^5), out _, out _));

        Assert.False(HevcSpsParser.TryParseDimensionsFromSpsNal([0x40, 0x01, 0x0C, 0x01], out _, out _));
    }

    internal static byte[] BuildHvcC(byte[] spsNal)
    {
        var result = new byte[23 + 5 + spsNal.Length];
        result[0] = 1;
        result[21] = 0xFF;
        result[22] = 1; // numOfArrays
        result[23] = 0x80 | 33; // array_completeness=1, nal_unit_type=33 (SPS)
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(24, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(26, 2), (ushort)spsNal.Length);
        spsNal.CopyTo(result, 28);
        return result;
    }

    internal static byte[] BuildHevcSpsNal(
        int maxSubLayersMinus1,
        uint chromaFormatIdc,
        uint rawWidth,
        uint rawHeight,
        uint confLeft,
        uint confRight,
        uint confTop,
        uint confBottom,
        bool[]? subLayerProfilePresent = null,
        bool[]? subLayerLevelPresent = null)
    {
        var writer = new BitWriter();
        writer.WriteBits(0, 4); // sps_video_parameter_set_id
        writer.WriteBits((uint)maxSubLayersMinus1, 3);
        writer.WriteBits(1, 1); // sps_temporal_id_nesting_flag

        // profile_tier_level fixed 96 bits
        for (var i = 0; i < 3; i++)
        {
            writer.WriteBits(0, 32);
        }

        if (maxSubLayersMinus1 > 0)
        {
            for (var i = 0; i < maxSubLayersMinus1; i++)
            {
                writer.WriteBits(subLayerProfilePresent is not null && subLayerProfilePresent[i] ? 1u : 0u, 1);
                writer.WriteBits(subLayerLevelPresent is not null && subLayerLevelPresent[i] ? 1u : 0u, 1);
            }

            writer.WriteBits(0, (8 - maxSubLayersMinus1) * 2);
            for (var i = 0; i < maxSubLayersMinus1; i++)
            {
                if (subLayerProfilePresent is not null && subLayerProfilePresent[i])
                {
                    writer.WriteBits(0, 32);
                    writer.WriteBits(0, 32);
                    writer.WriteBits(0, 24);
                }

                if (subLayerLevelPresent is not null && subLayerLevelPresent[i])
                {
                    writer.WriteBits(0, 8);
                }
            }
        }

        writer.WriteUe(0); // sps_seq_parameter_set_id
        writer.WriteUe(chromaFormatIdc);
        if (chromaFormatIdc == 3)
        {
            writer.WriteBits(0, 1);
        }

        writer.WriteUe(rawWidth);
        writer.WriteUe(rawHeight);

        var hasCrop = confLeft > 0 || confRight > 0 || confTop > 0 || confBottom > 0;
        writer.WriteBits(hasCrop ? 1u : 0u, 1);
        if (hasCrop)
        {
            writer.WriteUe(confLeft);
            writer.WriteUe(confRight);
            writer.WriteUe(confTop);
            writer.WriteUe(confBottom);
        }

        var rbsp = writer.ToArray();
        var nal = new byte[2 + rbsp.Length];
        nal[0] = 33 << 1;
        nal[1] = 1;
        rbsp.CopyTo(nal, 2);
        return nal;
    }

    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = [];
        private int _bitCount;

        public void WriteBits(uint value, int count)
        {
            for (var i = count - 1; i >= 0; i--)
            {
                var bit = (int)((value >> i) & 1);
                var byteIndex = _bitCount >> 3;
                if (byteIndex >= _bytes.Count)
                {
                    _bytes.Add(0);
                }

                if (bit != 0)
                {
                    _bytes[byteIndex] |= (byte)(1 << (7 - (_bitCount & 7)));
                }

                _bitCount++;
            }
        }

        public void WriteUe(uint value)
        {
            var codeNum = value + 1;
            var bits = 0;
            for (var tmp = codeNum; tmp > 0; tmp >>= 1)
            {
                bits++;
            }

            WriteBits(0, bits - 1);
            WriteBits(codeNum, bits);
        }

        public byte[] ToArray() => [.. _bytes];
    }
}
