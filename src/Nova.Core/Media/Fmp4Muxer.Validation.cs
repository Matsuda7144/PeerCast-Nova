using System.Buffers.Binary;

namespace PeerCast.Nova.Core.Media;

public sealed partial class Fmp4Muxer
{
    private static bool IsValidVideoTrack(Fmp4MuxTrackDescription track) =>
        track.Width is > 0 and <= ushort.MaxValue &&
        track.Height is > 0 and <= ushort.MaxValue &&
        track.SampleRate == 0 && track.ChannelCount == 0;

    private static bool IsValidAudioTrack(Fmp4MuxTrackDescription track) =>
        track.Width == 0 && track.Height == 0 &&
        track.SampleRate is > 0 and <= ushort.MaxValue &&
        track.ChannelCount is > 0 and <= 8;

    private static bool IsValidAvcConfiguration(ReadOnlySpan<byte> config)
    {
        if (config.Length < 7 || config[0] != 1 || (config[4] & 0xfc) != 0xfc ||
            (config[5] & 0xe0) != 0xe0)
        {
            return false;
        }

        var lengthSizeMinusOne = config[4] & 0x03;
        if (lengthSizeMinusOne == 2)
        {
            return false;
        }

        var offset = 6;
        var spsCount = config[5] & 0x1f;
        if (spsCount == 0 || !SkipParameterSets(config, ref offset, spsCount))
        {
            return false;
        }

        if (offset >= config.Length)
        {
            return false;
        }

        var ppsCount = config[offset++];
        if (ppsCount == 0 || !SkipParameterSets(config, ref offset, ppsCount))
        {
            return false;
        }

        if (offset != config.Length)
        {
            if (!SupportsHighProfileExtension(config[1]) ||
                config.Length - offset < 4 ||
                (config[offset] & 0xfc) != 0xfc ||
                (config[offset + 1] & 0xf8) != 0xf8 ||
                (config[offset + 2] & 0xf8) != 0xf8)
            {
                return false;
            }

            offset += 3;
            var extensionCount = config[offset++];
            if (!SkipParameterSets(config, ref offset, extensionCount))
            {
                return false;
            }
        }

        return offset == config.Length;
    }

    private static bool SupportsHighProfileExtension(byte profile) =>
        profile is 100 or 110 or 122 or 144;

    private static bool SkipParameterSets(
        ReadOnlySpan<byte> config,
        ref int offset,
        int count)
    {
        for (var index = 0; index < count; index++)
        {
            if (config.Length - offset < 2)
            {
                return false;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(config[offset..]);
            offset += 2;
            if (length == 0 || config.Length - offset < length)
            {
                return false;
            }

            offset += length;
        }

        return true;
    }

    private static bool IsValidAacConfiguration(
        ReadOnlySpan<byte> config,
        int expectedSampleRate,
        int expectedChannels) =>
        AacLcAudioSpecificConfigParser.TryParse(config, out var sampleRate, out var channels, out _) &&
        sampleRate == expectedSampleRate && channels == expectedChannels;

    private static bool TryGetCompositionOffset(
        long dts,
        long pts,
        out int offset)
    {
        offset = 0;
        try
        {
            var difference = checked(pts - dts);
            if (difference is < int.MinValue or > int.MaxValue)
            {
                return false;
            }

            offset = checked((int)difference);
            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }
}
