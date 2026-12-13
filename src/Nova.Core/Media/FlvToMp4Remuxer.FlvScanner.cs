using System.Buffers.Binary;
using System.Globalization;

namespace PeerCast.Nova.Core.Media;

public static partial class FlvToMp4Remuxer
{
    private static async Task<ScanOutcome> ScanFlvAsync(
        Stream source,
        IProgress<FlvToMp4RemuxProgress>? progress,
        CancellationToken cancellationToken)
    {
        var totalBytes = source.Length;
        if (totalBytes < FlvFixedHeaderLength + PreviousTagSizeLength)
        {
            return ScanOutcome.Fail(new(FlvToMp4RemuxStatus.InvalidFlv, ErrorMessage: "FLV ヘッダが不足しています。"));
        }

        source.Seek(0, SeekOrigin.Begin);
        var fixedHeader = new byte[FlvFixedHeaderLength];
        if (!await ReadExactlyAsync(source, fixedHeader, cancellationToken).ConfigureAwait(false))
        {
            return ScanOutcome.Fail(new(FlvToMp4RemuxStatus.InvalidFlv, ErrorMessage: "FLV ヘッダを読み取れませんでした。"));
        }

        if (fixedHeader[0] != (byte)'F' ||
            fixedHeader[1] != (byte)'L' ||
            fixedHeader[2] != (byte)'V' ||
            fixedHeader[3] != 1)
        {
            return ScanOutcome.Fail(new(FlvToMp4RemuxStatus.InvalidFlv, ErrorMessage: "有効な FLV ファイルではありません。"));
        }

        var dataOffset = BinaryPrimitives.ReadUInt32BigEndian(fixedHeader.AsSpan(5, 4));
        if (dataOffset < FlvFixedHeaderLength || dataOffset > MaximumFlvHeaderOffset)
        {
            return ScanOutcome.Fail(new(FlvToMp4RemuxStatus.InvalidFlv, ErrorMessage: "FLV ヘッダ長が不正です。"));
        }

        var firstTagOffset = (long)dataOffset + PreviousTagSizeLength;
        if (firstTagOffset > totalBytes)
        {
            return ScanOutcome.Fail(new(FlvToMp4RemuxStatus.InvalidFlv, ErrorMessage: "FLV ヘッダがファイル終端を超えています。"));
        }

        source.Seek(firstTagOffset, SeekOrigin.Begin);

        VideoTrackCodec? selectedVideoCodec = null;
        byte? selectedVideoTrackId = null;
        byte[]? videoConfig = null;
        string? unsupportedVideoCodecName = null;

        AudioTrackCodec? selectedAudioCodec = null;
        byte? selectedAudioTrackId = null;
        byte[]? audioConfig = null;
        var audioSampleRate = 0;
        var audioChannels = 0;
        var audioSampleSizeBits = 16;
        var mp3ObjectTypeIsMpeg2 = false;
        string? unsupportedAudioCodecName = null;

        int? metadataWidth = null;
        int? metadataHeight = null;

        var videoSamples = new List<RawSample>();
        var audioSamples = new List<RawSample>();
        var classicMp3Samples = new List<RawSample>();
        var classicMp3SampleRate = 0;
        var classicMp3Channels = 0;
        var classicMp3ObjectTypeIsMpeg2 = false;

        var tagHeader = new byte[TagHeaderLength];
        var smallBuffer = new byte[8];
        var headerProbeBuffer = new byte[EnhancedHeaderProbeBytes];
        var lastReportedBytes = 0L;

        while (source.Position < totalBytes)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var remaining = totalBytes - source.Position;
            if (remaining < TagHeaderLength)
            {
                break;
            }

            if (!await ReadExactlyAsync(source, tagHeader, cancellationToken).ConfigureAwait(false))
            {
                break;
            }

            var tagType = tagHeader[0];
            var dataSize = (int)ReadUInt24(tagHeader.AsSpan(1, 3));
            var rawDtsMs = ((uint)tagHeader[7] << 24) |
                           ((uint)tagHeader[4] << 16) |
                           ((uint)tagHeader[5] << 8) |
                           tagHeader[6];
            var bodyOffset = source.Position;
            var nextTagOffset = bodyOffset + dataSize + PreviousTagSizeLength;

            if (nextTagOffset > totalBytes)
            {
                // 録画中断等で末尾タグが途切れている場合は、直前までの完全なサンプルを採用する。
                break;
            }

            if (tagType == ScriptTagType)
            {
                if (dataSize is > 0 and <= MaximumScriptDataBytes &&
                    (metadataWidth is null || metadataHeight is null))
                {
                    var scriptBytes = new byte[dataSize];
                    if (await ReadExactlyAsync(source, scriptBytes, cancellationToken).ConfigureAwait(false))
                    {
                        TryExtractOnMetaDataDimensions(scriptBytes, ref metadataWidth, ref metadataHeight);
                    }
                }
            }
            else if (tagType == VideoTagType && dataSize >= 1)
            {
                if (!await ReadExactlyAsync(source, smallBuffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false))
                {
                    break;
                }

                var firstByte = smallBuffer[0];
                if ((firstByte & 0x80) != 0)
                {
                    var probeLength = Math.Min(dataSize, EnhancedHeaderProbeBytes);
                    headerProbeBuffer[0] = firstByte;
                    if (probeLength > 1 &&
                        !await ReadExactlyAsync(source, headerProbeBuffer.AsMemory(1, probeLength - 1), cancellationToken).ConfigureAwait(false))
                    {
                        break;
                    }

                    if (!EnhancedFlvHeaderParser.TryParseExVideoHeader(headerProbeBuffer.AsSpan(0, probeLength), out var exVideo))
                    {
                        unsupportedVideoCodecName ??= "Enhanced FLV マルチトラックまたは不正ヘッダ";
                    }
                    else if (exVideo.IsCommand || exVideo.IsMetadata || exVideo.IsSequenceEnd)
                    {
                        // 制御・メタデータ・終了タグはサンプルとしてスキップする。
                    }
                    else if (exVideo.IsMultitrack && exVideo.MultitrackType is not EnhancedMultitrackType.OneTrack)
                    {
                        unsupportedVideoCodecName ??= "Enhanced FLV マルチトラック";
                    }
                    else if (MapVideoFourCc(exVideo.FourCc) is not { } mappedCodec)
                    {
                        unsupportedVideoCodecName ??= $"Enhanced FLV ({FormatFourCc(exVideo.FourCc)})";
                    }
                    else if (exVideo.IsSequenceHeader)
                    {
                        if (exVideo.PacketType != EnhancedVideoPacketType.SequenceStart)
                        {
                            unsupportedVideoCodecName ??= "Enhanced FLV (MPEG-2 TS SequenceStart)";
                        }
                        else if ((selectedVideoCodec is null || (selectedVideoCodec == mappedCodec && videoConfig is null)) &&
                                 (selectedVideoTrackId is null || selectedVideoTrackId == exVideo.TrackId))
                        {
                            var configLength = dataSize - exVideo.PayloadOffset;
                            if (configLength is > 0 and <= MaximumCodecConfigBytes)
                            {
                                var candidate = await ReadPayloadSliceAsync(
                                    source,
                                    headerProbeBuffer,
                                    probeLength,
                                    bodyOffset,
                                    exVideo.PayloadOffset,
                                    configLength,
                                    cancellationToken).ConfigureAwait(false);
                                if (candidate is null)
                                {
                                    break;
                                }

                                if (TryNormalizeVideoConfig(mappedCodec, candidate, out var normalizedConfig))
                                {
                                    selectedVideoCodec = mappedCodec;
                                    selectedVideoTrackId = exVideo.TrackId;
                                    videoConfig = normalizedConfig;
                                }
                            }
                        }
                    }
                    else if (exVideo.IsMediaFrame &&
                             videoConfig is not null &&
                             selectedVideoCodec == mappedCodec &&
                             selectedVideoTrackId == exVideo.TrackId)
                    {
                        var hasCts = exVideo.PacketType == EnhancedVideoPacketType.CodedFrames &&
                                     EnhancedFlvHeaderParser.VideoFourCcUsesCompositionTimeOffset(exVideo.FourCc);
                        var ctsMs = 0;
                        var sampleRelOffset = exVideo.PayloadOffset;
                        var validFrame = true;

                        if (hasCts)
                        {
                            if (dataSize - sampleRelOffset < 3)
                            {
                                validFrame = false;
                            }
                            else if (sampleRelOffset + 3 <= probeLength)
                            {
                                ctsMs = ReadSignedInt24(headerProbeBuffer.AsSpan(sampleRelOffset, 3));
                                sampleRelOffset += 3;
                            }
                            else
                            {
                                source.Seek(bodyOffset + sampleRelOffset, SeekOrigin.Begin);
                                if (!await ReadExactlyAsync(source, smallBuffer.AsMemory(0, 3), cancellationToken).ConfigureAwait(false))
                                {
                                    break;
                                }

                                ctsMs = ReadSignedInt24(smallBuffer.AsSpan(0, 3));
                                sampleRelOffset += 3;
                            }
                        }

                        var payloadSize = dataSize - sampleRelOffset;
                        if (validFrame && payloadSize > 0)
                        {
                            videoSamples.Add(new RawSample(
                                bodyOffset + sampleRelOffset,
                                payloadSize,
                                rawDtsMs,
                                ctsMs,
                                exVideo.IsKeyFrame));
                        }
                    }
                }
                else
                {
                    var frameType = (firstByte >> 4) & 0x0F;
                    var codecId = firstByte & 0x0F;
                    if (codecId == 7)
                    {
                        if (dataSize >= 5 &&
                            (selectedVideoCodec is null || (selectedVideoCodec == VideoTrackCodec.Avc && selectedVideoTrackId is null)))
                        {
                            if (!await ReadExactlyAsync(source, smallBuffer.AsMemory(0, 4), cancellationToken).ConfigureAwait(false))
                            {
                                break;
                            }

                            var avcPacketType = smallBuffer[0];
                            var ctsMs = ReadSignedInt24(smallBuffer.AsSpan(1, 3));
                            var payloadSize = dataSize - 5;

                            if (avcPacketType == 0)
                            {
                                if (videoConfig is null && payloadSize is >= 7 and <= MaximumCodecConfigBytes)
                                {
                                    var candidate = new byte[payloadSize];
                                    if (!await ReadExactlyAsync(source, candidate, cancellationToken).ConfigureAwait(false))
                                    {
                                        break;
                                    }

                                    if (candidate[0] == 1)
                                    {
                                        selectedVideoCodec = VideoTrackCodec.Avc;
                                        selectedVideoTrackId = null;
                                        videoConfig = candidate;
                                    }
                                }
                            }
                            else if (avcPacketType == 1 && videoConfig is not null && payloadSize > 0)
                            {
                                videoSamples.Add(new RawSample(
                                    bodyOffset + 5,
                                    payloadSize,
                                    rawDtsMs,
                                    ctsMs,
                                    frameType == 1));
                            }
                        }
                    }
                    else if (frameType != 5)
                    {
                        unsupportedVideoCodecName ??= DescribeFlvVideoCodec(codecId);
                    }
                }
            }
            else if (tagType == AudioTagType && dataSize >= 1)
            {
                if (!await ReadExactlyAsync(source, smallBuffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false))
                {
                    break;
                }

                var firstByte = smallBuffer[0];
                var soundFormat = (firstByte >> 4) & 0x0F;
                if (soundFormat == 9)
                {
                    var probeLength = Math.Min(dataSize, EnhancedHeaderProbeBytes);
                    headerProbeBuffer[0] = firstByte;
                    if (probeLength > 1 &&
                        !await ReadExactlyAsync(source, headerProbeBuffer.AsMemory(1, probeLength - 1), cancellationToken).ConfigureAwait(false))
                    {
                        break;
                    }

                    if (!EnhancedFlvHeaderParser.TryParseExAudioHeader(headerProbeBuffer.AsSpan(0, probeLength), out var exAudio))
                    {
                        unsupportedAudioCodecName ??= "Enhanced FLV マルチトラックまたは不正ヘッダ";
                    }
                    else if (exAudio.IsMultichannelConfig || exAudio.IsSequenceEnd)
                    {
                        // マルチチャンネル設定・終了タグはサンプルとしてスキップする。
                    }
                    else if (exAudio.IsMultitrack && exAudio.MultitrackType is not EnhancedMultitrackType.OneTrack)
                    {
                        unsupportedAudioCodecName ??= "Enhanced FLV マルチトラック";
                    }
                    else if (MapAudioFourCc(exAudio.FourCc) is not { } mappedCodec)
                    {
                        unsupportedAudioCodecName ??= $"Enhanced FLV ({FormatFourCc(exAudio.FourCc)})";
                    }
                    else if (exAudio.IsSequenceHeader)
                    {
                        if ((selectedAudioCodec is null || (selectedAudioCodec == mappedCodec && audioConfig is null)) &&
                            (selectedAudioTrackId is null || selectedAudioTrackId == exAudio.TrackId))
                        {
                            var configLength = dataSize - exAudio.PayloadOffset;
                            if (configLength is > 0 and <= MaximumCodecConfigBytes)
                            {
                                var candidate = await ReadPayloadSliceAsync(
                                    source,
                                    headerProbeBuffer,
                                    probeLength,
                                    bodyOffset,
                                    exAudio.PayloadOffset,
                                    configLength,
                                    cancellationToken).ConfigureAwait(false);
                                if (candidate is null)
                                {
                                    break;
                                }

                                if (TryNormalizeAudioConfig(
                                    mappedCodec,
                                    candidate,
                                    out var normalizedConfig,
                                    out var parsedRate,
                                    out var parsedChannels,
                                    out var parsedBits))
                                {
                                    selectedAudioCodec = mappedCodec;
                                    selectedAudioTrackId = exAudio.TrackId;
                                    audioConfig = normalizedConfig;
                                    audioSampleRate = parsedRate;
                                    audioChannels = parsedChannels;
                                    audioSampleSizeBits = parsedBits;
                                }
                            }
                        }
                    }
                    else if (exAudio.IsMediaFrame)
                    {
                        var payloadSize = dataSize - exAudio.PayloadOffset;
                        if (payloadSize > 0)
                        {
                            if (mappedCodec == AudioTrackCodec.Mp3 &&
                                selectedAudioCodec is null &&
                                selectedAudioTrackId is null)
                            {
                                selectedAudioCodec = AudioTrackCodec.Mp3;
                                selectedAudioTrackId = exAudio.TrackId;
                                audioConfig = [];
                                audioSampleSizeBits = 16;
                            }

                            if (selectedAudioCodec == mappedCodec && selectedAudioTrackId == exAudio.TrackId)
                            {
                                if (mappedCodec == AudioTrackCodec.Mp3 && audioSampleRate == 0)
                                {
                                    if (payloadSize >= 4)
                                    {
                                        var mp3Head = await ReadPayloadSliceAsync(
                                            source,
                                            headerProbeBuffer,
                                            probeLength,
                                            bodyOffset,
                                            exAudio.PayloadOffset,
                                            4,
                                            cancellationToken).ConfigureAwait(false);
                                        if (mp3Head is not null)
                                        {
                                            TryParseMp3Header(mp3Head, firstByte, out audioSampleRate, out audioChannels, out mp3ObjectTypeIsMpeg2);
                                        }
                                    }

                                    if (audioSampleRate == 0)
                                    {
                                        audioSampleRate = 44_100;
                                        audioChannels = 2;
                                    }
                                }

                                var ready = mappedCodec == AudioTrackCodec.Mp3 ? audioSampleRate > 0 : audioConfig is not null;
                                if (ready)
                                {
                                    audioSamples.Add(new RawSample(
                                        bodyOffset + exAudio.PayloadOffset,
                                        payloadSize,
                                        rawDtsMs,
                                        0,
                                        true));
                                }
                            }
                        }
                    }
                }
                else if (soundFormat == 10)
                {
                    if (dataSize >= 2 &&
                        (selectedAudioCodec is null || (selectedAudioCodec == AudioTrackCodec.Aac && selectedAudioTrackId is null)))
                    {
                        if (!await ReadExactlyAsync(source, smallBuffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false))
                        {
                            break;
                        }

                        var aacPacketType = smallBuffer[0];
                        var payloadSize = dataSize - 2;
                        if (aacPacketType == 0)
                        {
                            if (audioConfig is null && payloadSize is >= 2 and <= MaximumAacConfigBytes)
                            {
                                var candidate = new byte[payloadSize];
                                if (!await ReadExactlyAsync(source, candidate, cancellationToken).ConfigureAwait(false))
                                {
                                    break;
                                }

                                if (TryParseAacConfig(candidate, out var rate, out var channels))
                                {
                                    selectedAudioCodec = AudioTrackCodec.Aac;
                                    selectedAudioTrackId = null;
                                    audioConfig = candidate;
                                    audioSampleRate = rate;
                                    audioChannels = channels;
                                    audioSampleSizeBits = 16;
                                }
                            }
                        }
                        else if (aacPacketType == 1 && audioConfig is not null && payloadSize > 0)
                        {
                            audioSamples.Add(new RawSample(
                                bodyOffset + 2,
                                payloadSize,
                                rawDtsMs,
                                0,
                                true));
                        }
                    }
                }
                else if (soundFormat == 2)
                {
                    var payloadSize = dataSize - 1;
                    if (payloadSize > 0)
                    {
                        if (classicMp3SampleRate == 0 && payloadSize >= 4)
                        {
                            if (await ReadExactlyAsync(source, smallBuffer.AsMemory(0, 4), cancellationToken).ConfigureAwait(false))
                            {
                                TryParseMp3Header(smallBuffer.AsSpan(0, 4), firstByte, out classicMp3SampleRate, out classicMp3Channels, out classicMp3ObjectTypeIsMpeg2);
                            }
                        }
                        else if (classicMp3SampleRate == 0)
                        {
                            FallbackFlvAudioFormat(firstByte, out classicMp3SampleRate, out classicMp3Channels);
                        }

                        classicMp3Samples.Add(new RawSample(
                            bodyOffset + 1,
                            payloadSize,
                            rawDtsMs,
                            0,
                            true));
                    }
                }
                else
                {
                    unsupportedAudioCodecName ??= DescribeFlvAudioCodec(soundFormat);
                }
            }

            source.Seek(nextTagOffset, SeekOrigin.Begin);

            if (progress is not null && (nextTagOffset - lastReportedBytes >= 256 * 1024 || nextTagOffset == totalBytes))
            {
                lastReportedBytes = nextTagOffset;
                progress.Report(new(
                    FlvToMp4RemuxPhase.Scanning,
                    nextTagOffset,
                    totalBytes,
                    totalBytes > 0 ? Math.Clamp((double)nextTagOffset / totalBytes, 0.0, 1.0) : 1.0));
            }
        }

        var hasVideo = videoSamples.Count > 0 && videoConfig is not null && selectedVideoCodec is not null;
        var usePrimaryAudio = audioSamples.Count > 0 && selectedAudioCodec is not null &&
            (selectedAudioCodec == AudioTrackCodec.Mp3 ? audioSampleRate > 0 : audioConfig is not null);
        var useClassicMp3 = !usePrimaryAudio && selectedAudioCodec is null &&
            classicMp3Samples.Count > 0 && classicMp3SampleRate > 0;
        var hasAudio = usePrimaryAudio || useClassicMp3;

        if (!hasVideo && !hasAudio)
        {
            if (unsupportedVideoCodecName is not null)
            {
                return ScanOutcome.Fail(new(
                    FlvToMp4RemuxStatus.UnsupportedCodec,
                    ErrorMessage: $"非対応の映像コーデック（{unsupportedVideoCodecName}）のため無劣化 MP4 変換できません。H.264/AVC・HEVC・AV1・VP9・VVC の FLV に対応しています。"));
            }

            if (unsupportedAudioCodecName is not null)
            {
                return ScanOutcome.Fail(new(
                    FlvToMp4RemuxStatus.UnsupportedCodec,
                    ErrorMessage: $"非対応の音声コーデック（{unsupportedAudioCodecName}）のため無劣化 MP4 変換できません。AAC・MP3・Opus・FLAC の FLV に対応しています。"));
            }

            return ScanOutcome.Fail(new(
                FlvToMp4RemuxStatus.NoMediaSamples,
                ErrorMessage: "変換可能な映像・音声サンプルが見つかりませんでした。"));
        }

        if (!hasVideo && unsupportedVideoCodecName is not null)
        {
            return ScanOutcome.Fail(new(
                FlvToMp4RemuxStatus.UnsupportedCodec,
                ErrorMessage: $"非対応の映像コーデック（{unsupportedVideoCodecName}）が含まれているため無劣化 MP4 変換できません。"));
        }

        if (!hasAudio && unsupportedAudioCodecName is not null)
        {
            return ScanOutcome.Fail(new(
                FlvToMp4RemuxStatus.UnsupportedCodec,
                ErrorMessage: $"非対応の音声コーデック（{unsupportedAudioCodecName}）が含まれているため無劣化 MP4 変換できません。"));
        }

        VideoTrackSpec? videoSpec = null;
        if (hasVideo)
        {
            var (width, height) = ResolveVideoDimensions(
                selectedVideoCodec!.Value,
                videoConfig!,
                metadataWidth,
                metadataHeight);
            videoSpec = new VideoTrackSpec(selectedVideoCodec.Value, videoConfig!, width, height);
        }

        var selectedAudioSamples = usePrimaryAudio ? audioSamples : useClassicMp3 ? classicMp3Samples : [];
        AudioTrackSpec? audioSpec = null;
        if (usePrimaryAudio)
        {
            audioSpec = new AudioTrackSpec(
                Codec: selectedAudioCodec!.Value,
                ConfigBytes: audioConfig ?? [],
                SampleRate: audioSampleRate,
                ChannelCount: audioChannels,
                SampleSizeBits: audioSampleSizeBits,
                Mp3ObjectTypeIndication: mp3ObjectTypeIsMpeg2 ? (byte)0x69 : (byte)0x6B);
        }
        else if (useClassicMp3)
        {
            audioSpec = new AudioTrackSpec(
                Codec: AudioTrackCodec.Mp3,
                ConfigBytes: [],
                SampleRate: classicMp3SampleRate,
                ChannelCount: classicMp3Channels,
                SampleSizeBits: 16,
                Mp3ObjectTypeIndication: classicMp3ObjectTypeIsMpeg2 ? (byte)0x69 : (byte)0x6B);
        }

        return ScanOutcome.Success(
            hasVideo ? videoSamples : [],
            videoSpec,
            selectedAudioSamples,
            audioSpec);
    }

    private static VideoTrackCodec? MapVideoFourCc(uint fourCc) => fourCc switch
    {
        EnhancedFlvHeaderParser.FourCcAvc1 => VideoTrackCodec.Avc,
        EnhancedFlvHeaderParser.FourCcHvc1 => VideoTrackCodec.Hevc,
        EnhancedFlvHeaderParser.FourCcAv01 => VideoTrackCodec.Av1,
        EnhancedFlvHeaderParser.FourCcVp09 => VideoTrackCodec.Vp9,
        EnhancedFlvHeaderParser.FourCcVvc1 => VideoTrackCodec.Vvc,
        _ => null,
    };

    private static AudioTrackCodec? MapAudioFourCc(uint fourCc) => fourCc switch
    {
        EnhancedFlvHeaderParser.FourCcMp4a => AudioTrackCodec.Aac,
        EnhancedFlvHeaderParser.FourCcMp3 => AudioTrackCodec.Mp3,
        EnhancedFlvHeaderParser.FourCcOpus => AudioTrackCodec.Opus,
        EnhancedFlvHeaderParser.FourCcFlac => AudioTrackCodec.Flac,
        _ => null,
    };

    private static bool TryNormalizeVideoConfig(
        VideoTrackCodec codec,
        byte[] candidate,
        out byte[] normalizedConfig)
    {
        normalizedConfig = [];
        switch (codec)
        {
            case VideoTrackCodec.Avc:
                if (candidate.Length >= 7 && candidate[0] == 1)
                {
                    normalizedConfig = candidate;
                    return true;
                }

                return false;

            case VideoTrackCodec.Hevc:
                if (candidate.Length >= 23 && candidate[0] == 1)
                {
                    normalizedConfig = candidate;
                    return true;
                }

                return false;

            case VideoTrackCodec.Av1:
                if (candidate.Length >= 4 && candidate[0] == 0x81)
                {
                    normalizedConfig = candidate;
                    return true;
                }

                return false;

            case VideoTrackCodec.Vp9:
                return TryNormalizeVp9Config(candidate, out normalizedConfig);

            case VideoTrackCodec.Vvc:
                if (candidate.Length >= 5 && (candidate[0] & 0xF8) == 0xF8)
                {
                    normalizedConfig = candidate;
                    return true;
                }

                return false;

            default:
                return false;
        }
    }

    private static bool TryNormalizeAudioConfig(
        AudioTrackCodec codec,
        byte[] candidate,
        out byte[] normalizedConfig,
        out int sampleRate,
        out int channels,
        out int bitsPerSample)
    {
        normalizedConfig = [];
        sampleRate = 0;
        channels = 0;
        bitsPerSample = 16;

        switch (codec)
        {
            case AudioTrackCodec.Aac:
                if (candidate.Length <= MaximumAacConfigBytes &&
                    TryParseAacConfig(candidate, out sampleRate, out channels))
                {
                    normalizedConfig = candidate;
                    return true;
                }

                return false;

            case AudioTrackCodec.Opus:
                if (TryParseOpusConfig(candidate, out normalizedConfig, out channels))
                {
                    sampleRate = 48_000;
                    bitsPerSample = 16;
                    return true;
                }

                return false;

            case AudioTrackCodec.Flac:
                return TryParseFlacConfig(candidate, out normalizedConfig, out sampleRate, out channels, out bitsPerSample);

            default:
                return false;
        }
    }

    private static (int Width, int Height) ResolveVideoDimensions(
        VideoTrackCodec codec,
        byte[] config,
        int? metadataWidth,
        int? metadataHeight)
    {
        var parsed = codec switch
        {
            VideoTrackCodec.Avc => AvcSpsParser.TryParseDimensionsFromAvcC(config, out var w, out var h)
                ? (Success: true, Width: w, Height: h)
                : default,
            VideoTrackCodec.Hevc => HevcSpsParser.TryParseDimensionsFromHvcC(config, out var w, out var h)
                ? (Success: true, Width: w, Height: h)
                : default,
            VideoTrackCodec.Av1 => Av1ConfigParser.TryParseDimensionsFromAv1C(config, out var w, out var h)
                ? (Success: true, Width: w, Height: h)
                : default,
            _ => default,
        };

        if (parsed.Success)
        {
            return (parsed.Width, parsed.Height);
        }

        if (metadataWidth is > 0 and <= 16_384 && metadataHeight is > 0 and <= 16_384)
        {
            return (metadataWidth.Value, metadataHeight.Value);
        }

        return (1280, 720);
    }

    private static async ValueTask<byte[]?> ReadPayloadSliceAsync(
        Stream source,
        byte[] probeBuffer,
        int probeLength,
        long bodyOffset,
        int relativeOffset,
        int length,
        CancellationToken cancellationToken)
    {
        if (relativeOffset + length <= probeLength)
        {
            return probeBuffer.AsSpan(relativeOffset, length).ToArray();
        }

        var buffer = new byte[length];
        source.Seek(bodyOffset + relativeOffset, SeekOrigin.Begin);
        return await ReadExactlyAsync(source, buffer, cancellationToken).ConfigureAwait(false)
            ? buffer
            : null;
    }

    private static string DescribeFlvVideoCodec(int codecId) => codecId switch
    {
        2 => "Sorenson H.263",
        3 => "Screen Video",
        4 => "On2 VP6",
        5 => "On2 VP6 Alpha",
        6 => "Screen Video 2",
        _ => $"Codec ID {codecId.ToString(CultureInfo.InvariantCulture)}",
    };

    private static string DescribeFlvAudioCodec(int soundFormat) => soundFormat switch
    {
        0 => "Linear PCM",
        1 => "ADPCM",
        4 => "Nellymoser 16kHz",
        5 => "Nellymoser 8kHz",
        6 => "Nellymoser",
        7 => "G.711 A-law",
        8 => "G.711 mu-law",
        9 => "Enhanced FLV Audio",
        11 => "Speex",
        14 => "MP3 8kHz",
        _ => $"SoundFormat {soundFormat.ToString(CultureInfo.InvariantCulture)}",
    };

    private static async ValueTask<bool> ReadExactlyAsync(
        Stream stream,
        Memory<byte> destination,
        CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < destination.Length)
        {
            var read = await stream.ReadAsync(destination[total..], cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return false;
            }

            total += read;
        }

        return true;
    }

    private static uint ReadUInt24(ReadOnlySpan<byte> value) =>
        ((uint)value[0] << 16) | ((uint)value[1] << 8) | value[2];

    private static int ReadSignedInt24(ReadOnlySpan<byte> value)
    {
        var raw = ((int)value[0] << 16) | ((int)value[1] << 8) | value[2];
        return (raw & 0x0080_0000) != 0 ? raw | unchecked((int)0xFF00_0000) : raw;
    }
}
