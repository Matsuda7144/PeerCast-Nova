using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PeerCast.Nova.App;

/// <summary>
/// チャンネルフィルタの JSON 永続化ストア。一時ファイルへ書き出してから
/// アトミックに差し替える。
/// </summary>
internal sealed class JsonGenesisChannelFilterStore : IGenesisChannelFilterStore
{
    private const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _path;
    private readonly Action? _checkAccess;

    public JsonGenesisChannelFilterStore(string path, Action? checkAccess = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Channel filter store path is required.", nameof(path));
        }

        _path = Path.GetFullPath(path);
        _checkAccess = checkAccess;
    }

    public async ValueTask<IReadOnlyList<GenesisChannelFilterRule>> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _checkAccess?.Invoke();
        FileStream stream;
        try
        {
            stream = new FileStream(
                _path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (FileNotFoundException)
        {
            return Array.Empty<GenesisChannelFilterRule>();
        }
        catch (DirectoryNotFoundException)
        {
            return Array.Empty<GenesisChannelFilterRule>();
        }

        await using (stream.ConfigureAwait(false))
        {
            var document = await JsonSerializer.DeserializeAsync<FilterDocument>(
                    stream,
                    SerializerOptions,
                    cancellationToken)
                .ConfigureAwait(false);
            if (document is null || document.SchemaVersion != CurrentSchemaVersion || document.Filters is null)
            {
                throw new InvalidDataException("Channel filter store schema is invalid.");
            }

            return Validate(document.Filters);
        }
    }

    public async ValueTask SaveAsync(
        IReadOnlyList<GenesisChannelFilterRule> filters,
        CancellationToken cancellationToken = default)
    {
        _checkAccess?.Invoke();
        ArgumentNullException.ThrowIfNull(filters);
        cancellationToken.ThrowIfCancellationRequested();
        var validated = Validate(filters);
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = Path.Combine(
            directory ?? string.Empty,
            $".{Path.GetFileName(_path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var document = new FilterDocument(CurrentSchemaVersion, validated);
                await JsonSerializer.SerializeAsync(
                        stream,
                        document,
                        SerializerOptions,
                        cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, _path, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static ReadOnlyCollection<GenesisChannelFilterRule> Validate(
        IReadOnlyList<GenesisChannelFilterRule> filters)
    {
        var validated = new List<GenesisChannelFilterRule>(filters.Count);
        foreach (var filter in filters)
        {
            if (filter is null || filter.Id == Guid.Empty)
            {
                throw new InvalidDataException("Channel filter rule contains invalid metadata.");
            }

            var (normalized, error) = GenesisChannelFilterValidator.Validate(filter);
            if (normalized is null || error is not null)
            {
                throw new InvalidDataException($"Channel filter rule is invalid: {error}");
            }

            validated.Add(normalized);
        }

        try
        {
            return new GenesisChannelFilterCollection(validated).Snapshot;
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException("Channel filter store contains duplicate IDs.", exception);
        }
    }

    private sealed record FilterDocument(
        int SchemaVersion,
        IReadOnlyList<GenesisChannelFilterRule> Filters);
}
