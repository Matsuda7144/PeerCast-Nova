using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using PeerCast.Nova.Core.Import;
using PeerCast.Nova.Network.Publishing;

namespace PeerCast.Nova.App.Tests;

public sealed class NovaPeCaRecorderImportTests
{
    private sealed class NoopSoundPlayer : IGenesisSystemNotificationSoundPlayer
    {
        public ValueTask PlayAsync(CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;

        public ValueTask PlayAsync(string? customSoundFilePath = null, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ImportTarget_MergesIdempotentlyAndCreatesRestorableBackupZip()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var cp932 = Encoding.GetEncoding(932);
        var root = Path.Combine(Path.GetTempPath(), $"nova-peca-app-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var settingsPath = Path.Combine(root, "settings.json");
            var defaultRecDir = Path.Combine(root, "default-rec");
            var importedRecDir = Path.Combine(root, "imported-rec");
            Directory.CreateDirectory(defaultRecDir);
            Directory.CreateDirectory(importedRecDir);
            var soundPath = Path.Combine(root, "notify.wav");
            await File.WriteAllBytesAsync(soundPath, [0x52, 0x49, 0x46, 0x46]);

            var settingsStore = new NovaSettingsStore(settingsPath);
            var recordingOutput = new GenesisRecordingOutputDirectorySettings(settingsStore, defaultRecDir);
            var appearance = new GenesisAppearanceSettings(settingsStore);
            var windowStateStore = new LibMpvPlaybackWindowStateStore(Path.Combine(root, "embedded-player-window.json"));
            var publishingStore = new JsonPublishingPreferencesStore(Path.Combine(root, "publishing.json"));
            var publishingSettings = new PublishingSettingsController(publishingStore);
            await publishingSettings.LoadAsync();

            var appState = await GenesisGuiNextApplicationState.LoadWithRecordingRuleRepositoryAndAnnounceOwnerAsync(
                new JsonGenesisFavoriteChannelStore(Path.Combine(root, "favorites.json")),
                new JsonGenesisChannelNotificationPreferenceStore(Path.Combine(root, "notifications.json")),
                new JsonGenesisYellowPageConfigurationStore(Path.Combine(root, "yellow-pages.json")),
                new JsonGenesisGuiNextPlaybackPreferencesStore(Path.Combine(root, "playback.json")),
                new NoopSoundPlayer(),
                pathSource: null,
                () => new GenesisRecordingRuleRepository(Path.Combine(root, "recording-rules.json")),
                new JsonGenesisGuiNextConnectionPreferencesStore(Path.Combine(root, "connection.json")),
                announceOwner: new PublishingAnnounceOwner(Guid.NewGuid()),
                new JsonGenesisNgChannelStore(Path.Combine(root, "ng.json")),
                new JsonGenesisChannelFilterStore(Path.Combine(root, "filters.json")));

            try
            {
                var backupsDir = Path.Combine(root, "backups");
                var backupService = new NovaBackupService(
                    settingsStore,
                    appState,
                    windowStateStore,
                    publishingSettings,
                    publishingStore,
                    recordingOutput,
                    appearance,
                    backupsDir);

                var sourceDir = Path.Combine(root, "peca");
                Directory.CreateDirectory(sourceDir);
                // 既存 SP (http://bayonet.ddo.jp/sp/index.txt) と重複する URL と新規 YP を用意
                var pecaIni = string.Join("\r\n",
                [
                    "[YellowPage]",
                    "nCount=2",
                    "[YellowPage0]",
                    "wsName=SP",
                    "wsURL=http://bayonet.ddo.jp/sp/",
                    "bCheck=1",
                    "[YellowPage1]",
                    "wsName=NewYP",
                    "wsURL=http://new-yp.example.com/",
                    "bCheck=1",
                    "[Refresh]",
                    "bAutoRefreshAtStart=1",
                    "nAutoRefreshMinute=3",
                    "[Notify]",
                    "bNotifyNew=0",
                    "bNotifyFavorite=1",
                    "bNotifyNewAlarm=1",
                    $"wsNotifyNewAlarm={soundPath}",
                    "[Download]",
                    $"wsDownloadPath={importedRecDir}",
                    "nDownloadMax=4",
                ]);
                await File.WriteAllBytesAsync(Path.Combine(sourceDir, "PeCaRecorder.ini"), cp932.GetBytes(pecaIni));

                var filterStruct = BuildFilterStructHex(0x00000001u | 0x00000002u | (1u << 4) | (1u << 19) | (1u << 20), false, 0, true, 0x0000FF00);
                var filterIni = string.Join("\r\n",
                [
                    "[Version]",
                    "nFilterVer=39",
                    "[Filter]",
                    "nCount=1",
                    "[Filter0]",
                    "wsName=ゲーム",
                    "wsSearch=RPG|アクション",
                    "wsAlarm=",
                    $"stValues={filterStruct}",
                    "dwAndSearch=FC000000FC",
                    "wsAndSearch=",
                ]);
                await File.WriteAllBytesAsync(Path.Combine(sourceDir, "Filter.ini"), cp932.GetBytes(filterIni));

                var input = PeCaRecorderImportInput.FromDirectory(sourceDir);
                var bundle = new PeCaRecorderImportSource().Load(input);
                var target = backupService.CreatePeCaRecorderImportTarget();
                var model = new PeCaRecorderImportDialogModel();
                model.SetSource(input, bundle, await target.ReadCurrentAsync());

                // 既存 SP は SkipDuplicate、NewYP は Add
                var ypSummary = model.Plan!.GetCategorySummary(ImportCategory.YellowPages);
                Assert.Equal(1, ypSummary.AddCount);
                Assert.Equal(1, ypSummary.SkipDuplicateCount);

                var result = await SettingsImportApplier.ApplyAsync(model.Plan, model.GetSelectedCategorySet(), target);
                Assert.True(result.Succeeded);
                Assert.NotNull(result.BackupPath);
                Assert.True(File.Exists(result.BackupPath));

                var inspected = await NovaBackupService.InspectAsync(result.BackupPath!);
                Assert.True(inspected.Succeeded);

                Assert.Equal(2, appState.YellowPages.Definitions.Count);
                Assert.Single(appState.ChannelFilters.Snapshot);
                var savedOptions = settingsStore.Load();
                Assert.Equal(3, savedOptions.AutoRefreshIntervalMinutes);
                Assert.Equal(4, savedOptions.MaxConcurrentRecordings);
                Assert.Equal(importedRecDir, savedOptions.RecordingOutputDirectory);

                // 2回目はすべて重複スキップになり増殖しないこと
                var plan2 = SettingsImportPlanner.BuildPlan(bundle, await target.ReadCurrentAsync());
                var result2 = await SettingsImportApplier.ApplyAsync(plan2, model.GetSelectedCategorySet(), target);
                Assert.True(result2.Succeeded);
                Assert.Equal(0, result2.AddedCount);
                Assert.Equal(2, appState.YellowPages.Definitions.Count);
                Assert.Single(appState.ChannelFilters.Snapshot);
            }
            finally
            {
                await publishingSettings.DisposeAsync();
                await appState.DisposeAsync();
            }
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static string BuildFilterStructHex(uint flags, bool enableText, uint textColorRef, bool enableBg, uint bgColorRef)
    {
        var payload = new byte[96];
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4, 4), enableText ? 1u : 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(8, 4), textColorRef);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(12, 4), enableBg ? 1u : 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(16, 4), bgColorRef);
        var sum = payload.Aggregate(0, static (acc, b) => (acc + b) & 0xFF);
        var sb = new StringBuilder(194);
        foreach (var b in payload)
        {
            sb.Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }

        sb.Append(((byte)sum).ToString("X2", CultureInfo.InvariantCulture));
        return sb.ToString();
    }
}
