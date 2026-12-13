using System.Collections.ObjectModel;

namespace PeerCast.Nova.App;

internal enum GenesisFavoriteChannelMutationResult
{
    Added,
    Updated,
    Unchanged,
}

/// <summary>
/// Persistent favorite identity plus bounded last-known display metadata. The
/// last-known source is retained for restoration and diagnostics only; callers
/// must use a live projection before treating a favorite as playable.
/// </summary>
internal sealed record GenesisFavoriteChannel(
    string StableKey,
    string Name,
    string LastKnownSource,
    string? Description,
    string? Type,
    string? ChannelId)
{
    internal const int MaximumGroupCharacters = 40;
    internal const int MaximumCustomSoundPathCharacters = 1024;

    public string? LastKnownYellowPage { get; init; }
    public string? Group { get; init; }
    public string? CustomNotificationSoundPath { get; init; }

    internal static string? NormalizeGroup(string? group)
    {
        if (string.IsNullOrWhiteSpace(group))
        {
            return null;
        }

        var trimmed = group.Trim();
        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch))
            {
                return null;
            }
        }

        return trimmed.Length > MaximumGroupCharacters
            ? trimmed[..MaximumGroupCharacters].TrimEnd()
            : trimmed;
    }

    internal static string? NormalizeCustomNotificationSoundPath(string? soundPath)
    {
        var normalized = GenesisNotificationSoundPath.Normalize(soundPath);
        if (normalized is null || normalized.Length > MaximumCustomSoundPathCharacters)
        {
            return null;
        }

        foreach (var ch in normalized)
        {
            if (char.IsControl(ch))
            {
                return null;
            }
        }

        return normalized;
    }

    public bool Matches(GenesisChannelItem channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        if (string.Equals(
            StableKey,
            GenesisChannelIdentity.GetStableKey(channel),
            StringComparison.Ordinal))
        {
            return true;
        }

        return MatchesName(channel.Name);
    }

    public bool MatchesName(string? channelName)
    {
        var normalizedFavoriteName = NormalizeMatchName(Name);
        var normalizedChannelName = NormalizeMatchName(channelName);
        return normalizedFavoriteName is not null &&
            normalizedChannelName is not null &&
            string.Equals(
                normalizedFavoriteName,
                normalizedChannelName,
                StringComparison.OrdinalIgnoreCase);
    }

    internal static string? NormalizeMatchName(string? name)
    {
        var normalized = name?.Trim();
        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }

    public static GenesisFavoriteChannel FromChannel(GenesisChannelItem channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return new(
            GenesisChannelIdentity.GetStableKey(channel),
            channel.Name,
            channel.Source,
            channel.Description,
            channel.Type,
            channel.ChannelId)
        {
            LastKnownYellowPage = channel.YellowPage,
        };
    }
}

internal interface IGenesisFavoriteChannelStore
{
    ValueTask<IReadOnlyList<GenesisFavoriteChannel>> LoadAsync(
        CancellationToken cancellationToken = default);

    ValueTask SaveAsync(
        IReadOnlyList<GenesisFavoriteChannel> favorites,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Thread-safe application-owned favorite set. Order is stable, adding an
/// existing identity refreshes its last-known metadata in place, and snapshots
/// are immutable from subsequent edits.
/// </summary>
internal sealed class GenesisFavoriteChannelCollection
{
    private readonly object _sync = new();
    private readonly List<GenesisFavoriteChannel> _favorites = [];
    private Func<IReadOnlyList<GenesisFavoriteChannel>, bool>? _persistExplicitMutation;

    public GenesisFavoriteChannelCollection()
    {
    }

    public GenesisFavoriteChannelCollection(
        IEnumerable<GenesisFavoriteChannel> favorites)
    {
        ArgumentNullException.ThrowIfNull(favorites);
        foreach (var favorite in favorites)
        {
            ArgumentNullException.ThrowIfNull(favorite);
            if (FindIndex(favorite.StableKey) >= 0)
            {
                throw new ArgumentException(
                    "Favorite channel identities must be unique.",
                    nameof(favorites));
            }

            _favorites.Add(favorite);
        }
    }

    public ReadOnlyCollection<GenesisFavoriteChannel> Snapshot
    {
        get
        {
            lock (_sync)
            {
                return Array.AsReadOnly(_favorites.ToArray());
            }
        }
    }

    internal void BindPersistence(
        Func<IReadOnlyList<GenesisFavoriteChannel>, bool> persistExplicitMutation)
    {
        ArgumentNullException.ThrowIfNull(persistExplicitMutation);
        lock (_sync)
        {
            _persistExplicitMutation = persistExplicitMutation;
        }
    }

    public GenesisFavoriteChannelMutationResult AddOrUpdate(
        GenesisChannelItem channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        var favorite = GenesisFavoriteChannel.FromChannel(channel);
        lock (_sync)
        {
            var index = FindMatchIndex(channel);
            if (index < 0)
            {
                var next = new List<GenesisFavoriteChannel>(_favorites)
                {
                    favorite,
                };
                if (!TryPersistExplicitMutation(next))
                {
                    return GenesisFavoriteChannelMutationResult.Unchanged;
                }

                _favorites.Add(favorite);
                return GenesisFavoriteChannelMutationResult.Added;
            }

            var preserved = favorite with
            {
                Group = _favorites[index].Group,
                CustomNotificationSoundPath = _favorites[index].CustomNotificationSoundPath,
            };
            if (Equals(_favorites[index], preserved))
            {
                return GenesisFavoriteChannelMutationResult.Unchanged;
            }

            var updated = new List<GenesisFavoriteChannel>(_favorites);
            updated[index] = preserved;
            if (!TryPersistExplicitMutation(updated))
            {
                return GenesisFavoriteChannelMutationResult.Unchanged;
            }

            _favorites[index] = preserved;
            return GenesisFavoriteChannelMutationResult.Updated;
        }
    }

    public bool Remove(GenesisChannelItem channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        lock (_sync)
        {
            var index = FindMatchIndex(channel);
            if (index < 0)
            {
                return false;
            }

            var next = new List<GenesisFavoriteChannel>(_favorites);
            next.RemoveAt(index);
            if (!TryPersistExplicitMutation(next))
            {
                return false;
            }

            _favorites.RemoveAt(index);
            return true;
        }
    }

    public bool Remove(string stableKey)
    {
        ArgumentNullException.ThrowIfNull(stableKey);
        lock (_sync)
        {
            var index = FindIndex(stableKey);
            if (index < 0)
            {
                return false;
            }

            var next = new List<GenesisFavoriteChannel>(_favorites);
            next.RemoveAt(index);
            if (!TryPersistExplicitMutation(next))
            {
                return false;
            }

            _favorites.RemoveAt(index);
            return true;
        }
    }

    public bool Contains(GenesisChannelItem channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        lock (_sync)
        {
            return FindMatchIndex(channel) >= 0;
        }
    }

    public GenesisFavoriteChannel? Find(GenesisChannelItem channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        lock (_sync)
        {
            var index = FindMatchIndex(channel);
            return index >= 0 ? _favorites[index] : null;
        }
    }

    public GenesisFavoriteChannel? Find(string stableKey)
    {
        ArgumentNullException.ThrowIfNull(stableKey);
        lock (_sync)
        {
            var index = FindIndex(stableKey);
            return index >= 0 ? _favorites[index] : null;
        }
    }

    public IReadOnlyList<string> GetDistinctGroups()
    {
        lock (_sync)
        {
            if (_favorites.Count == 0)
            {
                return [];
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var groups = new List<string>();
            for (var i = 0; i < _favorites.Count; i++)
            {
                var group = GenesisFavoriteChannel.NormalizeGroup(_favorites[i].Group);
                if (group is not null && seen.Add(group))
                {
                    groups.Add(group);
                }
            }

            groups.Sort(StringComparer.OrdinalIgnoreCase);
            return groups;
        }
    }

    public bool SetGroup(GenesisChannelItem channel, string? group)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return MutateAtMatch(() => FindMatchIndex(channel), fav =>
            fav with { Group = GenesisFavoriteChannel.NormalizeGroup(group) });
    }

    public bool SetGroup(string stableKey, string? group)
    {
        ArgumentNullException.ThrowIfNull(stableKey);
        return MutateAtMatch(() => FindIndex(stableKey), fav =>
            fav with { Group = GenesisFavoriteChannel.NormalizeGroup(group) });
    }

    public bool SetCustomNotificationSound(GenesisChannelItem channel, string? soundPath)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return MutateAtMatch(() => FindMatchIndex(channel), fav =>
            fav with { CustomNotificationSoundPath = GenesisFavoriteChannel.NormalizeCustomNotificationSoundPath(soundPath) });
    }

    public bool SetCustomNotificationSound(string stableKey, string? soundPath)
    {
        ArgumentNullException.ThrowIfNull(stableKey);
        return MutateAtMatch(() => FindIndex(stableKey), fav =>
            fav with { CustomNotificationSoundPath = GenesisFavoriteChannel.NormalizeCustomNotificationSoundPath(soundPath) });
    }

    private bool MutateAtMatch(
        Func<int> resolveIndex,
        Func<GenesisFavoriteChannel, GenesisFavoriteChannel> transform)
    {
        lock (_sync)
        {
            var index = resolveIndex();
            if (index < 0)
            {
                return false;
            }

            var current = _favorites[index];
            var nextEntry = transform(current);
            if (Equals(current, nextEntry))
            {
                return true;
            }

            var nextList = new List<GenesisFavoriteChannel>(_favorites);
            nextList[index] = nextEntry;
            if (!TryPersistExplicitMutation(nextList))
            {
                return false;
            }

            _favorites[index] = nextEntry;
            return true;
        }
    }

    public bool RefreshKnownMetadata(IEnumerable<GenesisChannelItem> currentChannels)
    {
        ArgumentNullException.ThrowIfNull(currentChannels);
        var currentByIdentity = new Dictionary<string, GenesisChannelItem>(
            StringComparer.Ordinal);
        var currentByName = new Dictionary<string, GenesisChannelItem>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var channel in currentChannels)
        {
            ArgumentNullException.ThrowIfNull(channel);
            currentByIdentity.TryAdd(
                GenesisChannelIdentity.GetStableKey(channel),
                channel);
            if (GenesisFavoriteChannel.NormalizeMatchName(channel.Name) is { } normalizedName)
            {
                currentByName.TryAdd(normalizedName, channel);
            }
        }

        var changed = false;
        lock (_sync)
        {
            for (var index = 0; index < _favorites.Count; index++)
            {
                var current = _favorites[index];
                if (!TryFindCurrentChannel(
                        current,
                        currentByIdentity,
                        currentByName,
                        out var channel))
                {
                    continue;
                }

                var refreshed = GenesisFavoriteChannel.FromChannel(channel) with
                {
                    Group = current.Group,
                    CustomNotificationSoundPath = current.CustomNotificationSoundPath,
                };
                if (Equals(current, refreshed))
                {
                    continue;
                }

                var duplicateIndex = FindIndex(refreshed.StableKey);
                if (duplicateIndex >= 0 && duplicateIndex != index)
                {
                    continue;
                }

                _favorites[index] = refreshed;
                changed = true;
            }
        }

        return changed;
    }

    public ReadOnlyCollection<GenesisFavoriteChannelProjectionEntry> Project(
        GenesisChannelPresenceSnapshot presence)
    {
        ArgumentNullException.ThrowIfNull(presence);
        return GenesisFavoriteChannelProjection.Create(Snapshot, presence);
    }

    public ReadOnlyCollection<GenesisFavoriteChannelProjectionEntry> Project(
        IEnumerable<GenesisChannelItem> currentChannels)
    {
        ArgumentNullException.ThrowIfNull(currentChannels);
        return GenesisFavoriteChannelProjection.Create(Snapshot, currentChannels);
    }

    internal bool ReplaceAll(IReadOnlyList<GenesisFavoriteChannel> favorites)
    {
        ArgumentNullException.ThrowIfNull(favorites);
        var next = new List<GenesisFavoriteChannel>(favorites.Count);
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var favorite in favorites)
        {
            ArgumentNullException.ThrowIfNull(favorite);
            if (!seenKeys.Add(favorite.StableKey))
            {
                throw new ArgumentException("Favorite channel identities must be unique.", nameof(favorites));
            }

            next.Add(favorite);
        }

        lock (_sync)
        {
            if (!TryPersistExplicitMutation(next))
            {
                return false;
            }

            _favorites.Clear();
            _favorites.AddRange(next);
            return true;
        }
    }

    private bool TryPersistExplicitMutation(
        IReadOnlyList<GenesisFavoriteChannel> favorites)
    {
        if (_persistExplicitMutation is null)
        {
            return true;
        }

        try
        {
            return _persistExplicitMutation(Array.AsReadOnly(favorites.ToArray()));
        }
        catch
        {
            return false;
        }
    }

    private int FindIndex(string stableKey)
    {
        for (var index = 0; index < _favorites.Count; index++)
        {
            if (string.Equals(
                _favorites[index].StableKey,
                stableKey,
                StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    private int FindMatchIndex(GenesisChannelItem channel)
    {
        var stableKeyIndex = FindIndex(GenesisChannelIdentity.GetStableKey(channel));
        if (stableKeyIndex >= 0)
        {
            return stableKeyIndex;
        }

        for (var index = 0; index < _favorites.Count; index++)
        {
            if (_favorites[index].MatchesName(channel.Name))
            {
                return index;
            }
        }

        return -1;
    }

    internal static bool TryFindCurrentChannel(
        GenesisFavoriteChannel favorite,
        Dictionary<string, GenesisChannelItem> currentByIdentity,
        Dictionary<string, GenesisChannelItem> currentByName,
        out GenesisChannelItem channel)
    {
        if (currentByIdentity.TryGetValue(favorite.StableKey, out channel!))
        {
            return true;
        }

        if (GenesisFavoriteChannel.NormalizeMatchName(favorite.Name) is { } normalizedName &&
            currentByName.TryGetValue(normalizedName, out channel!))
        {
            return true;
        }

        channel = null!;
        return false;
    }
}

internal sealed record GenesisFavoriteChannelProjectionEntry(
    GenesisFavoriteChannel Favorite,
    GenesisChannelItem? CurrentChannel,
    bool IsFilterMatched = false)
{
    public bool IsOnline => CurrentChannel is not null;

    public string DisplayName => CurrentChannel?.Name ?? Favorite.Name;

    public string? PlayableSource => CurrentChannel?.Source;
}

internal static class GenesisFavoriteChannelProjection
{
    public static ReadOnlyCollection<GenesisFavoriteChannelProjectionEntry> Create(
        IReadOnlyList<GenesisFavoriteChannel> favorites,
        GenesisChannelPresenceSnapshot presence)
    {
        ArgumentNullException.ThrowIfNull(favorites);
        ArgumentNullException.ThrowIfNull(presence);
        return Create(
            favorites,
            presence.Active
                .Where(static entry => entry.IsCurrentlyObserved)
                .Select(static entry => entry.Channel));
    }

    public static ReadOnlyCollection<GenesisFavoriteChannelProjectionEntry> Create(
        IReadOnlyList<GenesisFavoriteChannel> favorites,
        IEnumerable<GenesisChannelItem> currentChannels)
    {
        ArgumentNullException.ThrowIfNull(favorites);
        ArgumentNullException.ThrowIfNull(currentChannels);

        var currentByIdentity = new Dictionary<string, GenesisChannelItem>(
            StringComparer.Ordinal);
        var currentByName = new Dictionary<string, GenesisChannelItem>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var channel in currentChannels)
        {
            ArgumentNullException.ThrowIfNull(channel);
            currentByIdentity.TryAdd(
                GenesisChannelIdentity.GetStableKey(channel),
                channel);
            if (GenesisFavoriteChannel.NormalizeMatchName(channel.Name) is { } normalizedName)
            {
                currentByName.TryAdd(normalizedName, channel);
            }
        }

        var projection = new GenesisFavoriteChannelProjectionEntry[favorites.Count];
        for (var index = 0; index < favorites.Count; index++)
        {
            var favorite = favorites[index];
            ArgumentNullException.ThrowIfNull(favorite);
            _ = GenesisFavoriteChannelCollection.TryFindCurrentChannel(
                favorite,
                currentByIdentity,
                currentByName,
                out var currentChannel);
            projection[index] = new(favorite, currentChannel);
        }

        return Array.AsReadOnly(projection);
    }
}
