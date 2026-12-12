using System.Buffers.Binary;

namespace PeerCast.Nova.Core.Media;

/// <summary>
/// H.265（HEVC）の HEVCDecoderConfigurationRecord（hvcC）および SPS NAL ユニットから
/// 映像の解像度（幅・高さ）を抽出する純 C# パーサー。
/// </summary>
public static class HevcSpsParser
{
    private const int MaximumSpsNalBytes = 64 * 1024;
    private const int MaximumDimension = 16_384;
    private const int HevcSpsNalType = 33;

    /// <summary>
    /// HEVCDecoderConfigurationRecord（hvcC）から最初の有効な SPS を読み取り、解像度を抽出する。
    /// </summary>
    public static bool TryParseDimensionsFromHvcC(
        ReadOnlySpan<byte> hevcDecoderConfigurationRecord,
        out int width,
        out int height)
    {
        width = 0;
        height = 0;

        if (hevcDecoderConfigurationRecord.Length < 23 ||
            hevcDecoderConfigurationRecord[0] != 1)
        {
            return false;
        }

        var numOfArrays = hevcDecoderConfigurationRecord[22];
        var offset = 23;

        for (var i = 0; i < numOfArrays; i++)
        {
            if (hevcDecoderConfigurationRecord.Length - offset < 3)
            {
                return false;
            }

            var nalUnitType = hevcDecoderConfigurationRecord[offset] & 0x3F;
            var numNalus = BinaryPrimitives.ReadUInt16BigEndian(
                hevcDecoderConfigurationRecord.Slice(offset + 1, 2));
            offset += 3;

            for (var j = 0; j < numNalus; j++)
            {
                if (hevcDecoderConfigurationRecord.Length - offset < 2)
                {
                    return false;
                }

                var nalLength = BinaryPrimitives.ReadUInt16BigEndian(
                    hevcDecoderConfigurationRecord.Slice(offset, 2));
                offset += 2;
                if (nalLength == 0 || hevcDecoderConfigurationRecord.Length - offset < nalLength)
                {
                    return false;
                }

                if (nalUnitType == HevcSpsNalType)
                {
                    var spsNal = hevcDecoderConfigurationRecord.Slice(offset, nalLength);
                    if (TryParseDimensionsFromSpsNal(spsNal, out width, out height))
                    {
                        return true;
                    }
                }

                offset += nalLength;
            }
        }

        return false;
    }

    /// <summary>
    /// 単一の HEVC SPS NAL ユニットから conformance window クロップ適用後の映像解像度を抽出する。
    /// </summary>
    public static bool TryParseDimensionsFromSpsNal(
        ReadOnlySpan<byte> spsNalUnit,
        out int width,
        out int height)
    {
        width = 0;
        height = 0;

        if (spsNalUnit.Length < 4 || spsNalUnit.Length > MaximumSpsNalBytes)
        {
            return false;
        }

        var firstByte = spsNalUnit[0];
        if ((firstByte & 0x80) != 0 || ((firstByte >> 1) & 0x3F) != HevcSpsNalType)
        {
            return false;
        }

        var rbsp = ExtractRbsp(spsNalUnit[2..]);
        if (rbsp.Length < 3)
        {
            return false;
        }

        var reader = new SpsBitReader(rbsp);
        if (!reader.TryReadBits(4, out _) ||
            !reader.TryReadBits(3, out var maxSubLayersMinus1) ||
            !reader.TryReadBits(1, out _))
        {
            return false;
        }

        if (!TrySkipProfileTierLevel(ref reader, (int)maxSubLayersMinus1))
        {
            return false;
        }

        if (!reader.TryReadUe(out _) ||
            !reader.TryReadUe(out var chromaFormatIdc) ||
            chromaFormatIdc > 3)
        {
            return false;
        }

        uint separateColourPlaneFlag = 0;
        if (chromaFormatIdc == 3 && !reader.TryReadBits(1, out separateColourPlaneFlag))
        {
            return false;
        }

        if (!reader.TryReadUe(out var picWidthInLumaSamples) ||
            !reader.TryReadUe(out var picHeightInLumaSamples) ||
            !reader.TryReadBits(1, out var conformanceWindowFlag))
        {
            return false;
        }

        uint confLeft = 0;
        uint confRight = 0;
        uint confTop = 0;
        uint confBottom = 0;
        if (conformanceWindowFlag != 0)
        {
            if (!reader.TryReadUe(out confLeft) ||
                !reader.TryReadUe(out confRight) ||
                !reader.TryReadUe(out confTop) ||
                !reader.TryReadUe(out confBottom))
            {
                return false;
            }
        }

        var subWidthC = chromaFormatIdc is 1 or 2 && separateColourPlaneFlag == 0 ? 2L : 1L;
        var subHeightC = chromaFormatIdc == 1 && separateColourPlaneFlag == 0 ? 2L : 1L;
        var computedWidth = (long)picWidthInLumaSamples - ((long)confLeft + confRight) * subWidthC;
        var computedHeight = (long)picHeightInLumaSamples - ((long)confTop + confBottom) * subHeightC;

        if (computedWidth is < 1 or > MaximumDimension ||
            computedHeight is < 1 or > MaximumDimension)
        {
            return false;
        }

        width = (int)computedWidth;
        height = (int)computedHeight;
        return true;
    }

    private static bool TrySkipProfileTierLevel(ref SpsBitReader reader, int maxSubLayersMinus1)
    {
        // general_profile_space(2) + general_tier_flag(1) + general_profile_idc(5)
        // + general_profile_compatibility_flag(32) + general_constraint_indicator_flags(48)
        // + general_level_idc(8) = 96 bits
        if (!reader.TrySkipBits(96))
        {
            return false;
        }

        if (maxSubLayersMinus1 == 0)
        {
            return true;
        }

        Span<bool> profilePresent = stackalloc bool[7];
        Span<bool> levelPresent = stackalloc bool[7];
        for (var i = 0; i < maxSubLayersMinus1; i++)
        {
            if (!reader.TryReadBits(1, out var p) || !reader.TryReadBits(1, out var l))
            {
                return false;
            }

            profilePresent[i] = p != 0;
            levelPresent[i] = l != 0;
        }

        if (!reader.TrySkipBits((8 - maxSubLayersMinus1) * 2))
        {
            return false;
        }

        for (var i = 0; i < maxSubLayersMinus1; i++)
        {
            if (profilePresent[i] && !reader.TrySkipBits(88))
            {
                return false;
            }

            if (levelPresent[i] && !reader.TrySkipBits(8))
            {
                return false;
            }
        }

        return true;
    }

    private static byte[] ExtractRbsp(ReadOnlySpan<byte> payload)
    {
        var rbsp = new byte[payload.Length];
        var written = 0;
        var zeroCount = 0;

        for (var i = 0; i < payload.Length; i++)
        {
            var b = payload[i];
            if (zeroCount == 2 && b == 0x03)
            {
                zeroCount = 0;
                continue;
            }

            rbsp[written++] = b;
            zeroCount = b == 0x00 ? Math.Min(zeroCount + 1, 2) : 0;
        }

        return rbsp.AsSpan(0, written).ToArray();
    }

    private ref struct SpsBitReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _bitOffset;

        public bool TrySkipBits(int count)
        {
            if (count < 0 || (long)_bitOffset + count > (long)_data.Length * 8)
            {
                return false;
            }

            _bitOffset += count;
            return true;
        }

        public bool TryReadBits(int count, out uint value)
        {
            value = 0;
            if (count is <= 0 or > 32 || (long)_bitOffset + count > (long)_data.Length * 8)
            {
                return false;
            }

            for (var i = 0; i < count; i++)
            {
                var abs = _bitOffset++;
                value = (value << 1) | (uint)((_data[abs >> 3] >> (7 - (abs & 7))) & 1);
            }

            return true;
        }

        public bool TryReadUe(out uint value)
        {
            value = 0;
            var leadingZeros = 0;
            while (true)
            {
                if (!TryReadBits(1, out var bit))
                {
                    return false;
                }

                if (bit == 1)
                {
                    break;
                }

                leadingZeros++;
                if (leadingZeros > 31)
                {
                    return false;
                }
            }

            if (leadingZeros == 0)
            {
                value = 0;
                return true;
            }

            if (!TryReadBits(leadingZeros, out var suffix))
            {
                return false;
            }

            value = ((1U << leadingZeros) - 1U) + suffix;
            return true;
        }
    }
}
