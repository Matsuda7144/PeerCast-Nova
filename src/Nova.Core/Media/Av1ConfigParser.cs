namespace PeerCast.Nova.Core.Media;

/// <summary>
/// AV1 の AV1CodecConfigurationRecord（av1C）および Sequence Header OBU から
/// 映像の解像度（幅・高さ）を抽出する純 C# パーサー。
/// </summary>
public static class Av1ConfigParser
{
    private const int MaximumDimension = 16_384;
    private const int MaximumObuCount = 64;
    private const int ObuSequenceHeaderType = 1;

    /// <summary>
    /// AV1CodecConfigurationRecord（av1C）から Sequence Header OBU を探索し、最大解像度を抽出する。
    /// </summary>
    public static bool TryParseDimensionsFromAv1C(
        ReadOnlySpan<byte> av1CodecConfigurationRecord,
        out int width,
        out int height)
    {
        width = 0;
        height = 0;

        if (av1CodecConfigurationRecord.Length < 5 ||
            av1CodecConfigurationRecord[0] != 0x81)
        {
            return false;
        }

        var obus = av1CodecConfigurationRecord[4..];
        var offset = 0;

        for (var i = 0; i < MaximumObuCount && offset < obus.Length; i++)
        {
            var header = obus[offset++];
            if ((header & 0x80) != 0)
            {
                return false;
            }

            var obuType = (header >> 3) & 0x0F;
            var hasExtension = (header & 0x04) != 0;
            var hasSizeField = (header & 0x02) != 0;

            if (hasExtension)
            {
                if (offset >= obus.Length)
                {
                    return false;
                }

                offset++;
            }

            int obuSize;
            if (hasSizeField)
            {
                if (!TryReadLeb128(obus, ref offset, out obuSize) ||
                    obus.Length - offset < obuSize)
                {
                    return false;
                }
            }
            else
            {
                obuSize = obus.Length - offset;
            }

            if (obuType == ObuSequenceHeaderType &&
                TryParseSequenceHeaderDimensions(obus.Slice(offset, obuSize), out width, out height))
            {
                return true;
            }

            offset += obuSize;
        }

        return false;
    }

    private static bool TryParseSequenceHeaderDimensions(
        ReadOnlySpan<byte> payload,
        out int width,
        out int height)
    {
        width = 0;
        height = 0;

        var reader = new Av1BitReader(payload);
        if (!reader.TrySkipBits(3 + 1) ||
            !reader.TryReadBits(1, out var reducedStillPictureHeader))
        {
            return false;
        }

        if (reducedStillPictureHeader == 0)
        {
            if (!reader.TryReadBits(1, out var timingInfoPresentFlag))
            {
                return false;
            }

            uint decoderModelInfoPresent = 0;
            uint bufferDelayLengthMinus1 = 0;

            if (timingInfoPresentFlag == 1)
            {
                if (!reader.TrySkipBits(64) ||
                    !reader.TryReadBits(1, out var equalPictureInterval))
                {
                    return false;
                }

                if (equalPictureInterval == 1 && !reader.TrySkipUvlc())
                {
                    return false;
                }

                if (!reader.TryReadBits(1, out decoderModelInfoPresent))
                {
                    return false;
                }

                if (decoderModelInfoPresent == 1)
                {
                    if (!reader.TryReadBits(5, out bufferDelayLengthMinus1) ||
                        !reader.TrySkipBits(32 + 5 + 5))
                    {
                        return false;
                    }
                }
            }

            if (!reader.TryReadBits(1, out var initialDisplayDelayPresentFlag) ||
                !reader.TryReadBits(5, out var operatingPointsCntMinus1))
            {
                return false;
            }

            for (uint i = 0; i <= operatingPointsCntMinus1; i++)
            {
                if (!reader.TrySkipBits(12) ||
                    !reader.TryReadBits(5, out var seqLevelIdx))
                {
                    return false;
                }

                if (seqLevelIdx > 7 && !reader.TrySkipBits(1))
                {
                    return false;
                }

                if (decoderModelInfoPresent == 1)
                {
                    if (!reader.TryReadBits(1, out var opDecoderModelPresent))
                    {
                        return false;
                    }

                    if (opDecoderModelPresent == 1 &&
                        !reader.TrySkipBits((int)(2 * (bufferDelayLengthMinus1 + 1) + 1)))
                    {
                        return false;
                    }
                }

                if (initialDisplayDelayPresentFlag == 1)
                {
                    if (!reader.TryReadBits(1, out var initialDisplayDelayPresent))
                    {
                        return false;
                    }

                    if (initialDisplayDelayPresent == 1 && !reader.TrySkipBits(4))
                    {
                        return false;
                    }
                }
            }
        }

        if (!reader.TryReadBits(4, out var frameWidthBitsMinus1) ||
            !reader.TryReadBits(4, out var frameHeightBitsMinus1) ||
            !reader.TryReadBits((int)frameWidthBitsMinus1 + 1, out var maxFrameWidthMinus1) ||
            !reader.TryReadBits((int)frameHeightBitsMinus1 + 1, out var maxFrameHeightMinus1))
        {
            return false;
        }

        var computedWidth = (long)maxFrameWidthMinus1 + 1;
        var computedHeight = (long)maxFrameHeightMinus1 + 1;
        if (computedWidth is < 1 or > MaximumDimension ||
            computedHeight is < 1 or > MaximumDimension)
        {
            return false;
        }

        width = (int)computedWidth;
        height = (int)computedHeight;
        return true;
    }

    private static bool TryReadLeb128(ReadOnlySpan<byte> data, ref int offset, out int value)
    {
        ulong result = 0;
        for (var i = 0; i < 8; i++)
        {
            if (offset >= data.Length)
            {
                value = 0;
                return false;
            }

            var b = data[offset++];
            result |= (ulong)(b & 0x7F) << (i * 7);
            if ((b & 0x80) == 0)
            {
                if (result > int.MaxValue)
                {
                    value = 0;
                    return false;
                }

                value = (int)result;
                return true;
            }
        }

        value = 0;
        return false;
    }

    private ref struct Av1BitReader(ReadOnlySpan<byte> data)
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

        public bool TrySkipUvlc()
        {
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
                if (leadingZeros >= 32)
                {
                    return true;
                }
            }

            return TrySkipBits(leadingZeros);
        }
    }
}
