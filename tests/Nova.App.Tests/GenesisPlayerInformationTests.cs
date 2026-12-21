using PeerCast.Nova.Core.Channels;

namespace PeerCast.Nova.App.Tests;

public sealed class GenesisPlayerInformationTests
{
    [Fact]
    public void LatestPcpMetadataWinsAndStaleCatalogCountsBecomeUnknown()
    {
        var catalog = new GenesisChannelItem("old", "pcp://tracker.test:7144/channel/531DC8DFC7FB42928AC2C0A626517A87",
            "catalog details", 10, 2, 1000, Type: "FLV")
        { ContactUrl = "https://example.test/old" };
        var tracker = new ChannelStatusTracker(new(Guid.NewGuid()), new(Guid.NewGuid()));
        tracker.TransitionTo(ChannelSessionState.Connecting);
        tracker.TransitionTo(ChannelSessionState.Negotiating);
        tracker.UpdateMetadata(new("new", "game", "new details", "https://example.test/new", "FLV", 2000,
            comment: "new comment", track: new("song", "music", "album", "artist", "https://example.test/track")));
        var info = GenesisPlayerChannelInfo.Create(catalog, tracker.Snapshot, null, TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(3));
        Assert.Equal("new", info.Metadata.Name);
        Assert.Equal("https://example.test/new", info.Metadata.ContactUrl);
        Assert.Equal("new comment", info.Metadata.Comment);
        Assert.Equal("song", info.Metadata.Track!.Title);
        Assert.Null(info.Listeners);
        Assert.Null(info.Relays);
        info = GenesisPlayerChannelInfo.Create(catalog, tracker.Snapshot, new(3, 7, 4, 1), TimeSpan.FromSeconds(5), TimeSpan.Zero);
        Assert.Equal(7, info.Listeners);
        Assert.Equal(4, info.Relays);
        Assert.Equal(1, info.LocalRelays);
    }

    [Fact]
    public void PlayerArgumentsPreserveQuotedNamesAndOnlyAcceptSafeContactUrls()
    {
        const string url = "http://127.0.0.1:57133/pls/531DC8DFC7FB42928AC2C0A626517A87.pls";
        var pcrPlayerPath = Path.Combine("Player Tools", "pcrplayer64.EXE");
        var start = PcrPlayerExternalPlayerLauncher.CreateStartInfo(pcrPlayerPath, url, "船長 \"test\"", "https://example.test/?a=1&b=2");
        Assert.False(start.UseShellExecute);
        Assert.Equal(new[] { url, "船長 \"test\"", "https://example.test/?a=1&b=2" }, start.ArgumentList);
        start = PcrPlayerExternalPlayerLauncher.CreateStartInfo("PCRPlayer64.exe", url, "test\0", "file:///C:/private");
        Assert.Equal(new[] { url, "test", "" }, start.ArgumentList);
        Assert.Throws<ArgumentException>(() => PcrPlayerExternalPlayerLauncher.CreateStartInfo("PCRPlayer64.exe", "http://example.test/pls/531DC8DFC7FB42928AC2C0A626517A87.pls"));
        Assert.Throws<ArgumentException>(() => PcrPlayerExternalPlayerLauncher.CreateStartInfo("PCRPlayer64.exe", url + "?cmd=stop"));
    }

    [Theory]
    [InlineData("PCRBrowser.exe", "/stream/531DC8DFC7FB42928AC2C0A626517A87")]
    [InlineData("OtherPlayer.exe", "/pls/531DC8DFC7FB42928AC2C0A626517A87.pls")]
    public void OtherPlayerArgumentsContainOnlyTheValidatedPlaybackUrl(string executable, string playbackPath)
    {
        var url = "http://127.0.0.1:57133" + playbackPath;
        var start = PcrPlayerExternalPlayerLauncher.CreateStartInfo(executable, url, "channel name", "https://example.test/contact");

        Assert.Equal(executable, start.FileName);
        Assert.False(start.UseShellExecute);
        Assert.Equal([url], start.ArgumentList);
        Assert.Throws<ArgumentException>(() =>
            PcrPlayerExternalPlayerLauncher.CreateStartInfo(executable, "http://example.test" + playbackPath));
    }

    [Fact]
    public void CustomArgumentsTemplateExpandsPlaceholdersAndPreservesQuotes()
    {
        const string url = "http://127.0.0.1:57133/pls/531DC8DFC7FB42928AC2C0A626517A87.pls";
        var start = PcrPlayerExternalPlayerLauncher.CreateStartInfo(
            "mpv.exe",
            url,
            "My \"Cool\" Channel\nSecond",
            "https://example.invalid/watch?a=1",
            "--no-border --title=\"{TITLE}\" --referrer=\"{contact}\" \"{url}\" --channel={channel}");

        Assert.False(start.UseShellExecute);
        Assert.Equal(
            [
                "--no-border",
                "--title=My \"Cool\" ChannelSecond",
                "--referrer=https://example.invalid/watch?a=1",
                url,
                "--channel=My \"Cool\" ChannelSecond",
            ],
            start.ArgumentList);
    }

    [Fact]
    public void CustomArgumentsTemplateAppendsPlaybackUrlWhenPlaceholderIsOmitted()
    {
        const string url = "http://127.0.0.1:57133/stream/531DC8DFC7FB42928AC2C0A626517A87";
        var start = PcrPlayerExternalPlayerLauncher.CreateStartInfo(
            "vlc.exe",
            url,
            "Channel",
            "https://example.invalid/",
            "--fullscreen --qt-minimal-view");

        Assert.Equal(["--fullscreen", "--qt-minimal-view", url], start.ArgumentList);
    }

    [Fact]
    public void CatalogFieldsAndUptimeFallbackWhenPcpMetadataIsMissingAndConvertToLibMpvStatus()
    {
        var catalog = new GenesisChannelItem(
            "あくえり",
            "pcp://tracker.test:7144/channel/531DC8DFC7FB42928AC2C0A626517A87",
            "[game steam - スーパードリフトブレード]",
            Listeners: 1,
            Relays: 0,
            BitrateKbps: 894,
            Uptime: new TimeSpan(3, 48, 30),
            Type: "FLV")
        {
            Genre = "game",
            Detail = "steam-スーパードリフトブレード",
            Comment = "初見歓迎",
            TrackArtist = "Artist",
            TrackTitle = "Title",
            TrackAlbum = "Album",
            TrackContactUrl = "https://example.test/track",
            ContactUrl = "https://example.test/ch",
        };

        var fallback = GenesisPlayerChannelInfo.Create(
            catalog,
            status: null,
            peers: null,
            uptime: TimeSpan.FromSeconds(5),
            catalogAge: TimeSpan.FromSeconds(14));

        Assert.Equal("game", fallback.Metadata.Genre);
        Assert.Equal("steam-スーパードリフトブレード", fallback.Metadata.Description);
        Assert.Equal("初見歓迎", fallback.Metadata.Comment);
        Assert.Equal("Title", fallback.Metadata.Track!.Title);
        Assert.Equal("Artist", fallback.Metadata.Track.Creator);
        Assert.Equal("Album", fallback.Metadata.Track.Album);
        Assert.Equal(new TimeSpan(3, 48, 44), fallback.Uptime);

        var libMpvStatus = GenesisPlayerChannelInfo.ToLibMpvChannelStatus(fallback, PeerCast.Nova.Playback.PlaybackMediaContainer.FlashVideo);
        Assert.Equal("あくえり", libMpvStatus.ChannelName);
        Assert.Equal("FLV", libMpvStatus.Format);
        Assert.Equal("game", libMpvStatus.Genre);
        Assert.Equal("steam-スーパードリフトブレード", libMpvStatus.Description);
        Assert.Equal("初見歓迎", libMpvStatus.Comment);
        Assert.Equal("Artist / Title / Album", libMpvStatus.TrackSummary);
        Assert.Equal(1, libMpvStatus.Listeners);
        Assert.Equal(0, libMpvStatus.Relays);
        Assert.Equal(894, libMpvStatus.BitrateKbps);
        Assert.Equal(new TimeSpan(3, 48, 44), libMpvStatus.Uptime);

        var tracker = new ChannelStatusTracker(new(Guid.NewGuid()), new(Guid.NewGuid()));
        tracker.TransitionTo(ChannelSessionState.Connecting);
        tracker.TransitionTo(ChannelSessionState.Negotiating);
        tracker.UpdateMetadata(new("新名", "talk", "PCP詳細", "https://example.test/pcp", "WMV", 1200,
            comment: "PCPコメント", track: new("PCP曲", null, null, "PCP作者", null)));

        var overridden = GenesisPlayerChannelInfo.Create(
            catalog,
            tracker.Snapshot,
            new(2, 5, 3, 1),
            TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(14));
        Assert.Equal("新名", overridden.Metadata.Name);
        Assert.Equal("talk", overridden.Metadata.Genre);
        Assert.Equal("PCP詳細", overridden.Metadata.Description);
        Assert.Equal("PCPコメント", overridden.Metadata.Comment);
        Assert.Equal("PCP曲", overridden.Metadata.Track!.Title);
        Assert.Equal(5, overridden.Listeners);
        Assert.Equal(3, overridden.Relays);
        Assert.Equal(1, overridden.LocalRelays);
    }

    [Fact]
    public void StructuredCatalogWithoutDetailDoesNotFallbackToCombinedDescription()
    {
        var catalog = new GenesisChannelItem(
            "あくえり",
            "pcp://tracker.test:7144/channel/531DC8DFC7FB42928AC2C0A626517A87",
            "[game] 初見歓迎",
            Listeners: 2,
            Relays: 1,
            BitrateKbps: 800,
            Uptime: new TimeSpan(1, 5, 0),
            Type: "FLV")
        {
            Genre = "game",
            Detail = null,
            Comment = "初見歓迎",
        };

        var info = GenesisPlayerChannelInfo.Create(
            catalog,
            status: null,
            peers: null,
            uptime: TimeSpan.FromSeconds(5),
            catalogAge: TimeSpan.FromSeconds(10));

        Assert.Equal("game", info.Metadata.Genre);
        Assert.Null(info.Metadata.Description);
        Assert.Equal("初見歓迎", info.Metadata.Comment);

        var libMpvStatus = GenesisPlayerChannelInfo.ToLibMpvChannelStatus(
            info,
            PeerCast.Nova.Playback.PlaybackMediaContainer.FlashVideo);
        var leftText = PeerCast.Nova.Windows.LibMpvPlaybackStatusBarFormatter.FormatLeftText(
            "あくえり (FLV)",
            string.Empty,
            libMpvStatus,
            videoStats: null,
            fallbackStatsText: null,
            PeerCast.Nova.Windows.LibMpvLoudnessNormalizationMode.Off);
        Assert.Equal("あくえり (FLV) [game] 初見歓迎 [2/1]  800 kbps", leftText);
    }

    [Fact]
    public void ReconcileUptimeAnchorPreventsMinuteTruncationRollbackAndResyncsOnRestart()
    {
        var baseTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        var anchor = GenesisPlayerChannelInfo.ReconcileUptimeAnchor(
            current: null,
            updatedUptime: new TimeSpan(1, 5, 0),
            baseTimestamp);
        Assert.NotNull(anchor);

        // 42 秒経過後に YP が同じ 01:05:00 を返しても巻き戻らないこと。
        var after42Seconds = baseTimestamp + (long)(System.Diagnostics.Stopwatch.Frequency * 42);
        var kept = GenesisPlayerChannelInfo.ReconcileUptimeAnchor(
            anchor,
            new TimeSpan(1, 5, 0),
            after42Seconds);
        Assert.Equal(anchor, kept);
        var resolved = GenesisPlayerChannelInfo.ResolveElapsedUptime(kept, after42Seconds);
        Assert.NotNull(resolved);
        Assert.InRange(resolved.Value, TimeSpan.FromMinutes(65) + TimeSpan.FromSeconds(41.5), TimeSpan.FromMinutes(65) + TimeSpan.FromSeconds(43));

        // 前向き更新（01:06:00）には追従すること。
        var after55Seconds = baseTimestamp + (long)(System.Diagnostics.Stopwatch.Frequency * 55);
        var advanced = GenesisPlayerChannelInfo.ReconcileUptimeAnchor(
            kept,
            new TimeSpan(1, 6, 0),
            after55Seconds);
        Assert.NotNull(advanced);
        Assert.Equal(new TimeSpan(1, 6, 0), advanced.Value.BaseUptime);

        // 2 分以上の大幅逆行（配信再起動等）では新値へ再同期すること。
        var after70Seconds = baseTimestamp + (long)(System.Diagnostics.Stopwatch.Frequency * 70);
        var restarted = GenesisPlayerChannelInfo.ReconcileUptimeAnchor(
            advanced,
            new TimeSpan(0, 1, 0),
            after70Seconds);
        Assert.NotNull(restarted);
        Assert.Equal(new TimeSpan(0, 1, 0), restarted.Value.BaseUptime);
    }
}
