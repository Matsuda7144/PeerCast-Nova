using PeerCast.Nova.Core.Recording;
using PeerCast.Nova.Foundation.Logging;

namespace PeerCast.Nova.App;

public sealed partial class GenesisMainViewModel
{
    public IReadOnlyList<GenesisChannelItem> Channels => _channels;

    public int ChannelCount => _channels.Count;

    public GenesisChannelSort? ChannelSort => _channelSort;

    public GenesisChannelItem? SelectedChannel
    {
        get => _selectedChannel;
        set => SetSelectedChannel(value, updateSourceText: true);
    }

    public string SourceText
    {
        get => _sourceText;
        set
        {
            var next = value ?? string.Empty;
            if (string.Equals(_sourceText, next, StringComparison.Ordinal))
            {
                return;
            }

            _sourceText = next;
            if (_errorClearsOnSourceChange)
            {
                SetError(null);
            }

            OnPropertyChanged();
        }
    }

    public PlaybackSessionState PlaybackState => _snapshot.State;

    public string? CurrentSource => _snapshot.Source;

    internal PlaybackSessionSnapshot PlaybackSnapshot => _snapshot;

    // Non-owning typed boundary for the explicit local Relay command.
    // The application state owns shutdown. No Play/record command activates it.
    internal GenesisGuiNextPublicChannelComposition? PublicChannels { get; set; }

    internal IGenesisRecordingHistoryController? RecordingHistoryController =>
        _controller is GuiNextDailyPlaybackSessionController guiNext
            ? guiNext.RecordingHistoryController
            : _controller as IGenesisRecordingHistoryController;

    internal IGenesisRecordingLibraryController? RecordingLibraryController =>
        _controller is GuiNextDailyPlaybackSessionController guiNext
            ? guiNext.RecordingLibraryController
            : _controller as IGenesisRecordingLibraryController;

    internal IGenesisAutomaticRecordingCatalogObserver?
        AutomaticRecordingCatalogObserver =>
            _controller is GuiNextDailyPlaybackSessionController guiNextController
                ? guiNextController.AutomaticRecordingCatalogObserver
                : _controller as IGenesisAutomaticRecordingCatalogObserver;

    public string? ErrorMessage => _errorMessage;

    public bool IsChannelCatalogRefreshing => _channelCatalogRefreshing;

    public string? ChannelCatalogErrorMessage => _channelCatalogErrorMessage;

    public GenesisPlaybackWindowState PlaybackWindow => _playbackWindow;

    public bool IsPlaybackWindowOpen => _playbackWindow.IsOpen;

    public GenesisPlaybackWindowMode PlaybackWindowMode => _playbackWindow.Mode;

    public string? PlaybackWindowSource => _playbackWindow.Source;

    public string StatusText => PlaybackState switch
    {
        PlaybackSessionState.Starting => "Starting",
        PlaybackSessionState.Playing => "Playing",
        PlaybackSessionState.Stopping => "Stopping",
        PlaybackSessionState.Faulted => "Playback error",
        _ when _channelCatalogRefreshing => "Loading channels...",
        _ when !string.IsNullOrWhiteSpace(_channelCatalogErrorMessage) =>
            "Channel refresh failed.",
        _ => "Ready",
    };

    public bool CanPlay => !_playCommandInFlight &&
        !_stopCommandInFlight &&
        PlaybackState is PlaybackSessionState.Stopped or PlaybackSessionState.Faulted;

    public bool CanPlayInNewWindow => !_playCommandInFlight &&
        !_stopCommandInFlight &&
        PlaybackState is PlaybackSessionState.Stopped or PlaybackSessionState.Faulted or PlaybackSessionState.Playing;

    public bool CanStop => !_stopCommandInFlight &&
        PlaybackState is PlaybackSessionState.Starting or PlaybackSessionState.Playing;

    internal long RecordingPresentationRevision =>
        Interlocked.Read(ref _recordingPresentationRevision);

    internal bool ActiveRecordingSnapshotAvailable =>
        Volatile.Read(ref _activeRecordingSnapshotAvailable) != 0;

    internal IReadOnlyList<GenesisGuiNextActiveRecording> ActiveRecordings
    {
        get
        {
            var suppressionByChannel = SuppressionRows.ToDictionary(row => row.ChannelId);
            return Array.AsReadOnly(_activeRecordingSessions
            .Where(session => session.Origin != RecordingSessionOrigin.AutomaticRule ||
                !(_automaticRecordingCommands?.IsStoppedAutomaticGeneration(session.ChannelId, session.SessionId) ?? false))
            .Select(session =>
            {
                var isAvailable = ActiveRecordingSnapshotAvailable;
                var command = _recordingCommands.TryGetValue(
                    session.ChannelId,
                    out var currentCommand) &&
                    currentCommand.Kind == RecordingCommandState.Stopping &&
                    currentCommand.SessionId == session.SessionId
                        ? currentCommand
                        : (RecordingCommandStatus?)null;
                var errorMessage = GetRecordingError(
                    session.ChannelId,
                    session.SessionId);
                var displayName = ResolveRecordingDisplayName(session);
                return new GenesisGuiNextActiveRecording(
                    session.ChannelId,
                    session.SessionId,
                    session.Origin,
                    displayName,
                    !isAvailable
                        ? "状態を確認できません"
                        : suppressionByChannel.TryGetValue(session.ChannelId, out var suppressed) && suppressed.State == GenesisAutomaticRecordingSuppressionState.AdmittedPending
                            ? suppressed.StatusText
                        : command?.Kind == RecordingCommandState.Stopping
                            ? "録画停止中"
                            : "録画中",
                    session.AutomaticRuleId,
                    isAvailable ? errorMessage : "録画状態を確認できませんでした。");
            })
            .ToArray());
        }
    }

    internal IReadOnlyList<GenesisGuiNextActiveRecording> ActiveManualRecordings =>
        Array.AsReadOnly(ActiveRecordings
            .Where(static session => session.Origin == RecordingSessionOrigin.Manual)
            .ToArray());

    internal GenesisManualRecordingPresentation GetManualRecordingPresentation(
        GenesisChannelItem? channel)
    {
        if (_recordingController is null || channel is null ||
            !GenesisRecordingCandidateAdapter.TryGetChannelId(channel, out var channelId) ||
            channelId is null)
        {
            return GenesisManualRecordingPresentation.Unavailable;
        }

        GenesisRecordingCoreSnapshot snapshot;
        try
        {
            snapshot = _recordingController.GetSnapshot(channel);
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to read manual recording snapshot for channel.", exception);
            return GenesisManualRecordingPresentation.Unavailable;
        }

        var errorMessage = GetRecordingError(channelId, snapshot.SessionId);
        if (_recordingCommands.TryGetValue(channelId, out var command) &&
            (command.Kind == RecordingCommandState.Starting ||
                command.Kind == RecordingCommandState.Stopping &&
                command.SessionId == snapshot.SessionId))
        {
            return command.Kind == RecordingCommandState.Starting
                ? new(false, false, false, true, false, "録画開始中", null)
                : new(false, false, true, true, false, "録画停止中", errorMessage);
        }

        switch (snapshot.State)
        {
            case GenesisRecordingCoreStateKind.Manual:
                var canStop = snapshot.SessionId is not null &&
                    _recordingController.IsKnownManualSession(
                        channelId,
                        snapshot.SessionId);
                return new(
                    false,
                    canStop,
                    true,
                    false,
                    errorMessage is not null,
                    "録画中",
                    errorMessage);
            case GenesisRecordingCoreStateKind.Automatic:
                return new(
                    false,
                    false,
                    true,
                    false,
                    errorMessage is not null,
                    "自動録画中",
                    errorMessage);
            case GenesisRecordingCoreStateKind.Idle when snapshot.IsCandidateValid:
                var notice = _recordingNotices.GetValueOrDefault(channelId);
                return new(
                    true,
                    false,
                    false,
                    false,
                    errorMessage is not null,
                    errorMessage is null ? notice ?? string.Empty : "録画失敗",
                    errorMessage);
            case GenesisRecordingCoreStateKind.Unavailable when errorMessage is not null:
                return new(false, false, false, false, true, "録画失敗", errorMessage);
            default:
                return GenesisManualRecordingPresentation.Unavailable;
        }
    }

    internal GenesisManualRecordingPresentation GetManualRecordingPresentation(
        GenesisGuiNextActiveRecording recording) => GetActiveRecordingPresentation(recording);

    internal GenesisManualRecordingPresentation GetActiveRecordingPresentation(
        GenesisGuiNextActiveRecording recording)
    {
        ArgumentNullException.ThrowIfNull(recording);
        if (!ActiveRecordingSnapshotAvailable)
        {
            return new(
                CanRecord: false,
                CanStop: false,
                IsRecording: false,
                IsTransitioning: false,
                IsFailure: true,
                StatusText: "録画状態を確認できません",
                ErrorMessage: "録画状態を確認できませんでした。");
        }

        if (_recordingController is null)
        {
            return GenesisManualRecordingPresentation.Unavailable;
        }

        GenesisRecordingCoreSnapshot snapshot;
        try
        {
            snapshot = _recordingController.GetSnapshot(recording.ChannelId);
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to read manual recording snapshot for channel.", exception);
            return GenesisManualRecordingPresentation.Unavailable;
        }

        var expectedState = recording.Origin switch
        {
            RecordingSessionOrigin.Manual => GenesisRecordingCoreStateKind.Manual,
            RecordingSessionOrigin.AutomaticRule => GenesisRecordingCoreStateKind.Automatic,
            _ => GenesisRecordingCoreStateKind.Unavailable,
        };
        if (snapshot.State != expectedState || snapshot.SessionId != recording.SessionId)
        {
            return GenesisManualRecordingPresentation.Unavailable;
        }

        var commandMatches = _recordingCommands.TryGetValue(
                recording.ChannelId,
                out var command) &&
            command.Kind == RecordingCommandState.Stopping &&
            command.SessionId == recording.SessionId;
        var errorMessage = GetRecordingError(recording.ChannelId, recording.SessionId);
        if (recording.Origin == RecordingSessionOrigin.AutomaticRule)
        {
            var pendingEntry = SuppressionRows.FirstOrDefault(e => e.ChannelId == recording.ChannelId &&
                e.State == GenesisAutomaticRecordingSuppressionState.AdmittedPending);
            var pending = pendingEntry is not null;
            return new(
                CanRecord: false,
                CanStop: !commandMatches && (_automaticRecordingCommands?.CanStopAutomatic(recording.ChannelId, recording.SessionId) ?? false),
                IsRecording: true,
                IsTransitioning: pending || commandMatches,
                IsFailure: errorMessage is not null,
                StatusText: pending ? pendingEntry!.StatusText : commandMatches ? "停止処理中" : "自動録画中",
                ErrorMessage: errorMessage ?? _recordingNotices.GetValueOrDefault(recording.ChannelId));
        }

        return new(
            CanRecord: false,
            CanStop: !commandMatches && _recordingController.IsKnownManualSession(
                recording.ChannelId,
                recording.SessionId),
            IsRecording: true,
            IsTransitioning: commandMatches,
            IsFailure: errorMessage is not null,
            StatusText: commandMatches
                ? "録画停止中"
                : "録画中",
            ErrorMessage: errorMessage);
    }
}
