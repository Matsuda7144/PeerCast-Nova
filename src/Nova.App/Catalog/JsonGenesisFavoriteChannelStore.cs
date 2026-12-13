using System.Collections.ObjectModel;
using System.Text.Json;
using PeerCast.Nova.Foundation.Storage;

namespace PeerCast.Nova.App;

/// <summary>
/// JSON persistence for GUI Next favorites. Writes are staged beside the target
/// and atomically replaced so an interrupted save does not publish partial JSON.
/// The concrete application-data path is supplied by startup composition later.
/// </summary>
internal sealed class JsonGenesisFavoriteChannelStore : IGenesisFavoriteChannelStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
    };

    private readonly string _path;
    private readonly Action? _checkAccess;

    public JsonGenesisFavoriteChannelStore(string path, Action? checkAccess = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException(
                "Favorite channel store path is required.",
                nameof(path));
        }

        _path = Path.GetFullPath(path);
        _checkAccess = checkAccess;
    }

    public async ValueTask<IReadOnlyList<GenesisFavoriteChannel>> LoadAsync(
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
            return Array.Empty<GenesisFavoriteChannel>();
        }
        catch (DirectoryNotFoundException)
        {
            return Array.Empty<GenesisFavoriteChannel>();
        }

        await using (stream.ConfigureAwait(false))
        {
            var favorites = await JsonSerializer.DeserializeAsync<List<GenesisFavoriteChannel>>(
                    stream,
                    SerializerOptions,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (favorites is null)
            {
                throw new InvalidDataException(
                    "Favorite channel store did not contain a JSON array.");
            }

            return Validate(favorites);
        }
    }

    public async ValueTask SaveAsync(
        IReadOnlyList<GenesisFavoriteChannel> favorites,
        CancellationToken cancellationToken = default)
    {
        _checkAccess?.Invoke();
        ArgumentNullException.ThrowIfNull(favorites);
        cancellationToken.ThrowIfCancellationRequested();
        var validated = Validate(favorites);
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

    private static ReadOnlyCollection<GenesisFavoriteChannel> Validate(
        IReadOnlyList<GenesisFavoriteChannel> favorites)
    {
        var validated = new List<GenesisFavoriteChannel>(favorites.Count);
        foreach (var favorite in favorites)
        {
            if (favorite is null ||
                string.IsNullOrWhiteSpace(favorite.StableKey) ||
                string.IsNullOrWhiteSpace(favorite.Name) ||
                string.IsNullOrWhiteSpace(favorite.LastKnownSource) ||
                favorite.Name.Length > GenesisChannelCatalogSanitizer.MaximumNameCharacters ||
                favorite.LastKnownSource.Length >
                    GenesisChannelCatalogSanitizer.MaximumSourceCharacters ||
                favorite.Description?.Length >
                    GenesisChannelCatalogSanitizer.MaximumDescriptionCharacters ||
                favorite.Type?.Length > GenesisChannelCatalogSanitizer.MaximumTypeCharacters ||
                favorite.LastKnownYellowPage?.Length >
                    GenesisChannelCatalogSanitizer.MaximumYellowPageCharacters ||
                favorite.Group?.Length > GenesisFavoriteChannel.MaximumGroupCharacters ||
                favorite.CustomNotificationSoundPath?.Length >
                    GenesisFavoriteChannel.MaximumCustomSoundPathCharacters)
            {
                throw new InvalidDataException(
                    "Favorite channel store contains invalid metadata.");
            }

            var storedChannel = new GenesisChannelItem(
                favorite.Name,
                favorite.LastKnownSource,
                Description: favorite.Description,
                Type: favorite.Type,
                ChannelId: favorite.ChannelId);
            if (!string.Equals(
                favorite.StableKey,
                GenesisChannelIdentity.GetStableKey(storedChannel),
                StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "Favorite channel store contains an inconsistent identity.");
            }

            validated.Add(favorite with
            {
                Group = GenesisFavoriteChannel.NormalizeGroup(favorite.Group),
                CustomNotificationSoundPath =
                    GenesisFavoriteChannel.NormalizeCustomNotificationSoundPath(favorite.CustomNotificationSoundPath),
            });
        }

        try
        {
            return new GenesisFavoriteChannelCollection(validated).Snapshot;
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException(
                "Favorite channel store contains duplicate identities.",
                exception);
        }
    }
}
