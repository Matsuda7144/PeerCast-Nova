using PeerCast.Nova.Foundation.Logging;

namespace PeerCast.Nova.App;

[Flags]
internal enum GenesisGuiNextApplicationStateLoadFailure
{
    None = 0,
    Favorites = 1 << 0,
    NotificationPreferences = 1 << 1,
    YellowPages = 1 << 2,
    PlaybackPreferences = 1 << 3,
    ConnectionPreferences = 1 << 4,
    NgChannels = 1 << 5,
    ChannelFilters = 1 << 6,
}

/// <summary>
/// One application-owned GUI Next state graph. Favorites, Yellow Page
/// configuration, tabs, and notification settings are loaded once and shared for
/// the GUI lifetime. Explicit favorite edits, Yellow Page edits, and notification
/// preference toggles are persisted transactionally when applied. Finite shutdown
/// retries persistence only for domains that loaded successfully, so fallback state
/// cannot passively replace saved data that failed to load.
/// </summary>
internal sealed partial class GenesisGuiNextApplicationState : IAsyncDisposable
{
    private readonly IGenesisFavoriteChannelStore _favoriteStore;
    private readonly IGenesisNgChannelStore _ngStore;
    private readonly IGenesisChannelFilterStore _filterStore;
    private readonly IGenesisWatchHistoryStore? _watchHistoryStore;
    private readonly IGenesisChannelNotificationPreferenceStore _notificationStore;
    private readonly IGenesisYellowPageConfigurationStore _yellowPageStore;
    private readonly IGenesisGuiNextPlaybackPreferencesStore _playbackPreferencesStore;
    private readonly GenesisRecordingRuleRepository _recordingRuleRepository;
    private int _disposed;

    private GenesisGuiNextApplicationState(
        GenesisFavoriteChannelCollection favorites,
        GenesisNgChannelCollection ngChannels,
        GenesisChannelFilterCollection channelFilters,
        GenesisChannelNotificationSettings notifications,
        GenesisYellowPageConfiguration yellowPages,
        GenesisGuiNextPlaybackSettings playback,
        GenesisGuiNextConnectionSettings connection,
        IGenesisFavoriteChannelStore favoriteStore,
        IGenesisNgChannelStore ngStore,
        IGenesisChannelFilterStore filterStore,
        IGenesisChannelNotificationPreferenceStore notificationStore,
        IGenesisYellowPageConfigurationStore yellowPageStore,
        IGenesisGuiNextPlaybackPreferencesStore playbackPreferencesStore,
        GenesisRecordingRuleRepository recordingRuleRepository,
        GenesisGuiNextApplicationStateLoadFailure loadFailures,
        Func<string, string?>? readEnvironment = null,
        PeerCast.Nova.Network.Publishing.PublishingAnnounceOwner? announceOwner = null,
        GenesisWatchHistoryCollection? watchHistory = null,
        IGenesisWatchHistoryStore? watchHistoryStore = null,
        string? publishingStreamKey = null)
    {
        AnnounceOwner = announceOwner ?? new();
        PublishingStreamKey = publishingStreamKey;
        Favorites = favorites;
        NgChannels = ngChannels;
        ChannelFilters = channelFilters;
        WatchHistory = watchHistory ?? new();
        Notifications = notifications;
        YellowPages = yellowPages;
        Playback = playback;
        Connection = connection;
        NetworkPolicies = GenesisGuiNextNetworkPolicies.Create(connection, readEnvironment);
        DownstreamRelays = new GenesisDownstreamRelayOwnerRegistry(NetworkPolicies.Relays);
        PublicChannels = new GenesisGuiNextPublicChannelComposition(DownstreamRelays);
        PublicChannels.ConfigurePublic(connection.Startup);
        var envSmartRelay = GenesisGuiNextRelayActivation.RecoveryPolicy(
            (readEnvironment ?? Environment.GetEnvironmentVariable)("NOVA_SMART_RELAY_RECOVERY"));
        PublicChannels.ConfigureSmartRelayEnvironment(envSmartRelay);
        RelayActivation = new GenesisGuiNextRelayActivation(PublicChannels, envSmartRelay);
        ArgumentNullException.ThrowIfNull(recordingRuleRepository);
        _recordingRuleRepository = recordingRuleRepository;
        Tabs = new(favorites, recordingRuleRepository, ngChannels: ngChannels, channelFilters: channelFilters, watchHistory: WatchHistory);
        _favoriteStore = favoriteStore;
        _ngStore = ngStore;
        _filterStore = filterStore;
        _watchHistoryStore = watchHistoryStore;
        _notificationStore = notificationStore;
        _yellowPageStore = yellowPageStore;
        _playbackPreferencesStore = playbackPreferencesStore;
        LoadFailures = loadFailures;
        Favorites.BindPersistence(TryPersistFavorites);
        NgChannels.BindPersistence(TryPersistNgChannels);
        ChannelFilters.BindPersistence(TryPersistChannelFilters);
        if (watchHistoryStore is not null)
        {
            WatchHistory.BindPersistence(TryPersistWatchHistory);
        }
        Notifications.BindPersistence(TryPersistNotifications);
        YellowPages.BindPersistence(TryPersistYellowPages);
        Playback.BindPersistence(TryPersistPlaybackPreferences);
        Connection.BindLiveApplyWithFeedback(ApplyLiveConnectionSettingsAsync);
    }

    private async ValueTask<string?> ApplyLiveConnectionSettingsAsync(
        GenesisGuiNextConnectionPreferences next,
        CancellationToken cancellationToken)
    {
        NetworkPolicies.ApplyLive(next);
        Connection.MarkActive(next);
        try
        {
            var applied = await PublicChannels.ApplyLivePublicSettingsAsync(next).ConfigureAwait(false);
            if (!applied && next.WanRelayEnabled)
            {
                return "設定を保存しましたが、" +
                    (PublicChannels.PublicSnapshot?.Error ?? "WAN Relayの待受を開始できませんでした。ポート設定や他のアプリとの競合を確認してください。");
            }

            return null;
        }
        catch (Exception exception)
        {
            PeerCast.Nova.Foundation.Logging.FileNovaLogger.Default.Log(
                PeerCast.Nova.Foundation.Logging.LogLevel.Warning,
                "Failed to apply live public relay settings.",
                exception);
            return "設定を保存しましたが、" +
                (PublicChannels.PublicSnapshot?.Error ?? "WAN Relayの即時反映に失敗しました。ポート設定や他のアプリとの競合を確認してください。");
        }
    }

    public GenesisFavoriteChannelCollection Favorites { get; }

    public GenesisWatchHistoryCollection WatchHistory { get; }

    internal void RecordPlaybackHistory(PlaybackSessionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CatalogChannel is { } channel)
        {
            WatchHistory.RecordWatch(channel);
        }
        else
        {
            WatchHistory.RecordWatch(request.Source, request.ChannelName, request.ChannelId);
        }
    }

    public GenesisNgChannelCollection NgChannels { get; }

    public GenesisChannelFilterCollection ChannelFilters { get; }

    public GenesisChannelNotificationSettings Notifications { get; }

    public GenesisYellowPageConfiguration YellowPages { get; }

    public GenesisGuiNextPlaybackSettings Playback { get; }

    public GenesisGuiNextConnectionSettings Connection { get; }

    public GenesisGuiNextNetworkPolicies NetworkPolicies { get; }

    internal PeerCast.Nova.Network.Publishing.PublishingAnnounceOwner AnnounceOwner { get; }
    internal string? PublishingStreamKey { get; }
    public GenesisDownstreamRelayOwnerRegistry DownstreamRelays { get; }

    public GenesisGuiNextPublicChannelComposition PublicChannels { get; }
    public GenesisGuiNextRelayActivation RelayActivation { get; }

    public GenesisGuiNextTabsViewModel Tabs { get; }

    internal GenesisRecordingRuleRepository RecordingRuleRepository => _recordingRuleRepository;

    internal GenesisGuiNextApplicationStateLoadFailure LoadFailures { get; }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Connection.BindLiveApply(null);

        Exception? publicChannelFailure = null;
        try
        {
            await RelayActivation.DisposeAsync().ConfigureAwait(false);
            await PublicChannels.DisposeAsync().ConfigureAwait(false);
            if (!RelayActivation.Snapshot.CleanupConfirmed)
                throw new InvalidOperationException("Local relay cleanup was not confirmed.");
        }
        catch (Exception exception) { publicChannelFailure = exception; }
        finally
        {
            await AnnounceOwner.DisposeAsync().ConfigureAwait(false);
            DownstreamRelays.Dispose();
            NetworkPolicies.Dispose();
        }
        await Tabs.DisposeAsync().ConfigureAwait(false);
        await Connection.DisposeAsync().ConfigureAwait(false);
        await _recordingRuleRepository.DisposeAsync().ConfigureAwait(false);

        if (LoadedSuccessfully(GenesisGuiNextApplicationStateLoadFailure.Favorites))
        {
            try
            {
                await _favoriteStore.SaveAsync(Favorites.Snapshot, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // Persistence is auxiliary to finite application shutdown.
                FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to flush favorite channels on shutdown.", exception);
            }
        }

        if (LoadedSuccessfully(GenesisGuiNextApplicationStateLoadFailure.NgChannels))
        {
            try
            {
                await _ngStore.SaveAsync(NgChannels.Snapshot, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to flush NG channels on shutdown.", exception);
            }
        }

        if (LoadedSuccessfully(GenesisGuiNextApplicationStateLoadFailure.ChannelFilters))
        {
            try
            {
                await _filterStore.SaveAsync(ChannelFilters.Snapshot, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to flush channel filters on shutdown.", exception);
            }
        }

        if (LoadedSuccessfully(
                GenesisGuiNextApplicationStateLoadFailure.NotificationPreferences))
        {
            try
            {
                await _notificationStore.SaveAsync(
                        Notifications.Current,
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // One failed preference save must not block the remaining shutdown path.
                FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to flush notification preferences on shutdown.", exception);
            }
        }

        if (LoadedSuccessfully(GenesisGuiNextApplicationStateLoadFailure.YellowPages))
        {
            try
            {
                await _yellowPageStore.SaveAsync(
                        YellowPages.Definitions,
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // One failed configuration save must not block finite GUI shutdown.
                FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to flush yellow page configuration on shutdown.", exception);
            }
        }

        if (LoadedSuccessfully(GenesisGuiNextApplicationStateLoadFailure.PlaybackPreferences))
        {
            try
            {
                await _playbackPreferencesStore.SaveAsync(
                        Playback.Preferences,
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // One failed preference save must not block finite GUI shutdown.
                FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to flush playback preferences on shutdown.", exception);
            }
        }
        if (publicChannelFailure is not null)
            throw new InvalidOperationException("Public channel shutdown failed.", publicChannelFailure);
    }

    private bool LoadedSuccessfully(GenesisGuiNextApplicationStateLoadFailure failure) =>
        (LoadFailures & failure) == 0;

    private bool TryPersistFavorites(
        IReadOnlyList<GenesisFavoriteChannel> favorites)
    {
        ArgumentNullException.ThrowIfNull(favorites);
        try
        {
            // Add/remove are explicit user actions. Make the tiny local JSON
            // snapshot durable before publishing the membership change to the GUI.
            _favoriteStore.SaveAsync(favorites, CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            return true;
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to persist favorite channels.", exception);
            return false;
        }
    }

    private bool TryPersistNgChannels(
        IReadOnlyList<GenesisNgChannel> ngChannels)
    {
        ArgumentNullException.ThrowIfNull(ngChannels);
        try
        {
            _ngStore.SaveAsync(ngChannels, CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            return true;
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to persist NG channels.", exception);
            return false;
        }
    }

    private bool TryPersistChannelFilters(
        IReadOnlyList<GenesisChannelFilterRule> filters)
    {
        ArgumentNullException.ThrowIfNull(filters);
        try
        {
            _filterStore.SaveAsync(filters, CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            return true;
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to persist channel filters.", exception);
            return false;
        }
    }

    private bool TryPersistNotifications(
        GenesisChannelNotificationPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        try
        {
            // Settings toggles are explicit and infrequent. Complete the tiny local
            // JSON write before publishing the new preference to notification work.
            _notificationStore.SaveAsync(preferences, CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            return true;
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to persist notification preferences.", exception);
            return false;
        }
    }

    private bool TryPersistYellowPages(
        IReadOnlyList<GenesisYellowPageDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        try
        {
            // The settings window reports success only after the tiny local JSON
            // snapshot is durable. Keep this synchronous bridge scoped to explicit
            // user mutations; catalog/network work remains asynchronous.
            _yellowPageStore.SaveAsync(definitions, CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            return true;
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to persist yellow page configuration.", exception);
            return false;
        }
    }

    private bool TryPersistWatchHistory(IReadOnlyList<GenesisWatchHistoryEntry> entries)
    {
        if (_watchHistoryStore is null)
        {
            return true;
        }

        try
        {
            _watchHistoryStore.SaveAsync(entries, CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            return true;
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to persist watch history.", exception);
            return false;
        }
    }

    private bool TryPersistPlaybackPreferences(GenesisGuiNextPlaybackPreferences preferences)
    {
        try
        {
            _playbackPreferencesStore.SaveAsync(
                    preferences,
                    CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            return true;
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to persist playback preferences.", exception);
            return false;
        }
    }
}
