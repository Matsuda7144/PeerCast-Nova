using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Core.Recording;
using PeerCast.Nova.Foundation.Logging;

namespace PeerCast.Nova.App;

public sealed partial class GenesisMainViewModel
{
    internal bool CanStartTimeshiftPlayback(ChannelId? channelId) =>
        channelId is not null && (_timeshiftController?.CanStartTimeshift(channelId) ?? false);

    internal bool CanPlayRecordedFileInInternalPlayer() =>
        _recordedFileOperationsController?.CanPlayRecordedFileInInternalPlayer() ?? false;

    internal ValueTask<GenesisTimeshiftPlaybackCommandOutcome> PlayRecordedFileInInternalPlayerAsync(
        string filePath,
        string? displayTitle,
        CancellationToken cancellationToken = default) =>
        _recordedFileOperationsController is not null
            ? _recordedFileOperationsController.StartRecordedFilePlaybackAsync(filePath, displayTitle, cancellationToken)
            : ValueTask.FromResult(new GenesisTimeshiftPlaybackCommandOutcome(
                GenesisTimeshiftPlaybackCommandKind.Unavailable,
                "内蔵プレイヤーでの録画再生は利用できません。"));

    internal ValueTask<GenesisRecordingPromoteResult> PromoteTimeshiftToPermanentAsync(
        string filePath,
        CancellationToken cancellationToken = default) =>
        _recordedFileOperationsController is not null
            ? _recordedFileOperationsController.PromoteTimeshiftToPermanentAsync(filePath, cancellationToken)
            : ValueTask.FromResult(new GenesisRecordingPromoteResult(
                GenesisRecordingPromoteStatus.Failed,
                Message: "永久保存への昇格は利用できません。"));

    internal ValueTask<GenesisRecordingLibraryExcludeResult> RemoveFromRecordingLibraryAsync(
        string filePath,
        CancellationToken cancellationToken = default) =>
        _recordedFileOperationsController is not null
            ? _recordedFileOperationsController.RemoveFromLibraryAsync(filePath, cancellationToken)
            : ValueTask.FromResult(new GenesisRecordingLibraryExcludeResult(
                GenesisRecordingLibraryExcludeStatus.Failed,
                "ライブラリからの削除は利用できません。"));

    internal ValueTask<GenesisRecordingRemuxResult> RemuxRecordedFileToMp4Async(
        string filePath,
        CancellationToken cancellationToken = default) =>
        _recordedFileOperationsController is not null
            ? _recordedFileOperationsController.RemuxRecordedFileToMp4Async(filePath, cancellationToken)
            : ValueTask.FromResult(new GenesisRecordingRemuxResult(
                GenesisRecordingRemuxStatus.Failed,
                Message: "MP4 への変換は利用できません。"));

    internal ValueTask<GenesisTimeshiftPlaybackCommandOutcome> StartTimeshiftPlaybackAsync(
        ChannelId channelId,
        string? channelName,
        string? contactUrl,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channelId);
        return _timeshiftController is not null
            ? _timeshiftController.StartTimeshiftAsync(channelId, channelName, contactUrl, cancellationToken)
            : ValueTask.FromResult(new GenesisTimeshiftPlaybackCommandOutcome(
                GenesisTimeshiftPlaybackCommandKind.Unavailable,
                "追っかけ再生は利用できません。"));
    }

    internal ValueTask<GenesisTimeshiftPlaybackCommandOutcome> StartTimeshiftPlaybackAsync(
        GenesisChannelItem channel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channel);
        if (!GenesisRecordingCandidateAdapter.TryGetChannelId(channel, out var channelId) ||
            channelId is null)
        {
            return ValueTask.FromResult(new GenesisTimeshiftPlaybackCommandOutcome(
                GenesisTimeshiftPlaybackCommandKind.Unavailable,
                "チャンネル ID を解決できませんでした。"));
        }

        return StartTimeshiftPlaybackAsync(channelId, channel.Name, channel.ContactUrl, cancellationToken);
    }

    internal ValueTask<GenesisTimeshiftPlaybackCommandOutcome> StartTimeshiftPlaybackAsync(
        GenesisGuiNextActiveRecording recording,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recording);
        string? contactUrl = null;
        foreach (var channel in _channels)
        {
            if (GenesisRecordingCandidateAdapter.TryGetChannelId(channel, out var currentId) &&
                currentId == recording.ChannelId)
            {
                contactUrl = channel.ContactUrl;
                break;
            }
        }

        return StartTimeshiftPlaybackAsync(recording.ChannelId, recording.ChannelName, contactUrl, cancellationToken);
    }

    internal async ValueTask RefreshActiveRecordingsAsync(
        CancellationToken cancellationToken = default)
    {
        if (_recordingController is null)
        {
            return;
        }

        var sequence = Interlocked.Increment(ref _activeRecordingRefreshSequence);
        GenesisActiveRecordingSessionSnapshot snapshot;
        try
        {
            snapshot = await _recordingController
                .GetActiveRecordingSessionsAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            MarkActiveRecordingsUnavailable(sequence);
            return;
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to refresh active recording sessions.", exception);
            MarkActiveRecordingsUnavailable(sequence);
            return;
        }

        if (sequence != Interlocked.Read(ref _activeRecordingRefreshSequence))
        {
            return;
        }

        if (!snapshot.IsAvailable)
        {
            MarkActiveRecordingsUnavailable(sequence);
            return;
        }

        _activeRecordingSessions = Array.AsReadOnly(snapshot.Sessions
            .OrderBy(static session => session.ChannelId.Value)
            .ThenBy(static session => session.SessionId.Value)
            .ThenBy(static session => session.Origin)
            .ToArray());
        Volatile.Write(ref _activeRecordingSnapshotAvailable, 1);
        NotifyRecordingPresentationChanged();
    }

    internal ValueTask RefreshActiveManualRecordingsAsync(
        CancellationToken cancellationToken = default) =>
        RefreshActiveRecordingsAsync(cancellationToken);

    internal async ValueTask StartManualRecordingAsync(
        GenesisChannelItem? channel,
        CancellationToken cancellationToken = default)
    {
        if (_recordingController is null ||
            channel is null ||
            !GetManualRecordingPresentation(channel).CanRecord ||
            !GenesisRecordingCandidateAdapter.TryGetChannelId(channel, out var channelId) ||
            channelId is null ||
            !_recordingCommandLanes.TryEnter(channelId))
        {
            return;
        }

        _recordingErrors.TryRemove(channelId, out _);
        _recordingNotices.TryRemove(channelId, out _);
        _recordingCommands[channelId] = new(RecordingCommandState.Starting, null);
        NotifyRecordingPresentationChanged();
        try
        {
            var outcome = await _recordingController
                .StartAsync(channel, cancellationToken)
                .ConfigureAwait(false);
            switch (outcome.Kind)
            {
                case GenesisManualRecordingCommandKind.Started:
                case GenesisManualRecordingCommandKind.AlreadyRunning:
                    _recordingErrors.TryRemove(channelId, out _);
                    break;
                case GenesisManualRecordingCommandKind.Rejected
                    when outcome.Snapshot.State is GenesisRecordingCoreStateKind.Manual or
                        GenesisRecordingCoreStateKind.Automatic:
                    _recordingErrors.TryRemove(channelId, out _);
                    break;
                case GenesisManualRecordingCommandKind.Cancelled:
                    break;
                default:
                    _recordingErrors[channelId] = new(
                        "録画を開始できませんでした。",
                        SessionId: null);
                    break;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _recordingErrors.TryRemove(channelId, out _);
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to start manual recording.", exception);
            _recordingErrors[channelId] = new(
                "録画を開始できませんでした。",
                SessionId: null);
        }
        finally
        {
            _recordingCommands.TryRemove(channelId, out _);
            _recordingCommandLanes.Exit(channelId);
            await RefreshActiveRecordingsAsync(cancellationToken)
                .ConfigureAwait(false);
            NotifyRecordingPresentationChanged();
        }
    }

    internal async ValueTask StopManualRecordingAsync(
        GenesisChannelItem? channel,
        CancellationToken cancellationToken = default)
    {
        if (_recordingController is null ||
            channel is null ||
            !GenesisRecordingCandidateAdapter.TryGetChannelId(channel, out var channelId) ||
            channelId is null)
        {
            return;
        }

        var presentation = GetManualRecordingPresentation(channel);
        var snapshot = _recordingController.GetSnapshot(channel);
        if (!presentation.CanStop || snapshot.SessionId is null)
        {
            return;
        }

        await StopManualRecordingAsync(
            channelId,
            snapshot.SessionId,
            cancellationToken).ConfigureAwait(false);
    }

    internal async ValueTask StopManualRecordingAsync(
        ChannelId channelId,
        RecordingSessionId expectedSessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channelId);
        ArgumentNullException.ThrowIfNull(expectedSessionId);
        if (_recordingController is null ||
            !IsCurrentKnownManualSession(channelId, expectedSessionId) ||
            !_recordingCommandLanes.TryEnter(channelId))
        {
            return;
        }

        _recordingErrors.TryRemove(channelId, out _);
        _recordingNotices.TryRemove(channelId, out _);
        _recordingCommands[channelId] = new(
            RecordingCommandState.Stopping,
            expectedSessionId);
        NotifyRecordingPresentationChanged();
        try
        {
            var outcome = await _recordingController
                .StopAsync(channelId, expectedSessionId, cancellationToken)
                .ConfigureAwait(false);
            switch (outcome.Kind)
            {
                case GenesisManualRecordingCommandKind.Stopped:
                case GenesisManualRecordingCommandKind.NoActiveSession:
                case GenesisManualRecordingCommandKind.AlreadyStopped:
                case GenesisManualRecordingCommandKind.Cancelled:
                    break;
                case GenesisManualRecordingCommandKind.NoDecodableVideoStart:
                    _recordingNotices[channelId] = "録画ファイルなし（映像開始点未到達）";
                    break;
                case GenesisManualRecordingCommandKind.Rejected
                    when outcome.Snapshot.State == GenesisRecordingCoreStateKind.Automatic:
                    break;
                default:
                    _recordingErrors[channelId] = new(
                        "録画を停止できませんでした。",
                        expectedSessionId);
                    break;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _recordingErrors.TryRemove(channelId, out _);
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to stop manual recording.", exception);
            _recordingErrors[channelId] = new(
                "録画を停止できませんでした。",
                expectedSessionId);
        }
        finally
        {
            _recordingCommands.TryRemove(channelId, out _);
            _recordingCommandLanes.Exit(channelId);
            await RefreshActiveRecordingsAsync(cancellationToken)
                .ConfigureAwait(false);
            NotifyRecordingPresentationChanged();
        }
    }

    public void ReplaceChannels(IEnumerable<GenesisChannelItem> channels)
    {
        ArgumentNullException.ThrowIfNull(channels);
        SetChannels(channels, _selectedChannel);
    }

    public void SortChannels(GenesisChannelColumn column)
    {
        var direction = _channelSort?.Column == column &&
            _channelSort.Direction == GenesisChannelSortDirection.Ascending
                ? GenesisChannelSortDirection.Descending
                : GenesisChannelSortDirection.Ascending;
        _channelSort = new(column, direction);
        OnPropertyChanged(nameof(ChannelSort));
        SetChannels(_channels, _selectedChannel);
    }

    internal void ApplyChannelSort(GenesisChannelSort? sort)
    {
        if (sort is not null &&
            (!Enum.IsDefined(sort.Column) || !Enum.IsDefined(sort.Direction)))
        {
            return;
        }

        if (Equals(_channelSort, sort))
        {
            return;
        }

        _channelSort = sort;
        OnPropertyChanged(nameof(ChannelSort));
        SetChannels(_channels, _selectedChannel);
    }

    internal void SetChannelCatalogRefreshState(bool isRefreshing, string? errorMessage)
    {
        var statusChanged = _channelCatalogRefreshing != isRefreshing ||
            !string.Equals(
                _channelCatalogErrorMessage,
                errorMessage,
                StringComparison.Ordinal);
        if (!statusChanged)
        {
            return;
        }

        _channelCatalogRefreshing = isRefreshing;
        _channelCatalogErrorMessage = errorMessage;
        OnPropertyChanged(nameof(IsChannelCatalogRefreshing));
        OnPropertyChanged(nameof(ChannelCatalogErrorMessage));
        OnPropertyChanged(nameof(StatusText));
    }

    public ValueTask PlayAsync(CancellationToken cancellationToken = default) =>
        PlayCoreAsync(keepExistingSessions: false, cancellationToken);

    public ValueTask PlayInNewWindowAsync(CancellationToken cancellationToken = default) =>
        PlayCoreAsync(keepExistingSessions: true, cancellationToken);

    public async ValueTask StopAsync(CancellationToken cancellationToken = default)
    {
        if (!CanStop)
        {
            return;
        }

        var playbackWindowBeforeStop = _playbackWindow;
        SetStopCommandInFlight(true);
        SetSnapshot(_snapshot with { State = PlaybackSessionState.Stopping, ErrorMessage = null });
        try
        {
            var outcome = await _controller.StopAsync(cancellationToken).ConfigureAwait(false);
            ApplyOutcome(
                outcome,
                errorClearsOnSourceChange: false,
                rejectedErrorMessage: "Stop request was rejected.",
                faultedErrorMessage: "Stop failed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetSnapshot(_controller.Snapshot);
            SetError(null);
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to stop playback.", exception);
            SetSnapshot(_snapshot with
            {
                State = PlaybackSessionState.Faulted,
                ErrorMessage = "Stop failed.",
            });
            SetError("Stop failed.");
        }
        finally
        {
            if (playbackWindowBeforeStop.IsOpen &&
                _snapshot.State == PlaybackSessionState.Playing &&
                string.Equals(
                    _snapshot.Source,
                    playbackWindowBeforeStop.Source,
                    StringComparison.Ordinal))
            {
                SetPlaybackWindowMode(playbackWindowBeforeStop.Mode);
            }

            SetStopCommandInFlight(false);
        }
    }

    public ValueTask ClosePlaybackWindowAsync(
        CancellationToken cancellationToken = default)
    {
        if (!IsPlaybackWindowOpen)
        {
            return ValueTask.CompletedTask;
        }

        if (_playCommandInFlight)
        {
            _playbackWindowClosePending = true;
            _playbackWindowCloseCancellationToken = cancellationToken;
            return ValueTask.CompletedTask;
        }

        return StopAsync(cancellationToken);
    }

    public void ShowVideoOnly()
    {
        SetPlaybackWindowMode(GenesisPlaybackWindowMode.VideoOnly);
    }

    public void ShowFullscreen()
    {
        SetPlaybackWindowMode(GenesisPlaybackWindowMode.Fullscreen);
    }

    public void RestorePlaybackWindow()
    {
        SetPlaybackWindowMode(GenesisPlaybackWindowMode.Normal);
    }
}
