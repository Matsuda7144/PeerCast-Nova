using System.Buffers.Binary;

namespace PeerCast.Nova.Core.Media;

public sealed partial class Fmp4Muxer
{
    private byte[] BuildInitializationSegment()
    {
        var ftypPayload = new byte[16];
        WriteFourCc(ftypPayload, 0, FourCc("iso6"));
        BinaryPrimitives.WriteUInt32BigEndian(ftypPayload.AsSpan(4, 4), 0);
        WriteFourCc(ftypPayload, 8, FourCc("iso6"));
        WriteFourCc(ftypPayload, 12, FourCc("dash"));
        var ftyp = Box(Ftyp, ftypPayload);

        var mvhdPayload = new byte[96];
        BinaryPrimitives.WriteUInt32BigEndian(mvhdPayload.AsSpan(8, 4), 1_000);
        BinaryPrimitives.WriteUInt32BigEndian(mvhdPayload.AsSpan(16, 4), 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(mvhdPayload.AsSpan(20, 2), 0x0100);
        WriteIdentityMatrix(mvhdPayload.AsSpan(32, 36));
        BinaryPrimitives.WriteUInt32BigEndian(
            mvhdPayload.AsSpan(92, 4),
            checked(_tracks.Max(static track => track.TrackId) + 1));
        var mvhd = FullBox(Mvhd, 0, 0, mvhdPayload);

        var videoTrak = BuildTrack(_videoTrack);
        var audioTrak = BuildTrack(_audioTrack);
        var mvex = Box(
            Mvex,
            BuildTrex(_videoTrack.TrackId),
            BuildTrex(_audioTrack.TrackId));
        var moov = Box(Moov, mvhd, videoTrak, audioTrak, mvex);
        return Concat(ftyp, moov);
    }

    private static byte[] BuildTrack(Fmp4MuxTrackDescription track)
    {
        var tkhdPayload = new byte[80];
        BinaryPrimitives.WriteUInt32BigEndian(tkhdPayload.AsSpan(8, 4), track.TrackId);
        BinaryPrimitives.WriteUInt32BigEndian(tkhdPayload.AsSpan(16, 4), 0);
        BinaryPrimitives.WriteUInt16BigEndian(tkhdPayload.AsSpan(32, 2),
            track.MediaKind == Fmp4MuxMediaKind.Audio ? (ushort)0x0100 : (ushort)0);
        WriteIdentityMatrix(tkhdPayload.AsSpan(36, 36));
        if (track.MediaKind == Fmp4MuxMediaKind.Video)
        {
            BinaryPrimitives.WriteUInt32BigEndian(
                tkhdPayload.AsSpan(72, 4),
                checked((uint)track.Width << 16));
            BinaryPrimitives.WriteUInt32BigEndian(
                tkhdPayload.AsSpan(76, 4),
                checked((uint)track.Height << 16));
        }

        var tkhd = FullBox(Tkhd, 0, 7, tkhdPayload);
        var mdhdPayload = new byte[20];
        BinaryPrimitives.WriteUInt32BigEndian(mdhdPayload.AsSpan(8, 4), track.MediaTimescale);
        mdhdPayload[16] = 0x55;
        mdhdPayload[17] = 0xc4;
        var mdhd = FullBox(Mdhd, 0, 0, mdhdPayload);

        var hdlrPayload = new byte[33];
        WriteFourCc(hdlrPayload, 4,
            track.MediaKind == Fmp4MuxMediaKind.Video
                ? FourCc("vide")
                : FourCc("soun"));
        var name = track.MediaKind == Fmp4MuxMediaKind.Video
            ? "VideoHandler\0"u8
            : "SoundHandler\0"u8;
        name.CopyTo(hdlrPayload.AsSpan(20));
        var hdlr = FullBox(Hdlr, 0, 0, hdlrPayload);

        var sampleEntry = track.MediaKind == Fmp4MuxMediaKind.Video
            ? BuildAvc1SampleEntry(track)
            : BuildMp4aSampleEntry(track);
        var stsdCount = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(stsdCount, 1);
        var stsd = FullBox(Stsd, 0, 0, stsdCount, sampleEntry);
        var stts = FullBox(Stts, 0, 0, new byte[4]);
        var stsc = FullBox(Stsc, 0, 0, new byte[4]);
        var stsz = FullBox(Stsz, 0, 0, new byte[8]);
        var stco = FullBox(Stco, 0, 0, new byte[4]);
        var stbl = Box(Stbl, stsd, stts, stsc, stsz, stco);

        var dataReference = FullBox(
            Dref,
            0,
            0,
            UInt32Bytes(1),
            FullBox(Url, 0, 1));
        var dinf = Box(Dinf, dataReference);
        var mediaHeader = track.MediaKind == Fmp4MuxMediaKind.Video
            ? FullBox(Vmhd, 0, 1, new byte[8])
            : FullBox(Smhd, 0, 0, new byte[4]);
        var minf = Box(Minf, mediaHeader, dinf, stbl);
        var mdia = Box(Mdia, mdhd, hdlr, minf);
        return Box(Trak, tkhd, mdia);
    }

    private static byte[] BuildAvc1SampleEntry(Fmp4MuxTrackDescription track)
    {
        var visual = new byte[78];
        BinaryPrimitives.WriteUInt16BigEndian(visual.AsSpan(6, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(visual.AsSpan(24, 2),
            checked((ushort)track.Width));
        BinaryPrimitives.WriteUInt16BigEndian(visual.AsSpan(26, 2),
            checked((ushort)track.Height));
        BinaryPrimitives.WriteUInt32BigEndian(visual.AsSpan(28, 4), 0x00480000);
        BinaryPrimitives.WriteUInt32BigEndian(visual.AsSpan(32, 4), 0x00480000);
        BinaryPrimitives.WriteUInt16BigEndian(visual.AsSpan(40, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(visual.AsSpan(74, 2), 0x0018);
        BinaryPrimitives.WriteUInt16BigEndian(visual.AsSpan(76, 2), 0xffff);
        return Box(Avc1, visual, Box(AvcC, track.CodecConfigurationSpan.ToArray()));
    }

    private static byte[] BuildMp4aSampleEntry(Fmp4MuxTrackDescription track)
    {
        var audio = new byte[28];
        BinaryPrimitives.WriteUInt16BigEndian(audio.AsSpan(6, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(audio.AsSpan(16, 2),
            checked((ushort)track.ChannelCount));
        BinaryPrimitives.WriteUInt16BigEndian(audio.AsSpan(18, 2), 16);
        BinaryPrimitives.WriteUInt32BigEndian(audio.AsSpan(24, 4),
            checked((uint)track.SampleRate << 16));
        return Box(Mp4a, audio, BuildElementaryStreamDescriptor(track.CodecConfigurationSpan));
    }

    private static byte[] BuildElementaryStreamDescriptor(ReadOnlySpan<byte> audioSpecificConfig)
    {
        var decoderSpecific = BuildDescriptor(0x05, audioSpecificConfig);
        var decoderConfigPayload = new byte[13 + decoderSpecific.Length];
        decoderConfigPayload[0] = 0x40;
        decoderConfigPayload[1] = 0x15;
        decoderSpecific.CopyTo(decoderConfigPayload.AsSpan(13));
        var decoderConfig = BuildDescriptor(0x04, decoderConfigPayload);
        var slConfig = BuildDescriptor(0x06, [0x02]);
        var elementaryPayload = new byte[3 + decoderConfig.Length + slConfig.Length];
        BinaryPrimitives.WriteUInt16BigEndian(elementaryPayload.AsSpan(0, 2), 0);
        decoderConfig.CopyTo(elementaryPayload.AsSpan(3));
        slConfig.CopyTo(elementaryPayload.AsSpan(3 + decoderConfig.Length));
        var elementary = BuildDescriptor(0x03, elementaryPayload);
        return FullBox(Esds, 0, 0, elementary);
    }

    private static byte[] BuildTrex(uint trackId)
    {
        var payload = new byte[20];
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(0, 4), trackId);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4, 4), 1);
        return FullBox(Trex, 0, 0, payload);
    }

    private byte[] BuildMediaSegment(
        uint sequence,
        IReadOnlyList<PreparedSample> videoSamples,
        IReadOnlyList<PreparedSample> audioSamples,
        int moofLength,
        int videoPayloadLength,
        int mediaLength)
    {
        var moof = BuildMovieFragment(
            sequence,
            videoSamples,
            audioSamples,
            moofLength,
            videoPayloadLength);
        if (moof.Length != moofLength)
        {
            throw new InvalidDataException("The generated moof length changed after preflight.");
        }

        var payloadBytes = checked(videoPayloadLength +
            SumPayloadLengths(audioSamples));
        var mdatLength = checked(payloadBytes + 8);
        var output = new byte[mediaLength];
        moof.CopyTo(output, 0);
        BinaryPrimitives.WriteUInt32BigEndian(
            output.AsSpan(moofLength, 4),
            checked((uint)mdatLength));
        WriteFourCc(output, moofLength + 4, Mdat);
        var cursor = moofLength + 8;
        CopyPayloads(videoSamples, output, ref cursor);
        CopyPayloads(audioSamples, output, ref cursor);
        if (cursor != output.Length)
        {
            throw new InvalidDataException("The generated mdat payload length changed after preflight.");
        }

        return output;
    }

    private byte[] BuildMovieFragment(
        uint sequence,
        IReadOnlyList<PreparedSample> videoSamples,
        IReadOnlyList<PreparedSample> audioSamples,
        int moofLength,
        int videoPayloadLength)
    {
        var mfhdPayload = UInt32Bytes(sequence);
        var mfhd = FullBox(Mfhd, 0, 0, mfhdPayload);
        var trafs = new List<byte[]>(2);
        var videoDataOffset = checked(moofLength + 8);
        if (videoSamples.Count != 0)
        {
            trafs.Add(BuildTrackFragment(
                _videoTrack.TrackId,
                videoSamples,
                videoDataOffset));
        }

        if (audioSamples.Count != 0)
        {
            var audioDataOffset = checked(moofLength + 8 + videoPayloadLength);
            trafs.Add(BuildTrackFragment(
                _audioTrack.TrackId,
                audioSamples,
                audioDataOffset));
        }

        var payload = new byte[checked(mfhd.Length + trafs.Sum(static traf => traf.Length))];
        var cursor = 0;
        mfhd.CopyTo(payload, cursor);
        cursor += mfhd.Length;
        foreach (var traf in trafs)
        {
            traf.CopyTo(payload, cursor);
            cursor += traf.Length;
        }

        var moof = Box(Moof, payload);
        if (moof.Length != moofLength)
        {
            throw new InvalidDataException("The generated moof size differs from its preflight size.");
        }

        return moof;
    }

    private static byte[] BuildTrackFragment(
        uint trackId,
        IReadOnlyList<PreparedSample> samples,
        int dataOffset)
    {
        if (dataOffset < 0 || dataOffset > int.MaxValue)
        {
            throw new InvalidDataException("The trun data offset is outside the signed profile range.");
        }

        var tfhdPayload = UInt32Bytes(trackId);
        var tfhd = FullBox(Tfhd, 0, DefaultBaseIsMoof, tfhdPayload);
        var tfdtPayload = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(
            tfdtPayload,
            samples[0].DecodeTime);
        var tfdt = FullBox(Tfdt, 1, 0, tfdtPayload);

        var trunPayload = new byte[checked(8 + samples.Count * TrackRunSampleLength)];
        BinaryPrimitives.WriteUInt32BigEndian(trunPayload.AsSpan(0, 4),
            checked((uint)samples.Count));
        BinaryPrimitives.WriteInt32BigEndian(trunPayload.AsSpan(4, 4), dataOffset);
        var cursor = 8;
        foreach (var sample in samples)
        {
            BinaryPrimitives.WriteUInt32BigEndian(
                trunPayload.AsSpan(cursor, 4),
                sample.Duration);
            BinaryPrimitives.WriteUInt32BigEndian(
                trunPayload.AsSpan(cursor + 4, 4),
                checked((uint)sample.Payload.Length));
            BinaryPrimitives.WriteUInt32BigEndian(
                trunPayload.AsSpan(cursor + 8, 4),
                ToSampleFlags(sample.RandomAccessKind));
            BinaryPrimitives.WriteInt32BigEndian(
                trunPayload.AsSpan(cursor + 12, 4),
                sample.CompositionTimeOffset);
            cursor += TrackRunSampleLength;
        }

        var trun = FullBox(Trun, 1, TrackRunFlags, trunPayload);
        return Box(Traf, tfhd, tfdt, trun);
    }

    private static int CalculateMoofLength(int videoCount, int audioCount)
    {
        long length = 8 + 16;
        if (videoCount != 0)
        {
            length = checked(length + CalculateTrafLength(videoCount));
        }

        if (audioCount != 0)
        {
            length = checked(length + CalculateTrafLength(audioCount));
        }

        if (length > int.MaxValue || length > uint.MaxValue)
        {
            throw new OverflowException("The movie fragment box is too large.");
        }

        return checked((int)length);
    }

    private static int CalculateTrafLength(int sampleCount)
    {
        var trunLength = checked(TrackRunFixedLength +
            sampleCount * TrackRunSampleLength);
        return checked(8 + 16 + 20 + trunLength);
    }

    private static uint ToSampleFlags(Fmp4MuxRandomAccessKind randomAccessKind) =>
        randomAccessKind switch
        {
            Fmp4MuxRandomAccessKind.IndependentlyDecodable => VideoSyncSampleFlags,
            Fmp4MuxRandomAccessKind.NotIndependentlyDecodable => VideoDependentSampleFlags,
            _ => 0,
        };

    private static int SumPayloadLengths(IReadOnlyList<PreparedSample> samples)
    {
        var length = 0;
        foreach (var sample in samples)
        {
            length = checked(length + sample.Payload.Length);
        }

        return length;
    }

    private static void CopyPayloads(
        IReadOnlyList<PreparedSample> samples,
        byte[] destination,
        ref int cursor)
    {
        foreach (var sample in samples)
        {
            sample.Payload.Span.CopyTo(destination.AsSpan(cursor));
            cursor = checked(cursor + sample.Payload.Length);
        }
    }

    private static byte[] BuildDescriptor(byte tag, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > 0x0fff_ffff)
        {
            throw new OverflowException("An MPEG-4 descriptor is too large.");
        }

        Span<byte> encodedLength = stackalloc byte[4];
        var length = payload.Length;
        var lengthBytes = 1;
        encodedLength[3] = (byte)(length & 0x7f);
        length >>= 7;
        while (length != 0)
        {
            encodedLength[3 - lengthBytes] = (byte)((length & 0x7f) | 0x80);
            length >>= 7;
            lengthBytes++;
        }

        var descriptor = new byte[checked(1 + lengthBytes + payload.Length)];
        descriptor[0] = tag;
        encodedLength[(4 - lengthBytes)..].CopyTo(descriptor.AsSpan(1));
        payload.CopyTo(descriptor.AsSpan(1 + lengthBytes));
        return descriptor;
    }

    private static byte[] Box(uint type, params byte[][] payloads)
    {
        var payloadLength = 0;
        foreach (var payload in payloads)
        {
            payloadLength = checked(payloadLength + payload.Length);
        }

        var boxLength = checked(payloadLength + 8);
        var box = new byte[boxLength];
        BinaryPrimitives.WriteUInt32BigEndian(box, checked((uint)boxLength));
        WriteFourCc(box, 4, type);
        var offset = 8;
        foreach (var payload in payloads)
        {
            payload.CopyTo(box, offset);
            offset = checked(offset + payload.Length);
        }

        return box;
    }

    private static byte[] FullBox(
        uint type,
        byte version,
        uint flags,
        params byte[][] payloads)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(flags, 0x00ff_ffffU);

        var fullBoxHeader = new byte[4];
        fullBoxHeader[0] = version;
        fullBoxHeader[1] = (byte)(flags >> 16);
        fullBoxHeader[2] = (byte)(flags >> 8);
        fullBoxHeader[3] = (byte)flags;
        var allPayloads = new byte[payloads.Length + 1][];
        allPayloads[0] = fullBoxHeader;
        payloads.CopyTo(allPayloads, 1);
        return Box(type, allPayloads);
    }

    private static byte[] Concat(params byte[][] arrays)
    {
        var totalLength = 0;
        foreach (var array in arrays)
        {
            totalLength = checked(totalLength + array.Length);
        }

        var result = new byte[totalLength];
        var offset = 0;
        foreach (var array in arrays)
        {
            array.CopyTo(result, offset);
            offset = checked(offset + array.Length);
        }

        return result;
    }

    private static byte[] UInt32Bytes(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static uint FourCc(string value)
    {
        if (value.Length != 4)
        {
            throw new ArgumentException("A FourCC must contain exactly four characters.", nameof(value));
        }

        return ((uint)value[0] << 24) |
            ((uint)value[1] << 16) |
            ((uint)value[2] << 8) |
            value[3];
    }

    private static void WriteFourCc(Span<byte> destination, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(offset, 4), value);
    }

    private static void WriteIdentityMatrix(Span<byte> matrix)
    {
        BinaryPrimitives.WriteUInt32BigEndian(matrix[..4], 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(matrix.Slice(16, 4), 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(matrix.Slice(32, 4), 0x40000000);
    }
}
