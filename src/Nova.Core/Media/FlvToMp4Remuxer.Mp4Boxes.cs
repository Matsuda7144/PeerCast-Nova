using System.Buffers.Binary;

namespace PeerCast.Nova.Core.Media;

public static partial class FlvToMp4Remuxer
{
    private static byte[] BuildFtypBox(VideoTrackSpec? videoSpec)
    {
        var codecBrand = videoSpec?.Codec switch
        {
            VideoTrackCodec.Hevc => "hvc1",
            VideoTrackCodec.Av1 => "av01",
            VideoTrackCodec.Vp9 => "vp09",
            VideoTrackCodec.Vvc => "vvc1",
            _ => "avc1",
        };

        var payload = new byte[24];
        WriteFourCc(payload, 0, "isom");
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4, 4), 512);
        WriteFourCc(payload, 8, "isom");
        WriteFourCc(payload, 12, "iso2");
        WriteFourCc(payload, 16, codecBrand);
        WriteFourCc(payload, 20, "mp41");
        return Box("ftyp", payload);
    }

    private static byte[] BuildMoovBox(
        ScanOutcome scan,
        PreparedTrack? videoTrack,
        PreparedTrack? audioTrack,
        ulong mdatDataStartOffset,
        bool useCo64)
    {
        var movieDurationMs = Math.Max(
            videoTrack is null ? 0UL : videoTrack.StartOffsetMs + videoTrack.MediaDurationMs,
            audioTrack is null ? 0UL : audioTrack.StartOffsetMs + audioTrack.MediaDurationMs);
        uint nextTrackId = 1;
        uint? videoTrackId = videoTrack is not null ? nextTrackId++ : null;
        uint? audioTrackId = audioTrack is not null ? nextTrackId++ : null;

        var mvhd = BuildMvhdBox(movieDurationMs, nextTrackId);
        var children = new List<byte[]>(3) { mvhd };

        if (videoTrack is not null && videoTrackId is not null)
        {
            children.Add(BuildVideoTrackBox(
                videoTrackId.Value,
                scan.VideoSpec!,
                videoTrack,
                mdatDataStartOffset,
                useCo64));
        }

        if (audioTrack is not null && audioTrackId is not null)
        {
            children.Add(BuildAudioTrackBox(
                audioTrackId.Value,
                scan.AudioSpec!,
                audioTrack,
                mdatDataStartOffset,
                useCo64));
        }

        return Box("moov", children.ToArray());
    }

    private static byte[] BuildMvhdBox(ulong durationMs, uint nextTrackId)
    {
        if (durationMs > uint.MaxValue)
        {
            var payload = new byte[108];
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(16, 4), MediaTimescale);
            BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(20, 8), durationMs);
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(28, 4), 0x00010000);
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(32, 2), 0x0100);
            WriteIdentityMatrix(payload.AsSpan(44, 36));
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(104, 4), nextTrackId);
            return FullBox("mvhd", 1, 0, payload);
        }
        else
        {
            var payload = new byte[96];
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(8, 4), MediaTimescale);
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(12, 4), (uint)durationMs);
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(16, 4), 0x00010000);
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(20, 2), 0x0100);
            WriteIdentityMatrix(payload.AsSpan(32, 36));
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(92, 4), nextTrackId);
            return FullBox("mvhd", 0, 0, payload);
        }
    }

    private static byte[] BuildVideoTrackBox(
        uint trackId,
        VideoTrackSpec spec,
        PreparedTrack track,
        ulong mdatDataStartOffset,
        bool useCo64)
    {
        var trackDurationMs = track.StartOffsetMs + track.MediaDurationMs;
        var tkhd = BuildTkhdBox(trackId, trackDurationMs, isAudio: false, spec.Width, spec.Height);
        var edts = BuildEdtsBoxIfNeeded(track, isVideo: true);
        var mdhd = BuildMdhdBox(track.MediaDurationMs);
        var hdlr = BuildHdlrBox("vide", "VideoHandler\0"u8);

        var stsd = BuildSingleStsdBox(BuildVideoSampleEntry(spec));
        var stts = BuildSttsBox(track.Samples);
        var ctts = track.HasNonZeroCts ? BuildCttsBox(track.Samples, track.HasNegativeCts) : null;
        var stss = track.AllSync ? null : BuildStssBox(track.Samples);
        var stsc = BuildStscBox();
        var stsz = BuildStszBox(track.Samples);
        var stco = BuildChunkOffsetBox(track.MdatRelativeOffsets, mdatDataStartOffset, useCo64);

        var stblChildren = new List<byte[]>(7) { stsd, stts };
        if (ctts is not null)
        {
            stblChildren.Add(ctts);
        }

        if (stss is not null)
        {
            stblChildren.Add(stss);
        }

        stblChildren.Add(stsc);
        stblChildren.Add(stsz);
        stblChildren.Add(stco);
        var stbl = Box("stbl", stblChildren.ToArray());

        var dinf = BuildDinfBox();
        var vmhd = FullBox("vmhd", 0, 1, new byte[8]);
        var minf = Box("minf", vmhd, dinf, stbl);
        var mdia = Box("mdia", mdhd, hdlr, minf);

        return edts is not null
            ? Box("trak", tkhd, edts, mdia)
            : Box("trak", tkhd, mdia);
    }

    private static byte[] BuildAudioTrackBox(
        uint trackId,
        AudioTrackSpec spec,
        PreparedTrack track,
        ulong mdatDataStartOffset,
        bool useCo64)
    {
        var trackDurationMs = track.StartOffsetMs + track.MediaDurationMs;
        var tkhd = BuildTkhdBox(trackId, trackDurationMs, isAudio: true, width: 0, height: 0);
        var edts = BuildEdtsBoxIfNeeded(track, isVideo: false);
        var mdhd = BuildMdhdBox(track.MediaDurationMs);
        var hdlr = BuildHdlrBox("soun", "SoundHandler\0"u8);

        var stsd = BuildSingleStsdBox(BuildAudioSampleEntry(spec));
        var stts = BuildSttsBox(track.Samples);
        var stsc = BuildStscBox();
        var stsz = BuildStszBox(track.Samples);
        var stco = BuildChunkOffsetBox(track.MdatRelativeOffsets, mdatDataStartOffset, useCo64);
        var stbl = Box("stbl", stsd, stts, stsc, stsz, stco);

        var dinf = BuildDinfBox();
        var smhd = FullBox("smhd", 0, 0, new byte[4]);
        var minf = Box("minf", smhd, dinf, stbl);
        var mdia = Box("mdia", mdhd, hdlr, minf);

        return edts is not null
            ? Box("trak", tkhd, edts, mdia)
            : Box("trak", tkhd, mdia);
    }

    private static byte[] BuildTkhdBox(uint trackId, ulong durationMs, bool isAudio, int width, int height)
    {
        if (durationMs > uint.MaxValue)
        {
            var payload = new byte[92];
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(16, 4), trackId);
            BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(24, 8), durationMs);
            if (isAudio)
            {
                BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(44, 2), 0x0100);
            }

            WriteIdentityMatrix(payload.AsSpan(48, 36));
            if (!isAudio)
            {
                BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(84, 4), (uint)width << 16);
                BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(88, 4), (uint)height << 16);
            }

            return FullBox("tkhd", 1, 3, payload);
        }
        else
        {
            var payload = new byte[80];
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(8, 4), trackId);
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(16, 4), (uint)durationMs);
            if (isAudio)
            {
                BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(32, 2), 0x0100);
            }

            WriteIdentityMatrix(payload.AsSpan(36, 36));
            if (!isAudio)
            {
                BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(72, 4), (uint)width << 16);
                BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(76, 4), (uint)height << 16);
            }

            return FullBox("tkhd", 0, 3, payload);
        }
    }

    private static byte[]? BuildEdtsBoxIfNeeded(PreparedTrack track, bool isVideo)
    {
        var firstMediaTimeMs = isVideo && track.Samples[0].CtsMs > 0
            ? (long)track.Samples[0].CtsMs
            : 0L;
        if (track.StartOffsetMs == 0 && firstMediaTimeMs == 0)
        {
            return null;
        }

        var entries = new List<EditEntry>(2);
        if (track.StartOffsetMs > 0)
        {
            entries.Add(new EditEntry(track.StartOffsetMs, -1, 1, 0));
        }

        entries.Add(new EditEntry(track.MediaDurationMs, firstMediaTimeMs, 1, 0));
        var useVersion1 = entries.Any(static e => e.SegmentDuration > uint.MaxValue || e.MediaTime > int.MaxValue);

        var entryLength = useVersion1 ? 20 : 12;
        var elstPayload = new byte[4 + entries.Count * entryLength];
        BinaryPrimitives.WriteUInt32BigEndian(elstPayload.AsSpan(0, 4), (uint)entries.Count);
        var offset = 4;
        foreach (var entry in entries)
        {
            if (useVersion1)
            {
                BinaryPrimitives.WriteUInt64BigEndian(elstPayload.AsSpan(offset, 8), entry.SegmentDuration);
                BinaryPrimitives.WriteInt64BigEndian(elstPayload.AsSpan(offset + 8, 8), entry.MediaTime);
                BinaryPrimitives.WriteInt16BigEndian(elstPayload.AsSpan(offset + 16, 2), entry.MediaRateInteger);
                BinaryPrimitives.WriteInt16BigEndian(elstPayload.AsSpan(offset + 18, 2), entry.MediaRateFraction);
            }
            else
            {
                BinaryPrimitives.WriteUInt32BigEndian(elstPayload.AsSpan(offset, 4), (uint)entry.SegmentDuration);
                BinaryPrimitives.WriteInt32BigEndian(elstPayload.AsSpan(offset + 4, 4), (int)entry.MediaTime);
                BinaryPrimitives.WriteInt16BigEndian(elstPayload.AsSpan(offset + 8, 2), entry.MediaRateInteger);
                BinaryPrimitives.WriteInt16BigEndian(elstPayload.AsSpan(offset + 10, 2), entry.MediaRateFraction);
            }

            offset += entryLength;
        }

        var elst = FullBox("elst", useVersion1 ? (byte)1 : (byte)0, 0, elstPayload);
        return Box("edts", elst);
    }

    private static byte[] BuildMdhdBox(ulong durationMs)
    {
        if (durationMs > uint.MaxValue)
        {
            var payload = new byte[32];
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(16, 4), MediaTimescale);
            BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(20, 8), durationMs);
            payload[28] = 0x55;
            payload[29] = 0xC4;
            return FullBox("mdhd", 1, 0, payload);
        }
        else
        {
            var payload = new byte[20];
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(8, 4), MediaTimescale);
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(12, 4), (uint)durationMs);
            payload[16] = 0x55;
            payload[17] = 0xC4;
            return FullBox("mdhd", 0, 0, payload);
        }
    }

    private static byte[] BuildHdlrBox(string handlerType, ReadOnlySpan<byte> nameUtf8)
    {
        var payload = new byte[20 + nameUtf8.Length];
        WriteFourCc(payload, 4, handlerType);
        nameUtf8.CopyTo(payload.AsSpan(20));
        return FullBox("hdlr", 0, 0, payload);
    }

    private static byte[] BuildDinfBox()
    {
        var url = FullBox("url ", 0, 1);
        var dref = FullBox("dref", 0, 0, UInt32Bytes(1), url);
        return Box("dinf", dref);
    }

    private static byte[] BuildSingleStsdBox(byte[] sampleEntry)
    {
        return FullBox("stsd", 0, 0, UInt32Bytes(1), sampleEntry);
    }

    private static byte[] BuildVideoSampleEntry(VideoTrackSpec spec)
    {
        var visual = BuildVisualSampleEntryHeader(spec.Width, spec.Height);
        return spec.Codec switch
        {
            VideoTrackCodec.Avc => Box("avc1", visual, Box("avcC", spec.ConfigBytes)),
            VideoTrackCodec.Hevc => Box("hvc1", visual, Box("hvcC", spec.ConfigBytes)),
            VideoTrackCodec.Av1 => Box("av01", visual, Box("av1C", spec.ConfigBytes)),
            VideoTrackCodec.Vp9 => Box("vp09", visual, FullBox("vpcC", 1, 0, spec.ConfigBytes)),
            VideoTrackCodec.Vvc => Box("vvc1", visual, Box("vvcC", spec.ConfigBytes)),
            _ => throw new NotSupportedException($"未対応の映像コーデックです: {spec.Codec}"),
        };
    }

    private static byte[] BuildVisualSampleEntryHeader(int width, int height)
    {
        var visual = new byte[78];
        BinaryPrimitives.WriteUInt16BigEndian(visual.AsSpan(6, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(visual.AsSpan(24, 2), (ushort)Math.Clamp(width, 1, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16BigEndian(visual.AsSpan(26, 2), (ushort)Math.Clamp(height, 1, ushort.MaxValue));
        BinaryPrimitives.WriteUInt32BigEndian(visual.AsSpan(28, 4), 0x00480000);
        BinaryPrimitives.WriteUInt32BigEndian(visual.AsSpan(32, 4), 0x00480000);
        BinaryPrimitives.WriteUInt16BigEndian(visual.AsSpan(40, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(visual.AsSpan(74, 2), 0x0018);
        BinaryPrimitives.WriteUInt16BigEndian(visual.AsSpan(76, 2), 0xFFFF);
        return visual;
    }

    private static byte[] BuildAudioSampleEntry(AudioTrackSpec spec) => spec.Codec switch
    {
        AudioTrackCodec.Aac or AudioTrackCodec.Mp3 => BuildMp4aSampleEntry(spec),
        AudioTrackCodec.Opus => BuildOpusSampleEntry(spec),
        AudioTrackCodec.Flac => BuildFlacSampleEntry(spec),
        _ => throw new NotSupportedException($"未対応の音声コーデックです: {spec.Codec}"),
    };

    private static byte[] BuildMp4aSampleEntry(AudioTrackSpec spec)
    {
        var audio = BuildAudioSampleEntryHeader(
            channelCount: Math.Clamp(spec.ChannelCount, 1, 8),
            sampleSizeBits: 16,
            sampleRate: Math.Clamp(spec.SampleRate, 1, ushort.MaxValue));
        return Box("mp4a", audio, BuildEsdsBox(spec));
    }

    private static byte[] BuildOpusSampleEntry(AudioTrackSpec spec)
    {
        var audio = BuildAudioSampleEntryHeader(
            channelCount: Math.Clamp(spec.ChannelCount, 1, 255),
            sampleSizeBits: 16,
            sampleRate: 48_000);
        return Box("Opus", audio, Box("dOps", spec.ConfigBytes));
    }

    private static byte[] BuildFlacSampleEntry(AudioTrackSpec spec)
    {
        var audio = BuildAudioSampleEntryHeader(
            channelCount: Math.Clamp(spec.ChannelCount, 1, 8),
            sampleSizeBits: Math.Clamp(spec.SampleSizeBits, 8, 32),
            sampleRate: Math.Clamp(spec.SampleRate, 1, ushort.MaxValue));
        return Box("fLaC", audio, FullBox("dfLa", 0, 0, spec.ConfigBytes));
    }

    private static byte[] BuildAudioSampleEntryHeader(int channelCount, int sampleSizeBits, int sampleRate)
    {
        var audio = new byte[28];
        BinaryPrimitives.WriteUInt16BigEndian(audio.AsSpan(6, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(audio.AsSpan(16, 2), (ushort)channelCount);
        BinaryPrimitives.WriteUInt16BigEndian(audio.AsSpan(18, 2), (ushort)sampleSizeBits);
        BinaryPrimitives.WriteUInt32BigEndian(audio.AsSpan(24, 4), (uint)sampleRate << 16);
        return audio;
    }

    private static byte[] BuildEsdsBox(AudioTrackSpec spec)
    {
        byte[] decoderConfigPayload;
        if (spec.Codec == AudioTrackCodec.Aac)
        {
            var decoderSpecific = BuildDescriptor(0x05, spec.ConfigBytes);
            decoderConfigPayload = new byte[13 + decoderSpecific.Length];
            decoderConfigPayload[0] = 0x40;
            decoderConfigPayload[1] = 0x15;
            decoderSpecific.CopyTo(decoderConfigPayload.AsSpan(13));
        }
        else
        {
            decoderConfigPayload = new byte[13];
            decoderConfigPayload[0] = spec.Mp3ObjectTypeIndication;
            decoderConfigPayload[1] = 0x15;
        }

        var decoderConfig = BuildDescriptor(0x04, decoderConfigPayload);
        var slConfig = BuildDescriptor(0x06, [0x02]);
        var elementaryPayload = new byte[3 + decoderConfig.Length + slConfig.Length];
        decoderConfig.CopyTo(elementaryPayload.AsSpan(3));
        slConfig.CopyTo(elementaryPayload.AsSpan(3 + decoderConfig.Length));
        var elementary = BuildDescriptor(0x03, elementaryPayload);
        return FullBox("esds", 0, 0, elementary);
    }

    private static byte[] BuildSttsBox(PreparedSample[] samples)
    {
        var runs = new List<(uint Count, uint Duration)>(Math.Min(samples.Length, 256));
        var currentDuration = samples[0].DurationMs;
        uint currentCount = 1;

        for (var i = 1; i < samples.Length; i++)
        {
            if (samples[i].DurationMs == currentDuration)
            {
                currentCount++;
            }
            else
            {
                runs.Add((currentCount, currentDuration));
                currentDuration = samples[i].DurationMs;
                currentCount = 1;
            }
        }

        runs.Add((currentCount, currentDuration));

        var payload = new byte[4 + runs.Count * 8];
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(0, 4), (uint)runs.Count);
        var offset = 4;
        foreach (var (count, duration) in runs)
        {
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(offset, 4), count);
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(offset + 4, 4), duration);
            offset += 8;
        }

        return FullBox("stts", 0, 0, payload);
    }

    private static byte[] BuildCttsBox(PreparedSample[] samples, bool hasNegativeCts)
    {
        var runs = new List<(uint Count, int Cts)>(Math.Min(samples.Length, 256));
        var currentCts = samples[0].CtsMs;
        uint currentCount = 1;

        for (var i = 1; i < samples.Length; i++)
        {
            if (samples[i].CtsMs == currentCts)
            {
                currentCount++;
            }
            else
            {
                runs.Add((currentCount, currentCts));
                currentCts = samples[i].CtsMs;
                currentCount = 1;
            }
        }

        runs.Add((currentCount, currentCts));

        var payload = new byte[4 + runs.Count * 8];
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(0, 4), (uint)runs.Count);
        var offset = 4;
        foreach (var (count, cts) in runs)
        {
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(offset, 4), count);
            BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(offset + 4, 4), cts);
            offset += 8;
        }

        return FullBox("ctts", hasNegativeCts ? (byte)1 : (byte)0, 0, payload);
    }

    private static byte[] BuildStssBox(PreparedSample[] samples)
    {
        var syncIndices = new List<uint>();
        for (var i = 0; i < samples.Length; i++)
        {
            if (samples[i].IsSync)
            {
                syncIndices.Add((uint)(i + 1));
            }
        }

        var payload = new byte[4 + syncIndices.Count * 4];
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(0, 4), (uint)syncIndices.Count);
        var offset = 4;
        foreach (var index in syncIndices)
        {
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(offset, 4), index);
            offset += 4;
        }

        return FullBox("stss", 0, 0, payload);
    }

    private static byte[] BuildStscBox()
    {
        var payload = new byte[16];
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(0, 4), 1);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4, 4), 1);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(8, 4), 1);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(12, 4), 1);
        return FullBox("stsc", 0, 0, payload);
    }

    private static byte[] BuildStszBox(PreparedSample[] samples)
    {
        var payload = new byte[8 + samples.Length * 4];
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4, 4), (uint)samples.Length);
        var offset = 8;
        foreach (var sample in samples)
        {
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(offset, 4), (uint)sample.PayloadSize);
            offset += 4;
        }

        return FullBox("stsz", 0, 0, payload);
    }

    private static byte[] BuildChunkOffsetBox(
        ulong[] mdatRelativeOffsets,
        ulong mdatDataStartOffset,
        bool useCo64)
    {
        if (useCo64)
        {
            var payload = new byte[4 + mdatRelativeOffsets.Length * 8];
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(0, 4), (uint)mdatRelativeOffsets.Length);
            var offset = 4;
            foreach (var relative in mdatRelativeOffsets)
            {
                BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(offset, 8), mdatDataStartOffset + relative);
                offset += 8;
            }

            return FullBox("co64", 0, 0, payload);
        }
        else
        {
            var payload = new byte[4 + mdatRelativeOffsets.Length * 4];
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(0, 4), (uint)mdatRelativeOffsets.Length);
            var offset = 4;
            foreach (var relative in mdatRelativeOffsets)
            {
                BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(offset, 4), (uint)(mdatDataStartOffset + relative));
                offset += 4;
            }

            return FullBox("stco", 0, 0, payload);
        }
    }

    private static byte[] BuildDescriptor(byte tag, ReadOnlySpan<byte> payload)
    {
        Span<byte> encodedLength = stackalloc byte[4];
        var length = payload.Length;
        var lengthBytes = 1;
        encodedLength[3] = (byte)(length & 0x7F);
        length >>= 7;
        while (length != 0)
        {
            encodedLength[3 - lengthBytes] = (byte)((length & 0x7F) | 0x80);
            length >>= 7;
            lengthBytes++;
        }

        var descriptor = new byte[1 + lengthBytes + payload.Length];
        descriptor[0] = tag;
        encodedLength[(4 - lengthBytes)..].CopyTo(descriptor.AsSpan(1));
        payload.CopyTo(descriptor.AsSpan(1 + lengthBytes));
        return descriptor;
    }

    private static byte[] Box(string type, params byte[][] payloads)
    {
        var payloadLength = 0;
        foreach (var payload in payloads)
        {
            payloadLength = checked(payloadLength + payload.Length);
        }

        var boxLength = checked(payloadLength + 8);
        var box = new byte[boxLength];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)boxLength);
        WriteFourCc(box, 4, type);
        var offset = 8;
        foreach (var payload in payloads)
        {
            payload.CopyTo(box, offset);
            offset += payload.Length;
        }

        return box;
    }

    private static byte[] FullBox(string type, byte version, uint flags, params byte[][] payloads)
    {
        var header = new byte[4];
        header[0] = version;
        header[1] = (byte)(flags >> 16);
        header[2] = (byte)(flags >> 8);
        header[3] = (byte)flags;
        var allPayloads = new byte[payloads.Length + 1][];
        allPayloads[0] = header;
        payloads.CopyTo(allPayloads, 1);
        return Box(type, allPayloads);
    }

    private static byte[] UInt32Bytes(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static void WriteFourCc(Span<byte> destination, int offset, string fourCc)
    {
        destination[offset] = (byte)fourCc[0];
        destination[offset + 1] = (byte)fourCc[1];
        destination[offset + 2] = (byte)fourCc[2];
        destination[offset + 3] = (byte)fourCc[3];
    }

    private static void WriteIdentityMatrix(Span<byte> matrix)
    {
        BinaryPrimitives.WriteUInt32BigEndian(matrix[..4], 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(matrix.Slice(16, 4), 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(matrix.Slice(32, 4), 0x40000000);
    }
}
