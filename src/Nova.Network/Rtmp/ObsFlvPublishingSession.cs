using System.Buffers.Binary;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Core.Media;
using PeerCast.Nova.Network.Pcp;

namespace PeerCast.Nova.Network.Rtmp;

/// <summary>
/// Admits classic AVC/AAC RTMP messages and publishes them as FLV or as
/// borrowed access units for an explicitly selected encoded media consumer.
/// </summary>
internal sealed class ObsFlvPublishingSession(
    ChannelId channelId,
    ChannelSessionId sessionId,
    IPcpChannelPacketConsumer? consumer,
    ObsRtmpIngestOptions options,
    IObsRtmpEncodedMediaConsumer? encodedConsumer = null,
    long initialByteCount = 0)
{
    private readonly List<PendingMediaPacket> _pendingMedia = [];
    private readonly List<(byte TrackId, byte[] Tag)> _extraVideoTrackConfigs = [];
    private readonly List<(byte TrackId, byte[] Tag)> _extraAudioTrackConfigs = [];
    private int _pendingMediaBytes;
    private byte[]? _audio;
    private byte[]? _video;
    private byte[]? _metadata;
    private byte[]? _videoMetadata;
    private byte[]? _audioMultichannelConfig;
    private byte? _primaryVideoTrackId;
    private byte? _primaryAudioTrackId;
    private int _nalLengthBytes;
    private bool _audioConfiguredWithoutHeader;
    private bool _bootstrapPublished;
    private bool _mediaStarted;
    private bool _videoEnded;

    private bool HasAudioTrack => _audio is not null || _audioConfiguredWithoutHeader;

    private bool HasVideoTrack => _video is not null;

    private readonly record struct PendingMediaPacket(
        byte Type,
        uint Timestamp,
        byte[] Payload,
        bool IsVideoKeyframeIdr,
        bool IsVideoEndMarker);

    private int EffectiveSingleTrackWaitMaxBytes =>
        Math.Min(options.SingleTrackWaitMaxBytes, options.MaximumBufferedBytes);

    public long PacketCount { get; private set; }

    public long ByteCount { get; private set; } = initialByteCount;

    public async ValueTask AcceptAsync(RtmpMessage message, CancellationToken cancellationToken)
    {
        try
        {
            await AcceptCoreAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException exception)
        {
            byte? packetType = message.Type is 8 or 9 && message.Payload.Length >= 2 ? message.Payload[1] : null;
            var state = (_metadata is not null ? ObsFlvBootstrapState.Metadata : 0) |
                (HasAudioTrack ? ObsFlvBootstrapState.AudioConfiguration : 0) |
                (HasVideoTrack ? ObsFlvBootstrapState.VideoConfiguration : 0) |
                (_bootstrapPublished && encodedConsumer is null ? ObsFlvBootstrapState.HeadPublished : 0) |
                (_mediaStarted ? ObsFlvBootstrapState.MediaStarted : 0) |
                (_videoEnded ? ObsFlvBootstrapState.VideoEnded : 0);
            ObsRtmpRejection.Enrich(exception, ObsRtmpRejection.ForMessage(message) with
            {
                PacketType = packetType,
                ConfigLength = packetType == 0 ? Math.Max(0, message.Payload.Length - (message.Type == 8 ? 2 : 5)) : null,
                BootstrapState = state,
            });
            throw;
        }
    }

    private async ValueTask AcceptCoreAsync(RtmpMessage message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[]? tag = null;
        if (message.Type == 18)
        {
            var values = RtmpAmf0.Decode(message.Payload);
            var framed = values.Count > 0 && Equals(values[0], "@setDataFrame");
            var nameIndex = framed ? 1 : 0;
            if (values.Count <= nameIndex || values[0] is not string || values[nameIndex] is not string)
            {
                throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.Metadata,
                    ObsRtmpRejectionReason.MalformedMetadataEnvelope, "Invalid RTMP metadata envelope.",
                    new() { CommandOrEvent = values.Count > 0 && values[0] is string token ? ObsRtmpRejection.Token(token) : null });
            }

            if (values.Count != nameIndex + 2 ||
                !Equals(values[nameIndex], "onMetaData") ||
                values[nameIndex + 1] is not Dictionary<string, object?>)
            {
                // Decode the entire bounded payload before ignoring an unknown event or
                // unsupported body shape. Malformed/oversized AMF still fails closed.
                return;
            }

            if (encodedConsumer is not null)
            {
                return;
            }

            // Strip only the RTMP wrapper string. Preserve the original metadata encoding.
            var payload = message.Payload.AsSpan(framed ? 16 : 0);
            tag = CreateTag(18, message.Timestamp, payload);
            if (!_bootstrapPublished)
            {
                Retain(ref _metadata, tag);
                tag = null;
            }
        }
        else if (message.Type == 8)
        {
            var bytes = message.Payload;
            if (EnhancedFlvHeaderParser.IsExAudioHeader(bytes))
            {
                tag = await AcceptExAudioAsync(message, bytes, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                if (bytes.Length < 3 || bytes[0] >> 4 != 10 || bytes[1] > 1)
                {
                    throw ObsRtmpRejection.Create(bytes.Length >= 2 && bytes[1] == 0 ?
                        ObsRtmpRejectionStage.AacSequenceHeader : ObsRtmpRejectionStage.MediaPacket,
                        ObsRtmpRejectionReason.UnsupportedAudioPacket, "Only classic AAC audio is supported.");
                }

                if (bytes[1] == 0)
                {
                    ValidateAac(bytes.AsSpan(2));
                    if (_bootstrapPublished && !HasAudioTrack)
                    {
                        throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.FlvBootstrap,
                            ObsRtmpRejectionReason.CodecReplacement, "Midstream audio configuration after video-only bootstrap is unsupported.");
                    }
                    RetainConfiguration(ref _audio, CreateTag(8, message.Timestamp, bytes));
                }
                else
                {
                    if (!HasAudioTrack)
                    {
                        throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.MediaPacket,
                            ObsRtmpRejectionReason.MissingAudioConfiguration, "AAC configuration is required before media.");
                    }

                    if (!_bootstrapPublished && !HasVideoTrack && encodedConsumer is null)
                    {
                        await BufferOrFlushSingleTrackAsync(
                            new(8, message.Timestamp, bytes.ToArray(), IsVideoKeyframeIdr: false, IsVideoEndMarker: false),
                            cancellationToken).ConfigureAwait(false);
                    }
                    else if (_mediaStarted)
                    {
                        tag = PublishMedia(message);
                    }
                }
            }
        }
        else
        {
            var bytes = message.Payload;
            if (EnhancedFlvHeaderParser.IsExVideoHeader(bytes))
            {
                tag = await AcceptExVideoAsync(message, bytes, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                if (_videoEnded || bytes.Length < 5 || (bytes[0] & 15) != 7 ||
                    bytes[0] >> 4 is not (1 or 2) || bytes[1] > 2)
                {
                    throw ObsRtmpRejection.Create(bytes.Length >= 2 && bytes[1] == 0 ?
                        ObsRtmpRejectionStage.AvcSequenceHeader : ObsRtmpRejectionStage.MediaPacket,
                        ObsRtmpRejectionReason.UnsupportedVideoPacket, "Only classic AVC video is supported.");
                }

                if (bytes[1] == 0)
                {
                    if (bytes[0] >> 4 != 1 || bytes[2] != 0 || bytes[3] != 0 || bytes[4] != 0)
                    {
                        throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.AvcSequenceHeader,
                            ObsRtmpRejectionReason.MalformedAvcSequenceHeader, "Invalid AVC sequence header.");
                    }

                    _nalLengthBytes = ValidateAvc(bytes.AsSpan(5));
                    if (_bootstrapPublished && !HasVideoTrack)
                    {
                        throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.FlvBootstrap,
                            ObsRtmpRejectionReason.CodecReplacement, "Midstream video configuration after audio-only bootstrap is unsupported.");
                    }
                    RetainConfiguration(ref _video, CreateTag(9, message.Timestamp, bytes));
                }
                else
                {
                    if (!HasVideoTrack)
                    {
                        throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.MediaPacket,
                            ObsRtmpRejectionReason.MissingVideoConfiguration, "AVC configuration is required before media.");
                    }

                    if (bytes[1] == 2)
                    {
                        if (bytes.Length != 5 || bytes[0] >> 4 != 1 ||
                            bytes[2] != 0 || bytes[3] != 0 || bytes[4] != 0)
                        {
                            throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.MediaPacket,
                                ObsRtmpRejectionReason.MalformedAvcEndMarker, "Invalid AVC end marker.");
                        }

                        _videoEnded = true;

                        if (!_bootstrapPublished && !HasAudioTrack && encodedConsumer is null && _pendingMedia.Count > 0)
                        {
                            await BufferOrFlushSingleTrackAsync(
                                new(9, message.Timestamp, bytes.ToArray(), IsVideoKeyframeIdr: false, IsVideoEndMarker: true),
                                cancellationToken).ConfigureAwait(false);
                        }
                        else if (_mediaStarted && encodedConsumer is null)
                        {
                            tag = CreateTag(9, message.Timestamp, bytes);
                        }
                    }
                    else
                    {
                        var idr = ValidateNalus(bytes.AsSpan(5));
                        var isKeyframeIdr = bytes[0] >> 4 == 1 && idr;
                        if (!_bootstrapPublished && !HasAudioTrack && encodedConsumer is null)
                        {
                            if (_pendingMedia.Count > 0 || isKeyframeIdr)
                            {
                                await BufferOrFlushSingleTrackAsync(
                                    new(9, message.Timestamp, bytes.ToArray(), isKeyframeIdr, IsVideoEndMarker: false),
                                    cancellationToken).ConfigureAwait(false);
                            }
                        }
                        else if (_bootstrapPublished && (_mediaStarted || isKeyframeIdr))
                        {
                            _mediaStarted = true;
                            tag = PublishMedia(message, idr);
                        }
                    }
                }
            }
        }

        if (!_bootstrapPublished && HasAudioTrack && HasVideoTrack)
        {
            if (encodedConsumer is not null)
            {
                try
                {
                    encodedConsumer.Configure(CodecConfiguration(_video!, 5), CodecConfiguration(_audio!, 2));
                }
                catch (Exception exception)
                {
                    throw new ObsRtmpConsumerException(exception);
                }

                _bootstrapPublished = true;
            }
            else
            {
                await PublishFlvBootstrapAsync(cancellationToken).ConfigureAwait(false);
                await FlushPendingMediaForDualTrackAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        if (tag is not null)
        {
            await PublishAsync(tag, 0x61746164, cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask<byte[]?> AcceptExAudioAsync(
        RtmpMessage message,
        byte[] bytes,
        CancellationToken cancellationToken)
    {
        if (encodedConsumer is not null)
        {
            throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.MediaPacket,
                ObsRtmpRejectionReason.UnsupportedAudioPacket, "Unsupported Enhanced RTMP audio packet.");
        }

        if (!EnhancedFlvHeaderParser.TryParseExAudioHeader(bytes, out var header) ||
            !EnhancedFlvHeaderParser.TryValidateMultitrackAudioFourCcs(bytes, header))
        {
            var stage = header.IsSequenceHeader
                ? ObsRtmpRejectionStage.AacSequenceHeader
                : ObsRtmpRejectionStage.MediaPacket;
            throw ObsRtmpRejection.Create(stage,
                ObsRtmpRejectionReason.UnsupportedAudioPacket, "Unsupported Enhanced RTMP audio packet.");
        }

        if (header.IsSequenceHeader)
        {
            if (!header.IsMultitrack && bytes.Length <= header.PayloadOffset)
            {
                throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.AacSequenceHeader,
                    ObsRtmpRejectionReason.UnsupportedAudioPacket, "Empty Enhanced RTMP audio sequence header.");
            }

            if (_bootstrapPublished && _audio is null)
            {
                throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.FlvBootstrap,
                    ObsRtmpRejectionReason.CodecReplacement, "Midstream audio configuration after video-only bootstrap is unsupported.");
            }

            RetainTrackSequenceHeader(
                ref _audio,
                ref _primaryAudioTrackId,
                _extraAudioTrackConfigs,
                header.TrackId,
                CreateTag(8, message.Timestamp, bytes));
            return null;
        }

        if (header.IsMultichannelConfig)
        {
            if (!header.IsMultitrack && bytes.Length <= header.PayloadOffset)
            {
                throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.MediaPacket,
                    ObsRtmpRejectionReason.UnsupportedAudioPacket, "Empty Enhanced RTMP audio multichannel config.");
            }

            var configTag = CreateTag(8, message.Timestamp, bytes);
            Retain(ref _audioMultichannelConfig, configTag);
            return _bootstrapPublished ? configTag : null;
        }

        if (header.IsSequenceEnd)
        {
            return _mediaStarted ? CreateTag(8, message.Timestamp, bytes) : null;
        }

        if (!header.IsMultitrack && bytes.Length <= header.PayloadOffset)
        {
            throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.MediaPacket,
                ObsRtmpRejectionReason.UnsupportedAudioPacket, "Empty Enhanced RTMP audio frame.");
        }

        var becameImplicitlyConfigured = false;
        if (!HasAudioTrack)
        {
            if (!header.IsMultitrack && EnhancedFlvHeaderParser.AudioFourCcAllowsImplicitSequenceStart(header.FourCc))
            {
                if (_bootstrapPublished)
                {
                    throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.FlvBootstrap,
                        ObsRtmpRejectionReason.CodecReplacement, "Midstream audio configuration after video-only bootstrap is unsupported.");
                }

                _audioConfiguredWithoutHeader = true;
                becameImplicitlyConfigured = true;
            }
            else
            {
                throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.MediaPacket,
                    ObsRtmpRejectionReason.MissingAudioConfiguration, "Enhanced RTMP audio sequence header is required before media.");
            }
        }

        if (!_bootstrapPublished && !HasVideoTrack)
        {
            await BufferOrFlushSingleTrackAsync(
                new(8, message.Timestamp, bytes.ToArray(), IsVideoKeyframeIdr: false, IsVideoEndMarker: false),
                cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (becameImplicitlyConfigured && !_bootstrapPublished)
        {
            // 直後のブートストラップ発行とデュアルトラックフラッシュで順序・IDR 待ちを一貫処理する。
            _pendingMedia.Add(new(8, message.Timestamp, bytes.ToArray(), IsVideoKeyframeIdr: false, IsVideoEndMarker: false));
            _pendingMediaBytes += bytes.Length;
            return null;
        }

        return _mediaStarted ? PublishMedia(message) : null;
    }

    private async ValueTask<byte[]?> AcceptExVideoAsync(
        RtmpMessage message,
        byte[] bytes,
        CancellationToken cancellationToken)
    {
        if (_videoEnded || encodedConsumer is not null ||
            !EnhancedFlvHeaderParser.TryParseExVideoHeader(bytes, out var header))
        {
            throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.MediaPacket,
                ObsRtmpRejectionReason.UnsupportedVideoPacket, "Unsupported Enhanced RTMP video packet.");
        }

        if (header.IsCommand)
        {
            return null;
        }

        if (!EnhancedFlvHeaderParser.TryValidateMultitrackVideoFourCcs(bytes, header))
        {
            var stage = header.IsSequenceHeader
                ? ObsRtmpRejectionStage.AvcSequenceHeader
                : ObsRtmpRejectionStage.MediaPacket;
            throw ObsRtmpRejection.Create(stage,
                ObsRtmpRejectionReason.UnsupportedVideoPacket, "Unsupported Enhanced RTMP video FourCC.");
        }

        if (header.IsSequenceHeader)
        {
            if (!header.IsMultitrack && bytes.Length <= header.PayloadOffset)
            {
                throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.AvcSequenceHeader,
                    ObsRtmpRejectionReason.UnsupportedVideoPacket, "Empty Enhanced RTMP video sequence header.");
            }

            if (_bootstrapPublished && !HasVideoTrack)
            {
                throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.FlvBootstrap,
                    ObsRtmpRejectionReason.CodecReplacement, "Midstream video configuration after audio-only bootstrap is unsupported.");
            }

            RetainTrackSequenceHeader(
                ref _video,
                ref _primaryVideoTrackId,
                _extraVideoTrackConfigs,
                header.TrackId,
                CreateTag(9, message.Timestamp, bytes));
            return null;
        }

        if (header.IsMetadata)
        {
            if (!header.IsMultitrack && bytes.Length <= header.PayloadOffset)
            {
                throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.MediaPacket,
                    ObsRtmpRejectionReason.UnsupportedVideoPacket, "Empty Enhanced RTMP video metadata.");
            }

            var metadataTag = CreateTag(9, message.Timestamp, bytes);
            Retain(ref _videoMetadata, metadataTag);
            return _bootstrapPublished ? metadataTag : null;
        }

        if (!HasVideoTrack)
        {
            throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.MediaPacket,
                ObsRtmpRejectionReason.MissingVideoConfiguration, "Enhanced RTMP video sequence header is required before media.");
        }

        if (header.IsSequenceEnd)
        {
            _videoEnded = true;
            if (!_bootstrapPublished && !HasAudioTrack && _pendingMedia.Count > 0)
            {
                await BufferOrFlushSingleTrackAsync(
                    new(9, message.Timestamp, bytes.ToArray(), IsVideoKeyframeIdr: false, IsVideoEndMarker: true),
                    cancellationToken).ConfigureAwait(false);
                return null;
            }

            return _mediaStarted ? CreateTag(9, message.Timestamp, bytes) : null;
        }

        if (!header.IsMultitrack)
        {
            var minimumPayloadBytes = header.PacketType == EnhancedVideoPacketType.CodedFrames &&
                EnhancedFlvHeaderParser.VideoFourCcUsesCompositionTimeOffset(header.FourCc)
                ? 4
                : 1;
            if (bytes.Length - header.PayloadOffset < minimumPayloadBytes)
            {
                throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.MediaPacket,
                    ObsRtmpRejectionReason.UnsupportedVideoPacket, "Truncated Enhanced RTMP video frame.");
            }
        }

        var isKeyframe = header.IsKeyFrame;
        if (!_bootstrapPublished && !HasAudioTrack)
        {
            if (_pendingMedia.Count > 0 || isKeyframe)
            {
                await BufferOrFlushSingleTrackAsync(
                    new(9, message.Timestamp, bytes.ToArray(), isKeyframe, IsVideoEndMarker: false),
                    cancellationToken).ConfigureAwait(false);
            }

            return null;
        }

        if (_bootstrapPublished && (_mediaStarted || isKeyframe))
        {
            _mediaStarted = true;
            return PublishMedia(message, isKeyframe);
        }

        return null;
    }

    private async ValueTask PublishFlvBootstrapAsync(CancellationToken cancellationToken)
    {
        var flags = (byte)((HasAudioTrack ? 0x04 : 0) | (HasVideoTrack ? 0x01 : 0));
        var extraBytes = _extraVideoTrackConfigs.Sum(static item => item.Tag.Length) +
            _extraAudioTrackConfigs.Sum(static item => item.Tag.Length);
        var head = new byte[
            13 + (_metadata?.Length ?? 0) + (_video?.Length ?? 0) + (_videoMetadata?.Length ?? 0) +
            (_audio?.Length ?? 0) + (_audioMultichannelConfig?.Length ?? 0) + extraBytes];
        byte[] header = [0x46, 0x4C, 0x56, 1, flags, 0, 0, 0, 9, 0, 0, 0, 0];
        header.CopyTo(head, 0);
        var offset = 13;
        // The existing managed FLV parser creates its session at the AAC
        // sequence header, after observing AVC. Canonicalize this order
        // regardless of the order OBS sent the configurations.
        foreach (var bootstrap in new[] { _metadata, _video })
        {
            if (bootstrap is not null)
            {
                bootstrap.CopyTo(head, offset);
                offset += bootstrap.Length;
            }
        }

        foreach (var (_, extraVideoTag) in _extraVideoTrackConfigs)
        {
            extraVideoTag.CopyTo(head, offset);
            offset += extraVideoTag.Length;
        }

        foreach (var bootstrap in new[] { _videoMetadata, _audio })
        {
            if (bootstrap is not null)
            {
                bootstrap.CopyTo(head, offset);
                offset += bootstrap.Length;
            }
        }

        foreach (var (_, extraAudioTag) in _extraAudioTrackConfigs)
        {
            extraAudioTag.CopyTo(head, offset);
            offset += extraAudioTag.Length;
        }

        if (_audioMultichannelConfig is not null)
        {
            _audioMultichannelConfig.CopyTo(head, offset);
        }

        await PublishAsync(head, 0x64616568, cancellationToken).ConfigureAwait(false);
        _bootstrapPublished = true;
    }

    public async ValueTask CompleteAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_bootstrapPublished || _pendingMedia.Count == 0 || encodedConsumer is not null)
        {
            return;
        }

        await PublishSingleTrackPendingAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask BufferOrFlushSingleTrackAsync(
        PendingMediaPacket entry,
        CancellationToken cancellationToken)
    {
        _pendingMedia.Add(entry);
        _pendingMediaBytes += entry.Payload.Length;

        var spanMs = Math.Max(0, unchecked((int)(entry.Timestamp - _pendingMedia[0].Timestamp)));
        if (_pendingMedia.Count >= options.SingleTrackWaitMaxPackets ||
            _pendingMediaBytes >= EffectiveSingleTrackWaitMaxBytes ||
            spanMs >= options.SingleTrackWaitMaxSpanMs ||
            entry.IsVideoEndMarker)
        {
            await PublishSingleTrackPendingAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask PublishSingleTrackPendingAsync(CancellationToken cancellationToken)
    {
        var pending = _pendingMedia.ToArray();
        _pendingMedia.Clear();
        _pendingMediaBytes = 0;

        await PublishFlvBootstrapAsync(cancellationToken).ConfigureAwait(false);
        _mediaStarted = true;
        foreach (var item in pending)
        {
            var tag = CreateTag(item.Type, item.Timestamp, item.Payload);
            await PublishAsync(tag, 0x61746164, cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask FlushPendingMediaForDualTrackAsync(CancellationToken cancellationToken)
    {
        if (_pendingMedia.Count == 0)
        {
            return;
        }

        var pending = _pendingMedia.ToArray();
        _pendingMedia.Clear();
        _pendingMediaBytes = 0;

        foreach (var item in pending)
        {
            if (item.IsVideoEndMarker)
            {
                if (_mediaStarted)
                {
                    var endTag = CreateTag(9, item.Timestamp, item.Payload);
                    await PublishAsync(endTag, 0x61746164, cancellationToken).ConfigureAwait(false);
                }
                continue;
            }

            if (!_mediaStarted)
            {
                if (item.Type == 9 && item.IsVideoKeyframeIdr)
                {
                    _mediaStarted = true;
                }
                else
                {
                    // ADR-0491: 両トラック構成では最初の IDR 到達前の初期音声・非 IDR 映像をドロップする。
                    continue;
                }
            }

            var tag = CreateTag(item.Type, item.Timestamp, item.Payload);
            await PublishAsync(tag, 0x61746164, cancellationToken).ConfigureAwait(false);
        }
    }

    private static ReadOnlySpan<byte> CodecConfiguration(byte[] tag, int codecHeaderBytes) =>
        tag.AsSpan(11 + codecHeaderBytes, tag.Length - 15 - codecHeaderBytes);

    private byte[]? PublishMedia(RtmpMessage message, bool isIdr = false)
    {
        if (encodedConsumer is null)
        {
            return CreateTag(message.Type, message.Timestamp, message.Payload);
        }

        var bytes = message.Payload.AsSpan();
        try
        {
            if (message.Type == 8)
            {
                encodedConsumer.AcceptAudio(message.Timestamp, bytes[2..]);
            }
            else
            {
                var compositionTime = (unchecked((sbyte)bytes[2]) << 16) | (bytes[3] << 8) | bytes[4];
                encodedConsumer.AcceptVideo(message.Timestamp, compositionTime, isIdr, bytes[5..]);
            }
        }
        catch (Exception exception)
        {
            throw new ObsRtmpConsumerException(exception);
        }

        return null;
    }

    private void RetainTrackSequenceHeader(
        ref byte[]? primary,
        ref byte? primaryTrackId,
        List<(byte TrackId, byte[] Tag)> extras,
        byte? trackId,
        byte[] tag)
    {
        if (primary is null)
        {
            RetainConfiguration(ref primary, tag);
            primaryTrackId = trackId;
            return;
        }

        if (trackId is null || primaryTrackId == trackId)
        {
            RetainConfiguration(ref primary, tag);
            return;
        }

        var existingIndex = extras.FindIndex(item => item.TrackId == trackId.Value);
        if (existingIndex >= 0)
        {
            var existing = extras[existingIndex].Tag;
            if (!existing.AsSpan(11, existing.Length - 15).SequenceEqual(tag.AsSpan(11, tag.Length - 15)))
            {
                throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.FlvBootstrap,
                    ObsRtmpRejectionReason.CodecReplacement, "Midstream codec replacement is unsupported.");
            }

            return;
        }

        if (_bootstrapPublished)
        {
            throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.FlvBootstrap,
                ObsRtmpRejectionReason.CodecReplacement, "Midstream codec replacement is unsupported.");
        }

        EnsureBootstrapBudget(tag.Length);
        extras.Add((trackId.Value, tag));
    }

    private void RetainConfiguration(ref byte[]? retained, byte[] tag)
    {
        if (retained is not null)
        {
            if (!retained.AsSpan(11, retained.Length - 15).SequenceEqual(tag.AsSpan(11, tag.Length - 15)))
            {
                throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.FlvBootstrap,
                    ObsRtmpRejectionReason.CodecReplacement, "Midstream codec replacement is unsupported.");
            }

            return;
        }

        Retain(ref retained, tag);
    }

    private void Retain(ref byte[]? retained, byte[] tag)
    {
        EnsureBootstrapBudget(tag.Length - (retained?.Length ?? 0));
        retained = tag;
    }

    private void EnsureBootstrapBudget(int additionalBytes)
    {
        var extraLength = _extraVideoTrackConfigs.Sum(static item => item.Tag.Length) +
            _extraAudioTrackConfigs.Sum(static item => item.Tag.Length);
        var length = 13 + (_audio?.Length ?? 0) + (_video?.Length ?? 0) +
            (_metadata?.Length ?? 0) + (_videoMetadata?.Length ?? 0) +
            (_audioMultichannelConfig?.Length ?? 0) + extraLength + additionalBytes;
        if (length > options.MaximumBootstrapBytes)
        {
            throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.FlvBootstrap,
                ObsRtmpRejectionReason.BootstrapSizeLimit, "FLV bootstrap exceeds its budget.");
        }
    }

    private async ValueTask PublishAsync(byte[] bytes, uint type, CancellationToken cancellationToken)
    {
        if (ByteCount > long.MaxValue - bytes.Length)
        {
            throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.FlvBootstrap,
                ObsRtmpRejectionReason.PositionLimit, "The 64-bit PCP stream position budget is exhausted.");
        }

        for (var offset = 0; offset < bytes.Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(options.MaximumPacketBytes, bytes.Length - offset);
            // PCP の 32bit pos（WirePosition）は 4GB 到達時に正常にラップアラウンドし、
            // 64bit StreamPosition（ByteCount）は単調増加を維持する。
            var packet = new PcpChannelPacket(
                channelId, sessionId, PacketCount, type, unchecked((uint)ByteCount), ByteCount,
                bytes.AsMemory(offset, count), discontinuity: null);
            try
            {
                await consumer!.ConsumeAsync(packet, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                throw new ObsRtmpConsumerException(exception);
            }

            PacketCount++;
            ByteCount += count;
            offset += count;
        }
    }

    internal static byte[] CreateTag(byte type, uint timestamp, ReadOnlySpan<byte> payload)
    {
        var bytes = new byte[15 + payload.Length];
        bytes[0] = type;
        RtmpChunkReader.WriteUInt24(bytes.AsSpan(1), (uint)payload.Length);
        RtmpChunkReader.WriteUInt24(bytes.AsSpan(4), timestamp);
        bytes[7] = (byte)(timestamp >> 24);
        payload.CopyTo(bytes.AsSpan(11));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(11 + payload.Length), (uint)(11 + payload.Length));
        return bytes;
    }

    private static void ValidateAac(ReadOnlySpan<byte> bytes)
    {
        if (!AacLcAudioSpecificConfigParser.TryParse(bytes, out var sampleRate, out var channels, out var shortFrame) ||
            channels is not (1 or 2) || shortFrame ||
            sampleRate is not (96_000 or 88_200 or 64_000 or 48_000 or 44_100 or 32_000 or
                24_000 or 22_050 or 16_000 or 12_000 or 11_025 or 8_000 or 7_350))
        {
            throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.AacSequenceHeader,
                ObsRtmpRejectionReason.UnsupportedAudioSpecificConfig, "Unsupported AAC-LC configuration.");
        }
    }

    private static int ValidateAvc(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 7 || bytes[0] != 1 ||
            (bytes[4] & 0xFC) != 0xFC || (bytes[5] & 0xE0) != 0xE0 ||
            (bytes[4] & 3) == 2)
        {
            throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.AvcSequenceHeader,
                ObsRtmpRejectionReason.InvalidAvcConfiguration, "Invalid AVCDecoderConfigurationRecord.");
        }

        var offset = 6;
        ReadParameterSets(bytes, ref offset, bytes[5] & 31, 7, required: true);
        if (offset == bytes.Length)
        {
            throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.AvcSequenceHeader,
                ObsRtmpRejectionReason.MissingAvcParameterSets, "AVC picture parameter sets are missing.");
        }

        var pictureCount = bytes[offset++];
        ReadParameterSets(bytes, ref offset, pictureCount, 8, required: true);
        if (offset < bytes.Length)
        {
            if (bytes[1] is not (100 or 110 or 122 or 144) || bytes.Length - offset < 4 ||
                (bytes[offset] & 0xFC) != 0xFC ||
                (bytes[offset + 1] & 0xF8) != 0xF8 ||
                (bytes[offset + 2] & 0xF8) != 0xF8)
            {
                throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.AvcSequenceHeader,
                    ObsRtmpRejectionReason.UnsupportedAvcConfigurationExtension, "Unsupported AVC configuration extension.");
            }

            var count = bytes[offset + 3];
            offset += 4;
            ReadParameterSets(bytes, ref offset, count, 13, required: false);
        }

        if (offset != bytes.Length)
        {
            throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.AvcSequenceHeader,
                ObsRtmpRejectionReason.TrailingAvcConfigurationBytes, "Trailing AVC configuration bytes.");
        }

        return (bytes[4] & 3) + 1;
    }

    private static void ReadParameterSets(
        ReadOnlySpan<byte> bytes, ref int offset, int count, int type, bool required)
    {
        if (required && count == 0)
        {
            throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.AvcSequenceHeader,
                ObsRtmpRejectionReason.MissingAvcParameterSets, "AVC parameter sets are missing.");
        }

        for (var i = 0; i < count; i++)
        {
            if (bytes.Length - offset < 2)
            {
                throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.AvcSequenceHeader,
                    ObsRtmpRejectionReason.TruncatedAvcParameterSet, "Truncated AVC parameter set length.");
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes[offset..]);
            offset += 2;
            if (length == 0 || length > bytes.Length - offset ||
                (bytes[offset] & 0x80) != 0 || (bytes[offset] & 31) != type)
            {
                throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.AvcSequenceHeader,
                    ObsRtmpRejectionReason.InvalidAvcParameterSet, "Invalid AVC parameter set.");
            }

            offset += length;
        }
    }

    private bool ValidateNalus(ReadOnlySpan<byte> bytes)
    {
        var idr = false;
        var count = 0;
        while (!bytes.IsEmpty)
        {
            if (++count > 4096 || bytes.Length <= _nalLengthBytes)
            {
                throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.MediaPacket,
                    ObsRtmpRejectionReason.InvalidNaluLength, "Invalid AVC NALU lengths.");
            }

            uint length = 0;
            for (var i = 0; i < _nalLengthBytes; i++)
            {
                length = (length << 8) | bytes[i];
            }

            bytes = bytes[_nalLengthBytes..];
            if (length == 0 || length > bytes.Length ||
                (bytes[0] & 0x80) != 0 || (bytes[0] & 31) is 0 or >= 24)
            {
                throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.MediaPacket,
                    ObsRtmpRejectionReason.InvalidNaluBody, "Invalid AVC NALU body.");
            }

            idr |= (bytes[0] & 31) == 5;
            bytes = bytes[(int)length..];
        }

        if (count == 0)
        {
            throw ObsRtmpRejection.Create(ObsRtmpRejectionStage.MediaPacket,
                ObsRtmpRejectionReason.EmptyNaluMessage, "Empty AVC NALU message.");
        }

        return idr;
    }
}

internal sealed class ObsRtmpConsumerException(Exception innerException)
    : Exception("The RTMP media consumer rejected publication.", innerException);
