namespace PeerCast.Nova.Core.Media;

/// <summary>
/// Deterministic, bounded managed writer for fragmented ISO BMFF carrying one
/// AVC1 video track and one AAC-LC audio track. It is independent of PCP,
/// playback, decoder, capture, and native runtime projects.
/// </summary>
public sealed partial class Fmp4Muxer : IDisposable
{
    private const uint Ftyp = 0x66747970;
    private const uint Moov = 0x6d6f6f76;
    private const uint Mvhd = 0x6d766864;
    private const uint Trak = 0x7472616b;
    private const uint Tkhd = 0x746b6864;
    private const uint Mdia = 0x6d646961;
    private const uint Mdhd = 0x6d646864;
    private const uint Hdlr = 0x68646c72;
    private const uint Minf = 0x6d696e66;
    private const uint Vmhd = 0x766d6864;
    private const uint Smhd = 0x736d6864;
    private const uint Dinf = 0x64696e66;
    private const uint Dref = 0x64726566;
    private const uint Url = 0x75726c20;
    private const uint Stbl = 0x7374626c;
    private const uint Stsd = 0x73747364;
    private const uint Stts = 0x73747473;
    private const uint Stsc = 0x73747363;
    private const uint Stsz = 0x7374737a;
    private const uint Stco = 0x7374636f;
    private const uint Avc1 = 0x61766331;
    private const uint AvcC = 0x61766343;
    private const uint Mp4a = 0x6d703461;
    private const uint Esds = 0x65736473;
    private const uint Mvex = 0x6d766578;
    private const uint Trex = 0x74726578;
    private const uint Moof = 0x6d6f6f66;
    private const uint Mfhd = 0x6d666864;
    private const uint Traf = 0x74726166;
    private const uint Tfhd = 0x74666864;
    private const uint Tfdt = 0x74666474;
    private const uint Trun = 0x7472756e;
    private const uint Mdat = 0x6d646174;
    private const uint DefaultBaseIsMoof = 0x020000;
    private const uint TrackRunFlags = 0x000f01;
    private const int TrackRunFixedLength = 20;
    private const int TrackRunSampleLength = 16;
    private const uint SampleDependsOnOthersFlag = 0x01000000;
    private const uint SampleDoesNotDependOnOthersFlag = 0x02000000;
    private const uint SampleIsNonSyncSampleFlag = 0x00010000;
    private const uint VideoSyncSampleFlags = SampleDoesNotDependOnOthersFlag;
    private const uint VideoDependentSampleFlags =
        SampleDependsOnOthersFlag | SampleIsNonSyncSampleFlag;

    private readonly object _gate = new();
    private readonly Fmp4MuxTrackDescription[] _tracks;
    private readonly Fmp4MuxTrackDescription _videoTrack;
    private readonly Fmp4MuxTrackDescription _audioTrack;
    private readonly Fmp4MuxerOptions _options;
    private readonly Dictionary<uint, ulong> _nextDecodeTimeByTrack = [];
    private Fmp4MuxerState _state = Fmp4MuxerState.Created;
    private byte[]? _initializationSegment;
    private ulong _nextFragmentSequenceNumber;
    private long _mediaFragmentGeneratedCount;
    private long _inputSampleCount;
    private long _inputPayloadByteCount;
    private long _outputByteCount;
    private long _validationFailureCount;

    private Fmp4Muxer(
        Fmp4MuxTrackDescription[] tracks,
        Fmp4MuxerOptions options,
        Fmp4MuxTrackDescription videoTrack,
        Fmp4MuxTrackDescription audioTrack)
    {
        _tracks = tracks;
        _options = options with { };
        _videoTrack = videoTrack;
        _audioTrack = audioTrack;
        _nextFragmentSequenceNumber = options.InitialFragmentSequenceNumber;
    }

    public static Fmp4MuxerCreateResult Create(
        IReadOnlyList<Fmp4MuxTrackDescription>? tracks,
        out Fmp4Muxer? muxer,
        Fmp4MuxerOptions? options = null)
    {
        muxer = null;
        options ??= new Fmp4MuxerOptions();
        if (!options.IsValid)
        {
            return Fmp4MuxerCreateResult.InvalidOptions;
        }

        if (tracks is null || tracks.Count != 2)
        {
            return Fmp4MuxerCreateResult.InvalidInput;
        }

        Fmp4MuxTrackDescription[] snapshot;
        try
        {
            snapshot = new Fmp4MuxTrackDescription[tracks.Count];
            for (var index = 0; index < snapshot.Length; index++)
            {
                snapshot[index] = tracks[index];
            }
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException or
            IndexOutOfRangeException)
        {
            return Fmp4MuxerCreateResult.InvalidInput;
        }

        if (snapshot.Any(static track => track is null) ||
            snapshot.Any(static track => track.TrackId == 0 ||
                track.TrackId == uint.MaxValue || track.MediaTimescale == 0) ||
            snapshot.Select(static track => track.TrackId).Distinct().Count() != 2)
        {
            return Fmp4MuxerCreateResult.InvalidInput;
        }

        Fmp4MuxTrackDescription? video = null;
        Fmp4MuxTrackDescription? audio = null;
        foreach (var track in snapshot)
        {
            switch (track.MediaKind)
            {
                case Fmp4MuxMediaKind.Video:
                    if (video is not null)
                    {
                        return Fmp4MuxerCreateResult.InvalidInput;
                    }

                    video = track;
                    break;
                case Fmp4MuxMediaKind.Audio:
                    if (audio is not null)
                    {
                        return Fmp4MuxerCreateResult.InvalidInput;
                    }

                    audio = track;
                    break;
                default:
                    return Fmp4MuxerCreateResult.InvalidInput;
            }
        }

        if (video is null || audio is null)
        {
            return Fmp4MuxerCreateResult.InvalidInput;
        }

        if (video.Codec != Fmp4MuxCodec.Avc1 ||
            audio.Codec != Fmp4MuxCodec.AacLc ||
            !IsValidVideoTrack(video) || !IsValidAudioTrack(audio))
        {
            return Fmp4MuxerCreateResult.UnsupportedProfile;
        }

        if (video.CodecConfigurationSpan.Length > 64 * 1024 ||
            audio.CodecConfigurationSpan.Length > 64 * 1024)
        {
            return Fmp4MuxerCreateResult.InvalidInput;
        }

        if (!IsValidAvcConfiguration(video.CodecConfigurationSpan) ||
            !IsValidAacConfiguration(
                audio.CodecConfigurationSpan,
                audio.SampleRate,
                audio.ChannelCount))
        {
            return Fmp4MuxerCreateResult.UnsupportedProfile;
        }

        muxer = new(snapshot, options, video, audio);
        return Fmp4MuxerCreateResult.Created;
    }

    public Fmp4MuxerSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return new(
                    _state,
                    _initializationSegment is null ? 0 : 1,
                    _mediaFragmentGeneratedCount,
                    _inputSampleCount,
                    _inputPayloadByteCount,
                    _outputByteCount,
                    _nextFragmentSequenceNumber,
                    _validationFailureCount);
            }
        }
    }

    /// <summary>
    /// Generates initialization metadata once. Repeated successful calls
    /// return independent copies of the same deterministic bytes.
    /// </summary>
    public Fmp4MuxerResult GenerateInitializationSegment(out byte[]? segment)
    {
        lock (_gate)
        {
            segment = null;
            if (_state == Fmp4MuxerState.Disposed ||
                _state == Fmp4MuxerState.Faulted)
            {
                return Fmp4MuxerResult.InvalidState;
            }

            if (_initializationSegment is null)
            {
                try
                {
                    var generated = BuildInitializationSegment();
                    if (generated.Length > _options.MaximumInitializationSegmentBytes)
                    {
                        CountValidationFailure();
                        return Fmp4MuxerResult.LimitExceeded;
                    }

                    _initializationSegment = generated;
                    _state = Fmp4MuxerState.Ready;
                    _outputByteCount = checked(_outputByteCount + generated.Length);
                }
                catch (Exception exception) when (
                    exception is OverflowException or InvalidDataException)
                {
                    _state = Fmp4MuxerState.Faulted;
                    return Fmp4MuxerResult.InternalFailure;
                }
            }

            segment = _initializationSegment.ToArray();
            return Fmp4MuxerResult.Produced;
        }
    }

    /// <summary>
    /// Writes one bounded moof/mdat pair. Input sample payload memory is
    /// borrowed only until this synchronous call returns.
    /// </summary>
    public Fmp4MuxerResult MuxFragment(
        IReadOnlyList<Fmp4MuxEncodedSample>? samples,
        out Fmp4MuxMediaSegment? segment)
    {
        lock (_gate)
        {
            segment = null;
            if (_state is Fmp4MuxerState.Disposed or Fmp4MuxerState.Faulted)
            {
                return Fmp4MuxerResult.InvalidState;
            }

            if (_initializationSegment is null)
            {
                return Fmp4MuxerResult.InvalidState;
            }

            if (samples is null || samples.Count is <= 0 ||
                samples.Count > _options.MaximumSamplesPerFragment)
            {
                CountValidationFailure();
                return samples is not null &&
                    samples.Count > _options.MaximumSamplesPerFragment
                    ? Fmp4MuxerResult.LimitExceeded
                    : Fmp4MuxerResult.InvalidInput;
            }

            if (_nextFragmentSequenceNumber > uint.MaxValue)
            {
                CountValidationFailure();
                return Fmp4MuxerResult.SequenceExhausted;
            }

            var preflightResult = PrepareSamples(
                samples,
                out var videoSamples,
                out var audioSamples,
                out var payloadBytes);
            if (preflightResult != Fmp4MuxerResult.Produced)
            {
                CountValidationFailure();
                return preflightResult;
            }

            int moofLength;
            int mediaLength;
            int videoPayloadLength;
            try
            {
                videoPayloadLength = SumPayloadLengths(videoSamples);
                var audioPayloadLength = SumPayloadLengths(audioSamples);
                if (checked((long)videoPayloadLength + audioPayloadLength) != payloadBytes)
                {
                    CountValidationFailure();
                    _state = Fmp4MuxerState.Faulted;
                    return Fmp4MuxerResult.InternalFailure;
                }

                moofLength = CalculateMoofLength(videoSamples.Count, audioSamples.Count);
                mediaLength = checked(moofLength + 8 + checked((int)payloadBytes));
            }
            catch (OverflowException)
            {
                CountValidationFailure();
                return Fmp4MuxerResult.LimitExceeded;
            }

            if (mediaLength > _options.MaximumMediaSegmentBytes ||
                payloadBytes > (long)uint.MaxValue - 8)
            {
                CountValidationFailure();
                return Fmp4MuxerResult.LimitExceeded;
            }

            var sequence = checked((uint)_nextFragmentSequenceNumber);
            byte[] generated;
            try
            {
                generated = BuildMediaSegment(
                    sequence,
                    videoSamples,
                    audioSamples,
                    moofLength,
                    videoPayloadLength,
                    mediaLength);
            }
            catch (Exception exception) when (
                exception is OverflowException or InvalidDataException)
            {
                CountValidationFailure();
                _state = Fmp4MuxerState.Faulted;
                return Fmp4MuxerResult.InternalFailure;
            }

            foreach (var sample in videoSamples)
            {
                _nextDecodeTimeByTrack[_videoTrack.TrackId] =
                    checked(sample.DecodeTime + sample.Duration);
            }

            foreach (var sample in audioSamples)
            {
                _nextDecodeTimeByTrack[_audioTrack.TrackId] =
                    checked(sample.DecodeTime + sample.Duration);
            }

            _nextFragmentSequenceNumber++;
            _mediaFragmentGeneratedCount = checked(_mediaFragmentGeneratedCount + 1);
            _inputSampleCount = checked(_inputSampleCount + samples.Count);
            _inputPayloadByteCount = checked(_inputPayloadByteCount + payloadBytes);
            _outputByteCount = checked(_outputByteCount + generated.Length);
            segment = new(sequence, generated);
            return Fmp4MuxerResult.Produced;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_state == Fmp4MuxerState.Disposed)
            {
                return;
            }

            _initializationSegment = null;
            _nextDecodeTimeByTrack.Clear();
            _state = Fmp4MuxerState.Disposed;
        }
    }

    private Fmp4MuxerResult PrepareSamples(
        IReadOnlyList<Fmp4MuxEncodedSample> source,
        out List<PreparedSample> videoSamples,
        out List<PreparedSample> audioSamples,
        out long totalPayloadBytes)
    {
        videoSamples = [];
        audioSamples = [];
        totalPayloadBytes = 0;
        var snapshot = new Fmp4MuxEncodedSample[source.Count];
        try
        {
            for (var index = 0; index < source.Count; index++)
            {
                snapshot[index] = source[index];
            }
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException or
            IndexOutOfRangeException)
        {
            return Fmp4MuxerResult.InvalidInput;
        }

        ulong nextDtsVideo = _nextDecodeTimeByTrack.GetValueOrDefault(
            _videoTrack.TrackId);
        ulong nextDtsAudio = _nextDecodeTimeByTrack.GetValueOrDefault(
            _audioTrack.TrackId);
        foreach (var sample in snapshot)
        {
            var isVideo = sample.TrackId == _videoTrack.TrackId;
            var isAudio = sample.TrackId == _audioTrack.TrackId;
            if ((!isVideo && !isAudio) || sample.Payload.IsEmpty ||
                sample.Payload.Length > _options.MaximumSampleBytes ||
                sample.DtsTicks < 0 || sample.DurationTicks <= 0 ||
                sample.DurationTicks > uint.MaxValue ||
                !Enum.IsDefined(sample.RandomAccessKind))
            {
                return sample.Payload.Length > _options.MaximumSampleBytes
                    ? Fmp4MuxerResult.LimitExceeded
                    : Fmp4MuxerResult.InvalidInput;
            }

            if ((isVideo && sample.RandomAccessKind is not
                    (Fmp4MuxRandomAccessKind.IndependentlyDecodable or
                     Fmp4MuxRandomAccessKind.NotIndependentlyDecodable)) ||
                (isAudio && sample.RandomAccessKind !=
                    Fmp4MuxRandomAccessKind.NotApplicable))
            {
                return Fmp4MuxerResult.InvalidInput;
            }

            if (!TryGetCompositionOffset(
                    sample.DtsTicks,
                    sample.PtsTicks,
                    out var compositionOffset))
            {
                return Fmp4MuxerResult.InvalidInput;
            }

            var currentDts = (ulong)sample.DtsTicks;
            var hasTrackSampleInFragment = isVideo
                ? videoSamples.Count != 0
                : audioSamples.Count != 0;
            var nextDts = isVideo ? nextDtsVideo : nextDtsAudio;
            if (hasTrackSampleInFragment
                ? currentDts != nextDts
                : currentDts < nextDts)
            {
                return Fmp4MuxerResult.InvalidInput;
            }

            var prepared = new PreparedSample(
                currentDts,
                checked((uint)sample.DurationTicks),
                sample.Payload,
                compositionOffset,
                sample.RandomAccessKind);
            if (isVideo)
            {
                videoSamples.Add(prepared);
                nextDtsVideo = checked(currentDts + prepared.Duration);
            }
            else
            {
                audioSamples.Add(prepared);
                nextDtsAudio = checked(currentDts + prepared.Duration);
            }

            totalPayloadBytes = checked(totalPayloadBytes + sample.Payload.Length);
            if (totalPayloadBytes > _options.MaximumFragmentPayloadBytes)
            {
                return Fmp4MuxerResult.LimitExceeded;
            }
        }

        if (videoSamples.Count == 0 && audioSamples.Count == 0)
        {
            return Fmp4MuxerResult.InvalidInput;
        }

        return Fmp4MuxerResult.Produced;
    }

    private void CountValidationFailure()
    {
        if (_validationFailureCount != long.MaxValue)
        {
            _validationFailureCount++;
        }
    }

    private readonly record struct PreparedSample(
        ulong DecodeTime,
        uint Duration,
        ReadOnlyMemory<byte> Payload,
        int CompositionTimeOffset,
        Fmp4MuxRandomAccessKind RandomAccessKind);
}
