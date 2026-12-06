using System.Collections.ObjectModel;
using System.Text.Json;
using PeerCast.Nova.Foundation.Storage;

namespace PeerCast.Nova.App;

/// <summary>
/// 手動 NG チャンネルの JSON 永続化ストア。
/// </summary>
internal sealed class JsonGenesisNgChannelStore : IGenesisNgChannelStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
    };

    private readonly string _path;
    private readonly Action? _checkAccess;

    public JsonGenesisNgChannelStore(string path, Action? checkAccess = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("NG channel store path is required.", nameof(path));
        }

        _path = Path.GetFullPath(path);
        _checkAccess = checkAccess;
    }

    public async ValueTask<IReadOnlyList<GenesisNgChannel>> LoadAsync(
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
            return Array.Empty<GenesisNgChannel>();
        }
        catch (DirectoryNotFoundException)
        {
            return Array.Empty<GenesisNgChannel>();
        }

        await using (stream.ConfigureAwait(false))
        {
            var ngChannels = await JsonSerializer.DeserializeAsync<List<GenesisNgChannel>>(
                    stream,
                    SerializerOptions,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (ngChannels is null)
            {
                throw new InvalidDataException("NG channel store did not contain a JSON array.");
            }

            return Validate(ngChannels);
        }
    }

    public async ValueTask SaveAsync(
        IReadOnlyList<GenesisNgChannel> ngChannels,
        CancellationToken cancellationToken = default)
    {
        _checkAccess?.Invoke();
        ArgumentNullException.ThrowIfNull(ngChannels);
        cancellationToken.ThrowIfCancellationRequested();
        var validated = Validate(ngChannels);
        await AtomicFileWriter.WriteAsync(
                _path,
                async (stream, token) =>
                    await JsonSerializer.SerializeAsync(
                            stream,
                            validated,
                            SerializerOptions,
                            token)
                        .ConfigureAwait(false),
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    private static ReadOnlyCollection<GenesisNgChannel> Validate(
        IReadOnlyList<GenesisNgChannel> ngChannels)
    {
        var validated = new List<GenesisNgChannel>(ngChannels.Count);
        foreach (var ng in ngChannels)
        {
            if (ng is null ||
                string.IsNullOrWhiteSpace(ng.StableKey) ||
                string.IsNullOrWhiteSpace(ng.Name) ||
                string.IsNullOrWhiteSpace(ng.LastKnownSource) ||
                ng.Name.Length > GenesisChannelCatalogSanitizer.MaximumNameCharacters ||
                ng.LastKnownSource.Length > GenesisChannelCatalogSanitizer.MaximumSourceCharacters ||
                ng.Description?.Length > GenesisChannelCatalogSanitizer.MaximumDescriptionCharacters ||
                ng.Type?.Length > GenesisChannelCatalogSanitizer.MaximumTypeCharacters ||
                ng.LastKnownYellowPage?.Length > GenesisChannelCatalogSanitizer.MaximumYellowPageCharacters)
            {
                throw new InvalidDataException("NG channel store contains invalid metadata.");
            }

            var storedChannel = new GenesisChannelItem(
                ng.Name,
                ng.LastKnownSource,
                Description: ng.Description,
                Type: ng.Type,
                ChannelId: ng.ChannelId);
            if (!string.Equals(
                ng.StableKey,
                GenesisChannelIdentity.GetStableKey(storedChannel),
                StringComparison.Ordinal))
            {
                throw new InvalidDataException("NG channel store contains an inconsistent identity.");
            }

            validated.Add(ng);
        }

        try
        {
            return new GenesisNgChannelCollection(validated).Snapshot;
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException("NG channel store contains duplicate identities.", exception);
        }
    }
}
