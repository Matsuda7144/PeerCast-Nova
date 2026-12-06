using System.Text.Json;
using PeerCast.Nova.Foundation.Storage;

namespace PeerCast.Nova.App;

internal interface IGenesisGuiNextPlaybackPreferencesStore
{
    ValueTask<GenesisGuiNextPlaybackPreferences> LoadAsync(
        CancellationToken cancellationToken = default);

    ValueTask SaveAsync(
        GenesisGuiNextPlaybackPreferences preferences,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Persists GUI Next playback preferences with the same atomic JSON snapshot
/// mechanism used by the other user-owned GUI settings.
/// </summary>
internal sealed class JsonGenesisGuiNextPlaybackPreferencesStore :
    IGenesisGuiNextPlaybackPreferencesStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
    };

    private readonly string _path;
    private readonly Action? _checkAccess;

    public JsonGenesisGuiNextPlaybackPreferencesStore(string path, Action? checkAccess = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException(
                "Playback preference store path is required.",
                nameof(path));
        }

        _path = Path.GetFullPath(path);
        _checkAccess = checkAccess;
    }

    public async ValueTask<GenesisGuiNextPlaybackPreferences> LoadAsync(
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
            return GenesisGuiNextPlaybackPreferences.Default;
        }
        catch (DirectoryNotFoundException)
        {
            return GenesisGuiNextPlaybackPreferences.Default;
        }

        await using (stream.ConfigureAwait(false))
        {
            var preferences = await JsonSerializer
                .DeserializeAsync<GenesisGuiNextPlaybackPreferences>(
                    stream,
                    SerializerOptions,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return preferences ?? throw new InvalidDataException(
                "Playback preference store did not contain an object.");
        }
    }

    public async ValueTask SaveAsync(
        GenesisGuiNextPlaybackPreferences preferences,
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

internal sealed class DefaultGenesisGuiNextPlaybackPreferencesStore :
    IGenesisGuiNextPlaybackPreferencesStore
{
    public static DefaultGenesisGuiNextPlaybackPreferencesStore Instance { get; } = new();

    private DefaultGenesisGuiNextPlaybackPreferencesStore()
    {
    }

    public ValueTask<GenesisGuiNextPlaybackPreferences> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(GenesisGuiNextPlaybackPreferences.Default);
    }

    public ValueTask SaveAsync(
        GenesisGuiNextPlaybackPreferences preferences,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.CompletedTask;
    }
}
