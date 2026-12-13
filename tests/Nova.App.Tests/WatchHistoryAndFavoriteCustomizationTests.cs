namespace PeerCast.Nova.App.Tests;

public sealed class WatchHistoryAndFavoriteCustomizationTests
{
    private const string ChannelIdA = "531DC8DFC7FB42928AC2C0A626517A87";
    private const string ChannelIdB = "8A1F3E5D7C9B0123456789ABCDEF0123";
    private const string SourceA = "pcp://tracker.example:7144/channel/" + ChannelIdA;
    private const string SourceB = "pcp://tracker.example:7144/channel/" + ChannelIdB;

    [Fact]
    public void FavoriteGroupNormalization_AndCollectionOperations_WorkAndPreserveOnRefresh()
    {
        var collection = new GenesisFavoriteChannelCollection();
        var itemA = new GenesisChannelItem("Station A", SourceA, ChannelId: ChannelIdA, Description: "Game");
        var itemB = new GenesisChannelItem("Station B", SourceB, ChannelId: ChannelIdB, Description: "Music");

        collection.AddOrUpdate(itemA);
        collection.AddOrUpdate(itemB);
        var stableKeyA = collection.Snapshot[0].StableKey;
        var stableKeyB = collection.Snapshot[1].StableKey;

        Assert.True(collection.SetGroup(itemA, "  ゲーム配信  "));
        Assert.True(collection.SetGroup(itemB, "音楽"));
        Assert.True(collection.SetCustomNotificationSound(itemA, @"  C:\sounds\custom-a.wav  "));

        var groups = collection.GetDistinctGroups();
        Assert.Equal(2, groups.Count);
        Assert.Contains("ゲーム配信", groups);
        Assert.Contains("音楽", groups);

        var updatedA = itemA with { Name = "Station A Renamed" };
        collection.AddOrUpdate(updatedA);
        var foundA = collection.Find(stableKeyA);
        Assert.NotNull(foundA);
        Assert.Equal("Station A Renamed", foundA.Name);
        Assert.Equal("ゲーム配信", foundA.Group);
        Assert.Equal(@"C:\sounds\custom-a.wav", foundA.CustomNotificationSoundPath);

        collection.RefreshKnownMetadata([itemB with { Name = "Station B Live" }]);
        var foundB = collection.Find(stableKeyB);
        Assert.NotNull(foundB);
        Assert.Equal("Station B Live", foundB.Name);
        Assert.Equal("音楽", foundB.Group);

        Assert.True(collection.SetGroup(stableKeyA, "   "));
        Assert.True(collection.SetCustomNotificationSound(stableKeyA, string.Empty));
        foundA = collection.Find(stableKeyA);
        Assert.NotNull(foundA);
        Assert.Null(foundA.Group);
        Assert.Null(foundA.CustomNotificationSoundPath);
    }

    [Fact]
    public async Task JsonGenesisFavoriteChannelStore_RoundTripsNewFields_AndLoadsLegacyJson()
    {
        var tempDir = Directory.CreateTempSubdirectory("nova-fav-test-");
        try
        {
            var path = Path.Combine(tempDir.FullName, "favorites.json");
            var store = new JsonGenesisFavoriteChannelStore(path);
            var helper = new GenesisFavoriteChannelCollection();
            helper.AddOrUpdate(new GenesisChannelItem("Station A", SourceA, ChannelId: ChannelIdA));
            var stableKey = helper.Snapshot[0].StableKey;

            var fav = new GenesisFavoriteChannel(
                stableKey,
                "Station A",
                SourceA,
                "Desc",
                "FLV",
                ChannelIdA)
            {
                Group = "お気に入りグループ",
                CustomNotificationSoundPath = @"C:\sounds\notify.wav",
            };

            await store.SaveAsync([fav]);
            var loaded = await store.LoadAsync();

            var single = Assert.Single(loaded);
            Assert.Equal("お気に入りグループ", single.Group);
            Assert.Equal(@"C:\sounds\notify.wav", single.CustomNotificationSoundPath);

            // 旧フォーマット（Group / CustomNotificationSoundPath なし）の後方互換読込
            var legacyJson = $$"""
                [
                  {
                    "StableKey": "{{stableKey}}",
                    "Name": "Legacy Station",
                    "LastKnownSource": "{{SourceA}}",
                    "Description": "Old",
                    "Type": "FLV",
                    "ChannelId": "{{ChannelIdA}}"
                  }
                ]
                """;
            await File.WriteAllTextAsync(path, legacyJson);

            var legacyLoaded = await store.LoadAsync();
            var legacyItem = Assert.Single(legacyLoaded);
            Assert.Equal("Legacy Station", legacyItem.Name);
            Assert.Null(legacyItem.Group);
            Assert.Null(legacyItem.CustomNotificationSoundPath);
        }
        finally
        {
            tempDir.Delete(true);
        }
    }

    [Fact]
    public void NotificationProjection_PrioritizesFavoriteCustomSoundOverGlobal()
    {
        var itemA = new GenesisChannelItem("Station A", SourceA, ChannelId: ChannelIdA);
        var itemB = new GenesisChannelItem("Station B", SourceB, ChannelId: ChannelIdB);
        var favorites = new GenesisFavoriteChannelCollection();
        favorites.AddOrUpdate(itemA);
        favorites.AddOrUpdate(itemB);
        favorites.SetCustomNotificationSound(itemA, @"C:\sounds\a.wav");

        var presence = new GenesisChannelPresenceSnapshot(
            [
                new(favorites.Snapshot[0].StableKey, itemA, GenesisChannelPresenceState.Active, IsCurrentlyObserved: true, IsNew: true, ConsecutiveMissingSuccessfulRefreshes: 0, Array.Empty<string>()),
                new(favorites.Snapshot[1].StableKey, itemB, GenesisChannelPresenceState.Active, IsCurrentlyObserved: true, IsNew: true, ConsecutiveMissingSuccessfulRefreshes: 0, Array.Empty<string>()),
            ],
            [
                new(GenesisChannelPresenceTransitionKind.BecameActive, new(favorites.Snapshot[0].StableKey, itemA, GenesisChannelPresenceState.Active, IsCurrentlyObserved: true, IsNew: true, ConsecutiveMissingSuccessfulRefreshes: 0, Array.Empty<string>())),
                new(GenesisChannelPresenceTransitionKind.BecameActive, new(favorites.Snapshot[1].StableKey, itemB, GenesisChannelPresenceState.Active, IsCurrentlyObserved: true, IsNew: true, ConsecutiveMissingSuccessfulRefreshes: 0, Array.Empty<string>())),
            ]);
        var preferences = new GenesisChannelNotificationPreferences(
            NotifyNewChannels: false,
            NotifyFavoriteChannels: true,
            PlaySound: true,
            CustomSoundFilePath: @"C:\sounds\global.wav");

        var notifications = GenesisChannelNotificationProjection.Create(
            presence,
            favorites.Snapshot,
            preferences);

        Assert.Equal(2, notifications.Count);
        Assert.Equal(@"C:\sounds\a.wav", notifications[0].CustomSoundFilePath);
        Assert.Equal(@"C:\sounds\global.wav", notifications[1].CustomSoundFilePath);
    }

    [Fact]
    public async Task NotificationPublisher_PrioritizesCustomSoundAndSuppressesMultipleSoundsInSameBatch()
    {
        var itemA = new GenesisChannelItem("Station A", SourceA, ChannelId: ChannelIdA);
        var itemB = new GenesisChannelItem("Station B", SourceB, ChannelId: ChannelIdB);
        var favorites = new GenesisFavoriteChannelCollection();
        favorites.AddOrUpdate(itemA); // 個別通知音なし（リスト先頭）
        favorites.AddOrUpdate(itemB);
        favorites.SetCustomNotificationSound(itemB, @"C:\sounds\b-custom.wav"); // 個別通知音あり（後続）

        var presenter = new RecordingNotificationPresenter();
        var soundPlayer = new RecordingSoundPlayer();
        var dispatcher = new GenesisChannelNotificationDispatcher(presenter, soundPlayer);
        var preferences = new GenesisChannelNotificationPreferences(
            NotifyNewChannels: false,
            NotifyFavoriteChannels: true,
            PlaySound: true,
            CustomSoundFilePath: @"C:\sounds\global.wav");
        var publisher = new GenesisChannelNotificationPublisher(
            favorites,
            () => preferences,
            dispatcher);

        var entryA = new GenesisChannelPresenceEntry(
            favorites.Snapshot[0].StableKey,
            itemA,
            GenesisChannelPresenceState.Active,
            IsCurrentlyObserved: true,
            IsNew: true,
            ConsecutiveMissingSuccessfulRefreshes: 0,
            Array.Empty<string>());
        var entryB = new GenesisChannelPresenceEntry(
            favorites.Snapshot[1].StableKey,
            itemB,
            GenesisChannelPresenceState.Active,
            IsCurrentlyObserved: true,
            IsNew: true,
            ConsecutiveMissingSuccessfulRefreshes: 0,
            Array.Empty<string>());

        var presence = new GenesisChannelPresenceSnapshot(
            [entryA, entryB],
            [
                new(GenesisChannelPresenceTransitionKind.BecameActive, entryA),
                new(GenesisChannelPresenceTransitionKind.BecameActive, entryB),
            ]);

        await publisher.PublishAsync(presence);

        Assert.Equal(2, presenter.Presented.Count);
        Assert.Equal("Station A", presenter.Presented[0].Channel.Name);
        Assert.Equal("Station B", presenter.Presented[1].Channel.Name);
        var playedSound = Assert.Single(soundPlayer.PlayedPaths);
        Assert.Equal(@"C:\sounds\b-custom.wav", playedSound);
    }

    [Fact]
    public async Task TabsViewModel_FiltersFavoritesByGroup_Ungrouped_AndGroupSearch()
    {
        var favorites = new GenesisFavoriteChannelCollection();
        var itemA = new GenesisChannelItem("Station A", SourceA, ChannelId: ChannelIdA);
        var itemB = new GenesisChannelItem("Station B", SourceB, ChannelId: ChannelIdB);
        favorites.AddOrUpdate(itemA);
        favorites.AddOrUpdate(itemB);
        favorites.SetGroup(itemA, "レトロゲーム");

        await using var tabs = new GenesisGuiNextTabsViewModel(favorites);

        Assert.Equal(2, tabs.VisibleFavoriteChannels.Count);
        Assert.Single(tabs.FavoriteGroups, "レトロゲーム");

        tabs.SelectedFavoriteGroup = "レトロゲーム";
        Assert.Single(tabs.VisibleFavoriteChannels);
        Assert.Equal("Station A", tabs.VisibleFavoriteChannels[0].Favorite.Name);

        tabs.SelectedFavoriteGroup = GenesisGuiNextTabsViewModel.UngroupedFavoriteFilterToken;
        Assert.Single(tabs.VisibleFavoriteChannels);
        Assert.Equal("Station B", tabs.VisibleFavoriteChannels[0].Favorite.Name);

        tabs.SelectedFavoriteGroup = null;
        tabs.SearchText = "レトロ";
        Assert.Single(tabs.VisibleFavoriteChannels);
        Assert.Equal("Station A", tabs.VisibleFavoriteChannels[0].Favorite.Name);
    }

    [Fact]
    public void WatchHistoryCollection_TracksRewatchCount_EnforcesLimit_AndSupportsRemoveClear()
    {
        var history = new GenesisWatchHistoryCollection();
        var t0 = new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

        var itemA = new GenesisChannelItem("Station A", SourceA, ChannelId: ChannelIdA);
        var itemB = new GenesisChannelItem("Station B", SourceB, ChannelId: ChannelIdB);

        history.RecordWatch(itemA, t0);
        history.RecordWatch(itemB, t0.AddMinutes(1));
        history.RecordWatch(itemA, t0.AddMinutes(2));

        Assert.Equal(2, history.Snapshot.Count);
        Assert.Equal("Station A", history.Snapshot[0].ChannelName);
        Assert.Equal(2, history.Snapshot[0].WatchCount);
        Assert.Equal("Station B", history.Snapshot[1].ChannelName);
        Assert.Equal(1, history.Snapshot[1].WatchCount);

        var keyB = history.Snapshot[1].StableKey;
        Assert.True(history.Remove(keyB));
        Assert.Single(history.Snapshot);

        for (var i = 0; i < GenesisWatchHistoryCollection.MaximumEntries + 10; i++)
        {
            history.RecordWatch($"pcp://tracker.example:7144/channel/{i:X32}", $"Station {i}", $"{i:X32}", t0.AddMinutes(10 + i));
        }

        Assert.Equal(GenesisWatchHistoryCollection.MaximumEntries, history.Snapshot.Count);

        history.Clear();
        Assert.Empty(history.Snapshot);
    }

    [Fact]
    public async Task JsonGenesisWatchHistoryStore_RoundTrips_AndHandlesMissingOrCorruptFile()
    {
        var tempDir = Directory.CreateTempSubdirectory("nova-history-test-");
        try
        {
            var path = Path.Combine(tempDir.FullName, "watch-history.json");
            var store = new JsonGenesisWatchHistoryStore(path);

            Assert.Empty(await store.LoadAsync());

            await File.WriteAllTextAsync(path, "{ invalid json");
            Assert.Empty(await store.LoadAsync());

            var t0 = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
            var entry = new GenesisWatchHistoryEntry(
                "cid:" + ChannelIdA.ToLowerInvariant(),
                "Station A",
                SourceA,
                ChannelIdA,
                "Game",
                "Desc",
                "FLV",
                "SP",
                t0,
                3);

            await store.SaveAsync([entry]);
            var loaded = await store.LoadAsync();
            var single = Assert.Single(loaded);
            Assert.Equal(entry.StableKey, single.StableKey);
            Assert.Equal(3, single.WatchCount);
            Assert.Equal("Station A", single.ChannelName);
        }
        finally
        {
            tempDir.Delete(true);
        }
    }

    [Fact]
    public async Task MainViewModel_PlayAsync_RecordsWatchHistoryOnlyOnSuccess()
    {
        var controller = new StubPlaybackSessionController();
        var main = new GenesisMainViewModel(controller);
        var recorded = new List<PlaybackSessionRequest>();
        main.PlaybackSucceededRecorder = request => recorded.Add(request);

        var channel = new GenesisChannelItem("Station A", SourceA, ChannelId: ChannelIdA);
        main.ReplaceChannels([channel]);
        main.SelectedChannel = channel;

        controller.NextOutcome = new PlaybackSessionCommandOutcome(
            PlaybackSessionCommandResult.Faulted,
            PlaybackSessionSnapshot.Stopped with { State = PlaybackSessionState.Faulted, ErrorMessage = "Failed" });
        await main.PlayAsync();
        Assert.Empty(recorded);

        controller.NextOutcome = new PlaybackSessionCommandOutcome(
            PlaybackSessionCommandResult.Completed,
            PlaybackSessionSnapshot.Stopped with { State = PlaybackSessionState.Playing, Source = SourceA });
        await main.PlayAsync();
        var item = Assert.Single(recorded);
        Assert.Equal(SourceA, item.Source);
        Assert.Equal("Station A", item.ChannelName);
    }

    [Fact]
    public async Task TabsProjectionAndCommandPresentation_WatchHistoryMode_EnablesPlayOnlyForLiveChannels()
    {
        var favorites = new GenesisFavoriteChannelCollection();
        var history = new GenesisWatchHistoryCollection();
        var liveChannel = new GenesisChannelItem("Station A", SourceA, ChannelId: ChannelIdA, Description: "Live Game");
        var offlineChannel = new GenesisChannelItem("Station B", SourceB, ChannelId: ChannelIdB, Description: "Offline");
        var t0 = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

        history.RecordWatch(offlineChannel, t0);
        history.RecordWatch(liveChannel, t0.AddMinutes(1));

        await using var tabs = new GenesisGuiNextTabsViewModel(
            favorites,
            new GenesisRecordingRuleRepository(path: null),
            watchHistory: history);
        var livePresence = new GenesisChannelPresenceSnapshot(
            [
                new("cid:" + ChannelIdA.ToLowerInvariant(), liveChannel, GenesisChannelPresenceState.Active, IsCurrentlyObserved: true, IsNew: false, ConsecutiveMissingSuccessfulRefreshes: 0, Array.Empty<string>()),
            ],
            []);
        tabs.ApplyChannelViews(GenesisChannelViewProjectionSnapshot.FromPresence(livePresence), livePresence);

        var controller = new StubPlaybackSessionController();
        var main = new GenesisMainViewModel(controller);

        // 既定の Playing モードは従来通り空
        Assert.Equal(GenesisGuiNextPlayingPageMode.Playing, tabs.PlayingPageMode);
        Assert.Empty(GenesisGuiNextNativeTabProjection.Create(tabs, GenesisGuiNextTab.Playing));

        // 視聴履歴モードへ切替
        tabs.PlayingPageMode = GenesisGuiNextPlayingPageMode.WatchHistory;
        var rows = GenesisGuiNextNativeTabProjection.Create(tabs, GenesisGuiNextTab.Playing);
        Assert.Equal(2, rows.Count);

        var liveRow = rows[0];
        Assert.NotNull(liveRow.InteractiveChannel);
        var livePres = GenesisGuiNextPlaybackCommandPresentation.Resolve(
            main,
            GenesisGuiNextTab.Playing,
            liveRow,
            playingMode: GenesisGuiNextPlayingPageMode.WatchHistory);
        Assert.True(livePres.IsPlayEnabled);

        var offlineRow = rows[1];
        Assert.Null(offlineRow.InteractiveChannel);
        var offlinePres = GenesisGuiNextPlaybackCommandPresentation.Resolve(
            main,
            GenesisGuiNextTab.Playing,
            offlineRow,
            playingMode: GenesisGuiNextPlayingPageMode.WatchHistory);
        Assert.False(offlinePres.IsPlayEnabled);

        // 検索フィルタの動作
        tabs.SearchText = "Offline";
        var filteredRows = GenesisGuiNextNativeTabProjection.Create(tabs, GenesisGuiNextTab.Playing);
        var single = Assert.Single(filteredRows);
        Assert.Equal("Station B", single.DisplayChannel.Name);
    }

    private sealed class RecordingNotificationPresenter : IGenesisChannelNotificationPresenter
    {
        public List<GenesisChannelNotification> Presented { get; } = [];

        public ValueTask PresentAsync(
            GenesisChannelNotification notification,
            CancellationToken cancellationToken = default)
        {
            Presented.Add(notification);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingSoundPlayer : IGenesisSystemNotificationSoundPlayer
    {
        public List<string?> PlayedPaths { get; } = [];

        public ValueTask PlayAsync(CancellationToken cancellationToken = default)
        {
            PlayedPaths.Add(null);
            return ValueTask.CompletedTask;
        }

        public ValueTask PlayAsync(string? customSoundFilePath, CancellationToken cancellationToken = default)
        {
            PlayedPaths.Add(customSoundFilePath);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class StubPlaybackSessionController : IPlaybackSessionController
    {
        public PlaybackSessionSnapshot Snapshot => PlaybackSessionSnapshot.Stopped;

        public PlaybackSessionCommandOutcome NextOutcome { get; set; } = new(
            PlaybackSessionCommandResult.Completed,
            PlaybackSessionSnapshot.Stopped);

        public ValueTask<PlaybackSessionCommandOutcome> PlayAsync(
            string source,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(NextOutcome);

        public ValueTask<PlaybackSessionCommandOutcome> PlayAsync(
            PlaybackSessionRequest request,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(NextOutcome);

        public ValueTask<PlaybackSessionCommandOutcome> StopAsync(
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(NextOutcome);
    }
}
