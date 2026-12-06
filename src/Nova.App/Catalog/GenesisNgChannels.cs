using System.Collections.ObjectModel;

namespace PeerCast.Nova.App;

internal enum GenesisNgChannelMutationResult
{
    Added,
    Updated,
    Unchanged,
}

/// <summary>
/// 手動 NG チャンネルの永続化識別子と最終観測メタデータ。
/// </summary>
internal sealed record GenesisNgChannel(
    string StableKey,
    string Name,
    string LastKnownSource,
    string? Description,
    string? Type,
    string? ChannelId)
{
    public string? LastKnownYellowPage { get; init; }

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
        var normalizedNgName = GenesisFavoriteChannel.NormalizeMatchName(Name);
        var normalizedChannelName = GenesisFavoriteChannel.NormalizeMatchName(channelName);
        return normalizedNgName is not null &&
            normalizedChannelName is not null &&
            string.Equals(
                normalizedNgName,
                normalizedChannelName,
                StringComparison.OrdinalIgnoreCase);
    }

    public static GenesisNgChannel FromChannel(GenesisChannelItem channel)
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

internal interface IGenesisNgChannelStore
{
    ValueTask<IReadOnlyList<GenesisNgChannel>> LoadAsync(
        CancellationToken cancellationToken = default);

    ValueTask SaveAsync(
        IReadOnlyList<GenesisNgChannel> ngChannels,
        CancellationToken cancellationToken = default);
}

internal sealed class GenesisNgChannelCollection
{
    private readonly object _sync = new();
    private readonly List<GenesisNgChannel> _ngChannels = [];
    private Func<IReadOnlyList<GenesisNgChannel>, bool>? _persistExplicitMutation;

    public GenesisNgChannelCollection()
    {
    }

    public GenesisNgChannelCollection(IEnumerable<GenesisNgChannel> ngChannels)
    {
        ArgumentNullException.ThrowIfNull(ngChannels);
        foreach (var ng in ngChannels)
        {
            ArgumentNullException.ThrowIfNull(ng);
            if (FindIndex(ng.StableKey) >= 0)
            {
                throw new ArgumentException("NG channel identities must be unique.", nameof(ngChannels));
            }

            _ngChannels.Add(ng);
        }
    }

    public ReadOnlyCollection<GenesisNgChannel> Snapshot
    {
        get
        {
            lock (_sync)
            {
                return Array.AsReadOnly(_ngChannels.ToArray());
            }
        }
    }

    internal void BindPersistence(Func<IReadOnlyList<GenesisNgChannel>, bool> persistExplicitMutation)
    {
        ArgumentNullException.ThrowIfNull(persistExplicitMutation);
        lock (_sync)
        {
            _persistExplicitMutation = persistExplicitMutation;
        }
    }

    public GenesisNgChannelMutationResult AddOrUpdate(GenesisChannelItem channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        var entry = GenesisNgChannel.FromChannel(channel);
        lock (_sync)
        {
            var index = FindMatchIndex(channel);
            if (index < 0)
            {
                var next = new List<GenesisNgChannel>(_ngChannels) { entry };
                if (!TryPersistExplicitMutation(next))
                {
                    return GenesisNgChannelMutationResult.Unchanged;
                }

                _ngChannels.Add(entry);
                return GenesisNgChannelMutationResult.Added;
            }

            if (Equals(_ngChannels[index], entry))
            {
                return GenesisNgChannelMutationResult.Unchanged;
            }

            var updated = new List<GenesisNgChannel>(_ngChannels);
            updated[index] = entry;
            if (!TryPersistExplicitMutation(updated))
            {
                return GenesisNgChannelMutationResult.Unchanged;
            }

            _ngChannels[index] = entry;
            return GenesisNgChannelMutationResult.Updated;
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

            var next = new List<GenesisNgChannel>(_ngChannels);
            next.RemoveAt(index);
            if (!TryPersistExplicitMutation(next))
            {
                return false;
            }

            _ngChannels.RemoveAt(index);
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

            var next = new List<GenesisNgChannel>(_ngChannels);
            next.RemoveAt(index);
            if (!TryPersistExplicitMutation(next))
            {
                return false;
            }

            _ngChannels.RemoveAt(index);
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

    public bool RefreshKnownMetadata(IEnumerable<GenesisChannelItem> currentChannels)
    {
        ArgumentNullException.ThrowIfNull(currentChannels);
        var currentByIdentity = new Dictionary<string, GenesisChannelItem>(StringComparer.Ordinal);
        var currentByName = new Dictionary<string, GenesisChannelItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var channel in currentChannels)
        {
            ArgumentNullException.ThrowIfNull(channel);
            currentByIdentity.TryAdd(GenesisChannelIdentity.GetStableKey(channel), channel);
            if (GenesisFavoriteChannel.NormalizeMatchName(channel.Name) is { } normalizedName)
            {
                currentByName.TryAdd(normalizedName, channel);
            }
        }

        var changed = false;
        lock (_sync)
        {
            for (var index = 0; index < _ngChannels.Count; index++)
            {
                var current = _ngChannels[index];
                if (!TryFindCurrentChannel(current, currentByIdentity, currentByName, out var channel))
                {
                    continue;
                }

                var refreshed = GenesisNgChannel.FromChannel(channel);
                if (Equals(current, refreshed))
                {
                    continue;
                }

                var duplicateIndex = FindIndex(refreshed.StableKey);
                if (duplicateIndex >= 0 && duplicateIndex != index)
                {
                    continue;
                }

                _ngChannels[index] = refreshed;
                changed = true;
            }
        }

        return changed;
    }

    public ReadOnlyCollection<GenesisNgChannelProjectionEntry> Project(
        GenesisChannelPresenceSnapshot presence)
    {
        ArgumentNullException.ThrowIfNull(presence);
        return GenesisNgChannelProjection.Create(Snapshot, presence);
    }

    public ReadOnlyCollection<GenesisNgChannelProjectionEntry> Project(
        IEnumerable<GenesisChannelItem> currentChannels)
    {
        ArgumentNullException.ThrowIfNull(currentChannels);
        return GenesisNgChannelProjection.Create(Snapshot, currentChannels);
    }

    internal bool ReplaceAll(IReadOnlyList<GenesisNgChannel> ngChannels)
    {
        ArgumentNullException.ThrowIfNull(ngChannels);
        var next = new List<GenesisNgChannel>(ngChannels.Count);
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ng in ngChannels)
        {
            ArgumentNullException.ThrowIfNull(ng);
            if (!seenKeys.Add(ng.StableKey))
            {
                throw new ArgumentException("NG channel identities must be unique.", nameof(ngChannels));
            }

            next.Add(ng);
        }

        lock (_sync)
        {
            if (!TryPersistExplicitMutation(next))
            {
                return false;
            }

            _ngChannels.Clear();
            _ngChannels.AddRange(next);
            return true;
        }
    }

    private bool TryPersistExplicitMutation(IReadOnlyList<GenesisNgChannel> ngChannels)
    {
        if (_persistExplicitMutation is null)
        {
            return true;
        }

        try
        {
            return _persistExplicitMutation(Array.AsReadOnly(ngChannels.ToArray()));
        }
        catch
        {
            return false;
        }
    }

    private int FindIndex(string stableKey)
    {
        for (var index = 0; index < _ngChannels.Count; index++)
        {
            if (string.Equals(_ngChannels[index].StableKey, stableKey, StringComparison.Ordinal))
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

        for (var index = 0; index < _ngChannels.Count; index++)
        {
            if (_ngChannels[index].MatchesName(channel.Name))
            {
                return index;
            }
        }

        return -1;
    }

    internal static bool TryFindCurrentChannel(
        GenesisNgChannel ng,
        Dictionary<string, GenesisChannelItem> currentByIdentity,
        Dictionary<string, GenesisChannelItem> currentByName,
        out GenesisChannelItem channel)
    {
        if (currentByIdentity.TryGetValue(ng.StableKey, out channel!))
        {
            return true;
        }

        if (GenesisFavoriteChannel.NormalizeMatchName(ng.Name) is { } normalizedName &&
            currentByName.TryGetValue(normalizedName, out channel!))
        {
            return true;
        }

        channel = null!;
        return false;
    }
}

internal sealed record GenesisNgChannelProjectionEntry(
    GenesisNgChannel NgChannel,
    GenesisChannelItem? CurrentChannel,
    bool IsFilterMatched = false)
{
    public bool IsOnline => CurrentChannel is not null;

    public string DisplayName => CurrentChannel?.Name ?? NgChannel.Name;

    public string? PlayableSource => CurrentChannel?.Source;
}

internal static class GenesisNgChannelProjection
{
    public static ReadOnlyCollection<GenesisNgChannelProjectionEntry> Create(
        IReadOnlyList<GenesisNgChannel> ngChannels,
        GenesisChannelPresenceSnapshot presence)
    {
        ArgumentNullException.ThrowIfNull(ngChannels);
        ArgumentNullException.ThrowIfNull(presence);
        return Create(
            ngChannels,
            presence.Active
                .Where(static entry => entry.IsCurrentlyObserved)
                .Select(static entry => entry.Channel));
    }

    public static ReadOnlyCollection<GenesisNgChannelProjectionEntry> Create(
        IReadOnlyList<GenesisNgChannel> ngChannels,
        IEnumerable<GenesisChannelItem> currentChannels)
    {
        ArgumentNullException.ThrowIfNull(ngChannels);
        ArgumentNullException.ThrowIfNull(currentChannels);

        var currentByIdentity = new Dictionary<string, GenesisChannelItem>(StringComparer.Ordinal);
        var currentByName = new Dictionary<string, GenesisChannelItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var channel in currentChannels)
        {
            ArgumentNullException.ThrowIfNull(channel);
            currentByIdentity.TryAdd(GenesisChannelIdentity.GetStableKey(channel), channel);
            if (GenesisFavoriteChannel.NormalizeMatchName(channel.Name) is { } normalizedName)
            {
                currentByName.TryAdd(normalizedName, channel);
            }
        }

        var projection = new GenesisNgChannelProjectionEntry[ngChannels.Count];
        for (var index = 0; index < ngChannels.Count; index++)
        {
            var ng = ngChannels[index];
            ArgumentNullException.ThrowIfNull(ng);
            _ = GenesisNgChannelCollection.TryFindCurrentChannel(
                ng,
                currentByIdentity,
                currentByName,
                out var currentChannel);
            projection[index] = new(ng, currentChannel);
        }

        return Array.AsReadOnly(projection);
    }
}
