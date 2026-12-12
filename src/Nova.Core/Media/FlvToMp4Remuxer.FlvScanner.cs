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

        byte[]? avcConfig = null;
        byte[]? aacConfig = null;
        int aacSampleRate = 0;
        int aacChannels = 0;
        int mp3SampleRate = 0;
        int mp3Channels = 0;
        bool mp3ObjectTypeIsMpeg2 = false;
        int? metadataWidth = null;
        int? metadataHeight = null;
        int? unsupportedVideoCodec = null;
        bool hasEnhancedFlvVideo = false;
        int? unsupportedAudioCodec = null;

        var videoSamples = new List<RawSample>();
        var aacSamples = new List<RawSample>();
        var mp3Samples = new List<RawSample>();

        var tagHeader = new byte[TagHeaderLength];
        var smallBuffer = new byte[8];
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
            else if (tagType == VideoTagType)
            {
                if (dataSize >= 1)
                {
                    if (!await ReadExactlyAsync(source, smallBuffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false))
                    {
                        break;
                    }

                    var firstByte = smallBuffer[0];
                    if ((firstByte & 0x80) != 0)
                    {
                        hasEnhancedFlvVideo = true;
                    }
                    else
                    {
                        var frameType = (firstByte >> 4) & 0x0F;
                        var codecId = firstByte & 0x0F;
                        if (codecId == 7)
                        {
                            if (dataSize >= 5)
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
                                    if (avcConfig is null && payloadSize is >= 7 and <= MaximumAvcConfigBytes)
                                    {
                                        var candidate = new byte[payloadSize];
                                        if (!await ReadExactlyAsync(source, candidate, cancellationToken).ConfigureAwait(false))
                                        {
                                            break;
                                        }

                                        if (candidate[0] == 1)
                                        {
                                            avcConfig = candidate;
                                        }
                                    }
                                }
                                else if (avcPacketType == 1 && avcConfig is not null && payloadSize > 0)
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
                            unsupportedVideoCodec ??= codecId;
                        }
                    }
                }
            }
            else if (tagType == AudioTagType)
            {
                if (dataSize >= 1)
                {
                    if (!await ReadExactlyAsync(source, smallBuffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false))
                    {
                        break;
                    }

                    var firstByte = smallBuffer[0];
                    var soundFormat = (firstByte >> 4) & 0x0F;
                    if (soundFormat == 10)
                    {
                        if (dataSize >= 2)
                        {
                            if (!await ReadExactlyAsync(source, smallBuffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false))
                            {
                                break;
                            }

                            var aacPacketType = smallBuffer[0];
                            var payloadSize = dataSize - 2;
                            if (aacPacketType == 0)
                            {
                                if (aacConfig is null && payloadSize is >= 2 and <= MaximumAacConfigBytes)
                                {
                                    var candidate = new byte[payloadSize];
                                    if (!await ReadExactlyAsync(source, candidate, cancellationToken).ConfigureAwait(false))
                                    {
                                        break;
                                    }

                                    if (TryParseAacConfig(candidate, out var rate, out var channels))
                                    {
                                        aacConfig = candidate;
                                        aacSampleRate = rate;
                                        aacChannels = channels;
                                    }
                                }
                            }
                            else if (aacPacketType == 1 && aacConfig is not null && payloadSize > 0)
                            {
                                aacSamples.Add(new RawSample(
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
                            if (mp3SampleRate == 0 && payloadSize >= 4)
                            {
                                if (await ReadExactlyAsync(source, smallBuffer.AsMemory(0, 4), cancellationToken).ConfigureAwait(false))
                                {
                                    TryParseMp3Header(smallBuffer.AsSpan(0, 4), firstByte, out mp3SampleRate, out mp3Channels, out mp3ObjectTypeIsMpeg2);
                                }
                            }
                            else if (mp3SampleRate == 0)
                            {
                                FallbackFlvAudioFormat(firstByte, out mp3SampleRate, out mp3Channels);
                            }

                            mp3Samples.Add(new RawSample(
                                bodyOffset + 1,
                                payloadSize,
                                rawDtsMs,
                                0,
                                true));
                        }
                    }
                    else
                    {
                        unsupportedAudioCodec ??= soundFormat;
                    }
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

        var hasVideo = videoSamples.Count > 0 && avcConfig is not null;
        var useAac = aacSamples.Count > 0 && aacConfig is not null;
        var useMp3 = !useAac && mp3Samples.Count > 0 && mp3SampleRate > 0;
        var hasAudio = useAac || useMp3;

        if (!hasVideo && !hasAudio)
        {
            if (hasEnhancedFlvVideo || unsupportedVideoCodec is not null)
            {
                var name = hasEnhancedFlvVideo
                    ? "Enhanced FLV (HEVC/AV1 等)"
                    : DescribeFlvVideoCodec(unsupportedVideoCodec!.Value);
                return ScanOutcome.Fail(new(
                    FlvToMp4RemuxStatus.UnsupportedCodec,
                    ErrorMessage: $"非対応の映像コーデック（{name}）のため無劣化 MP4 変換できません。H.264/AVC の FLV のみ対応しています。"));
            }

            if (unsupportedAudioCodec is not null)
            {
                var name = DescribeFlvAudioCodec(unsupportedAudioCodec.Value);
                return ScanOutcome.Fail(new(
                    FlvToMp4RemuxStatus.UnsupportedCodec,
                    ErrorMessage: $"非対応の音声コーデック（{name}）のため無劣化 MP4 変換できません。AAC または MP3 の FLV のみ対応しています。"));
            }

            return ScanOutcome.Fail(new(
                FlvToMp4RemuxStatus.NoMediaSamples,
                ErrorMessage: "変換可能な映像・音声サンプルが見つかりませんでした。"));
        }

        if (!hasVideo && (hasEnhancedFlvVideo || unsupportedVideoCodec is not null))
        {
            var name = hasEnhancedFlvVideo
                ? "Enhanced FLV (HEVC/AV1 等)"
                : DescribeFlvVideoCodec(unsupportedVideoCodec!.Value);
            return ScanOutcome.Fail(new(
                FlvToMp4RemuxStatus.UnsupportedCodec,
                ErrorMessage: $"非対応の映像コーデック（{name}）が含まれているため無劣化 MP4 変換できません。"));
        }

        if (!hasAudio && unsupportedAudioCodec is not null)
        {
            var name = DescribeFlvAudioCodec(unsupportedAudioCodec.Value);
            return ScanOutcome.Fail(new(
                FlvToMp4RemuxStatus.UnsupportedCodec,
                ErrorMessage: $"非対応の音声コーデック（{name}）が含まれているため無劣化 MP4 変換できません。"));
        }

        var width = 0;
        var height = 0;
        if (hasVideo)
        {
            if (!AvcSpsParser.TryParseDimensionsFromAvcC(avcConfig, out width, out height))
            {
                if (metadataWidth is > 0 and <= 16_384 && metadataHeight is > 0 and <= 16_384)
                {
                    width = metadataWidth.Value;
                    height = metadataHeight.Value;
                }
                else
                {
                    width = 1280;
                    height = 720;
                }
            }
        }

        var selectedAudioSamples = useAac ? aacSamples : useMp3 ? mp3Samples : [];
        var audioSpec = hasAudio
            ? new AudioTrackSpec(
                IsAac: useAac,
                ConfigBytes: useAac ? aacConfig! : [],
                SampleRate: useAac ? aacSampleRate : mp3SampleRate,
                ChannelCount: useAac ? aacChannels : mp3Channels,
                Mp3ObjectTypeIndication: mp3ObjectTypeIsMpeg2 ? (byte)0x69 : (byte)0x6B)
            : null;

        return ScanOutcome.Success(
            hasVideo ? videoSamples : [],
            avcConfig,
            width,
            height,
            selectedAudioSamples,
            audioSpec);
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
