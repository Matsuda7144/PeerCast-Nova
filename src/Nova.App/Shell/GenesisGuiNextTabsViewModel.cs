using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Core.Recording;

namespace PeerCast.Nova.App;

internal enum GenesisGuiNextPlayingPageMode
{
    Playing = 0,
    WatchHistory = 1,
}

internal enum GenesisGuiNextTab
{
    Channels,
    New,
    Favorites,
    Playing,
    Recording,
    Publishing = 6,
    Logs = 8,
    RelayTree = 10,
    Ng = 11,
    Filters = 12,
}

internal sealed record GenesisGuiNextChannelFilterRow(
    Guid FilterId,
    int PersistedIndex,
    GenesisChannelFilterRule Rule,
    string ActionSummary,
    string CriteriaSummary);

internal sealed record GenesisGuiNextYellowPageFilterOption(
    string Id,
    string DisplayName);

/// <summary>
/// Truthful application-facing projection for one playback session in the
/// GUI Next Playing tab. Fields that the current playback contract cannot
/// prove are deliberately absent.
/// </summary>
internal sealed record GenesisGuiNextPlayingEntry(
    PlaybackSessionState State,
    string? Source,
    string? ErrorMessage,
    string? ChannelName,
    string? ChannelId);

internal sealed record GenesisGuiNextActiveRecording(
    ChannelId ChannelId,
    RecordingSessionId SessionId,
    RecordingSessionOrigin Origin,
    string ChannelName,
    string StatusText,
    Guid? AutomaticRuleId,
    string? ErrorMessage)
{
    public string OriginLabel => Origin switch
    {
        RecordingSessionOrigin.Manual => "手動録画",
        RecordingSessionOrigin.AutomaticRule => "自動録画",
        _ => "録画",
    };
}

/// <summary>
/// Framework-neutral state for the primary GUI Next pages. It reuses the
/// shared channel objects supplied by the presence/catalog projection, keeps
/// favorites as stable identities, and retains display-only YP notices outside
/// playable channel state.
/// </summary>
internal sealed partial class GenesisGuiNextTabsViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    internal const string UngroupedFavoriteFilterToken = "__UNGROUPED__";

    private readonly GenesisFavoriteChannelCollection _favorites;
    private readonly GenesisNgChannelCollection _ngChannels;
    private readonly GenesisChannelFilterCollection _channelFilters;
    private readonly GenesisWatchHistoryCollection _watchHistory;
    private readonly GenesisRecordingRuleRepository _recordingRuleRepository;
    private readonly object _recordingRulesLifecycleGate = new();
    private ReadOnlyCollection<GenesisChannelItem> _channels =
        Array.AsReadOnly(Array.Empty<GenesisChannelItem>());
    private ReadOnlyCollection<GenesisChannelItem> _newChannels =
        Array.AsReadOnly(Array.Empty<GenesisChannelItem>());
    private ReadOnlyCollection<GenesisYellowPageNoticeView> _notices =
        Array.AsReadOnly(Array.Empty<GenesisYellowPageNoticeView>());
    private ReadOnlyCollection<GenesisFavoriteChannelProjectionEntry> _favoriteChannels =
        Array.AsReadOnly(Array.Empty<GenesisFavoriteChannelProjectionEntry>());
    private ReadOnlyCollection<GenesisNgChannelProjectionEntry> _ngEntries =
        Array.AsReadOnly(Array.Empty<GenesisNgChannelProjectionEntry>());
    private IReadOnlyList<GenesisChannelItem> _visibleChannels =
        Array.AsReadOnly(Array.Empty<GenesisChannelItem>());
    private IReadOnlyList<GenesisChannelItem> _visibleNewChannels =
        Array.AsReadOnly(Array.Empty<GenesisChannelItem>());
    private IReadOnlyList<GenesisYellowPageNoticeView> _visibleNotices =
        Array.AsReadOnly(Array.Empty<GenesisYellowPageNoticeView>());
    private IReadOnlyList<GenesisFavoriteChannelProjectionEntry> _visibleFavoriteChannels =
        Array.AsReadOnly(Array.Empty<GenesisFavoriteChannelProjectionEntry>());
    private IReadOnlyList<GenesisNgChannelProjectionEntry> _visibleNgChannels =
        Array.AsReadOnly(Array.Empty<GenesisNgChannelProjectionEntry>());
    private IReadOnlyList<GenesisWatchHistoryEntry> _visibleWatchHistory =
        Array.AsReadOnly(Array.Empty<GenesisWatchHistoryEntry>());
    private ReadOnlyCollection<GenesisGuiNextChannelFilterRow> _filterRows =
        Array.AsReadOnly(Array.Empty<GenesisGuiNextChannelFilterRow>());
    private Dictionary<string, GenesisChannelFilterEvaluationResult> _filterEvaluations =
        new(StringComparer.Ordinal);
    private string _filterMutationMessage = string.Empty;
    private ReadOnlyCollection<GenesisGuiNextPlayingEntry> _playing =
        Array.AsReadOnly(Array.Empty<GenesisGuiNextPlayingEntry>());
    private ReadOnlyCollection<GenesisGuiNextActiveRecording> _activeRecordings =
        Array.AsReadOnly(Array.Empty<GenesisGuiNextActiveRecording>());
    private bool _activeRecordingsAvailable;
    private ReadOnlyCollection<GenesisGuiNextYellowPageFilterOption> _yellowPageFilters =
        Array.AsReadOnly(Array.Empty<GenesisGuiNextYellowPageFilterOption>());
    private GenesisChannelPresenceSnapshot? _presence;
    private GenesisGuiNextTab _selectedTab;
    private GenesisGuiNextPlayingPageMode _playingPageMode = GenesisGuiNextPlayingPageMode.Playing;
    private GenesisGuiNextRecordingPageMode _recordingPageMode =
        GenesisGuiNextRecordingPageMode.ActiveRecordings;
    private IReadOnlyList<GenesisGuiNextRecordingRuleRow> _recordingRuleRows =
        Array.AsReadOnly(Array.Empty<GenesisGuiNextRecordingRuleRow>());
    private GenesisRecordingRuleRepositorySnapshot? _recordingRulesSnapshot;
    private CancellationTokenSource? _recordingRulesLoadCancellation;
    private TaskCompletionSource _recordingRulesLoadsDrained = CreateCompletedDrainSource();
    private int _activeRecordingRulesLoads;
    private long _recordingRulesLoadRevision;
    private bool _isRecordingRulesLoading;
    private bool _disposed;
    private string _recordingRuleMutationMessage = string.Empty;
    private string _searchText = string.Empty;
    private string? _selectedYellowPageId;
    private string? _selectedFavoriteGroup;

    public GenesisGuiNextTabsViewModel(
        GenesisFavoriteChannelCollection favorites)
        : this(favorites, new GenesisRecordingRuleRepository(path: null))
    {
    }

    public GenesisGuiNextTabsViewModel(
        GenesisFavoriteChannelCollection favorites,
        GenesisRecordingRuleRepository recordingRuleRepository,
        IGenesisRecordingLibraryController? recordingLibraryController = null,
        IGenesisRecordingHistoryController? recordingHistoryController = null,
        GenesisNgChannelCollection? ngChannels = null,
        GenesisChannelFilterCollection? channelFilters = null,
        GenesisWatchHistoryCollection? watchHistory = null)
    {
        ArgumentNullException.ThrowIfNull(favorites);
        ArgumentNullException.ThrowIfNull(recordingRuleRepository);
        _favorites = favorites;
        _ngChannels = ngChannels ?? new GenesisNgChannelCollection();
        _channelFilters = channelFilters ?? new GenesisChannelFilterCollection();
        _watchHistory = watchHistory ?? new GenesisWatchHistoryCollection();
        _watchHistory.Changed += OnWatchHistoryChanged;
        _recordingRuleRepository = recordingRuleRepository;
        RuleMutations = new(recordingRuleRepository, PublishRecordingRulesSnapshot);
        RuleMutations.AvailabilityChanged += OnRuleMutationAvailabilityChanged;
        RuleEditor = new(RuleMutations);
        _selectedTab = GenesisGuiNextTab.Channels;
        RebuildFilterEvaluations();
        RebuildFilterRows();
        RebuildFavorites();
        RebuildNgChannels();
        RebuildVisibleChannelViews();
        BindRecordingLibraryController(recordingLibraryController);
        BindRecordingHistoryController(recordingHistoryController);
    }

    public event PropertyChangedEventHandler? PropertyChanged;


    public GenesisGuiNextTab SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (_selectedTab == value)
            {
                return;
            }

            _selectedTab = value;
            if (value != GenesisGuiNextTab.Publishing) MaskPublishingKey();
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanRefreshRecordingLibrary));
            RecordingHistoryPageChanged();
        }
    }

    public async ValueTask DisposeAsync()
    {
        ClosePublishingView();
        Task drained;
        Task libraryDrained;
        CancellationTokenSource? libraryCancellation;
        CancellationTokenSource? cancellation;
        lock (_recordingRulesLifecycleGate)
        {
            if (_disposed)
            {
                drained = _recordingRulesLoadsDrained.Task;
                cancellation = null;
            }
            else
            {
                _disposed = true;
                cancellation = _recordingRulesLoadCancellation;
                drained = _recordingRulesLoadsDrained.Task;
            }
            libraryCancellation = _recordingLibraryCancellation;
            libraryDrained = _recordingLibraryDrained.Task;
        }

        var historyDrained = CancelRecordingHistoryForDisposal();
        cancellation?.Cancel();
        try { libraryCancellation?.Cancel(); }
        catch (ObjectDisposedException) { }
        catch (AggregateException)
        {
            // A controller's cancellation callback cannot prevent lifecycle drain.
        }
        await RuleEditor.DisposeAsync().ConfigureAwait(false);
        await RuleMutations.DisposeAsync().ConfigureAwait(false);
        RuleMutations.AvailabilityChanged -= OnRuleMutationAvailabilityChanged;
        _watchHistory.Changed -= OnWatchHistoryChanged;
        await drained.ConfigureAwait(false);
        await libraryDrained.ConfigureAwait(false);
        await historyDrained.ConfigureAwait(false);
        _recordingHistoryCancellation.Dispose();
        cancellation?.Dispose();
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            var next = value ?? string.Empty;
            if (string.Equals(_searchText, next, StringComparison.Ordinal))
            {
                return;
            }

            _searchText = next;
            OnPropertyChanged();
            RebuildVisibleChannelViews();
        }
    }

    public string? SelectedYellowPageId
    {
        get => _selectedYellowPageId;
        set
        {
            var next = NormalizeYellowPageId(value);
            if (next is not null && !ContainsYellowPageFilter(next))
            {
                next = null;
            }

            if (string.Equals(
                _selectedYellowPageId,
                next,
                StringComparison.Ordinal))
            {
                return;
            }

            _selectedYellowPageId = next;
            OnPropertyChanged();
            RebuildVisibleChannelViews();
        }
    }

    public string? SelectedFavoriteGroup
    {
        get => _selectedFavoriteGroup;
        set
        {
            var next = string.IsNullOrWhiteSpace(value)
                ? null
                : string.Equals(value, UngroupedFavoriteFilterToken, StringComparison.Ordinal)
                    ? UngroupedFavoriteFilterToken
                    : GenesisFavoriteChannel.NormalizeGroup(value);
            if (string.Equals(_selectedFavoriteGroup, next, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _selectedFavoriteGroup = next;
            OnPropertyChanged();
            RebuildVisibleChannelViews();
        }
    }

    public IReadOnlyList<string> FavoriteGroups => _favorites.GetDistinctGroups();

    public GenesisGuiNextPlayingPageMode PlayingPageMode
    {
        get => _playingPageMode;
        set
        {
            if (_playingPageMode == value)
            {
                return;
            }

            _playingPageMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsWatchHistoryPage));
            OnPropertyChanged(nameof(Playing));
            OnPropertyChanged(nameof(PlayingCount));
        }
    }

    public bool IsWatchHistoryPage =>
        SelectedTab == GenesisGuiNextTab.Playing &&
        _playingPageMode == GenesisGuiNextPlayingPageMode.WatchHistory;

    public IReadOnlyList<GenesisWatchHistoryEntry> WatchHistory => _watchHistory.Snapshot;

    public IReadOnlyList<GenesisWatchHistoryEntry> VisibleWatchHistory => _visibleWatchHistory;

    public bool SetFavoriteGroup(GenesisChannelItem channel, string? group)
    {
        if (!_favorites.SetGroup(channel, group))
        {
            return false;
        }

        RebuildFavorites();
        RebuildVisibleChannelViews();
        OnPropertyChanged(nameof(FavoriteGroups));
        return true;
    }

    public bool SetFavoriteGroup(string stableKey, string? group)
    {
        if (!_favorites.SetGroup(stableKey, group))
        {
            return false;
        }

        RebuildFavorites();
        RebuildVisibleChannelViews();
        OnPropertyChanged(nameof(FavoriteGroups));
        return true;
    }

    public bool SetFavoriteCustomNotificationSound(GenesisChannelItem channel, string? soundPath)
    {
        if (!_favorites.SetCustomNotificationSound(channel, soundPath))
        {
            return false;
        }

        RebuildFavorites();
        RebuildVisibleChannelViews();
        return true;
    }

    public bool SetFavoriteCustomNotificationSound(string stableKey, string? soundPath)
    {
        if (!_favorites.SetCustomNotificationSound(stableKey, soundPath))
        {
            return false;
        }

        RebuildFavorites();
        RebuildVisibleChannelViews();
        return true;
    }

    public GenesisFavoriteChannel? FindManualFavorite(GenesisChannelItem channel) =>
        _favorites.Find(channel);

    public bool RemoveWatchHistory(string stableKey) =>
        _watchHistory.Remove(stableKey);

    public bool ClearWatchHistory() =>
        _watchHistory.Clear();

    internal void RecordPlaybackHistory(PlaybackSessionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CatalogChannel is { } channel)
        {
            _watchHistory.RecordWatch(channel);
        }
        else
        {
            _watchHistory.RecordWatch(request.Source, request.ChannelName, request.ChannelId);
        }
    }

    private void OnWatchHistoryChanged()
    {
        _visibleWatchHistory = GenesisChannelSearchFilter.ApplyWatchHistory(_watchHistory.Snapshot, _searchText);
        OnPropertyChanged(nameof(WatchHistory));
        OnPropertyChanged(nameof(VisibleWatchHistory));
        OnPropertyChanged(nameof(Playing));
    }

    public IReadOnlyList<GenesisChannelItem> Channels => _channels;

    public IReadOnlyList<GenesisChannelItem> NewChannels => _newChannels;

    public IReadOnlyList<GenesisYellowPageNoticeView> Notices => _notices;

    public IReadOnlyList<GenesisFavoriteChannelProjectionEntry> FavoriteChannels =>
        _favoriteChannels;

    public IReadOnlyList<GenesisNgChannelProjectionEntry> NgChannels =>
        _ngEntries;

    public IReadOnlyList<GenesisChannelItem> VisibleChannels => _visibleChannels;

    public IReadOnlyList<GenesisChannelItem> VisibleNewChannels => _visibleNewChannels;

    public IReadOnlyList<GenesisYellowPageNoticeView> VisibleNotices => _visibleNotices;

    public IReadOnlyList<GenesisFavoriteChannelProjectionEntry> VisibleFavoriteChannels =>
        _visibleFavoriteChannels;

    public IReadOnlyList<GenesisNgChannelProjectionEntry> VisibleNgChannels =>
        _visibleNgChannels;

    public IReadOnlyList<GenesisGuiNextChannelFilterRow> FilterRows => _filterRows;

    public IReadOnlyList<GenesisChannelFilterRule> FilterRules => _channelFilters.Snapshot;

    public IReadOnlyDictionary<string, GenesisChannelFilterEvaluationResult> FilterEvaluations => _filterEvaluations;

    public string FilterStatusText => _filterMutationMessage.Length != 0
        ? _filterMutationMessage
        : _filterRows.Count == 0
            ? "チャンネルフィルタはありません"
            : $"チャンネルフィルタ: {_filterRows.Count} 件（上から優先適用）";

    public Guid? FilterSelectionAfterSave { get; private set; }
    public void ClearFilterSelectionAfterSave() => FilterSelectionAfterSave = null;

    public IReadOnlyList<GenesisGuiNextPlayingEntry> Playing => _playing;

    public IReadOnlyList<GenesisGuiNextActiveRecording> ActiveRecordings => _activeRecordings;

    public IReadOnlyList<GenesisGuiNextActiveRecording> ActiveManualRecordings =>
        Array.AsReadOnly(_activeRecordings
            .Where(static recording => recording.Origin == RecordingSessionOrigin.Manual)
            .ToArray());

    public bool ActiveRecordingsAvailable => _activeRecordingsAvailable;

    public IReadOnlyList<GenesisGuiNextYellowPageFilterOption> YellowPageFilters =>
        _yellowPageFilters;

    public int ChannelCount => _channels.Count;

    public int NewChannelCount => _newChannels.Count;

    public int NoticeCount => _notices.Count;

    public int FavoriteChannelCount => _favoriteChannels.Count;

    public int NgChannelCount => _ngEntries.Count;

    public int VisibleChannelCount => _visibleChannels.Count;

    public int VisibleNewChannelCount => _visibleNewChannels.Count;

    public int VisibleNoticeCount => _visibleNotices.Count;

    public int VisibleFavoriteChannelCount => _visibleFavoriteChannels.Count;

    public int VisibleNgChannelCount => _visibleNgChannels.Count;

    public int PlayingCount => _playing.Count;

    public int ActiveRecordingCount => _activeRecordings.Count;

    public int ActiveManualRecordingCount => ActiveManualRecordings.Count;

    private static TaskCompletionSource CreateCompletedDrainSource()
    {
        var source = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        source.SetResult();
        return source;
    }

    public void UpdatePlayback(PlaybackSessionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var next = snapshot.State is not (PlaybackSessionState.Starting or
            PlaybackSessionState.Playing or
            PlaybackSessionState.Stopping)
                ? Array.AsReadOnly(Array.Empty<GenesisGuiNextPlayingEntry>())
                : Array.AsReadOnly(new[]
            {
                new GenesisGuiNextPlayingEntry(
                    snapshot.State,
                    snapshot.Source,
                    snapshot.ErrorMessage,
                    snapshot.ChannelName,
                    snapshot.ChannelId),
            });

        if (_playing.SequenceEqual(next))
        {
            return;
        }

        _playing = next;
        OnPropertyChanged(nameof(Playing));
        OnPropertyChanged(nameof(PlayingCount));
    }

    public void UpdateActiveRecordings(
        IReadOnlyList<GenesisGuiNextActiveRecording> recordings,
        bool isAvailable = true)
    {
        ArgumentNullException.ThrowIfNull(recordings);
        var next = Array.AsReadOnly(recordings.ToArray());
        if (_activeRecordings.SequenceEqual(next) &&
            _activeRecordingsAvailable == isAvailable)
        {
            return;
        }

        _activeRecordings = next;
        _activeRecordingsAvailable = isAvailable;
        OnPropertyChanged(nameof(ActiveRecordings));
        OnPropertyChanged(nameof(ActiveRecordingCount));
        OnPropertyChanged(nameof(ActiveRecordingsAvailable));
        OnPropertyChanged(nameof(ActiveManualRecordings));
        OnPropertyChanged(nameof(ActiveManualRecordingCount));
    }

    internal IReadOnlyList<GenesisAutomaticRecordingSuppressionRow> SuppressionRows { get; private set; } = [];

    internal void UpdateSuppression(IReadOnlyList<GenesisAutomaticRecordingSuppressionRow> rows)
    {
        if (SuppressionRows.SequenceEqual(rows)) return;
        SuppressionRows = Array.AsReadOnly(rows.ToArray());
        OnPropertyChanged(nameof(SuppressionRows));
        OnPropertyChanged(nameof(ActiveRecordings));
    }

    public void UpdateActiveManualRecordings(
        IReadOnlyList<GenesisGuiNextActiveRecording> recordings) =>
        UpdateActiveRecordings(recordings);

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new(propertyName));
}
