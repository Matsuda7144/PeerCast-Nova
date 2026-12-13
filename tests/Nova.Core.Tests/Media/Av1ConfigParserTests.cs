using PeerCast.Nova.Core.Media;

namespace PeerCast.Nova.Core.Tests.Media;

public sealed class Av1ConfigParserTests
{
    [Fact]
    public void Parses_dimensions_when_reduced_still_picture_header_is_set()
    {
        var av1C = BuildAv1C(BuildSequenceHeaderObu(
            width: 1280,
            height: 720,
            reducedStillPictureHeader: true));

        Assert.True(Av1ConfigParser.TryParseDimensionsFromAv1C(av1C, out var width, out var height));
        Assert.Equal(1280, width);
        Assert.Equal(720, height);
    }

    [Fact]
    public void Parses_dimensions_with_timing_info_and_multiple_operating_points()
    {
        var av1CNoTiming = BuildAv1C(BuildSequenceHeaderObu(
            width: 1920,
            height: 1080,
            reducedStillPictureHeader: false,
            timingInfoPresent: false,
            operatingPointsCount: 2,
            seqLevelIdx: 12));

        Assert.True(Av1ConfigParser.TryParseDimensionsFromAv1C(av1CNoTiming, out var w1, out var h1));
        Assert.Equal(1920, w1);
        Assert.Equal(1080, h1);

        var av1CWithTiming = BuildAv1C(BuildSequenceHeaderObu(
            width: 3840,
            height: 2160,
            reducedStillPictureHeader: false,
            timingInfoPresent: true,
            operatingPointsCount: 2,
            seqLevelIdx: 15));

        Assert.True(Av1ConfigParser.TryParseDimensionsFromAv1C(av1CWithTiming, out var w2, out var h2));
        Assert.Equal(3840, w2);
        Assert.Equal(2160, h2);
    }

    [Fact]
    public void Rejects_empty_configObus_invalid_marker_and_truncated_av1C()
    {
        Assert.False(Av1ConfigParser.TryParseDimensionsFromAv1C([0x81, 0x00, 0x0C, 0x00], out _, out _));

        var valid = BuildAv1C(BuildSequenceHeaderObu(1280, 720, reducedStillPictureHeader: true));
        var badMarker = (byte[])valid.Clone();
        badMarker[0] = 0x01;
        Assert.False(Av1ConfigParser.TryParseDimensionsFromAv1C(badMarker, out _, out _));

        Assert.False(Av1ConfigParser.TryParseDimensionsFromAv1C(valid.AsSpan(..^2), out _, out _));
    }

    internal static byte[] BuildAv1C(byte[] sequenceHeaderObu)
    {
        var result = new byte[4 + sequenceHeaderObu.Length];
        result[0] = 0x81;
        result[1] = 0x00;
        result[2] = 0x0C;
        result[3] = 0x00;
        sequenceHeaderObu.CopyTo(result, 4);
        return result;
    }

    internal static byte[] BuildSequenceHeaderObu(
        int width,
        int height,
        bool reducedStillPictureHeader,
        bool timingInfoPresent = false,
        int operatingPointsCount = 1,
        uint seqLevelIdx = 8)
    {
        var writer = new BitWriter();
        writer.WriteBits(0, 3); // seq_profile
        writer.WriteBits(0, 1); // still_picture
        writer.WriteBits(reducedStillPictureHeader ? 1u : 0u, 1);

        if (!reducedStillPictureHeader)
        {
            writer.WriteBits(timingInfoPresent ? 1u : 0u, 1);
            if (timingInfoPresent)
            {
                writer.WriteBits(1, 32); // num_units_in_display_tick
                writer.WriteBits(60, 32); // time_scale
                writer.WriteBits(1, 1); // equal_picture_interval
                writer.WriteBits(1, 1); // uvlc = 0
                writer.WriteBits(1, 1); // decoder_model_info_present_flag
                writer.WriteBits(4, 5); // buffer_delay_length_minus_1 = 4 (length 5)
                writer.WriteBits(0, 32); // num_units_in_decoding_tick
                writer.WriteBits(0, 5); // buffer_removal_time_length_minus_1
                writer.WriteBits(0, 5); // frame_presentation_time_length_minus_1
            }

            writer.WriteBits(1, 1); // initial_display_delay_present_flag
            writer.WriteBits((uint)(operatingPointsCount - 1), 5);

            for (var i = 0; i < operatingPointsCount; i++)
            {
                writer.WriteBits(0, 12); // operating_point_idc
                writer.WriteBits(seqLevelIdx, 5);
                if (seqLevelIdx > 7)
                {
                    writer.WriteBits(0, 1); // seq_tier
                }

                if (timingInfoPresent)
                {
                    writer.WriteBits(1, 1); // decoder_model_present_for_this_op
                    writer.WriteBits(0, 2 * 5 + 1);
                }

                writer.WriteBits(1, 1); // initial_display_delay_present_for_this_op
                writer.WriteBits(0, 4);
            }
        }

        writer.WriteBits(15, 4); // frame_width_bits_minus_1 (16 bits)
        writer.WriteBits(15, 4); // frame_height_bits_minus_1 (16 bits)
        writer.WriteBits((uint)(width - 1), 16);
        writer.WriteBits((uint)(height - 1), 16);

        var payload = writer.ToArray();
        var obu = new byte[2 + payload.Length];
        obu[0] = 0x0A; // obu_type=1 (SEQUENCE_HEADER), obu_has_size_field=1
        obu[1] = (byte)payload.Length;
        payload.CopyTo(obu, 2);
        return obu;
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

        public byte[] ToArray() => [.. _bytes];
    }
}
