using PeerCast.Nova.Core.Channels;

namespace PeerCast.Nova.Core.Recording;

/// <summary>
/// 録画中の FLV ファイルにおけるキーフレーム位置情報。
/// </summary>
public readonly record struct RecordingKeyframeEntry(
    uint TimestampMilliseconds,
    long ByteOffset);

/// <summary>
/// 録画中ファイルの現在状態をスレッドセーフに表すスナップショット。
/// </summary>
public readonly record struct RecordingLiveFileSnapshot(
    string? CurrentPath,
    string FinalPath,
    long BytesWritten,
    uint LatestTimestampMilliseconds,
    bool IsFinalized,
    bool IsClosed);

/// <summary>
/// 録画中セッションの書き込み先ファイル、進捗バイト数、FLV ブートストラップ、
/// キーフレーム位置を追っかけ再生リーダー向けに公開するスレッドセーフなハンドル。
/// </summary>
public sealed class RecordingLiveFileHandle
{
    private const int MaximumKeyframeCount = 200_000;

    private readonly object _gate = new();
    private readonly List<RecordingKeyframeEntry> _keyframes = [];
    private readonly List<TaskCompletionSource<bool>> _waiters = [];
    private string? _currentPath;
    private long _bytesWritten;
    private uint _latestTimestampMilliseconds;
    private bool _isFinalized;
    private bool _isClosed;
    private byte[]? _flvHeader;
    private byte[]? _scriptTag;
    private byte[]? _avcSequenceHeaderTag;
    private byte[]? _videoMetadataTag;
    private byte[]? _aacSequenceHeaderTag;
    private byte[]? _audioMultichannelConfigTag;

    public RecordingLiveFileHandle(
        RecordingSessionId sessionId,
        ChannelId channelId,
        string finalPath)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(channelId);
        ArgumentException.ThrowIfNullOrWhiteSpace(finalPath);

        SessionId = sessionId;
        ChannelId = channelId;
        FinalPath = finalPath;
    }

    public RecordingSessionId SessionId { get; }

    public ChannelId ChannelId { get; }

    public string FinalPath { get; }

    public RecordingLiveFileSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            return CreateSnapshotLocked();
        }
    }

    public ValueTask<RecordingLiveFileSnapshot> WaitForUpdateAsync(
        long knownBytesWritten,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled<RecordingLiveFileSnapshot>(cancellationToken);
        }

        TaskCompletionSource<bool> waiter;
        lock (_gate)
        {
            if (_bytesWritten > knownBytesWritten || _isClosed)
            {
                return ValueTask.FromResult(CreateSnapshotLocked());
            }

            waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add(waiter);
        }

        return WaitCoreAsync(waiter, cancellationToken);
    }

    public bool TryFindKeyframeAtOrBefore(
        uint targetTimestampMilliseconds,
        out RecordingKeyframeEntry entry)
    {
        lock (_gate)
        {
            if (_keyframes.Count == 0)
            {
                entry = default;
                return false;
            }

            var low = 0;
            var high = _keyframes.Count - 1;
            var bestIndex = 0;

            while (low <= high)
            {
                var mid = low + ((high - low) / 2);
                var midEntry = _keyframes[mid];
                if (midEntry.TimestampMilliseconds <= targetTimestampMilliseconds)
                {
                    bestIndex = mid;
                    low = mid + 1;
                }
                else
                {
                    high = mid - 1;
                }
            }

            entry = _keyframes[bestIndex];
            return true;
        }
    }

    public bool TryGetLatestKeyframe(out RecordingKeyframeEntry entry)
    {
        lock (_gate)
        {
            if (_keyframes.Count == 0)
            {
                entry = default;
                return false;
            }

            entry = _keyframes[^1];
            return true;
        }
    }

    public byte[]? TryBuildSeekBootstrapBytes()
    {
        lock (_gate)
        {
            if (_flvHeader is null)
            {
                return null;
            }

            var totalLength = checked(
                _flvHeader.Length +
                (_scriptTag?.Length ?? 0) +
                (_avcSequenceHeaderTag?.Length ?? 0) +
                (_videoMetadataTag?.Length ?? 0) +
                (_aacSequenceHeaderTag?.Length ?? 0) +
                (_audioMultichannelConfigTag?.Length ?? 0));
            var result = new byte[totalLength];
            var offset = 0;

            Buffer.BlockCopy(_flvHeader, 0, result, offset, _flvHeader.Length);
            offset += _flvHeader.Length;

            if (_scriptTag is not null)
            {
                Buffer.BlockCopy(_scriptTag, 0, result, offset, _scriptTag.Length);
                offset += _scriptTag.Length;
            }

            if (_avcSequenceHeaderTag is not null)
            {
                Buffer.BlockCopy(_avcSequenceHeaderTag, 0, result, offset, _avcSequenceHeaderTag.Length);
                offset += _avcSequenceHeaderTag.Length;
            }

            if (_videoMetadataTag is not null)
            {
                Buffer.BlockCopy(_videoMetadataTag, 0, result, offset, _videoMetadataTag.Length);
                offset += _videoMetadataTag.Length;
            }

            if (_aacSequenceHeaderTag is not null)
            {
                Buffer.BlockCopy(_aacSequenceHeaderTag, 0, result, offset, _aacSequenceHeaderTag.Length);
                offset += _aacSequenceHeaderTag.Length;
            }

            if (_audioMultichannelConfigTag is not null)
            {
                Buffer.BlockCopy(_audioMultichannelConfigTag, 0, result, offset, _audioMultichannelConfigTag.Length);
            }

            return result;
        }
    }

    internal void SetActivePath(string partialPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(partialPath);
        lock (_gate)
        {
            if (!_isFinalized)
            {
                _currentPath = partialPath;
            }
        }
    }

    internal void ReportProgress(long bytesWritten)
    {
        TaskCompletionSource<bool>[]? toNotify = null;
        lock (_gate)
        {
            if (bytesWritten > _bytesWritten)
            {
                _bytesWritten = bytesWritten;
                toNotify = DrainWaitersLocked();
            }
        }

        NotifyWaiters(toNotify);
    }

    internal void MarkFinalized(string finalPath, long bytesWritten)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(finalPath);
        TaskCompletionSource<bool>[]? toNotify;
        lock (_gate)
        {
            _currentPath = finalPath;
            if (bytesWritten > _bytesWritten)
            {
                _bytesWritten = bytesWritten;
            }

            _isFinalized = true;
            _isClosed = true;
            toNotify = DrainWaitersLocked();
        }

        NotifyWaiters(toNotify);
    }

    internal void MarkClosed()
    {
        TaskCompletionSource<bool>[]? toNotify = null;
        lock (_gate)
        {
            if (!_isClosed)
            {
                _isClosed = true;
                toNotify = DrainWaitersLocked();
            }
        }

        NotifyWaiters(toNotify);
    }

    internal void SetFlvHeader(byte[] header)
    {
        ArgumentNullException.ThrowIfNull(header);
        var copy = header.ToArray();
        lock (_gate)
        {
            _flvHeader = copy;
        }
    }

    internal void SetScriptTag(byte[] tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        var copy = tag.ToArray();
        lock (_gate)
        {
            _scriptTag = copy;
        }
    }

    internal void SetAvcSequenceHeaderTag(byte[] tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        var copy = tag.ToArray();
        lock (_gate)
        {
            _avcSequenceHeaderTag = copy;
        }
    }

    internal void SetVideoMetadataTag(byte[] tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        var copy = tag.ToArray();
        lock (_gate)
        {
            _videoMetadataTag = copy;
        }
    }

    internal void SetAacSequenceHeaderTag(byte[] tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        var copy = tag.ToArray();
        lock (_gate)
        {
            _aacSequenceHeaderTag = copy;
        }
    }

    internal void SetAudioMultichannelConfigTag(byte[] tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        var copy = tag.ToArray();
        lock (_gate)
        {
            _audioMultichannelConfigTag = copy;
        }
    }

    internal void RecordKeyframe(uint timestampMilliseconds, long byteOffset)
    {
        lock (_gate)
        {
            if (_keyframes.Count >= MaximumKeyframeCount)
            {
                return;
            }

            _keyframes.Add(new RecordingKeyframeEntry(timestampMilliseconds, byteOffset));
        }
    }

    internal void UpdateLatestTimestamp(uint timestampMilliseconds)
    {
        lock (_gate)
        {
            if (timestampMilliseconds > _latestTimestampMilliseconds)
            {
                _latestTimestampMilliseconds = timestampMilliseconds;
            }
        }
    }

    private async ValueTask<RecordingLiveFileSnapshot> WaitCoreAsync(
        TaskCompletionSource<bool> waiter,
        CancellationToken cancellationToken)
    {
        using var registration = cancellationToken.Register(
            static state =>
            {
                var (handle, target) = ((RecordingLiveFileHandle, TaskCompletionSource<bool>))state!;
                handle.CancelWaiter(target);
            },
            (this, waiter));

        try
        {
            _ = await waiter.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }

        return GetSnapshot();
    }

    private void CancelWaiter(TaskCompletionSource<bool> waiter)
    {
        lock (_gate)
        {
            _ = _waiters.Remove(waiter);
        }

        _ = waiter.TrySetCanceled();
    }

    private RecordingLiveFileSnapshot CreateSnapshotLocked() =>
        new(_currentPath, FinalPath, _bytesWritten, _latestTimestampMilliseconds, _isFinalized, _isClosed);

    private TaskCompletionSource<bool>[]? DrainWaitersLocked()
    {
        if (_waiters.Count == 0)
        {
            return null;
        }

        var snapshot = _waiters.ToArray();
        _waiters.Clear();
        return snapshot;
    }

    private static void NotifyWaiters(TaskCompletionSource<bool>[]? waiters)
    {
        if (waiters is null)
        {
            return;
        }

        foreach (var waiter in waiters)
        {
            _ = waiter.TrySetResult(true);
        }
    }
}
