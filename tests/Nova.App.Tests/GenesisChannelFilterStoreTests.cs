namespace PeerCast.Nova.App.Tests;

public sealed class GenesisChannelFilterStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "peercast-nova-filter-store-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public async Task FilterStoreRoundTripsAndHandlesMissingFile()
    {
        var path = Path.Combine(_directory, "channel-filters.json");
        var store = new JsonGenesisChannelFilterStore(path);

        Assert.Empty(await store.LoadAsync());

        var rule = new GenesisChannelFilterRule(
            Guid.NewGuid(),
            "お気に入りルール",
            IsEnabled: true,
            AddToFavorites: true,
            BasicSearch: new GenesisChannelFilterTextCondition("雑談", GenesisChannelFilterFields.ChannelName | GenesisChannelFilterFields.Genre),
            TextColorHex: "#FFCC00");
        await store.SaveAsync([rule]);

        var loaded = await store.LoadAsync();
        var roundTripped = Assert.Single(loaded);
        Assert.Equal(rule, roundTripped);
    }

    [Fact]
    public async Task NgStoreRoundTripsAndRejectsCorruptJson()
    {
        var path = Path.Combine(_directory, "ng-channels.json");
        var store = new JsonGenesisNgChannelStore(path);

        Assert.Empty(await store.LoadAsync());

        var channel = new GenesisChannelItem("NG Ch", "pcp://example.com:7144/channel/0123456789ABCDEF0123456789ABCDEF", ChannelId: "0123456789ABCDEF0123456789ABCDEF");
        var ng = GenesisNgChannel.FromChannel(channel);
        await store.SaveAsync([ng]);

        var loaded = await store.LoadAsync();
        Assert.Equal(ng, Assert.Single(loaded));

        await File.WriteAllTextAsync(path, "{invalid");
        await Assert.ThrowsAnyAsync<Exception>(() => store.LoadAsync().AsTask());
    }
}
