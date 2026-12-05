using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Security;
using System.Text;

namespace PeerCast.Nova.Core.Media;

/// <summary>無劣化 FLV → MP4 リマックスの処理結果種別。</summary>
public enum FlvToMp4RemuxStatus
{
    Succeeded = 0,
    SourceNotFound = 1,
    InvalidFlv = 2,
    UnsupportedCodec = 3,
    NoMediaSamples = 4,
    Cancelled = 5,
    IoError = 6,
}

/// <summary>無劣化 FLV → MP4 リマックスの進行フェーズ。</summary>
public enum FlvToMp4RemuxPhase
{
    Scanning = 0,
    Writing = 1,
}

/// <summary>無劣化 FLV → MP4 リマックスの進捗通知。</summary>
public readonly record struct FlvToMp4RemuxProgress(
    FlvToMp4RemuxPhase Phase,
    long BytesProcessed,
    long TotalBytes,
    double ProgressRatio);

/// <summary>無劣化 FLV → MP4 リマックスの実行結果。</summary>
public sealed record FlvToMp4RemuxResult(
    FlvToMp4RemuxStatus Status,
    string? OutputPath = null,
    int VideoSampleCount = 0,
    int AudioSampleCount = 0,
    TimeSpan Duration = default,
    long OutputBytes = 0,
    string? ErrorMessage = null)
{
    public bool Succeeded => Status == FlvToMp4RemuxStatus.Succeeded;
}

/// <summary>
/// 外部ツール（FFmpeg 等）を使わず、FLV ファイル（H.264/AVC + AAC または MP3）を
/// 再エンコードなし（無劣化）で FastStart 対応 MP4（ISO BMFF）へ変換する純 C# リマキサー。
/// </summary>
public static class FlvToMp4Remuxer
{
    private const byte AudioTagType = 8;
    private const byte VideoTagType = 9;
    private const byte ScriptTagType = 18;
    private const int FlvFixedHeaderLength = 9;
    private const int TagHeaderLength = 11;
    private const int PreviousTagSizeLength = 4;
    private const int MaximumFlvHeaderOffset = 64 * 1024;
    private const int MaximumScriptDataBytes = 1024 * 1024;
    private const int MaximumAvcConfigBytes = 64 * 1024;
    private const int MaximumAacConfigBytes = 64;
    private const int CopyBufferSize = 64 * 1024;
    private const uint MediaTimescale = 1_000;

    /// <summary>
    /// 指定された FLV ファイルを無劣化で MP4 ファイルへ変換する。
    /// 出力先は同一フォルダーの一時ファイル（.partial）経由でアトミックに確定し、失敗時は自動削除する。
    /// </summary>
    public static async Task<FlvToMp4RemuxResult> RemuxFileAsync(
        string sourcePath,
        string destinationPath,
        IProgress<FlvToMp4RemuxProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        if (cancellationToken.IsCancellationRequested)
        {
            return new(FlvToMp4RemuxStatus.Cancelled, ErrorMessage: "MP4 変換がキャンセルされました。");
        }

        if (!File.Exists(sourcePath))
        {
            return new(FlvToMp4RemuxStatus.SourceNotFound, ErrorMessage: $"変換元の録画ファイルが見つかりません:\n{sourcePath}");
        }

        var destDir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(destDir))
        {
            Directory.CreateDirectory(destDir);
        }

        var tempPath = ResolveUniqueTempPath(destinationPath);
        try
        {
            FlvToMp4RemuxResult result;
            await using (var sourceStream = new FileStream(
                sourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: CopyBufferSize,
                useAsync: true))
            await using (var destinationStream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: CopyBufferSize,
                useAsync: true))
            {
                result = await RemuxStreamAsync(sourceStream, destinationStream, progress, cancellationToken)
                    .ConfigureAwait(false);
                if (result.Succeeded)
                {
                    await destinationStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            if (!result.Succeeded)
            {
                return result;
            }

            File.Move(tempPath, destinationPath, overwrite: false);
            return result with { OutputPath = destinationPath };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new(FlvToMp4RemuxStatus.Cancelled, ErrorMessage: "MP4 変換がキャンセルされました。");
        }
        catch (Exception exception) when (IsSafeIoFailure(exception))
        {
            return new(FlvToMp4RemuxStatus.IoError, ErrorMessage: $"ファイル入出力エラーが発生しました: {exception.Message}");
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    /// <summary>
    /// シーク可能な FLV ストリームを無劣化で FastStart MP4 ストリームへ変換する。
    /// </summary>
    public static async Task<FlvToMp4RemuxResult> RemuxStreamAsync(
        Stream source,
        Stream destination,
        IProgress<FlvToMp4RemuxProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        if (!source.CanRead || !source.CanSeek)
        {
            throw new ArgumentException("入力ストリームは読み取りおよびシーク可能である必要があります。", nameof(source));
        }

        if (!destination.CanWrite)
        {
            throw new ArgumentException("出力ストリームは書き込み可能である必要があります。", nameof(destination));
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return new(FlvToMp4RemuxStatus.Cancelled, ErrorMessage: "MP4 変換がキャンセルされました。");
        }

        try
        {
            var scan = await ScanFlvAsync(source, progress, cancellationToken).ConfigureAwait(false);
            if (!scan.Succeeded)
            {
                return scan.ErrorResult!;
            }

            return await WriteMp4Async(source, destination, scan, progress, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new(FlvToMp4RemuxStatus.Cancelled, ErrorMessage: "MP4 変換がキャンセルされました。");
        }
        catch (Exception exception) when (IsSafeIoFailure(exception))
        {
            return new(FlvToMp4RemuxStatus.IoError, ErrorMessage: $"ストリーム処理中にエラーが発生しました: {exception.Message}");
        }
    }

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

    private static async Task<FlvToMp4RemuxResult> WriteMp4Async(
        Stream source,
        Stream destination,
        ScanOutcome scan,
        IProgress<FlvToMp4RemuxProgress>? progress,
        CancellationToken cancellationToken)
    {
        var hasVideo = scan.VideoSamples.Count > 0;
        var hasAudio = scan.AudioSamples.Count > 0;

        long? minDts = null;
        if (hasVideo)
        {
            minDts = scan.VideoSamples[0].RawDtsMs;
        }

        if (hasAudio)
        {
            var firstAudioDts = (long)scan.AudioSamples[0].RawDtsMs;
            minDts = minDts is null ? firstAudioDts : Math.Min(minDts.Value, firstAudioDts);
        }

        var baselineDts = minDts ?? 0L;
        var videoTrack = hasVideo
            ? BuildPreparedTrack(
                scan.VideoSamples,
                baselineDts,
                defaultLastDurationMs: 33,
                isVideo: true)
            : null;

        var defaultAudioDurationMs = scan.AudioSpec is { } spec
            ? Math.Max(1, (int)Math.Round((spec.IsAac ? 1024.0 : 1152.0) * 1000.0 / Math.Max(1, spec.SampleRate)))
            : 23;
        var audioTrack = hasAudio
            ? BuildPreparedTrack(
                scan.AudioSamples,
                baselineDts,
                defaultLastDurationMs: defaultAudioDurationMs,
                isVideo: false)
            : null;

        // mdat 内は元 FLV のオフセット昇順に配置し、入力ストリームのシーケンシャル読み取りを維持する。
        var orderedSamples = new List<OrderedSample>(
            (videoTrack?.Samples.Length ?? 0) + (audioTrack?.Samples.Length ?? 0));
        if (videoTrack is not null)
        {
            for (var i = 0; i < videoTrack.Samples.Length; i++)
            {
                orderedSamples.Add(new OrderedSample(IsVideo: true, i, videoTrack.Samples[i].SourceOffset, videoTrack.Samples[i].PayloadSize));
            }
        }

        if (audioTrack is not null)
        {
            for (var i = 0; i < audioTrack.Samples.Length; i++)
            {
                orderedSamples.Add(new OrderedSample(IsVideo: false, i, audioTrack.Samples[i].SourceOffset, audioTrack.Samples[i].PayloadSize));
            }
        }

        orderedSamples.Sort(static (a, b) => a.SourceOffset.CompareTo(b.SourceOffset));

        ulong mdatPayloadBytes = 0;
        foreach (var item in orderedSamples)
        {
            if (item.IsVideo)
            {
                videoTrack!.MdatRelativeOffsets[item.Index] = mdatPayloadBytes;
            }
            else
            {
                audioTrack!.MdatRelativeOffsets[item.Index] = mdatPayloadBytes;
            }

            mdatPayloadBytes += (ulong)item.PayloadSize;
        }

        var mdatUses64BitSize = mdatPayloadBytes + 8UL > uint.MaxValue;
        var mdatHeaderSize = mdatUses64BitSize ? 16UL : 8UL;
        var lastRelativeOffset = orderedSamples.Count > 0
            ? (orderedSamples[^1].IsVideo
                ? videoTrack!.MdatRelativeOffsets[orderedSamples[^1].Index]
                : audioTrack!.MdatRelativeOffsets[orderedSamples[^1].Index])
            : 0UL;

        var ftyp = BuildFtypBox();
        var moovSize32 = BuildMoovBox(
            scan,
            videoTrack,
            audioTrack,
            mdatDataStartOffset: 0,
            useCo64: false).Length;

        var maxAbsoluteOffsetIf32 = (ulong)ftyp.Length + (ulong)moovSize32 + mdatHeaderSize + lastRelativeOffset;
        var useCo64 = maxAbsoluteOffsetIf32 > uint.MaxValue;
        var actualMoovSize = useCo64
            ? BuildMoovBox(scan, videoTrack, audioTrack, mdatDataStartOffset: 0, useCo64: true).Length
            : moovSize32;
        var mdatDataStartOffset = (ulong)ftyp.Length + (ulong)actualMoovSize + mdatHeaderSize;
        var moov = BuildMoovBox(scan, videoTrack, audioTrack, mdatDataStartOffset, useCo64);

        await destination.WriteAsync(ftyp, cancellationToken).ConfigureAwait(false);
        await destination.WriteAsync(moov, cancellationToken).ConfigureAwait(false);

        if (mdatUses64BitSize)
        {
            var header16 = new byte[16];
            BinaryPrimitives.WriteUInt32BigEndian(header16.AsSpan(0, 4), 1);
            WriteFourCc(header16, 4, "mdat");
            BinaryPrimitives.WriteUInt64BigEndian(header16.AsSpan(8, 8), mdatPayloadBytes + 16UL);
            await destination.WriteAsync(header16, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var header8 = new byte[8];
            BinaryPrimitives.WriteUInt32BigEndian(header8.AsSpan(0, 4), checked((uint)(mdatPayloadBytes + 8UL)));
            WriteFourCc(header8, 4, "mdat");
            await destination.WriteAsync(header8, cancellationToken).ConfigureAwait(false);
        }

        var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        long copiedBytes = 0;
        var totalPayload = (long)mdatPayloadBytes;
        long lastReported = 0;
        try
        {
            foreach (var item in orderedSamples)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (source.Position != item.SourceOffset)
                {
                    source.Seek(item.SourceOffset, SeekOrigin.Begin);
                }

                var remaining = item.PayloadSize;
                while (remaining > 0)
                {
                    var chunkSize = Math.Min(remaining, buffer.Length);
                    if (!await ReadExactlyAsync(source, buffer.AsMemory(0, chunkSize), cancellationToken).ConfigureAwait(false))
                    {
                        return new(FlvToMp4RemuxStatus.InvalidFlv, ErrorMessage: "メディアペイロードの読み取り中に予期せぬファイル終端に達しました。");
                    }

                    await destination.WriteAsync(buffer.AsMemory(0, chunkSize), cancellationToken).ConfigureAwait(false);
                    remaining -= chunkSize;
                    copiedBytes += chunkSize;
                }

                if (progress is not null && (copiedBytes - lastReported >= 256 * 1024 || copiedBytes == totalPayload))
                {
                    lastReported = copiedBytes;
                    progress.Report(new(
                        FlvToMp4RemuxPhase.Writing,
                        copiedBytes,
                        totalPayload,
                        totalPayload > 0 ? Math.Clamp((double)copiedBytes / totalPayload, 0.0, 1.0) : 1.0));
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        var totalDurationMs = Math.Max(
            videoTrack is null ? 0UL : videoTrack.StartOffsetMs + videoTrack.MediaDurationMs,
            audioTrack is null ? 0UL : audioTrack.StartOffsetMs + audioTrack.MediaDurationMs);
        var outputBytes = checked((long)mdatDataStartOffset + totalPayload);
        return new(
            FlvToMp4RemuxStatus.Succeeded,
            VideoSampleCount: videoTrack?.Samples.Length ?? 0,
            AudioSampleCount: audioTrack?.Samples.Length ?? 0,
            Duration: TimeSpan.FromMilliseconds(Math.Min(totalDurationMs, (ulong)TimeSpan.MaxValue.TotalMilliseconds)),
            OutputBytes: outputBytes);
    }

    private static PreparedTrack BuildPreparedTrack(
        List<RawSample> rawSamples,
        long baselineDts,
        int defaultLastDurationMs,
        bool isVideo)
    {
        var count = rawSamples.Count;
        var samples = new PreparedSample[count];
        ulong previousDts = 0;

        for (var i = 0; i < count; i++)
        {
            var raw = rawSamples[i];
            var shifted = (long)raw.RawDtsMs - baselineDts;
            var dts = shifted <= 0 ? 0UL : (ulong)shifted;
            if (i > 0 && dts < previousDts)
            {
                dts = previousDts;
            }

            previousDts = dts;
            samples[i] = new PreparedSample(
                raw.SourceOffset,
                raw.PayloadSize,
                dts,
                DurationMs: 0,
                raw.CtsMs,
                raw.IsSync);
        }

        uint lastNonZeroDelta = (uint)Math.Max(1, defaultLastDurationMs);
        ulong totalMediaDuration = 0;
        var hasNonZeroCts = false;
        var hasNegativeCts = false;
        var allSync = true;

        for (var i = 0; i < count; i++)
        {
            uint duration;
            if (i < count - 1)
            {
                var diff = samples[i + 1].DtsMs - samples[i].DtsMs;
                duration = diff > uint.MaxValue ? uint.MaxValue : (uint)diff;
                if (duration > 0)
                {
                    lastNonZeroDelta = duration;
                }
            }
            else
            {
                duration = lastNonZeroDelta;
            }

            samples[i] = samples[i] with { DurationMs = duration };
            totalMediaDuration += duration;

            if (isVideo)
            {
                if (samples[i].CtsMs != 0)
                {
                    hasNonZeroCts = true;
                    if (samples[i].CtsMs < 0)
                    {
                        hasNegativeCts = true;
                    }
                }

                if (!samples[i].IsSync)
                {
                    allSync = false;
                }
            }
        }

        return new PreparedTrack(
            samples,
            samples[0].DtsMs,
            totalMediaDuration,
            hasNonZeroCts,
            hasNegativeCts,
            allSync);
    }

    private static byte[] BuildFtypBox()
    {
        var payload = new byte[24];
        WriteFourCc(payload, 0, "isom");
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4, 4), 512);
        WriteFourCc(payload, 8, "isom");
        WriteFourCc(payload, 12, "iso2");
        WriteFourCc(payload, 16, "avc1");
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
                scan.AvcConfig!,
                scan.Width,
                scan.Height,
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
        byte[] avcConfig,
        int width,
        int height,
        PreparedTrack track,
        ulong mdatDataStartOffset,
        bool useCo64)
    {
        var trackDurationMs = track.StartOffsetMs + track.MediaDurationMs;
        var tkhd = BuildTkhdBox(trackId, trackDurationMs, isAudio: false, width, height);
        var edts = BuildEdtsBoxIfNeeded(track, isVideo: true);
        var mdhd = BuildMdhdBox(track.MediaDurationMs);
        var hdlr = BuildHdlrBox("vide", "VideoHandler\0"u8);

        var stsd = BuildSingleStsdBox(BuildAvc1SampleEntry(avcConfig, width, height));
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

        var stsd = BuildSingleStsdBox(BuildMp4aSampleEntry(spec));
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

    private static byte[] BuildAvc1SampleEntry(byte[] avcConfig, int width, int height)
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
        return Box("avc1", visual, Box("avcC", avcConfig));
    }

    private static byte[] BuildMp4aSampleEntry(AudioTrackSpec spec)
    {
        var audio = new byte[28];
        BinaryPrimitives.WriteUInt16BigEndian(audio.AsSpan(6, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(audio.AsSpan(16, 2), (ushort)Math.Clamp(spec.ChannelCount, 1, 8));
        BinaryPrimitives.WriteUInt16BigEndian(audio.AsSpan(18, 2), 16);
        var clampedRate = (uint)Math.Clamp(spec.SampleRate, 1, ushort.MaxValue);
        BinaryPrimitives.WriteUInt32BigEndian(audio.AsSpan(24, 4), clampedRate << 16);
        return Box("mp4a", audio, BuildEsdsBox(spec));
    }

    private static byte[] BuildEsdsBox(AudioTrackSpec spec)
    {
        byte[] decoderConfigPayload;
        if (spec.IsAac)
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

    private static string ResolveUniqueTempPath(string destinationPath)
    {
        var candidate = destinationPath + ".partial";
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        return $"{destinationPath}.{Guid.NewGuid():N}.partial";
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 一時ファイルの削除失敗は無視する。
        }
    }

    private static bool IsSafeIoFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or SecurityException or
            ArgumentException or NotSupportedException;

    private readonly record struct RawSample(
        long SourceOffset,
        int PayloadSize,
        uint RawDtsMs,
        int CtsMs,
        bool IsSync);

    private readonly record struct PreparedSample(
        long SourceOffset,
        int PayloadSize,
        ulong DtsMs,
        uint DurationMs,
        int CtsMs,
        bool IsSync);

    private readonly record struct OrderedSample(
        bool IsVideo,
        int Index,
        long SourceOffset,
        int PayloadSize);

    private readonly record struct EditEntry(
        ulong SegmentDuration,
        long MediaTime,
        short MediaRateInteger,
        short MediaRateFraction);

    private sealed record AudioTrackSpec(
        bool IsAac,
        byte[] ConfigBytes,
        int SampleRate,
        int ChannelCount,
        byte Mp3ObjectTypeIndication);

    private sealed class PreparedTrack(
        PreparedSample[] samples,
        ulong startOffsetMs,
        ulong mediaDurationMs,
        bool hasNonZeroCts,
        bool hasNegativeCts,
        bool allSync)
    {
        public PreparedSample[] Samples { get; } = samples;
        public ulong[] MdatRelativeOffsets { get; } = new ulong[samples.Length];
        public ulong StartOffsetMs { get; } = startOffsetMs;
        public ulong MediaDurationMs { get; } = mediaDurationMs;
        public bool HasNonZeroCts { get; } = hasNonZeroCts;
        public bool HasNegativeCts { get; } = hasNegativeCts;
        public bool AllSync { get; } = allSync;
    }

    private sealed class ScanOutcome
    {
        private ScanOutcome(
            bool succeeded,
            FlvToMp4RemuxResult? errorResult,
            List<RawSample> videoSamples,
            byte[]? avcConfig,
            int width,
            int height,
            List<RawSample> audioSamples,
            AudioTrackSpec? audioSpec)
        {
            Succeeded = succeeded;
            ErrorResult = errorResult;
            VideoSamples = videoSamples;
            AvcConfig = avcConfig;
            Width = width;
            Height = height;
            AudioSamples = audioSamples;
            AudioSpec = audioSpec;
        }

        public bool Succeeded { get; }
        public FlvToMp4RemuxResult? ErrorResult { get; }
        public List<RawSample> VideoSamples { get; }
        public byte[]? AvcConfig { get; }
        public int Width { get; }
        public int Height { get; }
        public List<RawSample> AudioSamples { get; }
        public AudioTrackSpec? AudioSpec { get; }

        public static ScanOutcome Fail(FlvToMp4RemuxResult error) =>
            new(false, error, [], null, 0, 0, [], null);

        public static ScanOutcome Success(
            List<RawSample> videoSamples,
            byte[]? avcConfig,
            int width,
            int height,
            List<RawSample> audioSamples,
            AudioTrackSpec? audioSpec) =>
            new(true, null, videoSamples, avcConfig, width, height, audioSamples, audioSpec);
    }
}
