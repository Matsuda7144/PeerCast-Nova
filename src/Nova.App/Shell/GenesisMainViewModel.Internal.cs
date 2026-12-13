using System.Runtime.CompilerServices;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Core.Recording;
using PeerCast.Nova.Foundation.Logging;

namespace PeerCast.Nova.App;

public sealed partial class GenesisMainViewModel
{
    private void MarkActiveRecordingsUnavailable(long sequence)
    {
        if (sequence != Interlocked.Read(ref _activeRecordingRefreshSequence))
        {
            return;
        }

        Volatile.Write(ref _activeRecordingSnapshotAvailable, 0);
        NotifyRecordingPresentationChanged();
    }

    private async ValueTask PlayCoreAsync(bool keepExistingSessions, CancellationToken cancellationToken)
    {
        if (!(keepExistingSessions ? CanPlayInNewWindow : CanPlay))
        {
            return;
        }

        var source = SourceText.Trim();
        var validationError = GetSourceValidationError(source);
        if (validationError is not null)
        {
            SetError(validationError, clearsOnSourceChange: true);
            return;
        }

        var selectedChannel = SelectedChannel;
        var request = selectedChannel is not null &&
            string.Equals(selectedChannel.Source, source, StringComparison.Ordinal)
                ? new PlaybackSessionRequest(
                    source,
                    selectedChannel.Name,
                    selectedChannel.ChannelId)
                { CatalogChannel = selectedChannel }
                : new PlaybackSessionRequest(source);
        request = request with { KeepExistingSessions = keepExistingSessions };

        var preservePlaying = keepExistingSessions && PlaybackState == PlaybackSessionState.Playing;
        SetPlayCommandInFlight(true);
        if (!preservePlaying)
        {
            SetSnapshot(new PlaybackSessionSnapshot(
                PlaybackSessionState.Starting,
                source,
                null)
            {
                ChannelName = request.ChannelName ?? source,
                ChannelId = request.ChannelId,
            });
        }
        try
        {
            var outcome = await _controller.PlayAsync(request, cancellationToken)
                .ConfigureAwait(false);
            if (outcome.Result == PlaybackSessionCommandResult.Completed ||
                outcome.Snapshot.State == PlaybackSessionState.Playing)
            {
                try
                {
                    PlaybackSucceededRecorder?.Invoke(request);
                }
                catch
                {
                }
            }
            if (preservePlaying)
            {
                if (outcome.Result == PlaybackSessionCommandResult.Faulted)
                {
                    SetError(outcome.Snapshot.ErrorMessage, clearsOnSourceChange: true);
                }
            }
            else
            {
                var currentSnapshot = _controller.Snapshot;
                if (currentSnapshot != outcome.Snapshot)
                {
                    SetSnapshot(currentSnapshot);
                    SetError(currentSnapshot.ErrorMessage, clearsOnSourceChange: true);
                }
                else
                {
                    ApplyOutcome(outcome, errorClearsOnSourceChange: true);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (!preservePlaying)
            {
                SetSnapshot(_controller.Snapshot);
                SetError(null);
            }
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to start playback.", exception);
            if (preservePlaying)
            {
                SetError("Playback failed.", clearsOnSourceChange: true);
            }
            else
            {
                SetSnapshot(new(PlaybackSessionState.Faulted, source, "Playback failed."));
                SetError("Playback failed.", clearsOnSourceChange: true);
            }
        }
        finally
        {
            SetPlayCommandInFlight(false);
            if (_playbackWindowClosePending)
            {
                var closeCancellationToken = _playbackWindowCloseCancellationToken;
                _playbackWindowClosePending = false;
                _playbackWindowCloseCancellationToken = default;
                if (IsPlaybackWindowOpen && !closeCancellationToken.IsCancellationRequested)
                {
                    await StopAsync(closeCancellationToken).ConfigureAwait(false);
                }
            }
        }
    }

    internal static string? GetSourceValidationError(string? source)
    {
        var normalized = source?.Trim() ?? string.Empty;
        if (normalized.Length == 0)
        {
            return "Enter a channel or source URL.";
        }

        return normalized.Length > MaximumSourceCharacters
            ? "The channel or source URL is too long."
            : null;
    }

    private void SetChannels(
        IEnumerable<GenesisChannelItem> channels,
        GenesisChannelItem? selectedChannelBeforeReplace)
    {
        _channels = GenesisChannelListOrdering.Apply(channels, _channelSort);
        OnPropertyChanged(nameof(Channels));
        OnPropertyChanged(nameof(ChannelCount));
        NotifyRecordingPresentationChanged();

        if (selectedChannelBeforeReplace is not null)
        {
            var selectedSource = selectedChannelBeforeReplace.Source;
            var selectedChannel = _channels.FirstOrDefault(channel =>
                GenesisChannelIdentity.Matches(channel, selectedChannelBeforeReplace));
            var updateSourceText = string.Equals(
                _sourceText,
                selectedSource,
                StringComparison.Ordinal);
            SetSelectedChannel(selectedChannel, updateSourceText);
        }
    }

    private void SetSelectedChannel(
        GenesisChannelItem? value,
        bool updateSourceText)
    {
        if (ReferenceEquals(_selectedChannel, value))
        {
            return;
        }

        _selectedChannel = value;
        OnPropertyChanged(nameof(SelectedChannel));
        NotifyRecordingPresentationChanged();
        if (updateSourceText && value is not null)
        {
            SourceText = value.Source;
        }
    }

    private void ApplyOutcome(
        PlaybackSessionCommandOutcome outcome,
        bool errorClearsOnSourceChange,
        string rejectedErrorMessage = "Playback request was rejected.",
        string faultedErrorMessage = "Playback failed.")
    {
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(outcome.Snapshot);
        SetSnapshot(outcome.Snapshot);
        SetError(
            outcome.Result switch
            {
                PlaybackSessionCommandResult.Completed => outcome.Snapshot.ErrorMessage,
                PlaybackSessionCommandResult.Cancelled => null,
                PlaybackSessionCommandResult.Rejected =>
                    outcome.Snapshot.ErrorMessage ?? rejectedErrorMessage,
                _ => outcome.Snapshot.ErrorMessage ?? faultedErrorMessage,
            },
            errorClearsOnSourceChange);
    }

    private void SetSnapshot(PlaybackSessionSnapshot snapshot)
    {
        _snapshot = snapshot;
        OnPropertyChanged(nameof(PlaybackSnapshot));
        OnPropertyChanged(nameof(PlaybackState));
        OnPropertyChanged(nameof(CurrentSource));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(CanPlay));
        OnPropertyChanged(nameof(CanPlayInNewWindow));
        OnPropertyChanged(nameof(CanStop));
        SetPlaybackWindow(PlaybackWindowForSnapshot(snapshot));
    }

    private void SetPlaybackWindowMode(GenesisPlaybackWindowMode mode)
    {
        if (!_playbackWindow.IsOpen || _playbackWindow.Mode == mode)
        {
            return;
        }

        SetPlaybackWindow(_playbackWindow with { Mode = mode });
    }

    private void SetPlaybackWindow(GenesisPlaybackWindowState value)
    {
        if (Equals(_playbackWindow, value))
        {
            return;
        }

        _playbackWindow = value;
        OnPropertyChanged(nameof(PlaybackWindow));
        OnPropertyChanged(nameof(IsPlaybackWindowOpen));
        OnPropertyChanged(nameof(PlaybackWindowMode));
        OnPropertyChanged(nameof(PlaybackWindowSource));
    }

    private GenesisPlaybackWindowState PlaybackWindowForSnapshot(
        PlaybackSessionSnapshot snapshot) =>
        _hasPlaybackWindowSurface &&
        snapshot.State == PlaybackSessionState.Playing &&
        !string.IsNullOrWhiteSpace(snapshot.Source)
            ? GenesisPlaybackWindowState.Open(snapshot.Source)
            : GenesisPlaybackWindowState.Closed;

    private void SetError(string? value, bool clearsOnSourceChange = false)
    {
        var nextClearsOnSourceChange = value is not null && clearsOnSourceChange;
        if (string.Equals(_errorMessage, value, StringComparison.Ordinal) &&
            _errorClearsOnSourceChange == nextClearsOnSourceChange)
        {
            return;
        }

        _errorMessage = value;
        _errorClearsOnSourceChange = nextClearsOnSourceChange;
        OnPropertyChanged(nameof(ErrorMessage));
    }

    private void SetPlayCommandInFlight(bool value)
    {
        if (_playCommandInFlight == value)
        {
            return;
        }

        _playCommandInFlight = value;
        OnPropertyChanged(nameof(CanPlay));
        OnPropertyChanged(nameof(CanPlayInNewWindow));
        OnPropertyChanged(nameof(CanStop));
    }

    private void SetStopCommandInFlight(bool value)
    {
        if (_stopCommandInFlight == value)
        {
            return;
        }

        _stopCommandInFlight = value;
        OnPropertyChanged(nameof(CanPlay));
        OnPropertyChanged(nameof(CanPlayInNewWindow));
        OnPropertyChanged(nameof(CanStop));
    }

    private void OnPlaybackSnapshotChanged(object? sender, EventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        var snapshot = _controller.Snapshot;
        SetSnapshot(snapshot);
        SetError(
            snapshot.ErrorMessage,
            clearsOnSourceChange: snapshot.State == PlaybackSessionState.Faulted);
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new(propertyName));

    private void NotifyRecordingPresentationChanged()
    {
        _ = Interlocked.Increment(ref _recordingPresentationRevision);
        OnPropertyChanged(nameof(RecordingPresentationRevision));
        OnPropertyChanged(nameof(ActiveRecordings));
        OnPropertyChanged(nameof(ActiveManualRecordings));
        OnPropertyChanged(nameof(ActiveRecordingSnapshotAvailable));
    }

    private string? GetRecordingError(
        ChannelId channelId,
        RecordingSessionId? sessionId)
    {
        if (!_recordingErrors.TryGetValue(channelId, out var error) ||
            error.SessionId is not null && error.SessionId != sessionId)
        {
            return null;
        }

        return error.Message;
    }

    private string ResolveRecordingDisplayName(GenesisActiveRecordingSession session)
    {
        if (session.Origin == RecordingSessionOrigin.Manual &&
            !string.IsNullOrWhiteSpace(session.RetainedChannelName))
        {
            return session.RetainedChannelName;
        }

        foreach (var channel in _channels)
        {
            if (GenesisRecordingCandidateAdapter.TryGetChannelId(channel, out var currentId) &&
                currentId == session.ChannelId &&
                !string.IsNullOrWhiteSpace(channel.Name))
            {
                return channel.Name;
            }
        }

        return GenesisRecordingDisplayName.Fallback(session.ChannelId);
    }

    private bool IsCurrentKnownManualSession(
        ChannelId channelId,
        RecordingSessionId expectedSessionId)
    {
        if (_recordingController is null)
        {
            return false;
        }

        try
        {
            var snapshot = _recordingController.GetSnapshot(channelId);
            return snapshot.State == GenesisRecordingCoreStateKind.Manual &&
                snapshot.SessionId == expectedSessionId &&
                _recordingController.IsKnownManualSession(channelId, expectedSessionId);
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to check manual recording session.", exception);
            return false;
        }
    }

    private enum RecordingCommandState
    {
        Starting,
        Stopping,
    }

    private sealed record RecordingCommandStatus(
        RecordingCommandState Kind,
        RecordingSessionId? SessionId);

    private sealed record RecordingCommandError(
        string Message,
        RecordingSessionId? SessionId);
}
