namespace PeerCast.Nova.App;

internal sealed partial class GenesisGuiNextTabsViewModel
{
    public GenesisFavoriteChannelMutationResult AddFavorite(
        GenesisChannelItem channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        var result = _favorites.AddOrUpdate(channel);
        if (result != GenesisFavoriteChannelMutationResult.Unchanged)
        {
            RefreshFilterStateAndViews();
        }

        return result;
    }

    public bool RemoveFavorite(GenesisChannelItem channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        var removed = _favorites.Remove(channel);
        if (removed)
        {
            RefreshFilterStateAndViews();
        }

        return removed;
    }

    public bool IsFavorite(GenesisChannelItem channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return _favorites.Contains(channel) || EvaluateChannelFilter(channel).IsFavorite;
    }

    public bool IsManualFavorite(GenesisChannelItem channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return _favorites.Contains(channel);
    }

    public GenesisNgChannelMutationResult AddNg(GenesisChannelItem channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        var result = _ngChannels.AddOrUpdate(channel);
        if (result != GenesisNgChannelMutationResult.Unchanged)
        {
            RefreshFilterStateAndViews();
        }

        return result;
    }

    public bool RemoveNg(GenesisChannelItem channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        var removed = _ngChannels.Remove(channel);
        if (removed)
        {
            RefreshFilterStateAndViews();
        }

        return removed;
    }

    public bool IsManualNg(GenesisChannelItem channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return _ngChannels.Contains(channel);
    }

    public bool IsNg(GenesisChannelItem channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return EvaluateChannelFilter(channel).IsNg;
    }

    public GenesisChannelFilterEvaluationResult EvaluateChannelFilter(GenesisChannelItem channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        var key = GenesisChannelIdentity.GetStableKey(channel);
        if (_filterEvaluations.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var isNew = _newChannels.Any(candidate =>
            string.Equals(GenesisChannelIdentity.GetStableKey(candidate), key, StringComparison.Ordinal));
        return GenesisChannelFilterEvaluator.Evaluate(
            channel,
            isNew,
            _channelFilters.Snapshot,
            _favorites.Contains(channel),
            _ngChannels.Contains(channel));
    }

    public bool AddFilter(GenesisChannelFilterRule rule, out string? errorMessage)
    {
        var (normalized, error) = GenesisChannelFilterValidator.Validate(rule);
        if (normalized is null || error is not null)
        {
            errorMessage = error ?? "フィルタを保存できませんでした。";
            return false;
        }

        if (!_channelFilters.Add(normalized))
        {
            errorMessage = "フィルタを保存できませんでした。";
            return false;
        }

        FilterSelectionAfterSave = normalized.Id;
        _filterMutationMessage = string.Empty;
        RefreshFilterStateAndViews();
        errorMessage = null;
        return true;
    }

    public bool UpdateFilter(GenesisChannelFilterRule rule, out string? errorMessage)
    {
        var (normalized, error) = GenesisChannelFilterValidator.Validate(rule);
        if (normalized is null || error is not null)
        {
            errorMessage = error ?? "フィルタを保存できませんでした。";
            return false;
        }

        if (!_channelFilters.Update(normalized))
        {
            errorMessage = "フィルタを保存できませんでした。";
            return false;
        }

        FilterSelectionAfterSave = normalized.Id;
        _filterMutationMessage = string.Empty;
        RefreshFilterStateAndViews();
        errorMessage = null;
        return true;
    }

    public bool RemoveFilter(Guid id)
    {
        if (!_channelFilters.Remove(id))
        {
            return false;
        }

        _filterMutationMessage = string.Empty;
        RefreshFilterStateAndViews();
        return true;
    }

    public bool ToggleFilterEnabled(Guid id)
    {
        var current = _channelFilters.Snapshot.FirstOrDefault(r => r.Id == id);
        if (current is null || !_channelFilters.SetEnabled(id, !current.IsEnabled))
        {
            return false;
        }

        FilterSelectionAfterSave = id;
        _filterMutationMessage = string.Empty;
        RefreshFilterStateAndViews();
        return true;
    }

    public bool MoveFilterUp(Guid id)
    {
        if (!_channelFilters.MoveUp(id))
        {
            return false;
        }

        FilterSelectionAfterSave = id;
        _filterMutationMessage = string.Empty;
        RefreshFilterStateAndViews();
        return true;
    }

    public bool MoveFilterDown(Guid id)
    {
        if (!_channelFilters.MoveDown(id))
        {
            return false;
        }

        FilterSelectionAfterSave = id;
        _filterMutationMessage = string.Empty;
        RefreshFilterStateAndViews();
        return true;
    }

    public bool CanMoveFilterUp(Guid? id)
    {
        if (id is not { } target) return false;
        var list = _channelFilters.Snapshot;
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].Id == target) return i > 0;
        }
        return false;
    }

    public bool CanMoveFilterDown(Guid? id)
    {
        if (id is not { } target) return false;
        var list = _channelFilters.Snapshot;
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].Id == target) return i < list.Count - 1;
        }
        return false;
    }

    public string FilterToggleLabel(Guid? id) =>
        _channelFilters.Snapshot.FirstOrDefault(r => r.Id == id)?.IsEnabled == true
            ? "無効化"
            : "有効化";

    private void RefreshFavoriteMetadata()
    {
        IEnumerable<GenesisChannelItem> currentChannels = _channels;
        if (_presence is not null)
        {
            currentChannels = _presence.Entries
                .Where(static entry => entry.IsCurrentlyObserved)
                .Select(static entry => entry.Channel);
        }

        // Catalog-driven metadata is auxiliary to the successful refresh. Update the
        // in-memory last-known copy now, but leave disk persistence coalesced to the
        // next explicit favorite mutation or the application's final shutdown save.
        _favorites.RefreshKnownMetadata(currentChannels);
    }

    private void RefreshNgMetadata()
    {
        IEnumerable<GenesisChannelItem> currentChannels = _channels;
        if (_presence is not null)
        {
            currentChannels = _presence.Entries
                .Where(static entry => entry.IsCurrentlyObserved)
                .Select(static entry => entry.Channel);
        }

        _ngChannels.RefreshKnownMetadata(currentChannels);
    }

    private void RefreshFilterStateAndViews()
    {
        RebuildFilterEvaluations();
        RebuildFilterRows();
        RebuildFavorites();
        RebuildNgChannels();
        RebuildVisibleChannelViews();
    }

    internal void RefreshAfterBackupRestore() => RefreshFilterStateAndViews();

    private void RebuildFilterEvaluations()
    {
        var rules = _channelFilters.Snapshot;
        var newKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ch in _newChannels)
        {
            newKeys.Add(GenesisChannelIdentity.GetStableKey(ch));
        }

        var next = new Dictionary<string, GenesisChannelFilterEvaluationResult>(StringComparer.Ordinal);
        foreach (var channel in _channels)
        {
            var key = GenesisChannelIdentity.GetStableKey(channel);
            if (next.ContainsKey(key))
            {
                continue;
            }

            next[key] = GenesisChannelFilterEvaluator.Evaluate(
                channel,
                newKeys.Contains(key),
                rules,
                _favorites.Contains(channel),
                _ngChannels.Contains(channel));
        }

        _filterEvaluations = next;
        OnPropertyChanged(nameof(FilterEvaluations));
    }

    private void RebuildFilterRows()
    {
        var rules = _channelFilters.Snapshot;
        var rows = new GenesisGuiNextChannelFilterRow[rules.Count];
        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            rows[i] = new GenesisGuiNextChannelFilterRow(
                rule.Id,
                i + 1,
                rule,
                FormatFilterActionSummary(rule),
                FormatFilterCriteriaSummary(rule));
        }

        _filterRows = Array.AsReadOnly(rows);
        OnPropertyChanged(nameof(FilterRows));
        OnPropertyChanged(nameof(FilterRules));
        OnPropertyChanged(nameof(FilterStatusText));
    }

    private void RebuildFavorites()
    {
        var projected = _presence is null
            ? _favorites.Project(_channels)
            : _favorites.Project(_presence);

        var combined = new List<GenesisFavoriteChannelProjectionEntry>(projected.Count);
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in projected)
        {
            if (entry.CurrentChannel is { } current && EvaluateChannelFilter(current).IsNg)
            {
                continue;
            }

            if (entry.CurrentChannel is null && _ngChannels.Snapshot.Any(ng =>
                    string.Equals(ng.StableKey, entry.Favorite.StableKey, StringComparison.Ordinal) ||
                    ng.MatchesName(entry.Favorite.Name)))
            {
                continue;
            }

            combined.Add(entry);
            seenKeys.Add(entry.Favorite.StableKey);
        }

        foreach (var channel in _channels)
        {
            var key = GenesisChannelIdentity.GetStableKey(channel);
            if (seenKeys.Contains(key))
            {
                continue;
            }

            var eval = EvaluateChannelFilter(channel);
            if (!eval.IsNg && eval.IsMatchedFavoriteFilter && !_favorites.Contains(channel))
            {
                seenKeys.Add(key);
                combined.Add(new GenesisFavoriteChannelProjectionEntry(
                    GenesisFavoriteChannel.FromChannel(channel),
                    channel,
                    IsFilterMatched: true));
            }
        }

        _favoriteChannels = Array.AsReadOnly(combined.ToArray());
        OnPropertyChanged(nameof(FavoriteChannels));
        OnPropertyChanged(nameof(FavoriteChannelCount));
    }

    private void RebuildNgChannels()
    {
        var projected = _presence is null
            ? _ngChannels.Project(_channels)
            : _ngChannels.Project(_presence);

        var combined = new List<GenesisNgChannelProjectionEntry>(projected.Count);
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in projected)
        {
            combined.Add(entry);
            seenKeys.Add(entry.NgChannel.StableKey);
        }

        foreach (var channel in _channels)
        {
            var key = GenesisChannelIdentity.GetStableKey(channel);
            if (seenKeys.Contains(key))
            {
                continue;
            }

            var eval = EvaluateChannelFilter(channel);
            if (eval.IsMatchedNgFilter && !_ngChannels.Contains(channel))
            {
                seenKeys.Add(key);
                combined.Add(new GenesisNgChannelProjectionEntry(
                    GenesisNgChannel.FromChannel(channel),
                    channel,
                    IsFilterMatched: true));
            }
        }

        _ngEntries = Array.AsReadOnly(combined.ToArray());
        OnPropertyChanged(nameof(NgChannels));
        OnPropertyChanged(nameof(NgChannelCount));
    }

    private static string FormatFilterActionSummary(GenesisChannelFilterRule rule)
    {
        var actions = new List<string>(4);
        if (rule.Ignore) actions.Add("NG(無視)");
        else if (rule.AddToFavorites) actions.Add("お気に入り");
        if (rule.TextColorHex is not null || rule.BackgroundColorHex is not null) actions.Add("配色");
        if (rule.SuppressNotification) actions.Add("通知抑止");
        return actions.Count == 0 ? "未設定" : string.Join(" / ", actions);
    }

    private static string FormatFilterCriteriaSummary(GenesisChannelFilterRule rule)
    {
        var parts = new List<string>();
        if (rule.BasicSearch is { HasPattern: true } basic) parts.Add($"基本: {basic.Pattern}");
        if (rule.AndSearch is { HasPattern: true } andSearch) parts.Add($"AND: {andSearch.Pattern}");
        if (rule.NotSearch is { HasPattern: true } notSearch) parts.Add($"NOT: {notSearch.Pattern}");
        if (rule.OnlyNewChannels) parts.Add("新着のみ");
        if (rule.BitrateKbps is { HasBounds: true } bitrate) parts.Add($"kbps:{bitrate.Min?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? ""}〜{bitrate.Max?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? ""}");
        if (rule.Listeners is { HasBounds: true } listeners) parts.Add($"リスナー:{listeners.Min?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? ""}〜{listeners.Max?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? ""}");
        if (rule.Relays is { HasBounds: true } relays) parts.Add($"リレー:{relays.Min?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? ""}〜{relays.Max?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? ""}");
        if (rule.UptimeMinutes is { HasBounds: true } uptime) parts.Add($"時間(分):{uptime.Min?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? ""}〜{uptime.Max?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? ""}");
        return parts.Count == 0 ? "すべて一致" : string.Join(" / ", parts);
    }
}
