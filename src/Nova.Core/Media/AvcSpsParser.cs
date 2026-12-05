using System.Buffers.Binary;

namespace PeerCast.Nova.Core.Media;

/// <summary>
/// H.264（AVC）の AVCDecoderConfigurationRecord および SPS NAL ユニットから
/// 映像の解像度（幅・高さ）を抽出する純 C# パーサー。
/// </summary>
public static class AvcSpsParser
{
    private const int MaximumSpsNalBytes = 64 * 1024;
    private const int MaximumDimension = 16_384;

    /// <summary>
    /// AVCDecoderConfigurationRecord（avcC）から最初の有効な SPS を読み取り、解像度を抽出する。
    /// </summary>
    public static bool TryParseDimensionsFromAvcC(
        ReadOnlySpan<byte> avcDecoderConfigurationRecord,
        out int width,
        out int height)
    {
        width = 0;
        height = 0;

        if (avcDecoderConfigurationRecord.Length < 8 ||
            avcDecoderConfigurationRecord[0] != 1)
        {
            return false;
        }

        var spsCount = avcDecoderConfigurationRecord[5] & 0x1F;
        if (spsCount == 0)
        {
            return false;
        }

        var offset = 6;
        for (var i = 0; i < spsCount; i++)
        {
            if (avcDecoderConfigurationRecord.Length - offset < 2)
            {
                return false;
            }

            var spsLength = BinaryPrimitives.ReadUInt16BigEndian(
                avcDecoderConfigurationRecord.Slice(offset, 2));
            offset += 2;
            if (spsLength == 0 || avcDecoderConfigurationRecord.Length - offset < spsLength)
            {
                return false;
            }

            var spsNal = avcDecoderConfigurationRecord.Slice(offset, spsLength);
            if (TryParseDimensionsFromSpsNal(spsNal, out width, out height))
            {
                return true;
            }

            offset += spsLength;
        }

        return false;
    }

    /// <summary>
    /// 単一の H.264 SPS NAL ユニットからクロップ適用後の映像解像度を抽出する。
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

        var nalHeader = spsNalUnit[0];
        if ((nalHeader & 0x80) != 0 || (nalHeader & 0x1F) != 7)
        {
            return false;
        }

        var rbsp = ExtractRbsp(spsNalUnit[1..]);
        if (rbsp.Length < 3)
        {
            return false;
        }

        var reader = new SpsBitReader(rbsp);
        if (!reader.TryReadBits(8, out var profileIdc) ||
            !reader.TryReadBits(8, out _) ||
            !reader.TryReadBits(8, out _) ||
            !reader.TryReadUe(out _))
        {
            return false;
        }

        uint chromaFormatIdc = 1;
        uint separateColourPlaneFlag = 0;

        if (IsHighProfile(profileIdc))
        {
            if (!reader.TryReadUe(out chromaFormatIdc) || chromaFormatIdc > 3)
            {
                return false;
            }

            if (chromaFormatIdc == 3 &&
                !reader.TryReadBits(1, out separateColourPlaneFlag))
            {
                return false;
            }

            if (!reader.TryReadUe(out var bitDepthLumaMinus8) || bitDepthLumaMinus8 > 6 ||
                !reader.TryReadUe(out var bitDepthChromaMinus8) || bitDepthChromaMinus8 > 6 ||
                !reader.TryReadBits(1, out _) ||
                !reader.TryReadBits(1, out var seqScalingMatrixPresentFlag))
            {
                return false;
            }

            if (seqScalingMatrixPresentFlag != 0)
            {
                var scalingListCount = chromaFormatIdc != 3 ? 8 : 12;
                for (var i = 0; i < scalingListCount; i++)
                {
                    if (!reader.TryReadBits(1, out var listPresent))
                    {
                        return false;
                    }

                    if (listPresent != 0 && !SkipScalingList(ref reader, i < 6 ? 16 : 64))
                    {
                        return false;
                    }
                }
            }
        }

        if (!reader.TryReadUe(out _))
        {
            return false;
        }

        if (!reader.TryReadUe(out var picOrderCntType) || picOrderCntType > 2)
        {
            return false;
        }

        if (picOrderCntType == 0)
        {
            if (!reader.TryReadUe(out _))
            {
                return false;
            }
        }
        else if (picOrderCntType == 1)
        {
            if (!reader.TryReadBits(1, out _) ||
                !reader.TryReadSe(out _) ||
                !reader.TryReadSe(out _) ||
                !reader.TryReadUe(out var numRefFramesInCycle) ||
                numRefFramesInCycle > 256)
            {
                return false;
            }

            for (uint i = 0; i < numRefFramesInCycle; i++)
            {
                if (!reader.TryReadSe(out _))
                {
                    return false;
                }
            }
        }

        if (!reader.TryReadUe(out _) ||
            !reader.TryReadBits(1, out _) ||
            !reader.TryReadUe(out var picWidthInMbsMinus1) ||
            !reader.TryReadUe(out var picHeightInMapUnitsMinus1) ||
            !reader.TryReadBits(1, out var frameMbsOnlyFlag))
        {
            return false;
        }

        if (frameMbsOnlyFlag == 0 && !reader.TryReadBits(1, out _))
        {
            return false;
        }

        if (!reader.TryReadBits(1, out _) ||
            !reader.TryReadBits(1, out var frameCroppingFlag))
        {
            return false;
        }

        uint cropLeft = 0;
        uint cropRight = 0;
        uint cropTop = 0;
        uint cropBottom = 0;
        if (frameCroppingFlag != 0)
        {
            if (!reader.TryReadUe(out cropLeft) ||
                !reader.TryReadUe(out cropRight) ||
                !reader.TryReadUe(out cropTop) ||
                !reader.TryReadUe(out cropBottom))
            {
                return false;
            }
        }

        var chromaArrayType = separateColourPlaneFlag == 0 ? chromaFormatIdc : 0;
        long cropUnitX = chromaArrayType is 1 or 2 ? 2 : 1;
        long cropUnitY = (chromaArrayType == 1 ? 2L : 1L) * (2L - frameMbsOnlyFlag);

        var rawWidth = ((long)picWidthInMbsMinus1 + 1L) * 16L;
        var rawHeight = (2L - frameMbsOnlyFlag) * ((long)picHeightInMapUnitsMinus1 + 1L) * 16L;
        var computedWidth = rawWidth - ((long)cropLeft + cropRight) * cropUnitX;
        var computedHeight = rawHeight - ((long)cropTop + cropBottom) * cropUnitY;

        if (computedWidth is < 1 or > MaximumDimension ||
            computedHeight is < 1 or > MaximumDimension)
        {
            return false;
        }

        width = (int)computedWidth;
        height = (int)computedHeight;
        return true;
    }

    private static bool IsHighProfile(uint profileIdc) =>
        profileIdc is 100 or 110 or 122 or 244 or 44 or 83 or 86 or 118 or 128 or 138 or 139 or 134 or 135;

    private static bool SkipScalingList(ref SpsBitReader reader, int sizeOfScalingList)
    {
        var lastScale = 8;
        var nextScale = 8;
        for (var j = 0; j < sizeOfScalingList; j++)
        {
            if (nextScale != 0)
            {
                if (!reader.TryReadSe(out var deltaScale))
                {
                    return false;
                }

                nextScale = (lastScale + deltaScale + 256) & 0xFF;
            }

            lastScale = nextScale == 0 ? lastScale : nextScale;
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

        public bool TryReadSe(out int value)
        {
            value = 0;
            if (!TryReadUe(out var codeNum))
            {
                return false;
            }

            if (codeNum == 0)
            {
                value = 0;
                return true;
            }

            var magnitude = (int)((codeNum + 1) >> 1);
            value = (codeNum & 1) != 0 ? magnitude : -magnitude;
            return true;
        }
    }
}
