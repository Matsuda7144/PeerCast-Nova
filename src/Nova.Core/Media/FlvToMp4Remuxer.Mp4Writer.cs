using System.Buffers;
using System.Buffers.Binary;

namespace PeerCast.Nova.Core.Media;

public static partial class FlvToMp4Remuxer
{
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
            ? spec.Codec switch
            {
                AudioTrackCodec.Aac => Math.Max(1, (int)Math.Round(1024.0 * 1000.0 / Math.Max(1, spec.SampleRate))),
                AudioTrackCodec.Mp3 => Math.Max(1, (int)Math.Round(1152.0 * 1000.0 / Math.Max(1, spec.SampleRate))),
                AudioTrackCodec.Opus => 20,
                AudioTrackCodec.Flac => Math.Max(1, (int)Math.Round(4096.0 * 1000.0 / Math.Max(1, spec.SampleRate))),
                _ => 23,
            }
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

        var ftyp = BuildFtypBox(scan.VideoSpec);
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
}
