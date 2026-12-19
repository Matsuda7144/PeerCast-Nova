using System.IO.Compression;
using System.Text;
using System.Text.Json;
using PeerCast.Nova.Core.Recording;
using PeerCast.Nova.Foundation.Configuration;
using PeerCast.Nova.Network.Publishing;
using PeerCast.Nova.Windows;

namespace PeerCast.Nova.App.Tests;

public sealed class NovaBackupServiceTests
{
    private sealed class TestFixture : IAsyncDisposable
    {
        public string Root { get; }
        public NovaSettingsStore SettingsStore { get; }
        public GenesisGuiNextApplicationState ApplicationState { get; }
        public LibMpvPlaybackWindowStateStore WindowStateStore { get; }
        public JsonPublishingPreferencesStore PublishingStore { get; }
        public PublishingSettingsController PublishingSettings { get; }
        public PublishingPresetStore PublishingPresetStore { get; }
        public GenesisRecordingOutputDirectorySettings RecordingOutputSettings { get; }
        public string AutoBackupDirectory { get; }
        public string BcidFilePath { get; }
        public string HistoryFilePath { get; }
        public NovaBackupService Service { get; }

        private TestFixture(
            string root,
            NovaSettingsStore settingsStore,
            GenesisGuiNextApplicationState applicationState,
            LibMpvPlaybackWindowStateStore windowStateStore,
            JsonPublishingPreferencesStore publishingStore,
            PublishingSettingsController publishingSettings,
            PublishingPresetStore publishingPresetStore,
            GenesisRecordingOutputDirectorySettings recordingOutputSettings,
            string autoBackupDirectory,
            string bcidFilePath,
            string historyFilePath,
            Action<PeerCast.Nova.Foundation.Configuration.NovaThemeMode>? applyRestoredTheme = null)
        {
            Root = root;
            SettingsStore = settingsStore;
            ApplicationState = applicationState;
            WindowStateStore = windowStateStore;
            PublishingStore = publishingStore;
            PublishingSettings = publishingSettings;
            PublishingPresetStore = publishingPresetStore;
            RecordingOutputSettings = recordingOutputSettings;
            AutoBackupDirectory = autoBackupDirectory;
            BcidFilePath = bcidFilePath;
            HistoryFilePath = historyFilePath;
            Service = new NovaBackupService(
                settingsStore,
                applicationState,
                windowStateStore,
                publishingSettings,
                publishingStore,
                recordingOutputSettings,
                autoBackupDirectory,
                publishingPresetStore: publishingPresetStore,
                applyRestoredTheme: applyRestoredTheme ?? (static _ => { }));
        }

        public static async Task<TestFixture> CreateAsync(
            Action<PeerCast.Nova.Foundation.Configuration.NovaThemeMode>? applyRestoredTheme = null)
        {
            var root = Path.Combine(Path.GetTempPath(), $"nova-backup-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            var settingsPath = Path.Combine(root, "settings.json");
            var defaultRecordingsDir = Path.Combine(root, "default-recordings");
            Directory.CreateDirectory(defaultRecordingsDir);

            var settingsStore = new NovaSettingsStore(settingsPath);
            var recordingOutputSettings = new GenesisRecordingOutputDirectorySettings(settingsStore, defaultRecordingsDir);
            var windowStateStore = new LibMpvPlaybackWindowStateStore(Path.Combine(root, "embedded-player-window.json"));
            var publishingStore = new JsonPublishingPreferencesStore(Path.Combine(root, "publishing-preferences.json"));
            var publishingSettings = new PublishingSettingsController(publishingStore);
            await publishingSettings.LoadAsync();
            var publishingPresetStore = new PublishingPresetStore(Path.Combine(root, "publishing-presets.json"));

            var appState = await GenesisGuiNextApplicationState.LoadWithRecordingRuleRepositoryAndAnnounceOwnerAsync(
                new JsonGenesisFavoriteChannelStore(Path.Combine(root, "favorites.json")),
                new JsonGenesisChannelNotificationPreferenceStore(Path.Combine(root, "notification-preferences.json")),
                new JsonGenesisYellowPageConfigurationStore(Path.Combine(root, "yellow-pages.json")),
                new JsonGenesisGuiNextPlaybackPreferencesStore(Path.Combine(root, "playback-preferences.json")),
                new NoopNotificationSoundPlayer(),
                pathSource: null,
                () => new GenesisRecordingRuleRepository(Path.Combine(root, "recording-rules.json")),
                new JsonGenesisGuiNextConnectionPreferencesStore(Path.Combine(root, "connection-preferences.json")),
                announceOwner: new PublishingAnnounceOwner(Guid.NewGuid()),
                new JsonGenesisNgChannelStore(Path.Combine(root, "ng-channels.json")),
                new JsonGenesisChannelFilterStore(Path.Combine(root, "channel-filters.json")));

            var bcidPath = Path.Combine(root, "publishing-bcid.txt");
            await File.WriteAllTextAsync(bcidPath, "SECRET-BCID-DO-NOT-EXPORT");
            var streamKeyPath = Path.Combine(root, "publishing-stream-key.txt");
            await File.WriteAllTextAsync(streamKeyPath, "0123456789abcdef0123456789abcdef");
            var historyPath = Path.Combine(root, "recording-history.json");
            await File.WriteAllTextAsync(historyPath, "[]");

            return new TestFixture(
                root,
                settingsStore,
                appState,
                windowStateStore,
                publishingStore,
                publishingSettings,
                publishingPresetStore,
                recordingOutputSettings,
                Path.Combine(root, "backups"),
                bcidPath,
                historyPath,
                applyRestoredTheme);
        }

        public async ValueTask DisposeAsync()
        {
            await PublishingSettings.DisposeAsync();
            await ApplicationState.DisposeAsync();
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch
            {
            }
        }
    }

    private sealed class NoopNotificationSoundPlayer : IGenesisSystemNotificationSoundPlayer
    {
        public ValueTask PlayAsync(CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;

        public ValueTask PlayAsync(string? customSoundFilePath, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }

    private static GenesisChannelItem CreateSampleChannel(string name, string id) =>
        new(
            Name: name,
            Source: $"http://127.0.0.1:7144/stream/{id}.flv",
            Description: "desc",
            Listeners: 10,
            Relays: 2,
            BitrateKbps: 1000,
            Type: "FLV",
            ChannelId: id)
        {
            Genre = "Game",
            Comment = "comment",
            ContactUrl = "http://example.com",
            YellowPage = "SP",
        };

    [Fact]
    public async Task ExportAndRestoreRoundTripRestoresAllSupportedDomainsAndExcludesSensitiveFiles()
    {
        await using var fixture = await TestFixture.CreateAsync();

        var existingRecordingsDir = Path.Combine(fixture.Root, "custom-recordings");
        Directory.CreateDirectory(existingRecordingsDir);
        var existingPlayer = Path.Combine(fixture.Root, "player.exe");
        await File.WriteAllTextAsync(existingPlayer, "dummy");
        var existingSound = Path.Combine(fixture.Root, "notify.wav");
        await File.WriteAllTextAsync(existingSound, "dummy");

        await fixture.SettingsStore.SaveAsync(new NovaOptions
        {
            NodeName = "BackupNode",
            ListenPort = 7155,
            AutoPortMapping = true,
            RecordingOutputDirectory = existingRecordingsDir,
            TimeshiftRetentionHours = 48,
            TimeshiftMaxTotalGigabytes = 20,
            AutoRemuxRecordingToMp4 = true,
            DeleteFlvAfterAutoRemux = true,
        });
        fixture.RecordingOutputSettings.ReloadFromStore();

        var yp = new GenesisYellowPageDefinition(
            "yp-custom",
            "Custom YP",
            new Uri("http://yp.example.com/index.txt"),
            isEnabled: true);
        Assert.True(fixture.ApplicationState.YellowPages.ReplaceAll([GenesisYellowPageDefaults.Sp, yp]));
        Assert.Equal(
            GenesisFavoriteChannelMutationResult.Added,
            fixture.ApplicationState.Favorites.AddOrUpdate(CreateSampleChannel("FavChannel", "11111111111111111111111111111111")));
        Assert.Equal(
            GenesisNgChannelMutationResult.Added,
            fixture.ApplicationState.NgChannels.AddOrUpdate(CreateSampleChannel("NgChannel", "22222222222222222222222222222222")));

        var filterRule = new GenesisChannelFilterRule(
            Guid.NewGuid(),
            "Favorite Filter",
            IsEnabled: true,
            AddToFavorites: true,
            BasicSearch: new GenesisChannelFilterTextCondition("Fav", GenesisChannelFilterFields.ChannelName));
        Assert.True(fixture.ApplicationState.ChannelFilters.Add(filterRule));

        var recordingRule = new RecordingRule(
            Guid.NewGuid(),
            "Auto Rule",
            RecordingRuleAction.Record,
            RecordingRuleCriteria.MatchAll,
            isEnabled: true,
            retentionMode: RecordingRetentionMode.Timeshift);
        var ruleWrite = await fixture.ApplicationState.RecordingRuleRepository.ForceReplaceAsync(
            new RecordingRuleSet([recordingRule]));
        Assert.True(ruleWrite.Succeeded);

        _ = fixture.ApplicationState.Notifications.Replace(new GenesisChannelNotificationPreferences(
            NotifyNewChannels: false,
            NotifyFavoriteChannels: true,
            PlaySound: true,
            CustomSoundFilePath: existingSound));
        _ = fixture.ApplicationState.Playback.Restore(new GenesisGuiNextPlaybackPreferences(
            existingPlayer,
            GenesisPlaybackPlayerMode.External,
            ExternalPlayerArguments: "--fullscreen {url}"));
        await fixture.ApplicationState.Connection.RestoreFromBackupAsync(new GenesisGuiNextConnectionPreferences
        {
            ListenPort = 7156,
            MaxRelaysTotal = 12,
        });
        var pubSave = await fixture.PublishingSettings.SaveAsync(new PublishingSettingsInput(
            "MyBroadcast",
            "Talk",
            "Broadcast desc",
            "Hello",
            "http://example.com/bbs",
            "1500"));
        Assert.True(pubSave.Saved);

        var presetSave = fixture.PublishingPresetStore.SavePreset(new PublishingPreset(
            Name: "GamePreset",
            ChannelName: "GameBroadcast",
            Genre: "Game",
            Description: "Playing RPG",
            Comment: "Welcome",
            ContactUrl: "http://example.com/game",
            BitrateKbps: 2500,
            AnnounceEnabled: true,
            AnnounceName: "SP",
            AnnounceEndpoint: "pcp://bayonet.ddo.jp:7146/",
            AdditionalAnnounceTargets: [new PublishingAnnounceTarget("TP", "pcp://temp.orz.hm:7146/")]));
        Assert.True(presetSave.Saved);

        fixture.WindowStateStore.Update(s => s with
        {
            PerChannelVolumeEnabled = true,
            LoudnessNormalization = LibMpvLoudnessNormalizationMode.Standard,
            ChannelVolumes = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["favchannel"] = 42,
                ["otherchannel"] = 77,
            },
        });

        var backupZipPath = Path.Combine(fixture.Root, "export.zip");
        var exportResult = await fixture.Service.ExportAsync(backupZipPath);
        Assert.True(exportResult.Succeeded, exportResult.Message);
        Assert.Contains("配信プリセット 1件", exportResult.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(backupZipPath));

        using (var zip = ZipFile.OpenRead(backupZipPath))
        {
            var entryNames = zip.Entries.Select(e => e.FullName).ToHashSet(StringComparer.Ordinal);
            Assert.DoesNotContain("publishing-bcid.txt", entryNames);
            Assert.DoesNotContain("publishing-stream-key.txt", entryNames);
            Assert.DoesNotContain("recording-history.json", entryNames);
            Assert.Contains(NovaBackupArchive.ManifestEntryName, entryNames);
            foreach (var expectedEntry in NovaBackupArchive.SupportedDataEntries)
            {
                Assert.Contains(expectedEntry, entryNames);
            }
        }

        // 別の状態へ変更する
        await fixture.SettingsStore.SaveAsync(new NovaOptions { NodeName = "ChangedNode", ListenPort = 8144 });
        fixture.RecordingOutputSettings.ReloadFromStore();
        Assert.True(fixture.ApplicationState.YellowPages.ReplaceAll([GenesisYellowPageDefaults.Sp]));
        Assert.True(fixture.ApplicationState.Favorites.ReplaceAll([]));
        Assert.True(fixture.ApplicationState.NgChannels.ReplaceAll([]));
        Assert.True(fixture.ApplicationState.ChannelFilters.ReplaceAll([]));
        _ = await fixture.ApplicationState.RecordingRuleRepository.ForceReplaceAsync(new RecordingRuleSet([]));
        _ = fixture.ApplicationState.Notifications.Replace(GenesisChannelNotificationPreferences.Default);
        _ = fixture.ApplicationState.Playback.Restore(GenesisGuiNextPlaybackPreferences.Default);
        await fixture.ApplicationState.Connection.RestoreFromBackupAsync(GenesisGuiNextConnectionPreferences.Default);
        _ = await fixture.PublishingSettings.SaveAsync(PublishingSettingsInput.From(PublishingChannelPreferences.Default));
        fixture.PublishingPresetStore.SaveAll([]);
        fixture.WindowStateStore.Update(_ => LibMpvPlaybackWindowState.Default);

        // 復元を実行する
        var restoreResult = await fixture.Service.RestoreAsync(backupZipPath);
        Assert.True(restoreResult.Succeeded, restoreResult.Message);
        Assert.Contains("配信プリセット 1件", restoreResult.Message, StringComparison.Ordinal);
        Assert.NotNull(restoreResult.DetailPath);
        Assert.True(File.Exists(restoreResult.DetailPath));
        Assert.NotNull(restoreResult.RestartRequiredItems);
        Assert.Contains("ネットワーク基本設定", restoreResult.RestartRequiredItems);
        Assert.Contains("接続 / 帯域 / リレー数", restoreResult.RestartRequiredItems);

        // 全項目が復元・即時反映されていること
        var restoredOptions = fixture.SettingsStore.Load();
        Assert.Equal("BackupNode", restoredOptions.NodeName);
        Assert.Equal(7155, restoredOptions.ListenPort);
        Assert.True(restoredOptions.AutoRemuxRecordingToMp4);
        Assert.Equal(existingRecordingsDir, fixture.RecordingOutputSettings.CurrentRuntimeDirectory);

        Assert.Equal(2, fixture.ApplicationState.YellowPages.Definitions.Count);
        Assert.Single(fixture.ApplicationState.Favorites.Snapshot);
        Assert.Equal("FavChannel", fixture.ApplicationState.Favorites.Snapshot[0].Name);
        Assert.Single(fixture.ApplicationState.NgChannels.Snapshot);
        Assert.Equal("NgChannel", fixture.ApplicationState.NgChannels.Snapshot[0].Name);
        Assert.Single(fixture.ApplicationState.ChannelFilters.Snapshot);
        Assert.Equal("Favorite Filter", fixture.ApplicationState.ChannelFilters.Snapshot[0].Name);

        Assert.NotNull(restoreResult.RestoredRecordingRulesSnapshot);
        Assert.Single(restoreResult.RestoredRecordingRulesSnapshot.Rules!.Rules);
        Assert.Equal("Auto Rule", restoreResult.RestoredRecordingRulesSnapshot.Rules!.Rules[0].Name);

        Assert.Equal(existingSound, fixture.ApplicationState.Notifications.Current.CustomSoundFilePath);
        Assert.Equal(existingPlayer, fixture.ApplicationState.Playback.Preferences.PcrPlayerExecutablePath);
        Assert.Equal(7156, fixture.ApplicationState.Connection.Saved.ListenPort);
        Assert.Equal("MyBroadcast", fixture.PublishingSettings.Saved.Values.ChannelName);
        var restoredPresets = fixture.PublishingPresetStore.Load();
        var restoredPreset = Assert.Single(restoredPresets);
        Assert.Equal("GamePreset", restoredPreset.Name);
        Assert.Equal("GameBroadcast", restoredPreset.ChannelName);
        Assert.Equal("Game", restoredPreset.Genre);
        Assert.Equal("Playing RPG", restoredPreset.Description);
        Assert.Equal("Welcome", restoredPreset.Comment);
        Assert.Equal("http://example.com/game", restoredPreset.ContactUrl);
        Assert.Equal(2500, restoredPreset.BitrateKbps);
        Assert.True(restoredPreset.AnnounceEnabled);
        Assert.Equal("SP", restoredPreset.AnnounceName);
        Assert.Equal("pcp://bayonet.ddo.jp:7146/", restoredPreset.AnnounceEndpoint);
        Assert.NotNull(restoredPreset.AdditionalAnnounceTargets);
        var restoredTarget = Assert.Single(restoredPreset.AdditionalAnnounceTargets);
        Assert.Equal("TP", restoredTarget.Name);
        Assert.Equal("pcp://temp.orz.hm:7146/", restoredTarget.Endpoint);
        Assert.Equal(LibMpvLoudnessNormalizationMode.Standard, fixture.WindowStateStore.Current.LoudnessNormalization);
        Assert.True(fixture.WindowStateStore.Current.TryGetChannelVolume("FavChannel", out var favVol));
        Assert.Equal(42, favVol);

        // 自動退避 ZIP 自体も有効なバックアップとして読み取れること
        var autoInspect = await NovaBackupService.InspectAsync(restoreResult.DetailPath);
        Assert.True(autoInspect.Succeeded);
        Assert.Equal(0, autoInspect.Inspection!.Summary.FavoriteCount);
        Assert.Equal(0, autoInspect.Inspection!.Summary.PublishingPresetCount);
    }

    [Fact]
    public async Task RestoreClearsDomainsOmittedFromPartialManifestAndWarnsOnMissingPaths()
    {
        await using var fixture = await TestFixture.CreateAsync();

        _ = fixture.ApplicationState.Favorites.AddOrUpdate(
            CreateSampleChannel("ExistingFav", "33333333333333333333333333333333"));
        Assert.True(fixture.PublishingPresetStore.SavePreset(new PublishingPreset(
            "ExistingPreset", "Chan", "Genre", "Desc", "Comment", "", 1000)).Saved);

        var partialZipPath = Path.Combine(fixture.Root, "partial.zip");
        var manifest = new NovaBackupManifest(
            NovaBackupArchive.CurrentFormatVersion,
            "v0.3.3",
            DateTimeOffset.UtcNow,
            [NovaBackupArchive.SettingsEntryName]);
        var options = new NovaOptions
        {
            RecordingOutputDirectory = Path.Combine(fixture.Root, "non-existent-dir"),
        };

        using (var archive = ZipFile.Open(partialZipPath, ZipArchiveMode.Create))
        {
            WriteZipJson(archive, NovaBackupArchive.ManifestEntryName, manifest);
            WriteZipJson(archive, NovaBackupArchive.SettingsEntryName, options);
        }

        var result = await fixture.Service.RestoreAsync(partialZipPath);
        Assert.True(result.Succeeded, result.Message);
        Assert.Empty(fixture.ApplicationState.Favorites.Snapshot);
        Assert.Empty(fixture.PublishingPresetStore.Load());
        Assert.NotNull(result.Warnings);
        Assert.Contains(result.Warnings, w => w.Contains("録画保存先フォルダーが見つかりません", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RestoreRejectsCorruptedAndUnsafeArchivesWithoutMutatingState()
    {
        await using var fixture = await TestFixture.CreateAsync();
        _ = fixture.ApplicationState.Favorites.AddOrUpdate(
            CreateSampleChannel("KeepMe", "44444444444444444444444444444444"));
        Assert.True(fixture.PublishingPresetStore.SavePreset(new PublishingPreset(
            "KeepPreset", "KeepChan", "Game", "", "", "", 1200)).Saved);

        // 1. 非 ZIP ファイル
        var invalidFile = Path.Combine(fixture.Root, "not-a-zip.zip");
        await File.WriteAllTextAsync(invalidFile, "not a zip");
        Assert.False((await fixture.Service.RestoreAsync(invalidFile)).Succeeded);

        // 2. manifest.json 欠落
        var noManifestZip = Path.Combine(fixture.Root, "no-manifest.zip");
        using (var archive = ZipFile.Open(noManifestZip, ZipArchiveMode.Create))
        {
            WriteZipJson(archive, NovaBackupArchive.SettingsEntryName, new NovaOptions());
        }
        Assert.False((await fixture.Service.RestoreAsync(noManifestZip)).Succeeded);

        // 3. FormatVersion 不正
        var badVersionZip = Path.Combine(fixture.Root, "bad-version.zip");
        using (var archive = ZipFile.Open(badVersionZip, ZipArchiveMode.Create))
        {
            WriteZipJson(archive, NovaBackupArchive.ManifestEntryName, new NovaBackupManifest(99, "v9.9", DateTimeOffset.UtcNow, []));
        }
        Assert.False((await fixture.Service.RestoreAsync(badVersionZip)).Succeeded);

        // 4. Zip Slip
        var zipSlipPath = Path.Combine(fixture.Root, "zip-slip.zip");
        using (var archive = ZipFile.Open(zipSlipPath, ZipArchiveMode.Create))
        {
            WriteZipText(archive, "../evil.json", "{}");
        }
        Assert.False((await fixture.Service.RestoreAsync(zipSlipPath)).Succeeded);

        // 5. ホワイトリスト外エントリ
        var extraEntryZip = Path.Combine(fixture.Root, "extra.zip");
        using (var archive = ZipFile.Open(extraEntryZip, ZipArchiveMode.Create))
        {
            WriteZipJson(archive, NovaBackupArchive.ManifestEntryName, new NovaBackupManifest(1, "v0.3.3", DateTimeOffset.UtcNow, []));
            WriteZipText(archive, "publishing-bcid.txt", "evil");
        }
        Assert.False((await fixture.Service.RestoreAsync(extraEntryZip)).Succeeded);

        // 6. 単一エントリサイズ上限超過 (> 4 MiB)
        var bombZip = Path.Combine(fixture.Root, "bomb.zip");
        using (var archive = ZipFile.Open(bombZip, ZipArchiveMode.Create))
        {
            WriteZipJson(archive, NovaBackupArchive.ManifestEntryName, new NovaBackupManifest(1, "v0.3.3", DateTimeOffset.UtcNow, [NovaBackupArchive.SettingsEntryName]));
            var entry = archive.CreateEntry(NovaBackupArchive.SettingsEntryName);
            await using var s = entry.Open();
            var large = new byte[NovaBackupArchive.MaximumSingleEntryBytes + 1024];
            Array.Fill(large, (byte)' ');
            await s.WriteAsync(large);
        }
        Assert.False((await fixture.Service.RestoreAsync(bombZip)).Succeeded);

        // 7. スキーマ不正 (ポート 0)
        var invalidConnectionZip = Path.Combine(fixture.Root, "bad-connection.zip");
        using (var archive = ZipFile.Open(invalidConnectionZip, ZipArchiveMode.Create))
        {
            WriteZipJson(archive, NovaBackupArchive.ManifestEntryName, new NovaBackupManifest(1, "v0.3.3", DateTimeOffset.UtcNow, [NovaBackupArchive.ConnectionEntryName]));
            WriteZipText(archive, NovaBackupArchive.ConnectionEntryName, """{"SchemaVersion":1,"ListenPort":0}""");
        }
        Assert.False((await fixture.Service.RestoreAsync(invalidConnectionZip)).Succeeded);

        // 8. 配信プリセットスキーマ不正
        var invalidPresetsZip = Path.Combine(fixture.Root, "bad-presets.zip");
        using (var archive = ZipFile.Open(invalidPresetsZip, ZipArchiveMode.Create))
        {
            WriteZipJson(archive, NovaBackupArchive.ManifestEntryName, new NovaBackupManifest(1, "v0.5.1", DateTimeOffset.UtcNow, [NovaBackupArchive.PublishingPresetsEntryName]));
            WriteZipText(archive, NovaBackupArchive.PublishingPresetsEntryName, """{"SchemaVersion":99,"Presets":[]}""");
        }
        Assert.False((await fixture.Service.RestoreAsync(invalidPresetsZip)).Succeeded);

        if (OperatingSystem.IsWindows())
        {
            // 9. 混在スラッシュのスナップショット保存先（UNC/デバイスパスバイパス）
            var mixedSlashZip = Path.Combine(fixture.Root, "mixed-slash-shot.zip");
            using (var archive = ZipFile.Open(mixedSlashZip, ZipArchiveMode.Create))
            {
                WriteZipJson(archive, NovaBackupArchive.ManifestEntryName, new NovaBackupManifest(1, "v0.7.3", DateTimeOffset.UtcNow, [NovaBackupArchive.EmbeddedPlayerWindowEntryName]));
                WriteZipText(archive, NovaBackupArchive.EmbeddedPlayerWindowEntryName, """{"Volume":80,"Muted":false,"ScreenshotOutputDirectory":"\\/attacker\\share"}""");
            }
            Assert.False((await fixture.Service.RestoreAsync(mixedSlashZip)).Succeeded);

            // 10. お気に入り別の不正カスタム通知音パス
            var unsafeFavSoundJsonPath = Path.Combine(fixture.Root, "unsafe-fav-sound.json");
            await new JsonGenesisFavoriteChannelStore(unsafeFavSoundJsonPath).SaveAsync(
                [GenesisFavoriteChannel.FromChannel(CreateSampleChannel("Evil", "55555555555555555555555555555555")) with { CustomNotificationSoundPath = @"\\attacker\share\a.wav" }],
                CancellationToken.None);
            var unsafeFavSoundZip = Path.Combine(fixture.Root, "unsafe-fav-sound.zip");
            using (var archive = ZipFile.Open(unsafeFavSoundZip, ZipArchiveMode.Create))
            {
                WriteZipJson(archive, NovaBackupArchive.ManifestEntryName, new NovaBackupManifest(1, "v0.7.3", DateTimeOffset.UtcNow, [NovaBackupArchive.FavoritesEntryName]));
                WriteZipText(archive, NovaBackupArchive.FavoritesEntryName, await File.ReadAllTextAsync(unsafeFavSoundJsonPath));
            }
            var unsafeFavSoundResult = await fixture.Service.RestoreAsync(unsafeFavSoundZip);
            Assert.False(unsafeFavSoundResult.Succeeded);
            Assert.Contains("favorites.json", unsafeFavSoundResult.Message, StringComparison.Ordinal);

            // 11. 相対パスの録画保存先
            var relativeRecZip = Path.Combine(fixture.Root, "relative-rec.zip");
            using (var archive = ZipFile.Open(relativeRecZip, ZipArchiveMode.Create))
            {
                WriteZipJson(archive, NovaBackupArchive.ManifestEntryName, new NovaBackupManifest(1, "v0.7.3", DateTimeOffset.UtcNow, [NovaBackupArchive.SettingsEntryName]));
                WriteZipJson(archive, NovaBackupArchive.SettingsEntryName, new NovaOptions { RecordingOutputDirectory = @"..\..\Temp" });
            }
            Assert.False((await fixture.Service.RestoreAsync(relativeRecZip)).Succeeded);
        }

        // お気に入り・配信プリセットが一切汚れていないこと
        Assert.Single(fixture.ApplicationState.Favorites.Snapshot);
        Assert.Equal("KeepMe", fixture.ApplicationState.Favorites.Snapshot[0].Name);
        var keptPreset = Assert.Single(fixture.PublishingPresetStore.Load());
        Assert.Equal("KeepPreset", keptPreset.Name);
    }

    [Fact]
    public async Task RestoreWithNoRestartRequiredChangesReturnsEmptyRestartItems()
    {
        await using var fixture = await TestFixture.CreateAsync();
        _ = fixture.ApplicationState.Favorites.AddOrUpdate(
            CreateSampleChannel("SameModeFav", "55555555555555555555555555555555"));

        var zipPath = Path.Combine(fixture.Root, "no-restart.zip");
        var export = await fixture.Service.ExportAsync(zipPath);
        Assert.True(export.Succeeded, export.Message);

        Assert.True(fixture.ApplicationState.Favorites.ReplaceAll([]));

        var restore = await fixture.Service.RestoreAsync(zipPath);
        Assert.True(restore.Succeeded, restore.Message);
        Assert.NotNull(restore.RestartRequiredItems);
        Assert.Empty(restore.RestartRequiredItems);
        Assert.Single(fixture.ApplicationState.Favorites.Snapshot);
    }

    [Fact]
    public async Task RestoreRollsBackPreviousStateWhenMidApplyFails()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await fixture.SettingsStore.SaveAsync(new NovaOptions { NodeName = "OriginalNode" });
        _ = fixture.ApplicationState.Favorites.AddOrUpdate(
            CreateSampleChannel("OriginalFav", "66666666666666666666666666666666"));
        Assert.True(fixture.PublishingPresetStore.SavePreset(new PublishingPreset(
            "OriginalPreset", "OriginalChan", "Talk", "", "", "", 1000)).Saved);

        var zipPath = Path.Combine(fixture.Root, "rollback-source.zip");
        await using (var otherFixture = await TestFixture.CreateAsync())
        {
            await otherFixture.SettingsStore.SaveAsync(new NovaOptions { NodeName = "ShouldRollback" });
            _ = otherFixture.ApplicationState.Favorites.AddOrUpdate(
                CreateSampleChannel("NewFav", "77777777777777777777777777777777"));
            Assert.True(otherFixture.PublishingPresetStore.SavePreset(new PublishingPreset(
                "NewPreset", "NewChan", "Game", "", "", "", 2000)).Saved);
            var exported = await otherFixture.Service.ExportAsync(zipPath);
            Assert.True(exported.Succeeded, exported.Message);
        }

        var failingPublishingStore = new FailingOnFirstSavePublishingStore();
        var failingService = new NovaBackupService(
            fixture.SettingsStore,
            fixture.ApplicationState,
            fixture.WindowStateStore,
            fixture.PublishingSettings,
            failingPublishingStore,
            fixture.RecordingOutputSettings,
            fixture.AutoBackupDirectory,
            publishingPresetStore: fixture.PublishingPresetStore);

        var result = await failingService.RestoreAsync(zipPath);
        Assert.False(result.Succeeded);
        Assert.Contains("ロールバック", result.Message, StringComparison.Ordinal);
        Assert.NotNull(result.DetailPath);
        Assert.True(File.Exists(result.DetailPath));

        // 直前の状態へロールバックされていること
        Assert.Single(fixture.ApplicationState.Favorites.Snapshot);
        Assert.Equal("OriginalFav", fixture.ApplicationState.Favorites.Snapshot[0].Name);
        var rolledBackPreset = Assert.Single(fixture.PublishingPresetStore.Load());
        Assert.Equal("OriginalPreset", rolledBackPreset.Name);
        Assert.NotEqual("ShouldRollback", fixture.SettingsStore.Load().NodeName);
    }

    [Fact]
    public void SettingsStoreLoad_IgnoresLegacyClassicGuiModeProperty()
    {
        var root = Path.Combine(Path.GetTempPath(), $"nova-legacy-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var settingsPath = Path.Combine(root, "settings.json");
            File.WriteAllText(
                settingsPath,
                """
                {
                  "NodeName": "LegacyClassicNode",
                  "ListenPort": 7148,
                  "AutoPortMapping": true,
                  "GuiMode": "Classic"
                }
                """,
                Encoding.UTF8);

            var loaded = new NovaSettingsStore(settingsPath).Load();
            Assert.Equal("LegacyClassicNode", loaded.NodeName);
            Assert.Equal(7148, loaded.ListenPort);
            Assert.True(loaded.AutoPortMapping);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task RestoreAsync_IgnoresLegacyClassicGuiModeInBackupZip()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var legacyZipPath = Path.Combine(fixture.Root, "legacy-classic-backup.zip");
        using (var archive = ZipFile.Open(legacyZipPath, ZipArchiveMode.Create))
        {
            WriteZipJson(archive, NovaBackupArchive.ManifestEntryName, new NovaBackupManifest(
                NovaBackupArchive.CurrentFormatVersion,
                "v0.4.2",
                DateTimeOffset.UtcNow,
                [NovaBackupArchive.SettingsEntryName]));
            WriteZipText(
                archive,
                NovaBackupArchive.SettingsEntryName,
                """
                {
                  "NodeName": "RestoredLegacyNode",
                  "ListenPort": 7159,
                  "GuiMode": "Classic"
                }
                """);
        }

        var inspected = await NovaBackupService.InspectAsync(legacyZipPath);
        Assert.True(inspected.Succeeded, inspected.Message);

        var restored = await fixture.Service.RestoreAsync(legacyZipPath);
        Assert.True(restored.Succeeded, restored.Message);
        Assert.NotNull(restored.RestartRequiredItems);
        Assert.DoesNotContain(restored.RestartRequiredItems, item => item.Contains("外観", StringComparison.Ordinal));

        var loaded = fixture.SettingsStore.Load();
        Assert.Equal("RestoredLegacyNode", loaded.NodeName);
        Assert.Equal(7159, loaded.ListenPort);
    }

    [Fact]
    public async Task ExportAndRestoreThemeModeAppliesThemeAndSupportsLegacyNull()
    {
        var appliedThemes = new List<PeerCast.Nova.Foundation.Configuration.NovaThemeMode>();
        await using var fixture = await TestFixture.CreateAsync(mode => appliedThemes.Add(mode));
        await fixture.SettingsStore.SaveAsync(new NovaOptions { ThemeMode = "Light" });

        var lightZipPath = Path.Combine(fixture.Root, "light-theme-backup.zip");
        var exported = await fixture.Service.ExportAsync(lightZipPath);
        Assert.True(exported.Succeeded, exported.Message);

        await fixture.SettingsStore.SaveAsync(new NovaOptions { ThemeMode = "Dark" });
        var restoredLight = await fixture.Service.RestoreAsync(lightZipPath);
        Assert.True(restoredLight.Succeeded, restoredLight.Message);
        Assert.Equal("Light", fixture.SettingsStore.Load().ThemeMode);
        Assert.Equal([PeerCast.Nova.Foundation.Configuration.NovaThemeMode.Light], appliedThemes);

        var legacyZipPath = Path.Combine(fixture.Root, "legacy-null-theme-backup.zip");
        using (var archive = ZipFile.Open(legacyZipPath, ZipArchiveMode.Create))
        {
            WriteZipJson(archive, NovaBackupArchive.ManifestEntryName, new NovaBackupManifest(
                NovaBackupArchive.CurrentFormatVersion,
                "v0.6.0",
                DateTimeOffset.UtcNow,
                [NovaBackupArchive.SettingsEntryName]));
            WriteZipText(
                archive,
                NovaBackupArchive.SettingsEntryName,
                """
                {
                  "NodeName": "LegacyNode",
                  "ListenPort": 7144
                }
                """);
        }

        var restoredLegacy = await fixture.Service.RestoreAsync(legacyZipPath);
        Assert.True(restoredLegacy.Succeeded, restoredLegacy.Message);
        Assert.Null(fixture.SettingsStore.Load().ThemeMode);
        Assert.Equal(
            [
                PeerCast.Nova.Foundation.Configuration.NovaThemeMode.Light,
                PeerCast.Nova.Foundation.Configuration.NovaThemeMode.Dark,
            ],
            appliedThemes);
    }

    [Fact]
    public async Task InspectAndRestore_RejectUnsafePathsAndWarnOnExecutableOverrides()
    {
        await using var fixture = await TestFixture.CreateAsync();

        var streamKeyEntryZip = Path.Combine(fixture.Root, "stream-key.zip");
        using (var archive = ZipFile.Open(streamKeyEntryZip, ZipArchiveMode.Create))
        {
            WriteZipJson(archive, NovaBackupArchive.ManifestEntryName, new NovaBackupManifest(1, "v0.7.0", DateTimeOffset.UtcNow, []));
            WriteZipText(archive, "publishing-stream-key.txt", "evil");
        }
        Assert.False((await NovaBackupService.InspectAsync(streamKeyEntryZip)).Succeeded);

        var uncPlayerZip = Path.Combine(fixture.Root, "unc-player.zip");
        using (var archive = ZipFile.Open(uncPlayerZip, ZipArchiveMode.Create))
        {
            WriteZipJson(archive, NovaBackupArchive.ManifestEntryName, new NovaBackupManifest(1, "v0.7.0", DateTimeOffset.UtcNow, [NovaBackupArchive.PlaybackEntryName]));
            WriteZipJson(archive, NovaBackupArchive.PlaybackEntryName, new GenesisGuiNextPlaybackPreferences(@"\\attacker.example\share\evil.exe"));
        }
        Assert.False((await NovaBackupService.InspectAsync(uncPlayerZip)).Succeeded);
        Assert.False((await fixture.Service.RestoreAsync(uncPlayerZip)).Succeeded);

        var badExtPlayerZip = Path.Combine(fixture.Root, "bad-ext-player.zip");
        using (var archive = ZipFile.Open(badExtPlayerZip, ZipArchiveMode.Create))
        {
            WriteZipJson(archive, NovaBackupArchive.ManifestEntryName, new NovaBackupManifest(1, "v0.7.0", DateTimeOffset.UtcNow, [NovaBackupArchive.PlaybackEntryName]));
            WriteZipJson(archive, NovaBackupArchive.PlaybackEntryName, new GenesisGuiNextPlaybackPreferences(@"C:\Windows\System32\cmd.bat"));
        }
        Assert.False((await NovaBackupService.InspectAsync(badExtPlayerZip)).Succeeded);

        var uncRecordingZip = Path.Combine(fixture.Root, "unc-rec.zip");
        using (var archive = ZipFile.Open(uncRecordingZip, ZipArchiveMode.Create))
        {
            WriteZipJson(archive, NovaBackupArchive.ManifestEntryName, new NovaBackupManifest(1, "v0.7.0", DateTimeOffset.UtcNow, [NovaBackupArchive.SettingsEntryName]));
            WriteZipJson(archive, NovaBackupArchive.SettingsEntryName, new NovaOptions { RecordingOutputDirectory = @"\\attacker.example\share" });
        }
        Assert.False((await NovaBackupService.InspectAsync(uncRecordingZip)).Succeeded);

        var localPlayer = Path.Combine(fixture.Root, "local-player.exe");
        await File.WriteAllTextAsync(localPlayer, "dummy");
        var localLibMpv = Path.Combine(fixture.Root, "libmpv-2.dll");
        await File.WriteAllTextAsync(localLibMpv, "dummy");

        var warnZip = Path.Combine(fixture.Root, "warn-exec.zip");
        using (var archive = ZipFile.Open(warnZip, ZipArchiveMode.Create))
        {
            WriteZipJson(archive, NovaBackupArchive.ManifestEntryName, new NovaBackupManifest(1, "v0.7.0", DateTimeOffset.UtcNow, [NovaBackupArchive.PlaybackEntryName]));
            WriteZipJson(archive, NovaBackupArchive.PlaybackEntryName, new GenesisGuiNextPlaybackPreferences(
                localPlayer,
                GenesisPlaybackPlayerMode.External,
                localLibMpv,
                ExternalPlayerArguments: "/c evil {url}"));
        }

        var inspected = await NovaBackupService.InspectAsync(warnZip);
        Assert.True(inspected.Succeeded, inspected.Message);
        Assert.NotNull(inspected.Inspection);
        Assert.Contains(inspected.Inspection.Warnings, w => w.Contains("外部プレイヤー実行ファイルが設定されています", StringComparison.Ordinal));
        Assert.Contains(inspected.Inspection.Warnings, w => w.Contains("外部プレイヤー起動引数が設定されています", StringComparison.Ordinal));
        Assert.Contains(inspected.Inspection.Warnings, w => w.Contains("libmpv DLL パスが設定されています", StringComparison.Ordinal));
    }

    private sealed class FailingOnFirstSavePublishingStore : IPublishingPreferencesStore
    {
        private int _saveAttempts;

        public ValueTask<PublishingSettingsSnapshot> LoadAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(PublishingSettingsSnapshot.Default);

        public ValueTask SaveAsync(PublishingSettingsSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _saveAttempts) == 1)
            {
                throw new IOException("Simulated failure during restore.");
            }

            return ValueTask.CompletedTask;
        }
    }

    private static void WriteZipJson<T>(ZipArchive archive, string entryName, T value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        var entry = archive.CreateEntry(entryName);
        using var stream = entry.Open();
        stream.Write(bytes);
    }

    private static void WriteZipText(ZipArchive archive, string entryName, string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var entry = archive.CreateEntry(entryName);
        using var stream = entry.Open();
        stream.Write(bytes);
    }
}
