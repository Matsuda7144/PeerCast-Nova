using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Network.Pcp;
using PeerCast.Nova.Network.Publishing;
using PeerCast.Nova.Windows;

namespace PeerCast.Nova.App.Tests;

public sealed class NovaObsPublishingLiveMetadataTests
{
    [Fact]
    public async Task SavingPreferencesLiveUpdatesRunningPublishingRuntimeMetadata()
    {
        var store = new InMemoryPublishingPreferencesStore();
        var controller = new PublishingSettingsController(store);
        await controller.LoadAsync();

        var initialRuntime = new LiveMetadataFakeRuntime();
        var activeRuntime = new LiveMetadataFakeRuntime();
        await using var composition = NovaGuiNextPublishingComposition.Create(
            new SequenceRuntimeFactory(initialRuntime, activeRuntime),
            settings: controller);

        // 未開始中は保存してもライブ更新は行われない
        var beforeStartSave = await controller.SaveAsync(new PublishingSettingsInput(
            "初期チャンネル",
            "Game",
            "初期詳細",
            "開始前コメント",
            "https://example.invalid/before",
            "1500"));
        Assert.True(beforeStartSave.Saved);
        Assert.False(beforeStartSave.LiveApplied);
        Assert.Contains("次の配信開始から適用されます", beforeStartSave.Message);
        Assert.Empty(initialRuntime.UpdatedMetadata);
        Assert.Empty(activeRuntime.UpdatedMetadata);

        // 配信開始後は設定保存と同時に実行中ランタイムのメタデータがライブ更新される
        await composition.RequestStartAsync();
        await Until(() => activeRuntime.Started);

        var liveSave = await controller.SaveAsync(new PublishingSettingsInput(
            "更新後チャンネル",
            "Music",
            "ライブ更新した詳細",
            "放送中に変更したコメント",
            "https://example.invalid/after",
            "2000"));
        Assert.True(liveSave.Saved);
        Assert.True(liveSave.LiveApplied);
        Assert.Contains("配信中のチャンネル情報へ即時反映しました", liveSave.Message);

        await Until(() => activeRuntime.UpdatedMetadata.Count == 1);
        var updated = Assert.Single(activeRuntime.UpdatedMetadata);
        Assert.Equal("更新後チャンネル", updated.Name);
        Assert.Equal("Music", updated.Genre);
        Assert.Equal("ライブ更新した詳細", updated.Description);
        Assert.Equal("放送中に変更したコメント", updated.Comment);
        Assert.Equal("https://example.invalid/after", updated.ContactUrl);

        // 配信中に詳細設定（LAN等）も変更して保存した場合、基本設定即時反映＋詳細設定次回適用の案内となる
        var mixedSave = await controller.SaveAsync(new PublishingSettingsInput(
            "更新後チャンネル2",
            "Music",
            "ライブ更新した詳細2",
            "コメント2",
            "https://example.invalid/after2",
            "2200")
        {
            LanEnabled = true,
            LanInterfaceId = "saved-nic",
            LanAddress = "192.168.1.20",
            LanPort = "7144",
        });
        Assert.True(mixedSave.Saved);
        Assert.True(mixedSave.LiveApplied);
        Assert.Contains("基本設定は配信中へ即時反映し", mixedSave.Message);
        Assert.Contains("次回の配信開始から適用されます", mixedSave.Message);

        await composition.RequestInterruptAsync();
    }

    [Fact]
    public async Task BasicEditor_and_page_summary_show_live_update_guidance_when_publishing()
    {
        var store = new InMemoryPublishingPreferencesStore();
        await using var settings = new PublishingSettingsController(store);
        await settings.LoadAsync();

        var isLive = true;
        using var editor = new GenesisPublishingBasicEditor(settings, () => isLive);
        Assert.True(editor.Begin());
        Assert.Contains("保存して反映", editor.Result.Message);

        Assert.True(editor.ApplyPreset(new PublishingPreset(
            "テスト",
            "枠名",
            "ゲーム",
            "詳細",
            "コメント",
            "",
            2000,
            false,
            "",
            "")));
        Assert.Contains("保存して反映", editor.Result.Message);

        var liveStatus = new NovaObsPublishingReadOnlySnapshot(
            NovaObsPublishingAvailability.Observed,
            Guid.NewGuid(),
            Guid.NewGuid(),
            "配信中",
            "",
            NovaObsPublishingTone.Active,
            null,
            null,
            null)
        {
            LifecycleState = NovaObsPublishingLifecycleState.Running,
        };
        var summary = GenesisGuiNextPublishingPageSummary.Create(settings.Saved, settings.Saved, false, liveStatus, "", "");
        Assert.Contains("基本設定は保存すると配信中へ即時反映されます", summary.Options);
    }

    [Fact]
    public async Task HostUpdatesTrackerMetadataAndCurrentMetadataDynamically()
    {
        var options = new ObsPublishChannelOptions
        {
            ChannelName = "初期枠",
            Comment = "最初のコメント",
            Description = "最初の詳細",
            Ingest = new() { Port = 0 },
            Http = new() { Port = 0 },
            RelayPort = 0,
        };
        await using var host = new ObsPublishChannelHost(options);
        Assert.Equal("最初のコメント", host.CurrentMetadata.Comment);

        var next = new ChannelMetadataSnapshot(
            name: "枠変更なし",
            genre: "雑談",
            description: "更新後の詳細",
            contactUrl: "https://example.invalid/thread",
            bitrateKbps: 1800,
            streamType: "FLV",
            comment: "最新の配信コメント",
            streamExtension: ".flv");

        // Start 前は更新不可
        Assert.False(host.TryUpdateLiveMetadata(next));

        host.Start();
        await Until(() => host.Snapshot.State == ChannelSessionState.Negotiating);

        Assert.True(host.TryUpdateLiveMetadata(next));
        Assert.Equal("最新の配信コメント", host.CurrentMetadata.Comment);
        Assert.Equal("最新の配信コメント", host.Snapshot.Metadata.Comment);
        Assert.Equal("更新後の詳細", host.Snapshot.Metadata.Description);
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Condition was not satisfied within timeout.");
            }

            await Task.Delay(15);
        }
    }

    private sealed class InMemoryPublishingPreferencesStore : IPublishingPreferencesStore
    {
        private PublishingSettingsSnapshot _snapshot = PublishingSettingsSnapshot.Default;

        public ValueTask<PublishingSettingsSnapshot> LoadAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(_snapshot);

        public ValueTask SaveAsync(PublishingSettingsSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            _snapshot = snapshot;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SequenceRuntimeFactory(params LiveMetadataFakeRuntime[] runtimes)
        : INovaObsPublishingRuntimeFactory
    {
        private int _index;

        public INovaObsPublishingRuntime Create()
        {
            var current = Interlocked.Increment(ref _index) - 1;
            return current < runtimes.Length ? runtimes[current] : new LiveMetadataFakeRuntime();
        }

        public INovaObsPublishingRuntime Create(PublishingSettingsSnapshot settings) => Create();
    }

    private sealed class LiveMetadataFakeRuntime : INovaObsPublishingLifecycleRuntime
    {
        private readonly TaskCompletionSource<ObsPublishChannelResult> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Guid _channelId = Guid.NewGuid();
        private readonly Guid _sessionId = Guid.NewGuid();
        private bool _started;

        public bool Started => Volatile.Read(ref _started);
        public List<ChannelMetadataSnapshot> UpdatedMetadata { get; } = [];

        public ObsPublishStatusSnapshot Snapshot => new(
            new ChannelId(_channelId),
            new ChannelSessionId(_sessionId),
            1,
            Started ? ChannelSessionState.Connecting : ChannelSessionState.Created,
            Started,
            false,
            false,
            "rtmp://127.0.0.1:1935/live",
            "stream",
            null,
            null,
            null,
            null);

        public Task<ObsPublishChannelResult> Completion => _completion.Task;

        public void Start(CancellationToken cancellationToken)
        {
            Volatile.Write(ref _started, true);
            _ = cancellationToken.Register(() =>
                _completion.TrySetResult(new ObsPublishChannelResult(
                    ObsPublishChannelEndReason.HostCancelled,
                    0,
                    0,
                    0,
                    0,
                    PcpRelayDrainOutcome.NotRequired,
                    false,
                    true,
                    null,
                    null)));
        }

        public bool TryUpdateLiveMetadata(ChannelMetadataSnapshot metadata)
        {
            UpdatedMetadata.Add(metadata);
            return true;
        }

        public ValueTask DisposeAsync()
        {
            _completion.TrySetResult(new ObsPublishChannelResult(
                ObsPublishChannelEndReason.HostCancelled,
                0,
                0,
                0,
                0,
                PcpRelayDrainOutcome.NotRequired,
                false,
                true,
                null,
                null));
            return ValueTask.CompletedTask;
        }
    }
}
