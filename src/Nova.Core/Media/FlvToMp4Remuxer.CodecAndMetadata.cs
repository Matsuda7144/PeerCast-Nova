using System.Buffers.Binary;
using System.Text;

namespace PeerCast.Nova.Core.Media;

public static partial class FlvToMp4Remuxer
{
    private static bool TryParseAacConfig(
        ReadOnlySpan<byte> config,
        out int sampleRate,
        out int channels)
    {
        if (AacLcAudioSpecificConfigParser.TryParse(config, out sampleRate, out channels, out _))
        {
            return true;
        }

        sampleRate = 0;
        channels = 0;
        if (config.Length < 2)
        {
            return false;
        }

        var bitOffset = 0;
        if (!TryReadBits(config, ref bitOffset, 5, out var audioObjectType))
        {
            return false;
        }

        if (audioObjectType == 31)
        {
            if (!TryReadBits(config, ref bitOffset, 6, out var extType))
            {
                return false;
            }

            audioObjectType = 32 + extType;
        }

        if (audioObjectType is 0)
        {
            return false;
        }

        if (!TryReadBits(config, ref bitOffset, 4, out var freqIndex))
        {
            return false;
        }

        if (freqIndex == 15)
        {
            if (!TryReadBits(config, ref bitOffset, 24, out var explicitRate))
            {
                return false;
            }

            sampleRate = (int)explicitRate;
        }
        else
        {
            ReadOnlySpan<int> rates = [96_000, 88_200, 64_000, 48_000, 44_100, 32_000, 24_000, 22_050, 16_000, 12_000, 11_025, 8_000, 7_350];
            if (freqIndex >= rates.Length)
            {
                return false;
            }

            sampleRate = rates[(int)freqIndex];
        }

        if (!TryReadBits(config, ref bitOffset, 4, out var channelConfig))
        {
            return false;
        }

        channels = channelConfig switch
        {
            1 => 1,
            2 => 2,
            3 => 3,
            4 => 4,
            5 => 5,
            6 => 6,
            7 => 8,
            _ => 2,
        };
        return sampleRate > 0 && channels > 0;
    }

    private static void TryParseMp3Header(
        ReadOnlySpan<byte> frameHeader,
        byte flvAudioByte,
        out int sampleRate,
        out int channels,
        out bool isMpeg2Or25)
    {
        isMpeg2Or25 = false;
        if (frameHeader.Length >= 4 &&
            frameHeader[0] == 0xFF &&
            (frameHeader[1] & 0xE0) == 0xE0)
        {
            var versionBits = (frameHeader[1] >> 3) & 0x03;
            var sampleRateIndex = (frameHeader[2] >> 2) & 0x03;
            var channelMode = (frameHeader[3] >> 6) & 0x03;
            if (versionBits != 1 && sampleRateIndex != 3)
            {
                var baseRate = sampleRateIndex switch
                {
                    0 => 44_100,
                    1 => 48_000,
                    2 => 32_000,
                    _ => 44_100,
                };
                sampleRate = versionBits switch
                {
                    3 => baseRate,
                    2 => baseRate / 2,
                    0 => baseRate / 4,
                    _ => baseRate,
                };
                isMpeg2Or25 = versionBits != 3;
                channels = channelMode == 3 ? 1 : 2;
                return;
            }
        }

        FallbackFlvAudioFormat(flvAudioByte, out sampleRate, out channels);
    }

    private static void FallbackFlvAudioFormat(byte flvAudioByte, out int sampleRate, out int channels)
    {
        sampleRate = ((flvAudioByte >> 2) & 0x03) switch
        {
            0 => 5_512,
            1 => 11_025,
            2 => 22_050,
            _ => 44_100,
        };
        channels = (flvAudioByte & 0x01) != 0 ? 2 : 1;
    }

    private static void TryExtractOnMetaDataDimensions(
        ReadOnlySpan<byte> scriptBytes,
        ref int? width,
        ref int? height)
    {
        try
        {
            var offset = 0;
            if (!TrySkipAmfStringOrName(scriptBytes, ref offset, out var name) ||
                !string.Equals(name, "onMetaData", StringComparison.Ordinal))
            {
                return;
            }

            if (offset >= scriptBytes.Length)
            {
                return;
            }

            var marker = scriptBytes[offset++];
            if (marker == 8)
            {
                if (scriptBytes.Length - offset < 4)
                {
                    return;
                }

                offset += 4;
            }
            else if (marker != 3)
            {
                return;
            }

            for (var i = 0; i < 64 && offset + 3 <= scriptBytes.Length; i++)
            {
                var keyLen = BinaryPrimitives.ReadUInt16BigEndian(scriptBytes.Slice(offset, 2));
                offset += 2;
                if (keyLen == 0)
                {
                    break;
                }

                if (scriptBytes.Length - offset < keyLen + 1)
                {
                    break;
                }

                var key = Encoding.UTF8.GetString(scriptBytes.Slice(offset, keyLen));
                offset += keyLen;
                if (!TryReadAmf0ValueAndExtractDimension(scriptBytes, ref offset, key, ref width, ref height))
                {
                    break;
                }
            }
        }
        catch
        {
            // onMetaData は補助情報のため、パース失敗は無視する。
        }
    }

    private static bool TrySkipAmfStringOrName(ReadOnlySpan<byte> data, ref int offset, out string value)
    {
        value = string.Empty;
        if (offset >= data.Length || data[offset] != 2)
        {
            return false;
        }

        offset++;
        if (data.Length - offset < 2)
        {
            return false;
        }

        var length = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset, 2));
        offset += 2;
        if (data.Length - offset < length)
        {
            return false;
        }

        value = Encoding.UTF8.GetString(data.Slice(offset, length));
        offset += length;
        return true;
    }

    private static bool TryReadAmf0ValueAndExtractDimension(
        ReadOnlySpan<byte> data,
        ref int offset,
        string key,
        ref int? width,
        ref int? height)
    {
        if (offset >= data.Length)
        {
            return false;
        }

        var type = data[offset++];
        switch (type)
        {
            case 0:
                if (data.Length - offset < 8)
                {
                    return false;
                }

                var number = BinaryPrimitives.ReadDoubleBigEndian(data.Slice(offset, 8));
                offset += 8;
                if (double.IsFinite(number) && number is >= 1 and <= 16_384)
                {
                    if (string.Equals(key, "width", StringComparison.OrdinalIgnoreCase))
                    {
                        width ??= (int)Math.Round(number);
                    }
                    else if (string.Equals(key, "height", StringComparison.OrdinalIgnoreCase))
                    {
                        height ??= (int)Math.Round(number);
                    }
                }

                return true;

            case 1:
                if (data.Length - offset < 1)
                {
                    return false;
                }

                offset += 1;
                return true;

            case 2:
                if (data.Length - offset < 2)
                {
                    return false;
                }

                var strLen = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset, 2));
                offset += 2;
                if (data.Length - offset < strLen)
                {
                    return false;
                }

                offset += strLen;
                return true;

            case 5:
            case 6:
                return true;

            default:
                return false;
        }
    }

    private static bool TryReadBits(
        ReadOnlySpan<byte> bytes,
        ref int bitOffset,
        int count,
        out uint value)
    {
        value = 0;
        if (count is <= 0 or > 24 || bitOffset > bytes.Length * 8 - count)
        {
            return false;
        }

        for (var i = 0; i < count; i++)
        {
            var abs = bitOffset++;
            value = (value << 1) | (uint)((bytes[abs >> 3] >> (7 - (abs & 7))) & 1);
        }

        return true;
    }
}
