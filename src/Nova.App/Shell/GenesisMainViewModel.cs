using System.Collections.Concurrent;
using System.ComponentModel;
using PeerCast.Nova.Core.Channels;

namespace PeerCast.Nova.App;

/// <summary>
/// Minimal Genesis main-window state. This type is UI-framework neutral so the
/// first visible shell can remain independent from production playback.
/// </summary>
public sealed partial class GenesisMainViewModel : INotifyPropertyChanged
{
    internal const int MaximumSourceCharacters = 2_048;
    internal GenesisRecordingOutputDirectorySettings? RecordingOutputSettings { get; set; }
    internal GenesisGuiNextPlaybackSettings? PlaybackSettings { get; set; }
    internal GenesisChannelNotificationSettings? NotificationSettings { get; set; }
    internal GenesisGuiNextConnectionSettings? ConnectionSettings { get; set; }
    internal GenesisYellowPageSettingsModel? YellowPageSettings { get; set; }
    internal NovaBackupService? BackupService { get; set; }
    internal Action<PlaybackSessionRequest>? PlaybackSucceededRecorder { get; set; }
    private readonly IPlaybackSessionController _controller;
    private readonly IGenesisManualRecordingSessionController? _recordingController;
    private readonly IGenesisTimeshiftPlaybackController? _timeshiftController;
    private readonly IGenesisRecordedFileOperationsController? _recordedFileOperationsController;
    private readonly GenesisManualRecordingCommandLanes _recordingCommandLanes = new();
    private readonly ConcurrentDictionary<ChannelId, RecordingCommandStatus>
        _recordingCommands = new();
    private readonly ConcurrentDictionary<ChannelId, RecordingCommandError> _recordingErrors = new();
    private readonly ConcurrentDictionary<ChannelId, string> _recordingNotices = new();
    private readonly bool _hasPlaybackWindowSurface;
    private PlaybackSessionSnapshot _snapshot;
    private IReadOnlyList<GenesisChannelItem> _channels =
        Array.Empty<GenesisChannelItem>();
    private GenesisPlaybackWindowState _playbackWindow;
    private GenesisChannelSort? _channelSort;
    private string _sourceText = string.Empty;
    private string? _errorMessage;
    private bool _errorClearsOnSourceChange;
    private string? _channelCatalogErrorMessage;
    private bool _playCommandInFlight;
    private bool _stopCommandInFlight;
    private bool _channelCatalogRefreshing;
    private GenesisChannelItem? _selectedChannel;
    private bool _playbackWindowClosePending;
    private CancellationToken _playbackWindowCloseCancellationToken;
    private long _recordingPresentationRevision;
    private long _activeRecordingRefreshSequence;
    private IReadOnlyList<GenesisActiveRecordingSession> _activeRecordingSessions =
        Array.AsReadOnly(Array.Empty<GenesisActiveRecordingSession>());
    private int _activeRecordingSnapshotAvailable;

    public GenesisMainViewModel(IPlaybackSessionController controller)
        : this(controller, hasPlaybackWindowSurface: true)
    {
    }

    internal GenesisMainViewModel(
        IPlaybackSessionController controller,
        bool hasPlaybackWindowSurface,
        IGuiNextNetworkSettingsAdapter? networkSettingsAdapter = null)
    {
        ArgumentNullException.ThrowIfNull(controller);
        _controller = controller;
        NetworkSettingsAdapter = networkSettingsAdapter;
        _recordingController = controller as IGenesisManualRecordingSessionController;
        _timeshiftController = controller as IGenesisTimeshiftPlaybackController;
        _recordedFileOperationsController = controller as IGenesisRecordedFileOperationsController;
        _automaticRecordingCommands = controller is GuiNextDailyPlaybackSessionController guiNext
            ? guiNext.AutomaticRecordingUserCommands : controller as IGenesisAutomaticRecordingUserCommands;
        if (_automaticRecordingCommands is not null)
        {
            _automaticRecordingCommands.SuppressionChanged += OnSuppressionChanged;
        }
        _hasPlaybackWindowSurface = hasPlaybackWindowSurface;
        _snapshot = controller.Snapshot;
        _errorMessage = _snapshot.ErrorMessage;
        _playbackWindow = PlaybackWindowForSnapshot(_snapshot);
        if (_controller is IPlaybackSessionSnapshotNotifications notifications)
        {
            notifications.SnapshotChanged += OnPlaybackSnapshotChanged;
        }
    }

    // Borrowed application capability. Closing this view never disposes it.
    internal IGuiNextNetworkSettingsAdapter? NetworkSettingsAdapter { get; }

    public event PropertyChangedEventHandler? PropertyChanged;
}
