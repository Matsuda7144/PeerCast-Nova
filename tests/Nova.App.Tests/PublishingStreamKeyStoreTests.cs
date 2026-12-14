using PeerCast.Nova.Network.Publishing;
using PeerCast.Nova.Network.Rtmp;

namespace PeerCast.Nova.App.Tests;

public sealed class PublishingStreamKeyStoreTests
{
    [Fact]
    public void LoadOrCreateKey_PersistsRestoresAndRegeneratesInvalidOrDefaultKeys()
    {
        var root = Directory.CreateTempSubdirectory("nova-stream-key-store-");
        try
        {
            var filePath = Path.Combine(root.FullName, "publishing-stream-key.txt");

            var firstKey = SystemGenesisGuiNextApplicationState.PublishingStreamKeyStore.LoadOrCreateKey(filePath);
            Assert.True(SystemGenesisGuiNextApplicationState.PublishingStreamKeyStore.IsValidPersistedKey(firstKey));
            Assert.NotEqual(ObsRtmpIngestOptions.DefaultStreamName, firstKey);
            Assert.True(File.Exists(filePath));
            Assert.Equal(firstKey, File.ReadAllText(filePath).Trim());

            var secondKey = SystemGenesisGuiNextApplicationState.PublishingStreamKeyStore.LoadOrCreateKey(filePath);
            Assert.Equal(firstKey, secondKey);

            File.WriteAllText(filePath, ObsRtmpIngestOptions.DefaultStreamName);
            var replacedDefault = SystemGenesisGuiNextApplicationState.PublishingStreamKeyStore.LoadOrCreateKey(filePath);
            Assert.NotEqual(ObsRtmpIngestOptions.DefaultStreamName, replacedDefault);
            Assert.True(SystemGenesisGuiNextApplicationState.PublishingStreamKeyStore.IsValidPersistedKey(replacedDefault));

            File.WriteAllText(filePath, "invalid/key with spaces");
            var recoveredKey = SystemGenesisGuiNextApplicationState.PublishingStreamKeyStore.LoadOrCreateKey(filePath);
            Assert.True(SystemGenesisGuiNextApplicationState.PublishingStreamKeyStore.IsValidPersistedKey(recoveredKey));
            Assert.Equal(recoveredKey, File.ReadAllText(filePath).Trim());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task SystemFactory_AppliesApplicationStreamKeyUnlessExplicitlyOverridden()
    {
        const string generatedKey = "0123456789abcdef0123456789abcdef";
        await using var state = await GenesisGuiNextApplicationState.LoadWithRecordingRuleRepositoryAndAnnounceOwnerAsync(
            new EmptyFavoriteStore(),
            new EmptyNotificationStore(),
            DefaultGenesisYellowPageConfigurationStore.Instance,
            DefaultGenesisGuiNextPlaybackPreferencesStore.Instance,
            new SilentSoundPlayer(),
            pathSource: null,
            () => new GenesisRecordingRuleRepository(path: null),
            DefaultGenesisGuiNextConnectionPreferencesStore.Instance,
            announceOwner: new PublishingAnnounceOwner(Guid.NewGuid()),
            ngStore: null,
            filterStore: null,
            watchHistoryStore: null,
            publishingStreamKey: generatedKey);

        var factory = new SystemNovaObsPublishingRuntimeFactory(state);

        await using var defaultRuntime = factory.Create(new ObsPublishChannelOptions());
        Assert.Equal(generatedKey, defaultRuntime.Snapshot.PublishName);

        await using var explicitRuntime = factory.Create(new ObsPublishChannelOptions
        {
            Ingest = new ObsRtmpIngestOptions { StreamName = "custom-explicit-key" },
        });
        Assert.Equal("custom-explicit-key", explicitRuntime.Snapshot.PublishName);
    }

    private sealed class EmptyFavoriteStore : IGenesisFavoriteChannelStore
    {
        public ValueTask<IReadOnlyList<GenesisFavoriteChannel>> LoadAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyList<GenesisFavoriteChannel>>([]);

        public ValueTask SaveAsync(IReadOnlyList<GenesisFavoriteChannel> favorites, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }

    private sealed class EmptyNotificationStore : IGenesisChannelNotificationPreferenceStore
    {
        public ValueTask<GenesisChannelNotificationPreferences> LoadAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(GenesisChannelNotificationPreferences.Default);

        public ValueTask SaveAsync(GenesisChannelNotificationPreferences preferences, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }

    private sealed class SilentSoundPlayer : IGenesisSystemNotificationSoundPlayer
    {
        public ValueTask PlayAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }
}
