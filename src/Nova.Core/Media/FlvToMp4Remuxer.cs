using System.Security;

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
    InvalidRange = 7,
}

/// <summary>無劣化 MP4 変換時の切り出し区間（動画先頭からの相対時刻）。</summary>
public readonly record struct FlvToMp4TrimRange(TimeSpan Start, TimeSpan End)
{
    public bool IsValid => Start >= TimeSpan.Zero && End > Start;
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
/// 外部ツール（FFmpeg 等）を使わず、FLV ファイル（H.264/AVC・HEVC・AV1・VP9・VVC + AAC・MP3・Opus・FLAC）を
/// 再エンコードなし（無劣化）で FastStart 対応 MP4（ISO BMFF）へ変換する純 C# リマキサー。
/// </summary>
public static partial class FlvToMp4Remuxer
{
    private const byte AudioTagType = 8;
    private const byte VideoTagType = 9;
    private const byte ScriptTagType = 18;
    private const int FlvFixedHeaderLength = 9;
    private const int TagHeaderLength = 11;
    private const int PreviousTagSizeLength = 4;
    private const int MaximumFlvHeaderOffset = 64 * 1024;
    private const int MaximumScriptDataBytes = 1024 * 1024;
    private const int MaximumCodecConfigBytes = 64 * 1024;
    private const int MaximumAacConfigBytes = 64;
    private const int EnhancedHeaderProbeBytes = 512;
    private const int CopyBufferSize = 64 * 1024;
    private const uint MediaTimescale = 1_000;

    /// <summary>
    /// 指定された FLV ファイルを無劣化で MP4 ファイルへ変換する。
    /// 出力先は同一フォルダーの一時ファイル（.partial）経由でアトミックに確定し、失敗時は自動削除する。
    /// </summary>
    public static Task<FlvToMp4RemuxResult> RemuxFileAsync(
        string sourcePath,
        string destinationPath,
        IProgress<FlvToMp4RemuxProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        RemuxFileAsync(sourcePath, destinationPath, trimRange: null, progress, cancellationToken);

    /// <summary>
    /// 指定された FLV ファイル（または指定区間）を無劣化で MP4 ファイルへ変換する。
    /// 出力先は同一フォルダーの一時ファイル（.partial）経由でアトミックに確定し、失敗時は自動削除する。
    /// </summary>
    public static async Task<FlvToMp4RemuxResult> RemuxFileAsync(
        string sourcePath,
        string destinationPath,
        FlvToMp4TrimRange? trimRange,
        IProgress<FlvToMp4RemuxProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        if (trimRange is { IsValid: false })
        {
            return new(FlvToMp4RemuxStatus.InvalidRange, ErrorMessage: "切り出し区間が不正です。開始時刻より後の終了時刻を指定してください。");
        }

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
                result = await RemuxStreamAsync(sourceStream, destinationStream, trimRange, progress, cancellationToken)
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
    public static Task<FlvToMp4RemuxResult> RemuxStreamAsync(
        Stream source,
        Stream destination,
        IProgress<FlvToMp4RemuxProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        RemuxStreamAsync(source, destination, trimRange: null, progress, cancellationToken);

    /// <summary>
    /// シーク可能な FLV ストリーム（または指定区間）を無劣化で FastStart MP4 ストリームへ変換する。
    /// </summary>
    public static async Task<FlvToMp4RemuxResult> RemuxStreamAsync(
        Stream source,
        Stream destination,
        FlvToMp4TrimRange? trimRange,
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

        if (trimRange is { IsValid: false })
        {
            return new(FlvToMp4RemuxStatus.InvalidRange, ErrorMessage: "切り出し区間が不正です。開始時刻より後の終了時刻を指定してください。");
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

            return await WriteMp4Async(source, destination, scan, trimRange, progress, cancellationToken)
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

    private enum VideoTrackCodec
    {
        Avc = 0,
        Hevc = 1,
        Av1 = 2,
        Vp9 = 3,
        Vvc = 4,
    }

    private sealed record VideoTrackSpec(
        VideoTrackCodec Codec,
        byte[] ConfigBytes,
        int Width,
        int Height);

    private enum AudioTrackCodec
    {
        Aac = 0,
        Mp3 = 1,
        Opus = 2,
        Flac = 3,
    }

    private sealed record AudioTrackSpec(
        AudioTrackCodec Codec,
        byte[] ConfigBytes,
        int SampleRate,
        int ChannelCount,
        int SampleSizeBits,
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
            VideoTrackSpec? videoSpec,
            List<RawSample> audioSamples,
            AudioTrackSpec? audioSpec)
        {
            Succeeded = succeeded;
            ErrorResult = errorResult;
            VideoSamples = videoSamples;
            VideoSpec = videoSpec;
            AudioSamples = audioSamples;
            AudioSpec = audioSpec;
        }

        public bool Succeeded { get; }
        public FlvToMp4RemuxResult? ErrorResult { get; }
        public List<RawSample> VideoSamples { get; }
        public VideoTrackSpec? VideoSpec { get; }
        public List<RawSample> AudioSamples { get; }
        public AudioTrackSpec? AudioSpec { get; }

        public static ScanOutcome Fail(FlvToMp4RemuxResult error) =>
            new(false, error, [], null, [], null);

        public static ScanOutcome Success(
            List<RawSample> videoSamples,
            VideoTrackSpec? videoSpec,
            List<RawSample> audioSamples,
            AudioTrackSpec? audioSpec) =>
            new(true, null, videoSamples, videoSpec, audioSamples, audioSpec);
    }
}
