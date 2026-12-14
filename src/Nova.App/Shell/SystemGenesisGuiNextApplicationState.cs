using System.Security.Cryptography;
using PeerCast.Nova.Foundation.Storage;

namespace PeerCast.Nova.App;

internal static class SystemGenesisGuiNextApplicationState
{
    internal const string ApplicationDirectoryName = PeerCast.Nova.Foundation.Configuration.NovaAppDataPaths.PrimaryDirectoryName;
    private const string FavoriteFileName = "favorites.json";
    private const string NgChannelFileName = "ng-channels.json";
    private const string ChannelFilterFileName = "channel-filters.json";
    private const string NotificationPreferenceFileName =
        "notification-preferences.json";
    private const string YellowPageConfigurationFileName = "yellow-pages.json";
    private const string PlaybackPreferencesFileName = "playback-preferences.json";
    private const string ConnectionPreferencesFileName = "connection-preferences.json";
    private const string WatchHistoryFileName = "watch-history.json";
    private const string PublishingBroadcastIdFileName = "publishing-bcid.txt";
    private const string PublishingStreamKeyFileName = "publishing-stream-key.txt";

    public static ValueTask<GenesisGuiNextApplicationState> LoadAsync(
        CancellationToken cancellationToken = default) =>
        LoadAsync(pathSource: null, cancellationToken: cancellationToken);

    internal static async ValueTask<GenesisGuiNextApplicationState> LoadAsync(
        GenesisGuiNextPlaybackPreferencesSource? pathSource,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var localApplicationData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);
        GenesisGuiNextApplicationState state;
        if (string.IsNullOrWhiteSpace(localApplicationData))
        {
            state = await GenesisGuiNextApplicationState.LoadWithRecordingRuleRepositoryAndAnnounceOwnerAsync(
                    EmptyFavoriteStore.Instance,
                    EmptyNotificationPreferenceStore.Instance,
                    DefaultGenesisYellowPageConfigurationStore.Instance,
                    UnavailableGenesisGuiNextPlaybackPreferencesStore.Instance,
                    SystemGenesisSystemNotificationSoundPlayer.Instance,
                    pathSource,
                    GenesisRecordingRuleRepository.CreateSystem,
                    UnavailableGenesisGuiNextConnectionPreferencesStore.Instance,
                    announceOwner: null,
                    ngStore: null,
                    filterStore: null,
                    watchHistoryStore: null,
                    publishingStreamKey: PublishingStreamKeyStore.GenerateKey(),
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            var applicationDirectory = Path.Combine(
                localApplicationData,
                ApplicationDirectoryName);
            var announceOwner = PublishingBroadcastIdStore.LoadOrCreateOwner(
                Path.Combine(applicationDirectory, PublishingBroadcastIdFileName));
            var publishingStreamKey = PublishingStreamKeyStore.LoadOrCreateKey(
                Path.Combine(applicationDirectory, PublishingStreamKeyFileName));
            state = await GenesisGuiNextApplicationState.LoadWithRecordingRuleRepositoryAndAnnounceOwnerAsync(
                    new JsonGenesisFavoriteChannelStore(
                        Path.Combine(applicationDirectory, FavoriteFileName)),
                    new JsonGenesisChannelNotificationPreferenceStore(
                        Path.Combine(applicationDirectory, NotificationPreferenceFileName)),
                    new JsonGenesisYellowPageConfigurationStore(
                        Path.Combine(applicationDirectory, YellowPageConfigurationFileName)),
                    new JsonGenesisGuiNextPlaybackPreferencesStore(
                        Path.Combine(applicationDirectory, PlaybackPreferencesFileName)),
                    SystemGenesisSystemNotificationSoundPlayer.Instance,
                    pathSource,
                    GenesisRecordingRuleRepository.CreateSystem,
                    new JsonGenesisGuiNextConnectionPreferencesStore(
                        Path.Combine(applicationDirectory, ConnectionPreferencesFileName)),
                    announceOwner,
                    new JsonGenesisNgChannelStore(
                        Path.Combine(applicationDirectory, NgChannelFileName)),
                    new JsonGenesisChannelFilterStore(
                        Path.Combine(applicationDirectory, ChannelFilterFileName)),
                    watchHistoryStore: new JsonGenesisWatchHistoryStore(
                        Path.Combine(applicationDirectory, WatchHistoryFileName)),
                    publishingStreamKey: publishingStreamKey,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }

        SystemGenesisGuiNextNotificationSettingsFeedback.Bind(state.Notifications);
        SystemGenesisGuiNextTestSoundFeedback.Bind(state.Notifications);
        return state;
    }

    internal static class PublishingBroadcastIdStore
    {
        internal static PeerCast.Nova.Network.Publishing.PublishingAnnounceOwner LoadOrCreateOwner(string filePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            string? existingText = null;
            Guid? parsed = null;
            var existed = false;

            try
            {
                if (File.Exists(filePath))
                {
                    existed = true;
                    existingText = File.ReadAllText(filePath).Trim();
                    if (Guid.TryParse(existingText, out var candidate) && candidate != Guid.Empty)
                    {
                        parsed = candidate;
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
            {
            }

            var owner = new PeerCast.Nova.Network.Publishing.PublishingAnnounceOwner(parsed);
            var expectedText = owner.BroadcastId.ToString("N").ToUpperInvariant();
            if (!existed || !string.Equals(existingText, expectedText, StringComparison.Ordinal))
            {
                TryPersist(filePath, expectedText);
            }

            return owner;
        }

        private static void TryPersist(string filePath, string serializedBroadcastId)
        {
            try
            {
                AtomicFileWriter.WriteText(filePath, serializedBroadcastId);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
            {
            }
        }
    }

    internal static class PublishingStreamKeyStore
    {
        internal static string LoadOrCreateKey(string filePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            string? existingText = null;
            var existed = false;

            try
            {
                if (File.Exists(filePath))
                {
                    existed = true;
                    existingText = File.ReadAllText(filePath).Trim();
                    if (IsValidPersistedKey(existingText))
                    {
                        return existingText;
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
            {
            }

            var generated = GenerateKey();
            if (!existed || !string.Equals(existingText, generated, StringComparison.Ordinal))
            {
                TryPersist(filePath, generated);
            }

            return generated;
        }

        internal static string GenerateKey()
        {
            Span<byte> randomBytes = stackalloc byte[16];
            RandomNumberGenerator.Fill(randomBytes);
            return Convert.ToHexString(randomBytes).ToLowerInvariant();
        }

        internal static bool IsValidPersistedKey(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            var trimmed = value.Trim();
            if (trimmed.Length is < 16 or > 128 ||
                string.Equals(trimmed, PeerCast.Nova.Network.Rtmp.ObsRtmpIngestOptions.DefaultStreamName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            foreach (var ch in trimmed)
            {
                if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_'))
                {
                    return false;
                }
            }

            return true;
        }

        private static void TryPersist(string filePath, string key)
        {
            try
            {
                AtomicFileWriter.WriteText(filePath, key);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
            {
            }
        }
    }

    private sealed class EmptyFavoriteStore : IGenesisFavoriteChannelStore
    {
        public static EmptyFavoriteStore Instance { get; } = new();

        private EmptyFavoriteStore()
        {
        }

        public ValueTask<IReadOnlyList<GenesisFavoriteChannel>> LoadAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyList<GenesisFavoriteChannel>>(
                Array.Empty<GenesisFavoriteChannel>());
        }

        public ValueTask SaveAsync(
            IReadOnlyList<GenesisFavoriteChannel> favorites,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(favorites);
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.CompletedTask;
        }
    }

    internal sealed class EmptyNgStore : IGenesisNgChannelStore
    {
        public static EmptyNgStore Instance { get; } = new();

        private EmptyNgStore()
        {
        }

        public ValueTask<IReadOnlyList<GenesisNgChannel>> LoadAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyList<GenesisNgChannel>>(
                Array.Empty<GenesisNgChannel>());
        }

        public ValueTask SaveAsync(
            IReadOnlyList<GenesisNgChannel> ngChannels,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(ngChannels);
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.CompletedTask;
        }
    }

    internal sealed class EmptyFilterStore : IGenesisChannelFilterStore
    {
        public static EmptyFilterStore Instance { get; } = new();

        private EmptyFilterStore()
        {
        }

        public ValueTask<IReadOnlyList<GenesisChannelFilterRule>> LoadAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyList<GenesisChannelFilterRule>>(
                Array.Empty<GenesisChannelFilterRule>());
        }

        public ValueTask SaveAsync(
            IReadOnlyList<GenesisChannelFilterRule> filters,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(filters);
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class UnavailableGenesisGuiNextPlaybackPreferencesStore :
        IGenesisGuiNextPlaybackPreferencesStore
    {
        public static UnavailableGenesisGuiNextPlaybackPreferencesStore Instance { get; } = new();

        private UnavailableGenesisGuiNextPlaybackPreferencesStore()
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
            throw new InvalidOperationException("Local application data is unavailable.");
        }
    }

    private sealed class EmptyNotificationPreferenceStore :
        IGenesisChannelNotificationPreferenceStore
    {
        public static EmptyNotificationPreferenceStore Instance { get; } = new();

        private EmptyNotificationPreferenceStore()
        {
        }

        public ValueTask<GenesisChannelNotificationPreferences> LoadAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(GenesisChannelNotificationPreferences.Default);
        }

        public ValueTask SaveAsync(
            GenesisChannelNotificationPreferences preferences,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(preferences);
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.CompletedTask;
        }
    }
}
