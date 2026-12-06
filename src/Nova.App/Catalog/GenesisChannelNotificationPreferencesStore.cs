using System.Text.Json;
using PeerCast.Nova.Foundation.Storage;

namespace PeerCast.Nova.App;

internal interface IGenesisChannelNotificationPreferenceStore
{
    ValueTask<GenesisChannelNotificationPreferences> LoadAsync(
        CancellationToken cancellationToken = default);

    ValueTask SaveAsync(
        GenesisChannelNotificationPreferences preferences,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// JSON persistence for GUI Next notification preferences. Writes are staged
/// beside the target and atomically replaced so interrupted saves cannot publish
/// partial preference data.
/// </summary>
internal sealed class JsonGenesisChannelNotificationPreferenceStore :
    IGenesisChannelNotificationPreferenceStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
    };

    private readonly string _path;
    private readonly Action? _checkAccess;

    public JsonGenesisChannelNotificationPreferenceStore(string path, Action? checkAccess = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException(
                "Notification preference store path is required.",
                nameof(path));
        }

        _path = Path.GetFullPath(path);
        _checkAccess = checkAccess;
    }

    public async ValueTask<GenesisChannelNotificationPreferences> LoadAsync(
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
            return GenesisChannelNotificationPreferences.Default;
        }
        catch (DirectoryNotFoundException)
        {
            return GenesisChannelNotificationPreferences.Default;
        }

        await using (stream.ConfigureAwait(false))
        {
            var preferences = await JsonSerializer
                .DeserializeAsync<GenesisChannelNotificationPreferences>(
                    stream,
                    SerializerOptions,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (preferences is null)
            {
                throw new InvalidDataException(
                    "Notification preference store did not contain an object.");
            }

            return preferences with
            {
                CustomSoundFilePath = GenesisNotificationSoundPath.Normalize(
                    preferences.CustomSoundFilePath),
            };
        }
    }

    public async ValueTask SaveAsync(
        GenesisChannelNotificationPreferences preferences,
        CancellationToken cancellationToken = default)
    {
        _checkAccess?.Invoke();
        ArgumentNullException.ThrowIfNull(preferences);
        cancellationToken.ThrowIfCancellationRequested();
        await AtomicFileWriter.WriteAsync(
                _path,
                async (stream, token) =>
                    await JsonSerializer.SerializeAsync(
                            stream,
                            preferences,
                            SerializerOptions,
                            token)
                        .ConfigureAwait(false),
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }
}
