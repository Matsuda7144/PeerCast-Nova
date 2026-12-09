namespace PeerCast.Nova.Core.Media;

public enum Fmp4MuxMediaKind
{
    Video,
    Audio,
}

public enum Fmp4MuxCodec
{
    Avc1,
    AacLc,
}

public enum Fmp4MuxRandomAccessKind
{
    Indeterminate,
    IndependentlyDecodable,
    NotIndependentlyDecodable,
    NotApplicable,
}

public enum Fmp4MuxerCreateResult
{
    Created,
    InvalidInput,
    UnsupportedProfile,
    InvalidOptions,
}

public enum Fmp4MuxerResult
{
    Produced,
    InvalidState,
    InvalidInput,
    LimitExceeded,
    SequenceExhausted,
    InternalFailure,
}

public enum Fmp4MuxerState
{
    Created,
    Ready,
    Faulted,
    Disposed,
}

/// <summary>
/// Immutable track metadata and codec configuration for Nova's initial
/// AVC1/AAC-LC fragmented MP4 profile. Configuration bytes are copied on input.
/// </summary>
public sealed class Fmp4MuxTrackDescription
{
    private readonly byte[] _codecConfiguration;

    public Fmp4MuxTrackDescription(
        uint trackId,
        Fmp4MuxMediaKind mediaKind,
        Fmp4MuxCodec codec,
        uint mediaTimescale,
        ReadOnlyMemory<byte> codecConfiguration,
        int width = 0,
        int height = 0,
        int sampleRate = 0,
        int channelCount = 0)
    {
        TrackId = trackId;
        MediaKind = mediaKind;
        Codec = codec;
        MediaTimescale = mediaTimescale;
        _codecConfiguration = codecConfiguration.ToArray();
        Width = width;
        Height = height;
        SampleRate = sampleRate;
        ChannelCount = channelCount;
    }

    public uint TrackId { get; }

    public Fmp4MuxMediaKind MediaKind { get; }

    public Fmp4MuxCodec Codec { get; }

    public uint MediaTimescale { get; }

    /// <summary>Returns a defensive copy of the immutable codec configuration.</summary>
    public ReadOnlyMemory<byte> CodecConfiguration => _codecConfiguration.ToArray();

    // Internal readers can use the stable private bytes without a public copy.
    internal ReadOnlySpan<byte> CodecConfigurationSpan => _codecConfiguration;

    public int Width { get; }

    public int Height { get; }

    public int SampleRate { get; }

    public int ChannelCount { get; }
}

/// <summary>
/// One borrowed encoded access unit. Payload is read only during the
/// synchronous MuxFragment call; the muxer never retains caller payload memory.
/// </summary>
public readonly record struct Fmp4MuxEncodedSample(
    uint TrackId,
    long DtsTicks,
    long PtsTicks,
    long DurationTicks,
    ReadOnlyMemory<byte> Payload,
    Fmp4MuxRandomAccessKind RandomAccessKind);

public sealed record Fmp4MuxerOptions
{
    public const int MaximumInitializationSegmentBytesHardLimit = 8 * 1024 * 1024;
    public const int MaximumMediaSegmentBytesHardLimit = 64 * 1024 * 1024;
    public const int MaximumSampleBytesHardLimit = 32 * 1024 * 1024;
    public const int MaximumSamplesPerFragmentHardLimit = 65_536;

    public int MaximumInitializationSegmentBytes { get; init; } = 1024 * 1024;

    public int MaximumMediaSegmentBytes { get; init; } = 16 * 1024 * 1024;

    public int MaximumFragmentPayloadBytes { get; init; } = 15 * 1024 * 1024;

    public int MaximumSampleBytes { get; init; } = 4 * 1024 * 1024;

    public int MaximumSamplesPerFragment { get; init; } = 4_096;

    public uint InitialFragmentSequenceNumber { get; init; } = 1;

    internal bool IsValid =>
        MaximumInitializationSegmentBytes is > 0 and
            <= MaximumInitializationSegmentBytesHardLimit &&
        MaximumMediaSegmentBytes is > 0 and
            <= MaximumMediaSegmentBytesHardLimit &&
        MaximumFragmentPayloadBytes is > 0 &&
        MaximumFragmentPayloadBytes <= MaximumMediaSegmentBytes - 8 &&
        MaximumSampleBytes is > 0 and <= MaximumSampleBytesHardLimit &&
        MaximumSampleBytes <= MaximumFragmentPayloadBytes &&
        MaximumSamplesPerFragment is > 0 and
            <= MaximumSamplesPerFragmentHardLimit &&
        InitialFragmentSequenceNumber != 0;
}

public sealed record Fmp4MuxMediaSegment(uint SequenceNumber, byte[] Bytes);

public readonly record struct Fmp4MuxerSnapshot(
    Fmp4MuxerState State,
    long InitializationGeneratedCount,
    long MediaFragmentGeneratedCount,
    long InputSampleCount,
    long InputPayloadByteCount,
    long OutputByteCount,
    ulong NextFragmentSequenceNumber,
    long ValidationFailureCount);
