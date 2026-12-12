using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

namespace PeerCast.Nova.Core.Media;

/// <summary>Enhanced Video タグの PacketType。</summary>
public enum EnhancedVideoPacketType : byte
{
    SequenceStart = 0,
    CodedFrames = 1,
    SequenceEnd = 2,
    CodedFramesX = 3,
    Metadata = 4,
    Mpeg2TsSequenceStart = 5,
    Multitrack = 6,
    [SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Enhanced RTMP v2 specification uses ModEx.")]
    ModEx = 7,
}

/// <summary>Enhanced Video タグの FrameType。</summary>
public enum EnhancedVideoFrameType : byte
{
    KeyFrame = 1,
    InterFrame = 2,
    DisposableInterFrame = 3,
    GeneratedKeyFrame = 4,
    Command = 5,
}

/// <summary>Enhanced Audio タグの PacketType。</summary>
public enum EnhancedAudioPacketType : byte
{
    SequenceStart = 0,
    CodedFrames = 1,
    SequenceEnd = 2,
    MultichannelConfig = 4,
    Multitrack = 5,
    [SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Enhanced RTMP v2 specification uses ModEx.")]
    ModEx = 7,
}

/// <summary>Enhanced RTMP v2 の Multitrack 形式。</summary>
public enum EnhancedMultitrackType : byte
{
    OneTrack = 0,
    ManyTracks = 1,
    ManyTracksManyCodecs = 2,
}

/// <summary>Enhanced RTMP v2 connect コマンドの FourCC 機能フラグ。</summary>
[Flags]
public enum EnhancedRtmpFourCcInfoMask
{
    None = 0x00,
    CanDecode = 0x01,
    CanEncode = 0x02,
    CanForward = 0x04,
}

/// <summary>Enhanced RTMP v2 connect コマンドの拡張機能ビットマスク。</summary>
[Flags]
public enum EnhancedRtmpCapsExMask
{
    None = 0x00,
    Reconnect = 0x01,
    Multitrack = 0x02,
    [SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Enhanced RTMP v2 specification uses ModEx.")]
    ModEx = 0x04,
    TimestampNanoOffset = 0x08,
}

/// <summary>Enhanced Video タグヘッダの解析結果。</summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Enhanced RTMP v2 specification uses ModEx.")]
public readonly record struct EnhancedVideoHeaderInfo(
    EnhancedVideoFrameType FrameType,
    EnhancedVideoPacketType PacketType,
    bool IsMultitrack,
    EnhancedMultitrackType? MultitrackType,
    bool HasModEx,
    bool IsCommand,
    uint FourCc,
    byte? TrackId,
    int PayloadOffset)
{
    public bool IsSequenceHeader =>
        !IsCommand && PacketType is EnhancedVideoPacketType.SequenceStart or EnhancedVideoPacketType.Mpeg2TsSequenceStart;

    public bool IsMetadata =>
        !IsCommand && PacketType == EnhancedVideoPacketType.Metadata;

    public bool IsSequenceEnd =>
        !IsCommand && PacketType == EnhancedVideoPacketType.SequenceEnd;

    public bool IsMediaFrame =>
        !IsCommand && PacketType is EnhancedVideoPacketType.CodedFrames or EnhancedVideoPacketType.CodedFramesX;

    public bool IsKeyFrame =>
        IsMediaFrame && FrameType is EnhancedVideoFrameType.KeyFrame or EnhancedVideoFrameType.GeneratedKeyFrame;
}

/// <summary>Enhanced Audio タグヘッダの解析結果。</summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Enhanced RTMP v2 specification uses ModEx.")]
public readonly record struct EnhancedAudioHeaderInfo(
    EnhancedAudioPacketType PacketType,
    bool IsMultitrack,
    EnhancedMultitrackType? MultitrackType,
    bool HasModEx,
    uint FourCc,
    byte? TrackId,
    int PayloadOffset)
{
    public bool IsSequenceHeader =>
        PacketType == EnhancedAudioPacketType.SequenceStart;

    public bool IsMultichannelConfig =>
        PacketType == EnhancedAudioPacketType.MultichannelConfig;

    public bool IsSequenceEnd =>
        PacketType == EnhancedAudioPacketType.SequenceEnd;

    public bool IsMediaFrame =>
        PacketType == EnhancedAudioPacketType.CodedFrames;
}

/// <summary>
/// Enhanced RTMP v2 / Enhanced FLV の Video・Audio タグヘッダを解析する共通パーサー。
/// </summary>
public static class EnhancedFlvHeaderParser
{
    private const int MaxModExChainCount = 16;

    // 映像 FourCC（ビッグエンディアン）
    public const uint FourCcVp08 = 0x76703038; // "vp08"
    public const uint FourCcVp09 = 0x76703039; // "vp09"
    public const uint FourCcAv01 = 0x61763031; // "av01"
    public const uint FourCcAvc1 = 0x61766331; // "avc1"
    public const uint FourCcHvc1 = 0x68766331; // "hvc1"
    public const uint FourCcVvc1 = 0x76766331; // "vvc1"

    // 音声 FourCC（ビッグエンディアン）
    public const uint FourCcAc3 = 0x61632D33;  // "ac-3"
    public const uint FourCcEc3 = 0x65632D33;  // "ec-3"
    public const uint FourCcOpus = 0x4F707573; // "Opus"
    public const uint FourCcMp3 = 0x2E6D7033;  // ".mp3"
    public const uint FourCcFlac = 0x664C6143; // "fLaC"
    public const uint FourCcMp4a = 0x6D703461; // "mp4a"

    /// <summary>PeerCastStation 9.0.0 互換の対応映像 FourCC 一覧。</summary>
    public static IReadOnlyList<string> SupportedVideoFourCcs { get; } =
        ["vp08", "vp09", "av01", "avc1", "hvc1", "vvc1"];

    /// <summary>PeerCastStation 9.0.0 互換の対応音声 FourCC 一覧。</summary>
    public static IReadOnlyList<string> SupportedAudioFourCcs { get; } =
        ["ac-3", "ec-3", "Opus", ".mp3", "fLaC", "mp4a"];

    /// <summary>FLV Video タグボディが Enhanced Video ヘッダかどうかを判定する。</summary>
    public static bool IsExVideoHeader(ReadOnlySpan<byte> body) =>
        body.Length >= 1 && (body[0] & 0x80) != 0;

    /// <summary>FLV Audio タグボディが Enhanced Audio ヘッダかどうかを判定する。</summary>
    public static bool IsExAudioHeader(ReadOnlySpan<byte> body) =>
        body.Length >= 1 && (body[0] >> 4) == 9;

    /// <summary>既知の映像 FourCC かどうかを判定する。</summary>
    public static bool IsKnownVideoFourCc(uint fourCc) => fourCc is
        FourCcVp08 or FourCcVp09 or FourCcAv01 or FourCcAvc1 or FourCcHvc1 or FourCcVvc1;

    /// <summary>既知の音声 FourCC かどうかを判定する。</summary>
    public static bool IsKnownAudioFourCc(uint fourCc) => fourCc is
        FourCcAc3 or FourCcEc3 or FourCcOpus or FourCcMp3 or FourCcFlac or FourCcMp4a;

    /// <summary>SequenceStart なしで CodedFrames を送出できる音声 FourCC かどうかを判定する。</summary>
    public static bool AudioFourCcAllowsImplicitSequenceStart(uint fourCc) => fourCc is
        FourCcMp3 or FourCcAc3 or FourCcEc3;

    /// <summary>CodedFrames で 3 バイト符号付き CompositionTimeOffset を持つ映像 FourCC かどうかを判定する。</summary>
    public static bool VideoFourCcUsesCompositionTimeOffset(uint fourCc) => fourCc is
        FourCcAvc1 or FourCcHvc1 or FourCcVvc1;

    /// <summary>Enhanced Video タグヘッダを解析する。</summary>
    public static bool TryParseExVideoHeader(ReadOnlySpan<byte> body, out EnhancedVideoHeaderInfo info)
    {
        info = default;
        if (!IsExVideoHeader(body))
        {
            return false;
        }

        var frameType = (EnhancedVideoFrameType)((body[0] >> 4) & 0x07);
        var rawPacketType = (byte)(body[0] & 0x0F);
        var offset = 1;

        if (!TrySkipModEx(body, (byte)EnhancedVideoPacketType.ModEx, ref offset, ref rawPacketType, out var hasModEx))
        {
            return false;
        }

        var packetType = (EnhancedVideoPacketType)rawPacketType;
        if (packetType != EnhancedVideoPacketType.Metadata && frameType == EnhancedVideoFrameType.Command)
        {
            if (body.Length - offset < 1)
            {
                return false;
            }

            info = new EnhancedVideoHeaderInfo(
                frameType,
                packetType,
                IsMultitrack: false,
                MultitrackType: null,
                hasModEx,
                IsCommand: true,
                FourCc: 0,
                TrackId: null,
                PayloadOffset: offset);
            return true;
        }

        if (packetType != EnhancedVideoPacketType.Metadata &&
            frameType is < EnhancedVideoFrameType.KeyFrame or > EnhancedVideoFrameType.Command)
        {
            return false;
        }

        if (packetType == EnhancedVideoPacketType.Multitrack)
        {
            if (offset >= body.Length)
            {
                return false;
            }

            var mtByte = body[offset++];
            var mtType = (EnhancedMultitrackType)(mtByte >> 4);
            var innerType = (EnhancedVideoPacketType)(mtByte & 0x0F);
            if (innerType is < EnhancedVideoPacketType.SequenceStart or > EnhancedVideoPacketType.Mpeg2TsSequenceStart)
            {
                return false;
            }

            if (!TryParseMultitrackBody(body, mtType, ref offset, out var fourCc, out var trackId, out var payloadOffset))
            {
                return false;
            }

            info = new EnhancedVideoHeaderInfo(
                frameType,
                innerType,
                IsMultitrack: true,
                mtType,
                hasModEx,
                IsCommand: false,
                fourCc,
                trackId,
                payloadOffset);
            return true;
        }

        if (packetType is < EnhancedVideoPacketType.SequenceStart or > EnhancedVideoPacketType.Mpeg2TsSequenceStart)
        {
            return false;
        }

        if (body.Length - offset < 4)
        {
            return false;
        }

        var singleFourCc = BinaryPrimitives.ReadUInt32BigEndian(body.Slice(offset, 4));
        offset += 4;
        info = new EnhancedVideoHeaderInfo(
            frameType,
            packetType,
            IsMultitrack: false,
            MultitrackType: null,
            hasModEx,
            IsCommand: false,
            singleFourCc,
            TrackId: null,
            PayloadOffset: offset);
        return true;
    }

    /// <summary>Enhanced Audio タグヘッダを解析する。</summary>
    public static bool TryParseExAudioHeader(ReadOnlySpan<byte> body, out EnhancedAudioHeaderInfo info)
    {
        info = default;
        if (!IsExAudioHeader(body))
        {
            return false;
        }

        var rawPacketType = (byte)(body[0] & 0x0F);
        var offset = 1;

        if (!TrySkipModEx(body, (byte)EnhancedAudioPacketType.ModEx, ref offset, ref rawPacketType, out var hasModEx))
        {
            return false;
        }

        var packetType = (EnhancedAudioPacketType)rawPacketType;
        if (packetType == EnhancedAudioPacketType.Multitrack)
        {
            if (offset >= body.Length)
            {
                return false;
            }

            var mtByte = body[offset++];
            var mtType = (EnhancedMultitrackType)(mtByte >> 4);
            var innerType = (EnhancedAudioPacketType)(mtByte & 0x0F);
            if (!IsSupportedAudioInnerPacketType(innerType))
            {
                return false;
            }

            if (!TryParseMultitrackBody(body, mtType, ref offset, out var fourCc, out var trackId, out var payloadOffset))
            {
                return false;
            }

            info = new EnhancedAudioHeaderInfo(
                innerType,
                IsMultitrack: true,
                mtType,
                hasModEx,
                fourCc,
                trackId,
                payloadOffset);
            return true;
        }

        if (!IsSupportedAudioInnerPacketType(packetType))
        {
            return false;
        }

        if (body.Length - offset < 4)
        {
            return false;
        }

        var singleFourCc = BinaryPrimitives.ReadUInt32BigEndian(body.Slice(offset, 4));
        offset += 4;
        info = new EnhancedAudioHeaderInfo(
            packetType,
            IsMultitrack: false,
            MultitrackType: null,
            hasModEx,
            singleFourCc,
            TrackId: null,
            PayloadOffset: offset);
        return true;
    }

    /// <summary>Enhanced Video ヘッダ（Multitrack 含む）の全 FourCC が既知の映像コーデックかを検証する。</summary>
    public static bool TryValidateMultitrackVideoFourCcs(ReadOnlySpan<byte> body, in EnhancedVideoHeaderInfo info) =>
        info.IsCommand || TryValidateFourCcs(body, info.IsMultitrack, info.MultitrackType, info.FourCc, info.PayloadOffset, isVideo: true);

    /// <summary>Enhanced Audio ヘッダ（Multitrack 含む）の全 FourCC が既知の音声コーデックかを検証する。</summary>
    public static bool TryValidateMultitrackAudioFourCcs(ReadOnlySpan<byte> body, in EnhancedAudioHeaderInfo info) =>
        TryValidateFourCcs(body, info.IsMultitrack, info.MultitrackType, info.FourCc, info.PayloadOffset, isVideo: false);

    private static bool IsSupportedAudioInnerPacketType(EnhancedAudioPacketType packetType) => packetType is
        EnhancedAudioPacketType.SequenceStart or
        EnhancedAudioPacketType.CodedFrames or
        EnhancedAudioPacketType.SequenceEnd or
        EnhancedAudioPacketType.MultichannelConfig;

    private static bool TrySkipModEx(
        ReadOnlySpan<byte> body,
        byte modExPacketType,
        ref int offset,
        ref byte rawPacketType,
        out bool hasModEx)
    {
        hasModEx = false;
        var chainCount = 0;
        while (rawPacketType == modExPacketType)
        {
            if (++chainCount > MaxModExChainCount || offset >= body.Length)
            {
                return false;
            }

            hasModEx = true;
            int modExDataSize = body[offset++] + 1;
            if (modExDataSize == 256)
            {
                if (body.Length - offset < 2)
                {
                    return false;
                }

                modExDataSize = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(offset, 2)) + 1;
                offset += 2;
            }

            if (body.Length - offset < modExDataSize + 1)
            {
                return false;
            }

            offset += modExDataSize;
            rawPacketType = (byte)(body[offset++] & 0x0F);
        }

        return true;
    }

    private static bool TryParseMultitrackBody(
        ReadOnlySpan<byte> body,
        EnhancedMultitrackType mtType,
        ref int offset,
        out uint fourCc,
        out byte? trackId,
        out int payloadOffset)
    {
        fourCc = 0;
        trackId = null;
        payloadOffset = 0;

        switch (mtType)
        {
            case EnhancedMultitrackType.OneTrack:
                if (body.Length - offset < 5)
                {
                    return false;
                }

                fourCc = BinaryPrimitives.ReadUInt32BigEndian(body.Slice(offset, 4));
                trackId = body[offset + 4];
                offset += 5;
                payloadOffset = offset;
                return true;

            case EnhancedMultitrackType.ManyTracks:
                if (body.Length - offset < 4)
                {
                    return false;
                }

                fourCc = BinaryPrimitives.ReadUInt32BigEndian(body.Slice(offset, 4));
                offset += 4;
                payloadOffset = offset;
                return TryValidateTrackSlices(body[offset..], hasPerTrackFourCc: false, out _);

            case EnhancedMultitrackType.ManyTracksManyCodecs:
                payloadOffset = offset;
                return TryValidateTrackSlices(body[offset..], hasPerTrackFourCc: true, out fourCc);

            default:
                return false;
        }
    }

    private static bool TryValidateTrackSlices(
        ReadOnlySpan<byte> slices,
        bool hasPerTrackFourCc,
        out uint firstFourCc)
    {
        firstFourCc = 0;
        var offset = 0;
        var count = 0;
        var headerSize = hasPerTrackFourCc ? 8 : 4;

        while (offset < slices.Length)
        {
            if (slices.Length - offset < headerSize)
            {
                return false;
            }

            if (hasPerTrackFourCc)
            {
                var trackFourCc = BinaryPrimitives.ReadUInt32BigEndian(slices.Slice(offset, 4));
                if (count == 0)
                {
                    firstFourCc = trackFourCc;
                }

                offset += 4;
            }

            // trackId (1 byte) + sizeOfTrack (3 bytes, UI24 BE)
            var size = (slices[offset + 1] << 16) | (slices[offset + 2] << 8) | slices[offset + 3];
            offset += 4;
            if (slices.Length - offset < size)
            {
                return false;
            }

            offset += size;
            count++;
        }

        return count > 0 && offset == slices.Length;
    }

    private static bool TryValidateFourCcs(
        ReadOnlySpan<byte> body,
        bool isMultitrack,
        EnhancedMultitrackType? multitrackType,
        uint primaryFourCc,
        int payloadOffset,
        bool isVideo)
    {
        if (!isMultitrack || multitrackType is not EnhancedMultitrackType.ManyTracksManyCodecs)
        {
            return isVideo ? IsKnownVideoFourCc(primaryFourCc) : IsKnownAudioFourCc(primaryFourCc);
        }

        var slices = body[payloadOffset..];
        var offset = 0;
        while (offset < slices.Length)
        {
            if (slices.Length - offset < 8)
            {
                return false;
            }

            var trackFourCc = BinaryPrimitives.ReadUInt32BigEndian(slices.Slice(offset, 4));
            if (!(isVideo ? IsKnownVideoFourCc(trackFourCc) : IsKnownAudioFourCc(trackFourCc)))
            {
                return false;
            }

            var size = (slices[offset + 5] << 16) | (slices[offset + 6] << 8) | slices[offset + 7];
            offset += 8;
            if (slices.Length - offset < size)
            {
                return false;
            }

            offset += size;
        }

        return offset == slices.Length;
    }
}
