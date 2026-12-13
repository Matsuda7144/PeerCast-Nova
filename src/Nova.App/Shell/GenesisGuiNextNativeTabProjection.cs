using System.Collections.ObjectModel;

namespace PeerCast.Nova.App;

/// <summary>
/// One native list row for a GUI Next primary tab. Channel rows use
/// DisplayChannel for presentation metadata and InteractiveChannel only when the
/// current application state proves the row is a live playable catalog channel.
/// Rule rows carry their own immutable projection and are never interactive.
/// </summary>
internal sealed record GenesisGuiNextNativeTabRow(
    GenesisChannelItem DisplayChannel,
    GenesisChannelItem? InteractiveChannel,
    GenesisGuiNextActiveRecording? ActiveRecording = null,
    GenesisGuiNextRecordingRuleRow? RecordingRule = null,
    GenesisAutomaticRecordingSuppressionRow? Suppression = null,
    GenesisGuiNextRecordingLibraryRow? RecordingLibrary = null,
    GenesisGuiNextRecordingHistoryRow? RecordingHistory = null,
    string? StableSelectionKey = null,
    GenesisGuiNextLogRow? Log = null,
    NovaObsPublishingReadOnlySnapshot? Publishing = null,
    bool IsUnobservedFavorite = false,
    GenesisGuiNextChannelFilterRow? ChannelFilter = null,
    bool IsUnobservedNg = false,
    int? TextColorRef = null,
    int? BackgroundColorRef = null,
    GenesisWatchHistoryEntry? WatchHistory = null,
    string? FavoriteGroup = null,
    string? FavoriteCustomSoundFileName = null)
{
    public bool IsInteractive => InteractiveChannel is not null && RecordingRule is null && Suppression is null && RecordingLibrary is null && RecordingHistory is null && Log is null && Publishing is null && ChannelFilter is null;

    public GenesisGuiNextActiveRecording? ActiveManualRecording =>
        ActiveRecording?.Origin == PeerCast.Nova.Core.Recording.RecordingSessionOrigin.Manual
            ? ActiveRecording
            : null;
}

/// <summary>
/// Framework-neutral adapter from the heterogeneous GUI Next tab projections to
/// the existing Genesis list. Channel rows keep offline favorites and playback
/// snapshots non-interactive; rule rows carry a separate typed projection so
/// rule data is never rendered through channel-specific columns.
/// </summary>
internal static class GenesisGuiNextNativeTabProjection
{
    internal const string UnobservedFavoriteDescription = "現在の詳細は未取得";

    internal static string GetRecordingEmptyStateText(
        bool snapshotAvailable,
        int activeRecordingCount) =>
        !snapshotAvailable
            ? "録画状態を確認できません"
            : activeRecordingCount > 0
                ? "録画中のチャンネルを選択してください"
                : "現在録画中のチャンネルはありません";

    public static IReadOnlyList<GenesisGuiNextNativeTabRow> Create(
        GenesisGuiNextTabsViewModel tabs)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        return Create(tabs, tabs.SelectedTab);
    }

    internal static IReadOnlyList<GenesisGuiNextNativeTabRow> Create(
        GenesisGuiNextTabsViewModel tabs,
        GenesisGuiNextTab selectedTab)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        return selectedTab switch
        {
            GenesisGuiNextTab.Channels => ProjectChannels(tabs),
            GenesisGuiNextTab.RelayTree => Array.AsReadOnly(Array.Empty<GenesisGuiNextNativeTabRow>()),
            GenesisGuiNextTab.New => CreateLiveChannels(tabs.VisibleNewChannels, tabs),
            GenesisGuiNextTab.Favorites => ProjectFavorites(tabs.VisibleFavoriteChannels, tabs),
            GenesisGuiNextTab.Ng => ProjectNg(tabs.VisibleNgChannels, tabs),
            GenesisGuiNextTab.Filters => ProjectFilters(tabs.FilterRows),
            GenesisGuiNextTab.Playing => tabs.PlayingPageMode == GenesisGuiNextPlayingPageMode.WatchHistory
                ? ProjectWatchHistory(tabs.VisibleWatchHistory, tabs.Channels, tabs)
                : ProjectPlaying(tabs.Playing),
            GenesisGuiNextTab.Publishing => Array.AsReadOnly(tabs.PublishingRows.Select(static row =>
                new GenesisGuiNextNativeTabRow(new(string.Empty, string.Empty), null, Publishing: row)).ToArray()),
            GenesisGuiNextTab.Logs => Array.AsReadOnly(tabs.LogRows.Select(static row =>
                new GenesisGuiNextNativeTabRow(new(string.Empty, string.Empty), InteractiveChannel: null, Log: row)).ToArray()),
            GenesisGuiNextTab.Recording => tabs.RecordingPageMode switch
            {
                GenesisGuiNextRecordingPageMode.ActiveRecordings =>
                    Array.AsReadOnly(ProjectActiveRecordings(tabs.ActiveRecordings).Concat(
                        ProjectSuppressed(tabs)).ToArray()),
                GenesisGuiNextRecordingPageMode.Rules =>
                    ProjectRecordingRules(tabs.RecordingRuleRows),
                GenesisGuiNextRecordingPageMode.History =>
                    Array.AsReadOnly(tabs.RecordingHistoryRows.Select(static row =>
                        new GenesisGuiNextNativeTabRow(new(string.Empty, string.Empty),
                            InteractiveChannel: null, RecordingHistory: row)).ToArray()),
                GenesisGuiNextRecordingPageMode.Library =>
                    Array.AsReadOnly(tabs.RecordingLibraryRows.Select(static row =>
                        new GenesisGuiNextNativeTabRow(new(string.Empty, string.Empty),
                            InteractiveChannel: null, RecordingLibrary: row)).ToArray()),
                _ => Array.AsReadOnly(Array.Empty<GenesisGuiNextNativeTabRow>()),
            },
            _ => Array.AsReadOnly(Array.Empty<GenesisGuiNextNativeTabRow>()),
        };
    }

    private static IEnumerable<GenesisGuiNextNativeTabRow> ProjectSuppressed(GenesisGuiNextTabsViewModel tabs)
    {
        var currentNames = new Dictionary<PeerCast.Nova.Core.Channels.ChannelId, string>();
        foreach (var channel in tabs.Channels)
            if (GenesisRecordingCandidateAdapter.TryGetChannelId(channel, out var channelId) && channelId is not null)
                currentNames.TryAdd(channelId, channel.Name);

        return tabs.SuppressionRows.Where(e => e.State == GenesisAutomaticRecordingSuppressionState.Committed)
            .Select(e => new GenesisGuiNextNativeTabRow(
                new GenesisChannelItem(currentNames.GetValueOrDefault(e.ChannelId) ??
                    "一覧にないチャンネル · " + e.ChannelId.Value.ToString("N").ToUpperInvariant(),
                    string.Empty, Description: "自動録画を抑止中 · 停止時の対象ルール: " + e.RuleId.ToString("D") + " · " + e.StatusText,
                    Type: "自動録画を抑止中", ChannelId: e.ChannelId.Value.ToString("N").ToUpperInvariant()),
                InteractiveChannel: null, Suppression: e));
    }

    internal static ReadOnlyCollection<GenesisGuiNextNativeTabRow> CreateLiveChannels(
        IReadOnlyList<GenesisChannelItem> channels,
        GenesisGuiNextTabsViewModel? tabs = null)
    {
        ArgumentNullException.ThrowIfNull(channels);
        return Array.AsReadOnly(
            channels
                .Select(channel =>
                {
                    var eval = tabs?.EvaluateChannelFilter(channel) ?? GenesisChannelFilterEvaluationResult.None;
                    return new GenesisGuiNextNativeTabRow(
                        channel,
                        channel,
                        TextColorRef: eval.TextColorRef,
                        BackgroundColorRef: eval.BackgroundColorRef);
                })
                .ToArray());
    }

    internal static ReadOnlyCollection<GenesisGuiNextNativeTabRow> CreateNoticeRows(
        IReadOnlyList<GenesisYellowPageNoticeView> notices)
    {
        ArgumentNullException.ThrowIfNull(notices);
        return Array.AsReadOnly(
            notices
                .Select(static notice =>
                {
                    var display = new GenesisChannelItem(
                        notice.Notice.Name,
                        string.Empty,
                        Description: notice.Notice.Description,
                        Type: notice.Notice.Type)
                    {
                        YellowPage = notice.YellowPageName,
                    };
                    return new GenesisGuiNextNativeTabRow(
                        display,
                        InteractiveChannel: null,
                        StableSelectionKey: notice.StableKey);
                })
                .ToArray());
    }

    private static ReadOnlyCollection<GenesisGuiNextNativeTabRow> ProjectChannels(
        GenesisGuiNextTabsViewModel tabs)
    {
        var ordered = GenesisChannelListOrdering.Apply(
            tabs.VisibleChannels,
            sort: null,
            ch => tabs.EvaluateChannelFilter(ch).FilterSortRank);
        var rows = new List<GenesisGuiNextNativeTabRow>(
            ordered.Count + tabs.VisibleNotices.Count);
        rows.AddRange(CreateLiveChannels(ordered, tabs));
        rows.AddRange(CreateNoticeRows(tabs.VisibleNotices));
        return Array.AsReadOnly(rows.ToArray());
    }

    private static ReadOnlyCollection<GenesisGuiNextNativeTabRow> ProjectFavorites(
        IReadOnlyList<GenesisFavoriteChannelProjectionEntry> favorites,
        GenesisGuiNextTabsViewModel? tabs = null) =>
        Array.AsReadOnly(
            favorites
                .Select(favorite =>
                {
                    var saved = favorite.Favorite;
                    var group = GenesisFavoriteChannel.NormalizeGroup(saved.Group);
                    var soundFileName = string.IsNullOrWhiteSpace(saved.CustomNotificationSoundPath)
                        ? null
                        : Path.GetFileName(saved.CustomNotificationSoundPath);
                    if (favorite.CurrentChannel is { } currentChannel)
                    {
                        var eval = tabs?.EvaluateChannelFilter(currentChannel) ?? GenesisChannelFilterEvaluationResult.None;
                        return new GenesisGuiNextNativeTabRow(
                            currentChannel,
                            currentChannel,
                            TextColorRef: eval.TextColorRef,
                            BackgroundColorRef: eval.BackgroundColorRef,
                            FavoriteGroup: group,
                            FavoriteCustomSoundFileName: soundFileName);
                    }

                    // Retain the original source and channel ID for favorite identity and
                    // removal, but do not present last-known metadata as current details.
                    return new GenesisGuiNextNativeTabRow(
                        new GenesisChannelItem(
                            saved.Name,
                            saved.LastKnownSource,
                            Description: UnobservedFavoriteDescription,
                            ChannelId: saved.ChannelId),
                        InteractiveChannel: null,
                        StableSelectionKey: saved.StableKey,
                        IsUnobservedFavorite: true,
                        FavoriteGroup: group,
                        FavoriteCustomSoundFileName: soundFileName);
                })
                .ToArray());

    private static ReadOnlyCollection<GenesisGuiNextNativeTabRow> ProjectNg(
        IReadOnlyList<GenesisNgChannelProjectionEntry> ngChannels,
        GenesisGuiNextTabsViewModel? tabs = null) =>
        Array.AsReadOnly(
            ngChannels
                .Select(ng =>
                {
                    if (ng.CurrentChannel is { } currentChannel)
                    {
                        var eval = tabs?.EvaluateChannelFilter(currentChannel) ?? GenesisChannelFilterEvaluationResult.None;
                        return new GenesisGuiNextNativeTabRow(
                            currentChannel,
                            currentChannel,
                            TextColorRef: eval.TextColorRef,
                            BackgroundColorRef: eval.BackgroundColorRef);
                    }

                    var saved = ng.NgChannel;
                    return new GenesisGuiNextNativeTabRow(
                        new GenesisChannelItem(
                            saved.Name,
                            saved.LastKnownSource,
                            Description: UnobservedFavoriteDescription,
                            ChannelId: saved.ChannelId),
                        InteractiveChannel: null,
                        StableSelectionKey: saved.StableKey,
                        IsUnobservedNg: true);
                })
                .ToArray());

    private static ReadOnlyCollection<GenesisGuiNextNativeTabRow> ProjectFilters(
        IReadOnlyList<GenesisGuiNextChannelFilterRow> filters) =>
        Array.AsReadOnly(
            filters
                .Select(static filter => new GenesisGuiNextNativeTabRow(
                    DisplayChannel: new GenesisChannelItem(string.Empty, string.Empty),
                    InteractiveChannel: null,
                    ChannelFilter: filter))
                .ToArray());

    private static ReadOnlyCollection<GenesisGuiNextNativeTabRow> ProjectPlaying(
        IReadOnlyList<GenesisGuiNextPlayingEntry> playing) =>
        Array.AsReadOnly(
            playing
                .Select(static entry =>
                {
                    var source = entry.Source ?? string.Empty;
                    var name = string.IsNullOrWhiteSpace(entry.ChannelName)
                        ? source
                        : entry.ChannelName;
                    var details = string.IsNullOrWhiteSpace(source)
                        ? entry.State.ToString()
                        : $"{entry.State} · {source}";
                    if (!string.IsNullOrWhiteSpace(entry.ErrorMessage))
                    {
                        details = $"{details} — {entry.ErrorMessage}";
                    }

                    return new GenesisGuiNextNativeTabRow(
                        new GenesisChannelItem(
                            name,
                            source,
                            Description: details,
                            ChannelId: entry.ChannelId),
                        InteractiveChannel: null);
                })
                .ToArray());

    private static ReadOnlyCollection<GenesisGuiNextNativeTabRow> ProjectWatchHistory(
        IReadOnlyList<GenesisWatchHistoryEntry> historyEntries,
        IReadOnlyList<GenesisChannelItem> liveChannels,
        GenesisGuiNextTabsViewModel tabs)
    {
        var liveByKey = new Dictionary<string, GenesisChannelItem>(StringComparer.Ordinal);
        var liveByName = new Dictionary<string, GenesisChannelItem>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < liveChannels.Count; i++)
        {
            var ch = liveChannels[i];
            liveByKey.TryAdd(GenesisChannelIdentity.GetStableKey(ch), ch);
            if (GenesisFavoriteChannel.NormalizeMatchName(ch.Name) is { } name)
            {
                liveByName.TryAdd(name, ch);
            }
        }

        var rows = new GenesisGuiNextNativeTabRow[historyEntries.Count];
        for (var i = 0; i < historyEntries.Count; i++)
        {
            var entry = historyEntries[i];
            GenesisChannelItem? live = null;
            if (!liveByKey.TryGetValue(entry.StableKey, out live) &&
                GenesisFavoriteChannel.NormalizeMatchName(entry.ChannelName) is { } normalizedName)
            {
                _ = liveByName.TryGetValue(normalizedName, out live);
            }

            var watchedLocal = entry.LastWatchedAtUtc.ToLocalTime();
            var watchSummary = $"最終視聴: {watchedLocal:MM/dd HH:mm} · {entry.WatchCount} 回";
            if (live is not null)
            {
                var eval = tabs.EvaluateChannelFilter(live);
                var desc = string.IsNullOrWhiteSpace(live.DetailsText)
                    ? $"配信中 · {watchSummary}"
                    : $"配信中 · {watchSummary} · {live.DetailsText}";
                var display = live with { Description = desc };
                rows[i] = new GenesisGuiNextNativeTabRow(
                    display,
                    live,
                    StableSelectionKey: entry.StableKey,
                    TextColorRef: eval.TextColorRef,
                    BackgroundColorRef: eval.BackgroundColorRef,
                    WatchHistory: entry);
            }
            else
            {
                var display = new GenesisChannelItem(
                    entry.ChannelName,
                    entry.Source,
                    Description: $"未配信 · {watchSummary}",
                    Type: entry.Type,
                    ChannelId: entry.ChannelId)
                {
                    Genre = entry.Genre,
                    YellowPage = entry.YellowPage,
                };
                rows[i] = new GenesisGuiNextNativeTabRow(
                    display,
                    InteractiveChannel: null,
                    StableSelectionKey: entry.StableKey,
                    WatchHistory: entry);
            }
        }

        return Array.AsReadOnly(rows);
    }

    private static ReadOnlyCollection<GenesisGuiNextNativeTabRow>
        ProjectActiveRecordings(
            IReadOnlyList<GenesisGuiNextActiveRecording> recordings) =>
        Array.AsReadOnly(
            recordings
                .Select(static recording =>
                {
                    var description = string.IsNullOrWhiteSpace(recording.ErrorMessage)
                        ? $"状態: {recording.StatusText}"
                        : $"状態: {recording.StatusText}  {recording.ErrorMessage}";
                    return new GenesisGuiNextNativeTabRow(
                        new GenesisChannelItem(
                            recording.ChannelName,
                            Source: string.Empty,
                            Description: description,
                            Type: recording.OriginLabel,
                            ChannelId: recording.ChannelId.Value.ToString("N")
                                .ToUpperInvariant()),
                        InteractiveChannel: null,
                        ActiveRecording: recording);
                })
                .ToArray());

    private static ReadOnlyCollection<GenesisGuiNextNativeTabRow>
        ProjectRecordingRules(
            IReadOnlyList<GenesisGuiNextRecordingRuleRow> rules) =>
        Array.AsReadOnly(
            rules
                .Select(static rule => new GenesisGuiNextNativeTabRow(
                    DisplayChannel: new GenesisChannelItem(string.Empty, string.Empty),
                    InteractiveChannel: null,
                    RecordingRule: rule))
                .ToArray());
}
