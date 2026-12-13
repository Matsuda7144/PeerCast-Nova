using System.Collections.ObjectModel;

namespace PeerCast.Nova.App;

internal sealed partial class GenesisGuiNextTabsViewModel
{
    public void ApplyChannelViews(
        GenesisChannelViewProjectionSnapshot views,
        GenesisChannelPresenceSnapshot? presence = null)
    {
        ArgumentNullException.ThrowIfNull(views);
        _channels = Array.AsReadOnly(views.Channels.ToArray());
        _newChannels = Array.AsReadOnly(views.NewChannels.ToArray());
        _notices = Array.AsReadOnly(views.Notices.ToArray());
        _presence = presence;
        RefreshFavoriteMetadata();
        RefreshNgMetadata();
        RebuildYellowPageFilters();
        RebuildFilterEvaluations();
        RebuildFavorites();
        RebuildNgChannels();

        OnPropertyChanged(nameof(Channels));
        OnPropertyChanged(nameof(ChannelCount));
        OnPropertyChanged(nameof(NewChannels));
        OnPropertyChanged(nameof(NewChannelCount));
        OnPropertyChanged(nameof(Notices));
        OnPropertyChanged(nameof(NoticeCount));
        RebuildVisibleChannelViews();
    }

    private void RebuildYellowPageFilters()
    {
        _yellowPageFilters = BuildYellowPageFilters(_presence);
        OnPropertyChanged(nameof(YellowPageFilters));

        if (_selectedYellowPageId is not null &&
            !ContainsYellowPageFilter(_selectedYellowPageId))
        {
            _selectedYellowPageId = null;
            OnPropertyChanged(nameof(SelectedYellowPageId));
        }
    }

    private void RebuildVisibleChannelViews()
    {
        var stableKeys = BuildSelectedYellowPageStableKeys();
        var activeChannels = _channels.Where(ch => !EvaluateChannelFilter(ch).IsNg).ToArray();
        var activeNewChannels = _newChannels.Where(ch => !EvaluateChannelFilter(ch).IsNg).ToArray();
        var channels = FilterChannelsByYellowPage(activeChannels, stableKeys);
        var newChannels = FilterChannelsByYellowPage(activeNewChannels, stableKeys);
        var notices = FilterNoticesByYellowPage(_notices, _selectedYellowPageId);
        var favorites = FilterFavoritesByYellowPage(_favoriteChannels, stableKeys);
        favorites = FilterFavoritesByGroup(favorites, _selectedFavoriteGroup);
        var ngChannels = FilterNgByYellowPage(_ngEntries, stableKeys);

        _visibleChannels = GenesisChannelSearchFilter.Apply(channels, _searchText);
        _visibleNewChannels = GenesisChannelSearchFilter.Apply(newChannels, _searchText);
        _visibleNotices = GenesisChannelSearchFilter.ApplyNotices(notices, _searchText);
        _visibleFavoriteChannels = GenesisChannelSearchFilter.ApplyFavorites(
            favorites,
            _searchText);
        _visibleNgChannels = GenesisChannelSearchFilter.ApplyNg(
            ngChannels,
            _searchText);
        _visibleWatchHistory = GenesisChannelSearchFilter.ApplyWatchHistory(
            _watchHistory.Snapshot,
            _searchText);

        OnPropertyChanged(nameof(VisibleChannels));
        OnPropertyChanged(nameof(VisibleChannelCount));
        OnPropertyChanged(nameof(VisibleNewChannels));
        OnPropertyChanged(nameof(VisibleNewChannelCount));
        OnPropertyChanged(nameof(VisibleNotices));
        OnPropertyChanged(nameof(VisibleNoticeCount));
        OnPropertyChanged(nameof(VisibleFavoriteChannels));
        OnPropertyChanged(nameof(VisibleFavoriteChannelCount));
        OnPropertyChanged(nameof(VisibleNgChannels));
        OnPropertyChanged(nameof(VisibleNgChannelCount));
        OnPropertyChanged(nameof(VisibleWatchHistory));
        OnPropertyChanged(nameof(FavoriteGroups));
    }

    private HashSet<string>? BuildSelectedYellowPageStableKeys()
    {
        if (_selectedYellowPageId is null)
        {
            return null;
        }

        var stableKeys = new HashSet<string>(StringComparer.Ordinal);
        if (_presence is null)
        {
            return stableKeys;
        }

        foreach (var entry in _presence.Entries)
        {
            if (entry.KnownYellowPageIds.Contains(
                    _selectedYellowPageId,
                    StringComparer.Ordinal))
            {
                stableKeys.Add(entry.StableKey);
            }
        }

        return stableKeys;
    }

    private bool ContainsYellowPageFilter(string yellowPageId)
    {
        foreach (var option in _yellowPageFilters)
        {
            if (string.Equals(option.Id, yellowPageId, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static ReadOnlyCollection<GenesisGuiNextYellowPageFilterOption> BuildYellowPageFilters(
        GenesisChannelPresenceSnapshot? presence)
    {
        if (presence is null || presence.YellowPages.Count == 0)
        {
            return Array.AsReadOnly(Array.Empty<GenesisGuiNextYellowPageFilterOption>());
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var options = new List<GenesisGuiNextYellowPageFilterOption>();
        foreach (var status in presence.YellowPages)
        {
            if (seen.Add(status.Definition.Id))
            {
                options.Add(new(
                    status.Definition.Id,
                    status.Definition.Name));
            }
        }

        return Array.AsReadOnly(options.ToArray());
    }

    private static ReadOnlyCollection<GenesisChannelItem> FilterChannelsByYellowPage(
        IReadOnlyList<GenesisChannelItem> channels,
        HashSet<string>? stableKeys)
    {
        ArgumentNullException.ThrowIfNull(channels);
        if (stableKeys is null)
        {
            return Array.AsReadOnly(channels.ToArray());
        }

        return Array.AsReadOnly(
            channels
                .Where(channel => stableKeys.Contains(
                    GenesisChannelIdentity.GetStableKey(channel)))
                .ToArray());
    }

    private static ReadOnlyCollection<GenesisYellowPageNoticeView> FilterNoticesByYellowPage(
        IReadOnlyList<GenesisYellowPageNoticeView> notices,
        string? yellowPageId)
    {
        ArgumentNullException.ThrowIfNull(notices);
        if (yellowPageId is null)
        {
            return Array.AsReadOnly(notices.ToArray());
        }

        return Array.AsReadOnly(
            notices
                .Where(notice => string.Equals(
                    notice.YellowPageId,
                    yellowPageId,
                    StringComparison.Ordinal))
                .ToArray());
    }

    private static ReadOnlyCollection<GenesisFavoriteChannelProjectionEntry> FilterFavoritesByYellowPage(
        IReadOnlyList<GenesisFavoriteChannelProjectionEntry> favorites,
        HashSet<string>? stableKeys)
    {
        ArgumentNullException.ThrowIfNull(favorites);
        if (stableKeys is null)
        {
            return Array.AsReadOnly(favorites.ToArray());
        }

        return Array.AsReadOnly(
            favorites
                .Where(favorite =>
                    stableKeys.Contains(favorite.Favorite.StableKey) ||
                    (favorite.CurrentChannel is { } current &&
                        stableKeys.Contains(GenesisChannelIdentity.GetStableKey(current))))
                .ToArray());
    }

    private static ReadOnlyCollection<GenesisNgChannelProjectionEntry> FilterNgByYellowPage(
        IReadOnlyList<GenesisNgChannelProjectionEntry> ngChannels,
        HashSet<string>? stableKeys)
    {
        ArgumentNullException.ThrowIfNull(ngChannels);
        if (stableKeys is null)
        {
            return Array.AsReadOnly(ngChannels.ToArray());
        }

        return Array.AsReadOnly(
            ngChannels
                .Where(ng =>
                    stableKeys.Contains(ng.NgChannel.StableKey) ||
                    (ng.CurrentChannel is { } current &&
                        stableKeys.Contains(GenesisChannelIdentity.GetStableKey(current))))
                .ToArray());
    }

    private static ReadOnlyCollection<GenesisFavoriteChannelProjectionEntry> FilterFavoritesByGroup(
        IReadOnlyList<GenesisFavoriteChannelProjectionEntry> favorites,
        string? selectedGroup)
    {
        if (string.IsNullOrWhiteSpace(selectedGroup))
        {
            return Array.AsReadOnly(favorites.ToArray());
        }

        if (string.Equals(selectedGroup, UngroupedFavoriteFilterToken, StringComparison.Ordinal))
        {
            return Array.AsReadOnly(
                favorites
                    .Where(static entry => string.IsNullOrWhiteSpace(entry.Favorite.Group))
                    .ToArray());
        }

        return Array.AsReadOnly(
            favorites
                .Where(entry => string.Equals(
                    entry.Favorite.Group,
                    selectedGroup,
                    StringComparison.OrdinalIgnoreCase))
                .ToArray());
    }

    private static string? NormalizeYellowPageId(string? yellowPageId)
    {
        if (string.IsNullOrWhiteSpace(yellowPageId))
        {
            return null;
        }

        return yellowPageId.Trim();
    }
}
