namespace PeerCast.Nova.App.Tests;

public sealed class GenesisGuiNextNgAndFilterTabsTests
{
    [Fact]
    public void NgAndFilterRulesHideNgChannelsFromChannelsAndNewAndPopulateTabs()
    {
        var favs = new GenesisFavoriteChannelCollection();
        var ngs = new GenesisNgChannelCollection();
        var filters = new GenesisChannelFilterCollection();
        var vm = new GenesisGuiNextTabsViewModel(favs, new GenesisRecordingRuleRepository(path: null), ngChannels: ngs, channelFilters: filters);

        var chNormal = new GenesisChannelItem("通常配信", "pcp://127.0.0.1:7144/channel/11111111111111111111111111111111", ChannelId: "11111111111111111111111111111111");
        var chFav = new GenesisChannelItem("お気に入り対象", "pcp://127.0.0.1:7144/channel/22222222222222222222222222222222", ChannelId: "22222222222222222222222222222222");
        var chNg = new GenesisChannelItem("スパム配信", "pcp://127.0.0.1:7144/channel/33333333333333333333333333333333", ChannelId: "33333333333333333333333333333333");

        Assert.True(vm.AddFilter(new GenesisChannelFilterRule(
            Guid.NewGuid(),
            "お気に入りフィルタ",
            AddToFavorites: true,
            BasicSearch: new GenesisChannelFilterTextCondition("お気に入り対象")), out _));
        Assert.True(vm.AddFilter(new GenesisChannelFilterRule(
            Guid.NewGuid(),
            "NGフィルタ",
            Ignore: true,
            BasicSearch: new GenesisChannelFilterTextCondition("スパム")), out _));

        vm.ApplyChannelViews(new GenesisChannelViewProjectionSnapshot([chNormal, chFav, chNg], [chNormal, chFav, chNg]));

        Assert.Equal([chNormal, chFav], vm.VisibleChannels);
        Assert.Equal([chNormal, chFav], vm.VisibleNewChannels);
        Assert.Single(vm.VisibleFavoriteChannels, e => e.CurrentChannel == chFav && e.IsFilterMatched);
        Assert.Single(vm.VisibleNgChannels, e => e.CurrentChannel == chNg && e.IsFilterMatched);
        Assert.Equal(2, vm.FilterRows.Count);

        // 手動 NG 追加で通常配信も一覧から除外され、NG タブへ移動する
        _ = vm.AddNg(chNormal);
        Assert.Equal([chFav], vm.VisibleChannels);
        Assert.Equal(2, vm.VisibleNgChannels.Count);
        Assert.True(vm.IsManualNg(chNormal));

        // 解除すると戻る
        Assert.True(vm.RemoveNg(chNormal));
        Assert.Equal([chNormal, chFav], vm.VisibleChannels);
    }

    [Fact]
    public void NotificationsSuppressNgAndNotifyFavoriteFilterMatches()
    {
        var chNg = new GenesisChannelItem("NGチャンネル", "pcp://127.0.0.1:7144/channel/11111111111111111111111111111111", ChannelId: "11111111111111111111111111111111");
        var chFav = new GenesisChannelItem("推し配信", "pcp://127.0.0.1:7144/channel/22222222222222222222222222222222", ChannelId: "22222222222222222222222222222222");
        var entryNg = new GenesisChannelPresenceEntry(
            GenesisChannelIdentity.GetStableKey(chNg),
            chNg,
            GenesisChannelPresenceState.Active,
            IsCurrentlyObserved: true,
            IsNew: true,
            ConsecutiveMissingSuccessfulRefreshes: 0,
            []);
        var entryFav = new GenesisChannelPresenceEntry(
            GenesisChannelIdentity.GetStableKey(chFav),
            chFav,
            GenesisChannelPresenceState.Active,
            IsCurrentlyObserved: true,
            IsNew: false,
            ConsecutiveMissingSuccessfulRefreshes: 0,
            []);
        var presence = new GenesisChannelPresenceSnapshot(
            [entryNg, entryFav],
            [
                new(GenesisChannelPresenceTransitionKind.BecameActive, entryNg),
                new(GenesisChannelPresenceTransitionKind.BecameActive, entryFav),
            ]);

        var rules = new[]
        {
            new GenesisChannelFilterRule(Guid.NewGuid(), "NG", Ignore: true, BasicSearch: new GenesisChannelFilterTextCondition("NG")),
            new GenesisChannelFilterRule(Guid.NewGuid(), "推し", AddToFavorites: true, BasicSearch: new GenesisChannelFilterTextCondition("推し")),
        };

        var notifications = GenesisChannelNotificationProjection.Create(
            presence,
            [],
            GenesisChannelNotificationPreferences.Default,
            [],
            rules);

        var single = Assert.Single(notifications);
        Assert.Equal(chFav, single.Channel);
        Assert.Equal(GenesisChannelNotificationReason.FavoriteChannel, single.Reasons);
    }

    [Fact]
    public void ParserExtractsAllExtendedFieldsWithoutChangingDescription()
    {
        var line = "TestCh<>0123456789ABCDEF0123456789ABCDEF<>203.0.113.10:7144<>https://contact.example<>Game<>Minecraft<>10<>2<>1200<>FLV<>Artist<>Album<>Title<>https://track.example<><>01:23<>click<>CommentText";
        var snapshot = PeerCastIndexChannelCatalogParser.Parse(line);
        var ch = Assert.Single(snapshot.Channels);

        Assert.Equal("[Game - Minecraft] CommentText Artist/Title/Album", ch.Description);
        Assert.Equal("Game", ch.Genre);
        Assert.Equal("Minecraft", ch.Detail);
        Assert.Equal("CommentText", ch.Comment);
        Assert.Equal("Artist", ch.TrackArtist);
        Assert.Equal("Title", ch.TrackTitle);
        Assert.Equal("Album", ch.TrackAlbum);
        Assert.Equal("https://track.example/", ch.TrackContactUrl);
        Assert.Equal("click", ch.Status);
        Assert.Equal("203.0.113.10:7144", ch.TrackerIp);
    }

    [Fact]
    public void SidebarNavigationIncludesNgAndFiltersWithinMinimumSidebarHeight()
    {
        foreach (var modern in new[] { false, true })
        {
            var entries = GenesisGuiNextNavigationPresentation.NavigationEntriesFor(modern);
            Assert.Contains(entries, e => e.TabIndex == (int)GenesisGuiNextTab.Ng && e.Label == "NG");
            Assert.Contains(entries, e => e.TabIndex == (int)GenesisGuiNextTab.Filters && e.Label == "フィルタ");
            var rowHeight = GenesisGuiNextNavigationPresentation.RowHeight(modern);
            var totalHeight = 8 + (entries.Count * rowHeight) + 8;
            Assert.True(totalHeight <= 376, $"Sidebar entries overflow minimum height: {totalHeight}");
        }
    }
}
