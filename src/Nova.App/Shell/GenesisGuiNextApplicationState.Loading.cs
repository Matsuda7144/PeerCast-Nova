using PeerCast.Nova.Foundation.Logging;

namespace PeerCast.Nova.App;

internal sealed partial class GenesisGuiNextApplicationState
{
    public static ValueTask<GenesisGuiNextApplicationState> LoadAsync(
        IGenesisFavoriteChannelStore favoriteStore,
        IGenesisChannelNotificationPreferenceStore notificationStore,
        IGenesisSystemNotificationSoundPlayer soundPlayer,
        CancellationToken cancellationToken = default) =>
        LoadAsync(
            favoriteStore,
            notificationStore,
            DefaultGenesisYellowPageConfigurationStore.Instance,
            DefaultGenesisGuiNextPlaybackPreferencesStore.Instance,
            soundPlayer,
            pathSource: null,
            cancellationToken);

    public static async ValueTask<GenesisGuiNextApplicationState> LoadAsync(
        IGenesisFavoriteChannelStore favoriteStore,
        IGenesisChannelNotificationPreferenceStore notificationStore,
        IGenesisYellowPageConfigurationStore yellowPageStore,
        IGenesisSystemNotificationSoundPlayer soundPlayer,
        CancellationToken cancellationToken = default) =>
        await LoadAsync(
                favoriteStore,
                notificationStore,
                yellowPageStore,
                DefaultGenesisGuiNextPlaybackPreferencesStore.Instance,
                soundPlayer,
                pathSource: null,
                cancellationToken)
            .ConfigureAwait(false);

    internal static ValueTask<GenesisGuiNextApplicationState> LoadAsync(
        IGenesisFavoriteChannelStore favoriteStore,
        IGenesisChannelNotificationPreferenceStore notificationStore,
        IGenesisYellowPageConfigurationStore yellowPageStore,
        IGenesisGuiNextPlaybackPreferencesStore playbackPreferencesStore,
        IGenesisSystemNotificationSoundPlayer soundPlayer,
        GenesisGuiNextPlaybackPreferencesSource? pathSource = null,
        CancellationToken cancellationToken = default) =>
        LoadAsync(favoriteStore, notificationStore, yellowPageStore, playbackPreferencesStore,
            DefaultGenesisGuiNextConnectionPreferencesStore.Instance, soundPlayer, pathSource, cancellationToken);

    internal static ValueTask<GenesisGuiNextApplicationState> LoadAsync(
        IGenesisFavoriteChannelStore favoriteStore,
        IGenesisChannelNotificationPreferenceStore notificationStore,
        IGenesisYellowPageConfigurationStore yellowPageStore,
        IGenesisGuiNextPlaybackPreferencesStore playbackPreferencesStore,
        IGenesisGuiNextConnectionPreferencesStore connectionPreferencesStore,
        IGenesisSystemNotificationSoundPlayer soundPlayer,
        GenesisGuiNextPlaybackPreferencesSource? pathSource = null,
        CancellationToken cancellationToken = default) =>
        LoadCoreAsync(
            favoriteStore,
            notificationStore,
            yellowPageStore,
            playbackPreferencesStore,
            soundPlayer,
            pathSource,
            recordingRuleRepositoryFactory: null,
            connectionPreferencesStore,
            cancellationToken);

    internal static ValueTask<GenesisGuiNextApplicationState> LoadAsync(
        Func<string, string?> readEnvironment,
        IGenesisFavoriteChannelStore favoriteStore,
        IGenesisChannelNotificationPreferenceStore notificationStore,
        IGenesisYellowPageConfigurationStore yellowPageStore,
        IGenesisGuiNextPlaybackPreferencesStore playbackPreferencesStore,
        IGenesisGuiNextConnectionPreferencesStore connectionPreferencesStore,
        IGenesisSystemNotificationSoundPlayer soundPlayer,
        CancellationToken cancellationToken = default) =>
        LoadCoreAsync(favoriteStore, notificationStore, yellowPageStore, playbackPreferencesStore,
            soundPlayer, pathSource: null, recordingRuleRepositoryFactory: null,
            connectionPreferencesStore, cancellationToken, readEnvironment);

    internal static ValueTask<GenesisGuiNextApplicationState> LoadWithRecordingRuleRepositoryFactoryAsync(
        IGenesisFavoriteChannelStore favoriteStore,
        IGenesisChannelNotificationPreferenceStore notificationStore,
        IGenesisYellowPageConfigurationStore yellowPageStore,
        IGenesisGuiNextPlaybackPreferencesStore playbackPreferencesStore,
        IGenesisSystemNotificationSoundPlayer soundPlayer,
        GenesisGuiNextPlaybackPreferencesSource? pathSource,
        Func<GenesisRecordingRuleRepository> recordingRuleRepositoryFactory,
        CancellationToken cancellationToken = default) =>
        LoadWithRecordingRuleRepositoryFactoryAsync(favoriteStore, notificationStore, yellowPageStore,
            playbackPreferencesStore, soundPlayer, pathSource, recordingRuleRepositoryFactory,
            DefaultGenesisGuiNextConnectionPreferencesStore.Instance, cancellationToken);

    internal static ValueTask<GenesisGuiNextApplicationState> LoadWithRecordingRuleRepositoryFactoryAsync(
        IGenesisFavoriteChannelStore favoriteStore,
        IGenesisChannelNotificationPreferenceStore notificationStore,
        IGenesisYellowPageConfigurationStore yellowPageStore,
        IGenesisGuiNextPlaybackPreferencesStore playbackPreferencesStore,
        IGenesisSystemNotificationSoundPlayer soundPlayer,
        GenesisGuiNextPlaybackPreferencesSource? pathSource,
        Func<GenesisRecordingRuleRepository> recordingRuleRepositoryFactory,
        IGenesisGuiNextConnectionPreferencesStore connectionPreferencesStore,
        CancellationToken cancellationToken = default) =>
        LoadCoreAsync(
            favoriteStore,
            notificationStore,
            yellowPageStore,
            playbackPreferencesStore,
            soundPlayer,
            pathSource,
            (Func<GenesisRecordingRuleRepository>?)recordingRuleRepositoryFactory,
            connectionPreferencesStore,
            cancellationToken);

    internal static ValueTask<GenesisGuiNextApplicationState> LoadWithRecordingRuleRepositoryAndAnnounceOwnerAsync(
        IGenesisFavoriteChannelStore favoriteStore,
        IGenesisChannelNotificationPreferenceStore notificationStore,
        IGenesisYellowPageConfigurationStore yellowPageStore,
        IGenesisGuiNextPlaybackPreferencesStore playbackPreferencesStore,
        IGenesisSystemNotificationSoundPlayer soundPlayer,
        GenesisGuiNextPlaybackPreferencesSource? pathSource,
        Func<GenesisRecordingRuleRepository> recordingRuleRepositoryFactory,
        IGenesisGuiNextConnectionPreferencesStore connectionPreferencesStore,
        PeerCast.Nova.Network.Publishing.PublishingAnnounceOwner? announceOwner,
        CancellationToken cancellationToken = default) =>
        LoadCoreAsync(
            favoriteStore,
            notificationStore,
            yellowPageStore,
            playbackPreferencesStore,
            soundPlayer,
            pathSource,
            (Func<GenesisRecordingRuleRepository>?)recordingRuleRepositoryFactory,
            connectionPreferencesStore,
            cancellationToken,
            announceOwner: announceOwner);

    internal static ValueTask<GenesisGuiNextApplicationState> LoadWithRecordingRuleRepositoryAndAnnounceOwnerAsync(
        IGenesisFavoriteChannelStore favoriteStore,
        IGenesisChannelNotificationPreferenceStore notificationStore,
        IGenesisYellowPageConfigurationStore yellowPageStore,
        IGenesisGuiNextPlaybackPreferencesStore playbackPreferencesStore,
        IGenesisSystemNotificationSoundPlayer soundPlayer,
        GenesisGuiNextPlaybackPreferencesSource? pathSource,
        Func<GenesisRecordingRuleRepository> recordingRuleRepositoryFactory,
        IGenesisGuiNextConnectionPreferencesStore connectionPreferencesStore,
        PeerCast.Nova.Network.Publishing.PublishingAnnounceOwner? announceOwner,
        IGenesisNgChannelStore? ngStore,
        IGenesisChannelFilterStore? filterStore,
        IGenesisWatchHistoryStore? watchHistoryStore = null,
        string? publishingStreamKey = null,
        CancellationToken cancellationToken = default) =>
        LoadCoreAsync(
            favoriteStore,
            notificationStore,
            yellowPageStore,
            playbackPreferencesStore,
            soundPlayer,
            pathSource,
            (Func<GenesisRecordingRuleRepository>?)recordingRuleRepositoryFactory,
            connectionPreferencesStore,
            cancellationToken,
            announceOwner: announceOwner,
            ngStore: ngStore,
            filterStore: filterStore,
            watchHistoryStore: watchHistoryStore,
            publishingStreamKey: publishingStreamKey);

    private static async ValueTask<GenesisGuiNextApplicationState> LoadCoreAsync(
        IGenesisFavoriteChannelStore favoriteStore,
        IGenesisChannelNotificationPreferenceStore notificationStore,
        IGenesisYellowPageConfigurationStore yellowPageStore,
        IGenesisGuiNextPlaybackPreferencesStore playbackPreferencesStore,
        IGenesisSystemNotificationSoundPlayer soundPlayer,
        GenesisGuiNextPlaybackPreferencesSource? pathSource,
        Func<GenesisRecordingRuleRepository>? recordingRuleRepositoryFactory,
        IGenesisGuiNextConnectionPreferencesStore connectionPreferencesStore,
        CancellationToken cancellationToken,
        Func<string, string?>? readEnvironment = null,
        PeerCast.Nova.Network.Publishing.PublishingAnnounceOwner? announceOwner = null,
        IGenesisNgChannelStore? ngStore = null,
        IGenesisChannelFilterStore? filterStore = null,
        IGenesisWatchHistoryStore? watchHistoryStore = null,
        string? publishingStreamKey = null)
    {
        ArgumentNullException.ThrowIfNull(favoriteStore);
        ArgumentNullException.ThrowIfNull(notificationStore);
        ArgumentNullException.ThrowIfNull(yellowPageStore);
        ArgumentNullException.ThrowIfNull(playbackPreferencesStore);
        ArgumentNullException.ThrowIfNull(connectionPreferencesStore);
        ArgumentNullException.ThrowIfNull(soundPlayer);
        ngStore ??= SystemGenesisGuiNextApplicationState.EmptyNgStore.Instance;
        filterStore ??= SystemGenesisGuiNextApplicationState.EmptyFilterStore.Instance;
        cancellationToken.ThrowIfCancellationRequested();

        var loadFailures = GenesisGuiNextApplicationStateLoadFailure.None;
        IReadOnlyList<GenesisFavoriteChannel> loadedFavorites;
        try
        {
            loadedFavorites = await favoriteStore.LoadAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to load favorite channels.", exception);
            loadFailures |= GenesisGuiNextApplicationStateLoadFailure.Favorites;
            loadedFavorites = Array.Empty<GenesisFavoriteChannel>();
        }

        IReadOnlyList<GenesisNgChannel> loadedNgChannels;
        try
        {
            loadedNgChannels = await ngStore.LoadAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to load NG channels.", exception);
            loadFailures |= GenesisGuiNextApplicationStateLoadFailure.NgChannels;
            loadedNgChannels = Array.Empty<GenesisNgChannel>();
        }

        IReadOnlyList<GenesisChannelFilterRule> loadedChannelFilters;
        try
        {
            loadedChannelFilters = await filterStore.LoadAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to load channel filters.", exception);
            loadFailures |= GenesisGuiNextApplicationStateLoadFailure.ChannelFilters;
            loadedChannelFilters = Array.Empty<GenesisChannelFilterRule>();
        }

        GenesisChannelNotificationPreferences loadedNotifications;
        try
        {
            loadedNotifications = await notificationStore.LoadAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to load notification preferences.", exception);
            loadFailures |=
                GenesisGuiNextApplicationStateLoadFailure.NotificationPreferences;
            loadedNotifications = GenesisChannelNotificationPreferences.Default;
        }

        GenesisYellowPageConfiguration loadedYellowPages;
        try
        {
            var definitions = await yellowPageStore.LoadAsync(cancellationToken)
                .ConfigureAwait(false);
            loadedYellowPages = new GenesisYellowPageConfiguration(definitions);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to load yellow page configuration.", exception);
            loadFailures |= GenesisGuiNextApplicationStateLoadFailure.YellowPages;
            loadedYellowPages = GenesisYellowPageConfiguration.CreateDefault();
        }

        GenesisGuiNextPlaybackPreferences loadedPlaybackPreferences;
        try
        {
            loadedPlaybackPreferences = await playbackPreferencesStore
                .LoadAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to load playback preferences.", exception);
            loadFailures |= GenesisGuiNextApplicationStateLoadFailure.PlaybackPreferences;
            loadedPlaybackPreferences = GenesisGuiNextPlaybackPreferences.Default;
        }

        GenesisGuiNextConnectionPreferences loadedConnectionPreferences;
        try
        {
            loadedConnectionPreferences = await connectionPreferencesStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            loadedConnectionPreferences.Validate();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to load connection preferences.", exception);
            loadFailures |= GenesisGuiNextApplicationStateLoadFailure.ConnectionPreferences;
            loadedConnectionPreferences = GenesisGuiNextConnectionPreferences.Default;
        }

        var loadedWatchHistory = watchHistoryStore is null
            ? Array.Empty<GenesisWatchHistoryEntry>()
            : await watchHistoryStore.LoadAsync(cancellationToken).ConfigureAwait(false);

        var recordingRuleRepository = (recordingRuleRepositoryFactory ??
            (static () => new GenesisRecordingRuleRepository(path: null)))();
        try
        {
            return new(
                new GenesisFavoriteChannelCollection(loadedFavorites),
                new GenesisNgChannelCollection(loadedNgChannels),
                new GenesisChannelFilterCollection(loadedChannelFilters),
                new GenesisChannelNotificationSettings(loadedNotifications, soundPlayer),
                loadedYellowPages,
                new GenesisGuiNextPlaybackSettings(loadedPlaybackPreferences, pathSource),
                new GenesisGuiNextConnectionSettings(loadedConnectionPreferences, connectionPreferencesStore,
                    (loadFailures & GenesisGuiNextApplicationStateLoadFailure.ConnectionPreferences) != 0),
                favoriteStore,
                ngStore,
                filterStore,
                notificationStore,
                yellowPageStore,
                playbackPreferencesStore,
                recordingRuleRepository,
                loadFailures, readEnvironment, announceOwner,
                new GenesisWatchHistoryCollection(loadedWatchHistory),
                watchHistoryStore,
                publishingStreamKey);
        }
        catch
        {
            await recordingRuleRepository.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
