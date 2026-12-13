using System.Collections.ObjectModel;
using System.Text.Json;
using PeerCast.Nova.Foundation.Storage;

namespace PeerCast.Nova.App;

internal sealed record GenesisWatchHistoryEntry(
    string StableKey,
    string ChannelName,
    string Source,
    string? ChannelId,
    string? Genre,
    string? Description,
    string? Type,
    string? YellowPage,
    DateTimeOffset LastWatchedAtUtc,
    int WatchCount);

internal interface IGenesisWatchHistoryStore
{
    ValueTask<IReadOnlyList<GenesisWatchHistoryEntry>> LoadAsync(
        CancellationToken cancellationToken = default);

    ValueTask SaveAsync(
        IReadOnlyList<GenesisWatchHistoryEntry> entries,
        CancellationToken cancellationToken = default);
}

internal sealed class JsonGenesisWatchHistoryStore : IGenesisWatchHistoryStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _path;

    public JsonGenesisWatchHistoryStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    public async ValueTask<IReadOnlyList<GenesisWatchHistoryEntry>> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (!File.Exists(_path))
            {
                return [];
            }

            await using var stream = new FileStream(
                _path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var loaded = await JsonSerializer.DeserializeAsync<List<GenesisWatchHistoryEntry>>(
                    stream,
                    SerializerOptions,
                    cancellationToken)
                .ConfigureAwait(false);
            if (loaded is null)
            {
                return [];
            }

            var valid = new List<GenesisWatchHistoryEntry>(loaded.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in loaded)
            {
                if (entry is null ||
                    string.IsNullOrWhiteSpace(entry.StableKey) ||
                    string.IsNullOrWhiteSpace(entry.Source) ||
                    entry.WatchCount <= 0 ||
                    !seen.Add(entry.StableKey))
                {
                    continue;
                }

                valid.Add(entry with
                {
                    ChannelName = string.IsNullOrWhiteSpace(entry.ChannelName) ? entry.Source : entry.ChannelName.Trim(),
                });
                if (valid.Count >= GenesisWatchHistoryCollection.MaximumEntries)
                {
                    break;
                }
            }

            return valid;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return [];
        }
    }

    public async ValueTask SaveAsync(
        IReadOnlyList<GenesisWatchHistoryEntry> entries,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        cancellationToken.ThrowIfCancellationRequested();
        await AtomicFileWriter.WriteAsync(
                _path,
                async (stream, token) =>
                    await JsonSerializer.SerializeAsync(
                            stream,
                            entries,
                            SerializerOptions,
                            token)
                        .ConfigureAwait(false),
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }
}

internal sealed class GenesisWatchHistoryCollection
{
    internal const int MaximumEntries = 100;

    private readonly object _sync = new();
    private readonly List<GenesisWatchHistoryEntry> _entries = [];
    private Func<IReadOnlyList<GenesisWatchHistoryEntry>, bool>? _persist;

    public GenesisWatchHistoryCollection()
    {
    }

    public GenesisWatchHistoryCollection(IEnumerable<GenesisWatchHistoryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.StableKey) || !seen.Add(entry.StableKey))
            {
                continue;
            }

            _entries.Add(entry);
            if (_entries.Count >= MaximumEntries)
            {
                break;
            }
        }
    }

    public event Action? Changed;

    public ReadOnlyCollection<GenesisWatchHistoryEntry> Snapshot
    {
        get
        {
            lock (_sync)
            {
                return Array.AsReadOnly(_entries.ToArray());
            }
        }
    }

    internal void BindPersistence(Func<IReadOnlyList<GenesisWatchHistoryEntry>, bool> persist)
    {
        ArgumentNullException.ThrowIfNull(persist);
        lock (_sync)
        {
            _persist = persist;
        }
    }

    public void RecordWatch(GenesisChannelItem channel, DateTimeOffset? watchedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(channel);
        var stableKey = GenesisChannelIdentity.GetStableKey(channel);
        RecordCore(
            stableKey,
            channel.Name,
            channel.Source,
            channel.ChannelId,
            channel.Genre,
            channel.Description,
            channel.Type,
            channel.YellowPage,
            watchedAtUtc ?? DateTimeOffset.UtcNow);
    }

    public void RecordWatch(
        string source,
        string? channelName = null,
        string? channelId = null,
        DateTimeOffset? watchedAtUtc = null)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return;
        }

        var trimmedSource = source.Trim();
        var effectiveName = string.IsNullOrWhiteSpace(channelName) ? trimmedSource : channelName.Trim();
        var item = new GenesisChannelItem(effectiveName, trimmedSource, ChannelId: channelId);
        RecordCore(
            GenesisChannelIdentity.GetStableKey(item),
            effectiveName,
            trimmedSource,
            channelId,
            genre: null,
            description: null,
            type: null,
            yellowPage: null,
            watchedAtUtc ?? DateTimeOffset.UtcNow);
    }

    public bool Remove(string stableKey)
    {
        if (string.IsNullOrWhiteSpace(stableKey))
        {
            return false;
        }

        lock (_sync)
        {
            var index = FindIndexByStableKey(stableKey);
            if (index < 0)
            {
                return false;
            }

            var next = new List<GenesisWatchHistoryEntry>(_entries);
            next.RemoveAt(index);
            if (!TryPersist(next))
            {
                return false;
            }

            _entries.RemoveAt(index);
        }

        Changed?.Invoke();
        return true;
    }

    public bool Clear()
    {
        lock (_sync)
        {
            if (_entries.Count == 0)
            {
                return false;
            }

            if (!TryPersist(Array.Empty<GenesisWatchHistoryEntry>()))
            {
                return false;
            }

            _entries.Clear();
        }

        Changed?.Invoke();
        return true;
    }

    private void RecordCore(
        string stableKey,
        string channelName,
        string source,
        string? channelId,
        string? genre,
        string? description,
        string? type,
        string? yellowPage,
        DateTimeOffset watchedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(stableKey) || string.IsNullOrWhiteSpace(source))
        {
            return;
        }

        lock (_sync)
        {
            var existingIndex = FindMatchIndex(stableKey, channelName);
            var existingCount = existingIndex >= 0 ? _entries[existingIndex].WatchCount : 0;
            var entry = new GenesisWatchHistoryEntry(
                stableKey,
                string.IsNullOrWhiteSpace(channelName) ? source : channelName.Trim(),
                source,
                channelId ?? (existingIndex >= 0 ? _entries[existingIndex].ChannelId : null),
                genre ?? (existingIndex >= 0 ? _entries[existingIndex].Genre : null),
                description ?? (existingIndex >= 0 ? _entries[existingIndex].Description : null),
                type ?? (existingIndex >= 0 ? _entries[existingIndex].Type : null),
                yellowPage ?? (existingIndex >= 0 ? _entries[existingIndex].YellowPage : null),
                watchedAtUtc,
                Math.Max(1, existingCount + 1));

            var next = new List<GenesisWatchHistoryEntry>(_entries);
            if (existingIndex >= 0)
            {
                next.RemoveAt(existingIndex);
            }

            next.Insert(0, entry);
            if (next.Count > MaximumEntries)
            {
                next.RemoveRange(MaximumEntries, next.Count - MaximumEntries);
            }

            _ = TryPersist(next);
            _entries.Clear();
            _entries.AddRange(next);
        }

        Changed?.Invoke();
    }

    private bool TryPersist(IReadOnlyList<GenesisWatchHistoryEntry> entries)
    {
        if (_persist is null)
        {
            return true;
        }

        try
        {
            return _persist(Array.AsReadOnly(entries.ToArray()));
        }
        catch
        {
            return false;
        }
    }

    private int FindIndexByStableKey(string stableKey)
    {
        for (var i = 0; i < _entries.Count; i++)
        {
            if (string.Equals(_entries[i].StableKey, stableKey, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private int FindMatchIndex(string stableKey, string? channelName)
    {
        var keyIndex = FindIndexByStableKey(stableKey);
        if (keyIndex >= 0)
        {
            return keyIndex;
        }

        var normalizedName = GenesisFavoriteChannel.NormalizeMatchName(channelName);
        if (normalizedName is null)
        {
            return -1;
        }

        for (var i = 0; i < _entries.Count; i++)
        {
            var candidateName = GenesisFavoriteChannel.NormalizeMatchName(_entries[i].ChannelName);
            if (candidateName is not null &&
                string.Equals(candidateName, normalizedName, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }
}
