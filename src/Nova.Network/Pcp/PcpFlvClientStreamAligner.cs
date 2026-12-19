using System.Buffers.Binary;

namespace PeerCast.Nova.Network.Pcp;

/// <summary>
/// HTTP-FLV クライアント接続直後に、ライブチャンクが FLV タグの途中から始まっていても
/// 正規の FLV タグ先頭へ同期させてから送出するための軽量ステートマシン。
/// 一度タグ境界へロックすると以後はゼロコピーの完全パススルーへ移行する。
/// </summary>
internal sealed class PcpFlvClientStreamAligner
{
    private const int TagHeaderLength = 11;
    private const int PreviousTagSizeLength = 4;
    private const int MaxSyncTagDataSize = 2 * 1024 * 1024;
    private const int MaxResyncDiscardedBytes = 2 * 1024 * 1024;

    private bool _enabled;
    private bool _aligned = true;
    private int _skipRemaining;
    private byte[]? _partialTagHeader;
    private int _partialTagHeaderLength;
    private byte[]? _buffer;
    private int _bufferOffset;
    private int _bufferCount;
    private int _discardedBytes;

    internal void Configure(PcpFlvStreamAlignmentState state)
    {
        _enabled = state.Enabled;
        _aligned = !state.Enabled;
        _skipRemaining = Math.Max(0, state.SkipRemainingBytes);
        _partialTagHeaderLength = 0;
        _partialTagHeader = null;
        _buffer = null;
        _bufferOffset = 0;
        _bufferCount = 0;
        _discardedBytes = 0;

        if (!state.Enabled)
        {
            return;
        }

        if (state.PartialTagHeader is { Length: > 0 and < TagHeaderLength } partial)
        {
            _partialTagHeader = new byte[TagHeaderLength];
            partial.CopyTo(_partialTagHeader, 0);
            _partialTagHeaderLength = partial.Length;
        }
    }

    internal void ResetForDiscontinuity()
    {
        if (!_enabled)
        {
            return;
        }

        _aligned = false;
        _skipRemaining = 0;
        _partialTagHeader = null;
        _partialTagHeaderLength = 0;
        ClearBuffer();
        _discardedBytes = 0;
    }

    internal ReadOnlyMemory<byte> Process(ReadOnlyMemory<byte> incoming)
    {
        if (!_enabled || _aligned || incoming.IsEmpty)
        {
            return incoming;
        }

        var working = incoming;
        var span = working.Span;
        var consumed = 0;

        // ステップ A-1: 接続時点で FLV タグヘッダ（11B）の途中だった場合は残りヘッダを読み足してスキップ長を決定する。
        if (_partialTagHeaderLength > 0 && _partialTagHeader is not null)
        {
            var needed = TagHeaderLength - _partialTagHeaderLength;
            var take = Math.Min(needed, span.Length);
            span[..take].CopyTo(_partialTagHeader.AsSpan(_partialTagHeaderLength));
            _partialTagHeaderLength += take;
            consumed += take;

            if (_partialTagHeaderLength < TagHeaderLength)
            {
                return ReadOnlyMemory<byte>.Empty;
            }

            if (IsPlausibleTagHeader(_partialTagHeader, requireNonEmpty: false))
            {
                var dataSize = ReadUInt24(_partialTagHeader.AsSpan(1, 3));
                _skipRemaining = checked(dataSize + PreviousTagSizeLength);
                _partialTagHeader = null;
                _partialTagHeaderLength = 0;
            }
            else
            {
                // 上流が不正なヘッダ境界になっていた場合は、破棄せずバイトスキャン再同期（ステップ B）へ引き継ぐ。
                var fallback = new byte[TagHeaderLength + (span.Length - consumed)];
                _partialTagHeader.CopyTo(fallback, 0);
                span[consumed..].CopyTo(fallback.AsSpan(TagHeaderLength));
                _partialTagHeader = null;
                _partialTagHeaderLength = 0;
                working = fallback;
                span = working.Span;
                consumed = 0;
            }
        }

        // ステップ A-2: 既知の進行中 FLV タグの残骸（ボディ＋PreviousTagSize）をスキップする。
        if (_skipRemaining > 0)
        {
            var available = span.Length - consumed;
            if (available <= 0)
            {
                return ReadOnlyMemory<byte>.Empty;
            }

            var skip = Math.Min(_skipRemaining, available);
            _skipRemaining -= skip;
            consumed += skip;
            if (_skipRemaining > 0 || consumed >= span.Length)
            {
                return ReadOnlyMemory<byte>.Empty;
            }
        }

        var remainder = working[consumed..];
        if (remainder.IsEmpty)
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        // ステップ B: 正規 FLV タグ境界の検証およびバイトスキャン再同期。
        var wasBufferEmpty = _bufferCount == 0;
        AppendToBuffer(remainder.Span);

        var scanOffset = 0;
        while (scanOffset < _bufferCount)
        {
            var remaining = _bufferCount - scanOffset;
            if (remaining < TagHeaderLength)
            {
                break;
            }

            var candidate = _buffer.AsSpan(_bufferOffset + scanOffset, remaining);
            var requireNonEmpty = _discardedBytes > 0 || scanOffset > 0;
            if (!IsPlausibleTagHeader(candidate, requireNonEmpty))
            {
                scanOffset++;
                continue;
            }

            var tagType = candidate[0];
            var dataSize = ReadUInt24(candidate.Slice(1, 3));
            var totalTagLength = checked(TagHeaderLength + dataSize + PreviousTagSizeLength);

            if (remaining < totalTagLength)
            {
                // 映像タグで先頭 1 バイト目が明らかに FLV / Enhanced FLV 仕様外なら即座に偽候補として棄却する。
                if (tagType == 9 && remaining > TagHeaderLength && !IsPlausibleVideoBodyPrefix(candidate[TagHeaderLength]))
                {
                    scanOffset++;
                    continue;
                }

                break;
            }

            var previousTagSize = BinaryPrimitives.ReadUInt32BigEndian(
                candidate.Slice(TagHeaderLength + dataSize, PreviousTagSizeLength));
            if (previousTagSize != (uint)(TagHeaderLength + dataSize))
            {
                scanOffset++;
                continue;
            }

            if (tagType == 9 && dataSize >= 1 && !IsPlausibleVideoBodyPrefix(candidate[TagHeaderLength]))
            {
                scanOffset++;
                continue;
            }

            // 正規の FLV タグ境界へロック完了。以後はパススルーへ移行する。
            _aligned = true;
            if (wasBufferEmpty && scanOffset == 0 && consumed == 0)
            {
                ClearBuffer();
                return incoming;
            }

            var output = _buffer.AsSpan(_bufferOffset + scanOffset, remaining).ToArray();
            ClearBuffer();
            return output;
        }

        if (scanOffset > 0)
        {
            ConsumeBuffer(scanOffset);
            _discardedBytes += scanOffset;
        }

        // 異常なストリームで無限待機・OOM にならないよう上限を超えたらパススルーへフォールバックする。
        if (_discardedBytes >= MaxResyncDiscardedBytes)
        {
            _aligned = true;
            var fallbackOutput = _bufferCount > 0
                ? _buffer.AsSpan(_bufferOffset, _bufferCount).ToArray()
                : [];
            ClearBuffer();
            return fallbackOutput;
        }

        return ReadOnlyMemory<byte>.Empty;
    }

    private void AppendToBuffer(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return;
        }

        if (_buffer is null)
        {
            var initialCapacity = Math.Max(4096, bytes.Length);
            _buffer = new byte[initialCapacity];
            bytes.CopyTo(_buffer);
            _bufferOffset = 0;
            _bufferCount = bytes.Length;
            return;
        }

        var required = checked(_bufferCount + bytes.Length);
        if (_bufferOffset + required > _buffer.Length)
        {
            if (required <= _buffer.Length)
            {
                Buffer.BlockCopy(_buffer, _bufferOffset, _buffer, 0, _bufferCount);
                _bufferOffset = 0;
            }
            else
            {
                var nextSize = Math.Max(_buffer.Length * 2, required);
                var next = new byte[nextSize];
                Buffer.BlockCopy(_buffer, _bufferOffset, next, 0, _bufferCount);
                _buffer = next;
                _bufferOffset = 0;
            }
        }

        bytes.CopyTo(_buffer.AsSpan(_bufferOffset + _bufferCount));
        _bufferCount += bytes.Length;
    }

    private void ConsumeBuffer(int count)
    {
        _bufferOffset += count;
        _bufferCount -= count;
        if (_bufferCount == 0)
        {
            _bufferOffset = 0;
        }
    }

    private void ClearBuffer()
    {
        _buffer = null;
        _bufferOffset = 0;
        _bufferCount = 0;
    }

    private static bool IsPlausibleTagHeader(ReadOnlySpan<byte> header, bool requireNonEmpty)
    {
        if (header.Length < TagHeaderLength)
        {
            return false;
        }

        var tagType = header[0];
        if (tagType is not 8 and not 9 and not 15 and not 18)
        {
            return false;
        }

        // FLV の StreamID（byte 8..10）は仕様上常に 0。
        if (header[8] != 0 || header[9] != 0 || header[10] != 0)
        {
            return false;
        }

        var dataSize = ReadUInt24(header.Slice(1, 3));
        if (dataSize > MaxSyncTagDataSize)
        {
            return false;
        }

        return !requireNonEmpty || dataSize >= 1;
    }

    private static bool IsPlausibleVideoBodyPrefix(byte firstByte) =>
        (firstByte & 0x80) != 0 || ((firstByte >> 4) is >= 1 and <= 5);

    private static int ReadUInt24(ReadOnlySpan<byte> value) =>
        (value[0] << 16) | (value[1] << 8) | value[2];
}
