using System.Buffers.Binary;
using PeerCast.Nova.Core.Media;

namespace PeerCast.Nova.Core.Tests.Media;

public sealed class AvcSpsParserTests
{
    private static readonly byte[] MainProfileFixtureAvcConfiguration =
    [
        1, 77, 0x5C, 11, 0xFF, 0xE1,
        0, 13, 0x67, 0x4D, 0x5C, 0x0B, 0x8C, 0x68, 0x47, 0x30,
        0x10, 0x1E, 0x11, 0x08, 0xD4,
        1, 0, 4, 0x68, 0xEE, 0x3C, 0x80,
    ];

    [Fact]
    public void Parses_720p_baseline_and_1080p_high_profile_with_cropping()
    {
        var sps720p = BuildSpsNal(profileIdc: 66, width: 1280, height: 720);
        Assert.True(AvcSpsParser.TryParseDimensionsFromSpsNal(sps720p, out var w720, out var h720));
        Assert.Equal(1280, w720);
        Assert.Equal(720, h720);

        var avcC1080p = BuildAvcC(BuildSpsNal(profileIdc: 100, width: 1920, height: 1080, includeScalingMatrix: true));
        Assert.True(AvcSpsParser.TryParseDimensionsFromAvcC(avcC1080p, out var w1080, out var h1080));
        Assert.Equal(1920, w1080);
        Assert.Equal(1080, h1080);
    }

    [Fact]
    public void Parses_existing_main_profile_fixture_and_emulation_prevention_bytes()
    {
        Assert.True(AvcSpsParser.TryParseDimensionsFromAvcC(MainProfileFixtureAvcConfiguration, out var fw, out var fh));
        Assert.True(fw > 0);
        Assert.True(fh > 0);

        var spsWithEmulationPrevention = InsertEmulationPreventionByte(BuildSpsNal(profileIdc: 77, width: 854, height: 480));
        Assert.True(AvcSpsParser.TryParseDimensionsFromSpsNal(spsWithEmulationPrevention, out var ew, out var eh));
        Assert.Equal(854, ew);
        Assert.Equal(480, eh);
    }

    [Fact]
    public void Rejects_malformed_or_non_sps_inputs_safely()
    {
        Assert.False(AvcSpsParser.TryParseDimensionsFromAvcC([], out _, out _));
        Assert.False(AvcSpsParser.TryParseDimensionsFromAvcC([1, 66, 0, 30, 0xFF, 0xE0], out _, out _));
        Assert.False(AvcSpsParser.TryParseDimensionsFromSpsNal([0x68, 0xEE, 0x3C, 0x80], out _, out _));
        Assert.False(AvcSpsParser.TryParseDimensionsFromSpsNal([0x67, 0x42, 0x00], out _, out _));
    }

    internal static byte[] BuildAvcC(byte[] spsNal)
    {
        var result = new byte[11 + spsNal.Length + 4];
        result[0] = 1;
        result[1] = spsNal[1];
        result[2] = spsNal[2];
        result[3] = spsNal[3];
        result[4] = 0xFF;
        result[5] = 0xE1;
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(6, 2), (ushort)spsNal.Length);
        spsNal.CopyTo(result, 8);
        var ppsOffset = 8 + spsNal.Length;
        result[ppsOffset] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(ppsOffset + 1, 2), 4);
        result[ppsOffset + 3] = 0x68;
        result[ppsOffset + 4] = 0xEE;
        result[ppsOffset + 5] = 0x3C;
        result[ppsOffset + 6] = 0x80;
        return result;
    }

    internal static byte[] BuildSpsNal(byte profileIdc, int width, int height, bool includeScalingMatrix = false)
    {
        var writer = new BitWriter();
        writer.WriteBits(profileIdc, 8);
        writer.WriteBits(0, 8);
        writer.WriteBits(40, 8);
        writer.WriteUe(0);

        if (profileIdc is 100 or 110 or 122 or 244)
        {
            writer.WriteUe(1); // chroma_format_idc = 4:2:0
            writer.WriteUe(0); // bit_depth_luma_minus8
            writer.WriteUe(0); // bit_depth_chroma_minus8
            writer.WriteBits(0, 1); // qpprime_y_zero_transform_bypass_flag
            writer.WriteBits(includeScalingMatrix ? 1u : 0u, 1);
            if (includeScalingMatrix)
            {
                for (var i = 0; i < 8; i++)
                {
                    writer.WriteBits(i == 0 ? 1u : 0u, 1);
                    if (i == 0)
                    {
                        // delta_scale = -8 で nextScale = 0 になり以降スキップされる最小スケーリングリスト
                        writer.WriteSe(-8);
                    }
                }
            }
        }

        writer.WriteUe(0); // log2_max_frame_num_minus4
        writer.WriteUe(0); // pic_order_cnt_type
        writer.WriteUe(0); // log2_max_pic_order_cnt_lsb_minus4
        writer.WriteUe(2); // max_num_ref_frames
        writer.WriteBits(0, 1); // gaps_in_frame_num_value_allowed_flag

        var mbWidth = (width + 15) / 16;
        var mbHeight = (height + 15) / 16;
        writer.WriteUe((uint)(mbWidth - 1));
        writer.WriteUe((uint)(mbHeight - 1));
        writer.WriteBits(1, 1); // frame_mbs_only_flag
        writer.WriteBits(1, 1); // direct_8x8_inference_flag

        var cropRight = (mbWidth * 16 - width) / 2;
        var cropBottom = (mbHeight * 16 - height) / 2;
        if (cropRight > 0 || cropBottom > 0)
        {
            writer.WriteBits(1, 1);
            writer.WriteUe(0);
            writer.WriteUe((uint)cropRight);
            writer.WriteUe(0);
            writer.WriteUe((uint)cropBottom);
        }
        else
        {
            writer.WriteBits(0, 1);
        }

        writer.WriteBits(0, 1); // vui_parameters_present_flag
        writer.WriteBits(1, 1); // rbsp_stop_one_bit

        var rbsp = writer.ToArray();
        var nal = new byte[1 + rbsp.Length];
        nal[0] = 0x67;
        rbsp.CopyTo(nal, 1);
        return nal;
    }

    private static byte[] InsertEmulationPreventionByte(byte[] spsNal)
    {
        var result = new List<byte>(spsNal.Length + 4) { spsNal[0] };
        var zeroCount = 0;
        for (var i = 1; i < spsNal.Length; i++)
        {
            var b = spsNal[i];
            if (zeroCount == 2 && b <= 0x03)
            {
                result.Add(0x03);
                zeroCount = 0;
            }

            result.Add(b);
            zeroCount = b == 0x00 ? Math.Min(zeroCount + 1, 2) : 0;
        }

        return [.. result];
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
            var tmp = codeNum;
            while (tmp > 1)
            {
                tmp >>= 1;
                bits++;
            }

            WriteBits(0, bits);
            WriteBits(codeNum, bits + 1);
        }

        public void WriteSe(int value)
        {
            uint codeNum = value <= 0 ? (uint)(-value * 2) : (uint)(value * 2 - 1);
            WriteUe(codeNum);
        }

        public byte[] ToArray() => [.. _bytes];
    }
}
