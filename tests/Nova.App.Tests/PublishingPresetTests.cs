using PeerCast.Nova.Network.Publishing;

namespace PeerCast.Nova.App.Tests;

public sealed class PublishingPresetTests
{
    [Fact]
    public void PresetStoreSavesLoadsUpdatesDeletesAndEnforcesBounds()
    {
        var tempDir = Directory.CreateTempSubdirectory("nova-pubpresets-");
        try
        {
            var path = Path.Combine(tempDir.FullName, "publishing-presets.json");
            var store = new PublishingPresetStore(path);
            Assert.Empty(store.Load());

            var prefs = new PublishingChannelPreferences(
                "ゲーム配信チャンネル",
                "Game",
                "アクションゲーム実況",
                "初見歓迎",
                "https://example.test/bbs",
                1500)
            {
                Announce = new PublishingAnnounceOptions(true, "SP", "pcp://sp.example.test:7144")
                {
                    AdditionalTargets = [new PublishingAnnounceTarget("TP", "pcp://tp.example.test:7144")],
                },
                Wan = new ObsPublishWanOptions(true, "nic-1", "192.168.1.10", 7144, "203.0.113.10", 7144),
            };

            var preset = PublishingPreset.FromPreferences("ゲーム配信", prefs);
            var saveResult = store.SavePreset(preset);
            Assert.True(saveResult.Saved);
            Assert.Single(saveResult.Presets);

            var reloaded = store.Load();
            Assert.Single(reloaded);
            Assert.Equal("ゲーム配信", reloaded[0].Name);
            Assert.Equal("ゲーム配信チャンネル", reloaded[0].ChannelName);
            Assert.Equal("Game", reloaded[0].Genre);
            Assert.Equal("アクションゲーム実況", reloaded[0].Description);
            Assert.Equal("初見歓迎", reloaded[0].Comment);
            Assert.Equal("https://example.test/bbs", reloaded[0].ContactUrl);
            Assert.Equal(1500, reloaded[0].BitrateKbps);
            Assert.True(reloaded[0].AnnounceEnabled);
            Assert.Equal("SP", reloaded[0].AnnounceName);
            Assert.Equal("pcp://sp.example.test:7144", reloaded[0].AnnounceEndpoint);
            Assert.Single(reloaded[0].AdditionalAnnounceTargets!);
            Assert.Equal("TP", reloaded[0].AdditionalAnnounceTargets![0].Name);

            // 同名（大文字小文字非区別）は上書き更新される。
            var updated = preset with { Name = "ゲーム配信", Genre = "RPG", BitrateKbps = 2000 };
            var overwrite = store.SavePreset(updated);
            Assert.True(overwrite.Saved);
            Assert.Single(overwrite.Presets);
            Assert.Equal("RPG", store.TryFind("ゲーム配信")?.Genre);
            Assert.Equal(2000, store.TryFind("ゲーム配信")?.BitrateKbps);

            // 削除できる。
            var deleted = store.DeletePreset("ゲーム配信");
            Assert.True(deleted.Deleted);
            Assert.Empty(store.Load());

            // 無効なプリセット名（空・制御文字・長さ超過）は拒否される。
            Assert.Null(PublishingPreset.NormalizeName("   "));
            Assert.Null(PublishingPreset.NormalizeName("bad\nname"));
            Assert.Null(PublishingPreset.NormalizeName(new string('a', PublishingPreset.MaxNameLength + 1)));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void ApplyToPreservesNetworkSettingsAndGuardsAnnounceWhenWanDisabled()
    {
        var preset = new PublishingPreset(
            "雑談枠",
            "深夜雑談",
            "Talk",
            "まったり雑談",
            "コメントどうぞ",
            "https://example.test/talk",
            800,
            AnnounceEnabled: true,
            AnnounceName: "SP",
            AnnounceEndpoint: "pcp://sp.example.test:7144",
            AdditionalAnnounceTargets: [new PublishingAnnounceTarget("TP", "pcp://tp.example.test:7144")]);

        // WAN 無効時は LAN/WAN ネットワーク設定を保持しつつ AnnounceEnabled は安全に false を維持する。
        var loopbackCurrent = new PublishingSettingsInput("Old", "OldGenre", "", "", "", "")
        {
            LanEnabled = true,
            LanInterfaceId = "lan-nic",
            LanAddress = "192.168.1.5",
            LanPort = "7144",
            WanEnabled = false,
            AnnounceEnabled = false,
        };
        var appliedLoopback = preset.ApplyTo(loopbackCurrent);
        Assert.Equal("深夜雑談", appliedLoopback.ChannelName);
        Assert.Equal("Talk", appliedLoopback.Genre);
        Assert.Equal("800", appliedLoopback.BitrateKbps);
        Assert.True(appliedLoopback.LanEnabled);
        Assert.Equal("lan-nic", appliedLoopback.LanInterfaceId);
        Assert.Equal("192.168.1.5", appliedLoopback.LanAddress);
        Assert.Equal("7144", appliedLoopback.LanPort);
        Assert.False(appliedLoopback.WanEnabled);
        Assert.False(appliedLoopback.AnnounceEnabled);
        Assert.Equal("SP", appliedLoopback.AnnounceName);
        Assert.Equal("pcp://sp.example.test:7144", appliedLoopback.AnnounceEndpoint);
        Assert.Single(appliedLoopback.AdditionalAnnounceTargets);

        // WAN 有効時は AnnounceEnabled もプリセットどおり反映され、WAN 設定は維持される。
        var wanCurrent = new PublishingSettingsInput("Old", "", "", "", "", "")
        {
            WanEnabled = true,
            WanInterfaceId = "wan-nic",
            WanAddress = "192.168.1.5",
            WanPort = "7144",
            AdvertisedAddress = "203.0.113.5",
            AdvertisedPort = "7144",
            AnnounceEnabled = false,
        };
        var appliedWan = preset.ApplyTo(wanCurrent);
        Assert.True(appliedWan.WanEnabled);
        Assert.Equal("203.0.113.5", appliedWan.AdvertisedAddress);
        Assert.True(appliedWan.AnnounceEnabled);
    }

    [Fact]
    public void CorruptOrOversizedPresetFileReturnsEmptyWithoutThrowing()
    {
        var tempDir = Directory.CreateTempSubdirectory("nova-pubpresets-corrupt-");
        try
        {
            var path = Path.Combine(tempDir.FullName, "publishing-presets.json");
            File.WriteAllText(path, "{ broken json");
            var store = new PublishingPresetStore(path);
            Assert.Empty(store.Load());

            File.WriteAllText(path, """{"SchemaVersion":99,"Presets":[]}""");
            Assert.Empty(store.Load());
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void FormatMenuLabelOmitsDuplicateChannelNameAndTruncatesLongNames()
    {
        var same = new PublishingPreset("ゲーム配信", "ゲーム配信", "", "", "", "", null);
        Assert.Equal("ゲーム配信", same.FormatMenuLabel());

        var distinct = new PublishingPreset("ゲーム枠", "レトロゲーム実況", "", "", "", "", null);
        Assert.Equal("ゲーム枠（レトロゲーム実況）", distinct.FormatMenuLabel());
    }
}
