namespace PeerCast.Nova.App.Tests;

public sealed class GenesisChannelFilterEvaluationTests
{
    [Fact]
    public void BasicAndNotSearchAndRegexCaseSensitivityWork()
    {
        var channel = CreateFullChannel();
        var rule = new GenesisChannelFilterRule(
            Guid.NewGuid(),
            "雑談配信",
            AddToFavorites: true,
            BasicSearch: new GenesisChannelFilterTextCondition("雑談", GenesisChannelFilterFields.ChannelName, UseRegex: true, IgnoreCase: true),
            AndSearch: new GenesisChannelFilterTextCondition("Minecraft", GenesisChannelFilterFields.Detail | GenesisChannelFilterFields.Comment, UseRegex: false, IgnoreCase: false),
            NotSearch: new GenesisChannelFilterTextCondition("NGワード", GenesisChannelFilterFields.Comment, UseRegex: true, IgnoreCase: true));

        var matched = GenesisChannelFilterEvaluator.Evaluate(channel, isNewChannel: false, [rule], isManualFavorite: false, isManualNg: false);
        Assert.True(matched.IsFavorite);
        Assert.True(matched.IsMatchedFavoriteFilter);
        Assert.False(matched.IsNg);

        var excludedByNot = GenesisChannelFilterEvaluator.Evaluate(
            channel with { Comment = "NGワードあり" },
            isNewChannel: false,
            [rule],
            isManualFavorite: false,
            isManualNg: false);
        Assert.False(excludedByNot.IsFavorite);

        var excludedByCase = GenesisChannelFilterEvaluator.Evaluate(
            channel with { Detail = "minecraft" },
            isNewChannel: false,
            [rule],
            isManualFavorite: false,
            isManualNg: false);
        Assert.False(excludedByCase.IsFavorite);
    }

    [Theory]
    [InlineData(nameof(GenesisChannelFilterFields.ChannelName), "TestCh")]
    [InlineData(nameof(GenesisChannelFilterFields.Genre), "Game")]
    [InlineData(nameof(GenesisChannelFilterFields.Detail), "Minecraft")]
    [InlineData(nameof(GenesisChannelFilterFields.Comment), "初見歓迎")]
    [InlineData(nameof(GenesisChannelFilterFields.Artist), "ArtistA")]
    [InlineData(nameof(GenesisChannelFilterFields.Title), "SongB")]
    [InlineData(nameof(GenesisChannelFilterFields.Album), "AlbumC")]
    [InlineData(nameof(GenesisChannelFilterFields.YellowPageName), "SP")]
    [InlineData(nameof(GenesisChannelFilterFields.YellowPageUrl), "sp.example")]
    [InlineData(nameof(GenesisChannelFilterFields.ContactUrl), "bbs.example")]
    [InlineData(nameof(GenesisChannelFilterFields.TrackContactUrl), "track.example")]
    [InlineData(nameof(GenesisChannelFilterFields.Type), "FLV")]
    [InlineData(nameof(GenesisChannelFilterFields.ChannelId), "0123456789ABCDEF")]
    [InlineData(nameof(GenesisChannelFilterFields.Status), "click")]
    [InlineData(nameof(GenesisChannelFilterFields.TrackerIp), "203.0.113.5")]
    public void AllFifteenTargetFieldsCanBeMatched(string fieldName, string token)
    {
        var field = Enum.Parse<GenesisChannelFilterFields>(fieldName);
        var channel = CreateFullChannel();
        var rule = new GenesisChannelFilterRule(
            Guid.NewGuid(),
            "FieldTest",
            AddToFavorites: true,
            BasicSearch: new GenesisChannelFilterTextCondition(token, field, UseRegex: false, IgnoreCase: true));

        var result = GenesisChannelFilterEvaluator.Evaluate(channel, isNewChannel: false, [rule], isManualFavorite: false, isManualNg: false);
        Assert.True(result.IsFavorite);
    }

    [Fact]
    public void NumericRangesAndOnlyNewChannelsAreEnforced()
    {
        var channel = CreateFullChannel() with
        {
            BitrateKbps = 1500,
            Listeners = 12,
            Relays = 4,
            Uptime = TimeSpan.FromMinutes(45),
        };
        var rule = new GenesisChannelFilterRule(
            Guid.NewGuid(),
            "数値テスト",
            AddToFavorites: true,
            BitrateKbps: new GenesisChannelFilterNumericRange(Min: 1000, Max: 2000),
            Listeners: new GenesisChannelFilterNumericRange(Min: 10, Max: 50),
            Relays: new GenesisChannelFilterNumericRange(Min: 1, Max: 10),
            UptimeMinutes: new GenesisChannelFilterNumericRange(Min: 30, Max: 60),
            OnlyNewChannels: true);

        Assert.True(GenesisChannelFilterEvaluator.Evaluate(channel, isNewChannel: true, [rule], false, false).IsFavorite);
        Assert.False(GenesisChannelFilterEvaluator.Evaluate(channel, isNewChannel: false, [rule], false, false).IsFavorite);
        Assert.False(GenesisChannelFilterEvaluator.Evaluate(channel with { BitrateKbps = 500 }, isNewChannel: true, [rule], false, false).IsFavorite);
        Assert.False(GenesisChannelFilterEvaluator.Evaluate(channel with { Listeners = null }, isNewChannel: true, [rule], false, false).IsFavorite);
    }

    [Fact]
    public void HigherRuleTakesPrecedenceAndResolvesColorsAndSortRank()
    {
        var channel = CreateFullChannel();
        var topNg = new GenesisChannelFilterRule(
            Guid.NewGuid(),
            "TopNG",
            Ignore: true,
            TextColorHex: "#112233",
            BackgroundColorHex: "#445566",
            IncludeInFilterSort: true,
            SuppressNotification: true);
        var secondFav = new GenesisChannelFilterRule(
            Guid.NewGuid(),
            "SecondFav",
            AddToFavorites: true,
            TextColorHex: "#AABBCC");

        var ngFirst = GenesisChannelFilterEvaluator.Evaluate(channel, false, [topNg, secondFav], false, false);
        Assert.True(ngFirst.IsNg);
        Assert.False(ngFirst.IsFavorite);
        Assert.Equal(0x00332211, ngFirst.TextColorRef);
        Assert.Equal(0x00665544, ngFirst.BackgroundColorRef);
        Assert.Equal(0, ngFirst.FilterSortRank);
        Assert.True(ngFirst.SuppressNotification);

        var favFirst = GenesisChannelFilterEvaluator.Evaluate(channel, false, [secondFav, topNg], false, false);
        Assert.True(favFirst.IsFavorite);
        Assert.False(favFirst.IsNg);
        Assert.Equal(0x00CCBBAA, favFirst.TextColorRef);
        Assert.Equal(0x00665544, favFirst.BackgroundColorRef);
        Assert.Equal(0, favFirst.FilterSortRank);
    }

    [Fact]
    public void ValidatorRejectsInvalidRegexAndMissingAction()
    {
        var missingAction = new GenesisChannelFilterRule(Guid.NewGuid(), "EmptyAction");
        Assert.Null(GenesisChannelFilterValidator.Validate(missingAction).Normalized);

        var invalidRegex = new GenesisChannelFilterRule(
            Guid.NewGuid(),
            "BadRegex",
            AddToFavorites: true,
            BasicSearch: new GenesisChannelFilterTextCondition("[unclosed", GenesisChannelFilterFields.ChannelName, UseRegex: true));
        Assert.Null(GenesisChannelFilterValidator.Validate(invalidRegex).Normalized);
    }

    [Fact]
    public void RegexCacheReusesInstancePerPatternAndIgnoreCaseAndSupportsLongPatterns()
    {
        var longPattern = string.Join("|", Enumerable.Range(1, 450).Select(i => $"ChannelToken{i:D4}"));
        Assert.InRange(longPattern.Length, 7000, GenesisChannelFilterValidator.MaximumPatternCharacters);

        var first = GenesisChannelFilterEvaluator.GetOrCreateRegex(longPattern, ignoreCase: true);
        var second = GenesisChannelFilterEvaluator.GetOrCreateRegex(longPattern, ignoreCase: true);
        var caseSensitive = GenesisChannelFilterEvaluator.GetOrCreateRegex(longPattern, ignoreCase: false);

        Assert.NotNull(first);
        Assert.Same(first, second);
        Assert.NotNull(caseSensitive);
        Assert.NotSame(first, caseSensitive);

        Assert.Null(GenesisChannelFilterEvaluator.GetOrCreateRegex("[unclosed", ignoreCase: true));

        var rule = new GenesisChannelFilterRule(
            Guid.NewGuid(),
            "LongPatternRule",
            AddToFavorites: true,
            BasicSearch: new GenesisChannelFilterTextCondition(longPattern, GenesisChannelFilterFields.ChannelName, UseRegex: true, IgnoreCase: true));
        var matchedChannel = CreateFullChannel() with { Name = "ChannelToken0420 Live" };
        Assert.True(GenesisChannelFilterEvaluator.Evaluate(matchedChannel, false, [rule], false, false).IsFavorite);
    }

    private static GenesisChannelItem CreateFullChannel() =>
        new(
            "TestCh 雑談",
            "pcp://203.0.113.5:7144/channel/0123456789ABCDEF0123456789ABCDEF",
            Description: "[Game - Minecraft] 初見歓迎 ArtistA/SongB/AlbumC",
            Listeners: 10,
            Relays: 2,
            BitrateKbps: 1200,
            Uptime: TimeSpan.FromMinutes(20),
            Type: "FLV",
            ChannelId: "0123456789ABCDEF0123456789ABCDEF")
        {
            YellowPage = "SP",
            YellowPageUrl = "https://sp.example/index.txt",
            ContactUrl = "https://bbs.example/thread",
            Genre = "Game",
            Detail = "Minecraft",
            Comment = "初見歓迎",
            TrackArtist = "ArtistA",
            TrackTitle = "SongB",
            TrackAlbum = "AlbumC",
            TrackContactUrl = "https://track.example/info",
            Status = "click",
            TrackerIp = "203.0.113.5:7144",
        };
}
