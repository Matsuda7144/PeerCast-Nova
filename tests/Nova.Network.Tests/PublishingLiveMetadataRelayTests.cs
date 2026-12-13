using System.IO.Pipelines;
using System.Net;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Network.Pcp;
using PeerCast.Nova.Network.Publishing;
using PeerCast.Nova.Network.Transport;
using PeerCast.Nova.Protocol.Pcp;

namespace PeerCast.Nova.Network.Tests;

public sealed class PublishingLiveMetadataRelayTests
{
    [Fact]
    public async Task Connected_and_late_downstream_pcp_peers_receive_live_metadata_updates()
    {
        var options = new ObsPublishChannelOptions
        {
            ChannelName = "初期枠タイトル",
            Genre = "雑談",
            Description = "初期の概要",
            Comment = "初期コメント",
            ContactUrl = "https://example.invalid/initial",
            BitrateKbps = 1500,
            Ingest = new() { Port = 0 },
            Http = new() { Port = 0 },
            RelayPort = 0,
        };

        await using var host = new ObsPublishChannelHost(options);
        host.Start();

        using var rtmp = new ObsRtmpTestClient();
        await rtmp.ConnectAsync(host.IngestEndPoint);
        await rtmp.PublishAsync();
        await rtmp.SendAsync(9, 1, 0, ObsFlvPublishingSessionTests.VideoConfiguration);
        await rtmp.SendAsync(8, 1, 0, ObsFlvPublishingSessionTests.AudioConfiguration);
        await rtmp.SendAsync(9, 1, 33, ObsFlvPublishingSessionTests.Idr);
        Assert.True(await host.HeadAvailable.WaitAsync(TimeSpan.FromSeconds(10)));

        // 1. すでに接続済みの第 1 下流ピアが初期メタデータを受信する
        await using var peer1 = await ConnectDownstreamPeerAsync(host.RelayEndPoint, host.ChannelId);
        await UntilAsync(() => peer1.Tracker.Snapshot.Metadata.Name == "初期枠タイトル");
        Assert.Equal("初期コメント", peer1.Tracker.Snapshot.Metadata.Comment);

        // 2. 配信中にチャンネル情報を更新し、次のメディアパケット配信で接続済みピアへ即時届く
        var updated = new ChannelMetadataSnapshot(
            name: "更新後タイトル",
            genre: "ゲーム",
            description: "更新後の詳細",
            contactUrl: "https://example.invalid/updated",
            bitrateKbps: 2500,
            streamType: "FLV",
            comment: "配信中に変更したコメント",
            streamExtension: ".flv");
        Assert.True(host.TryUpdateLiveMetadata(updated));

        await rtmp.SendAsync(9, 1, 66, ObsFlvPublishingSessionTests.Idr);
        await rtmp.SendAsync(8, 1, 67, ObsFlvPublishingSessionTests.Audio);
        Assert.False(peer1.ReadTask.IsCompleted, $"peer1 readTask ended early: {peer1.ReadTask.Status} {peer1.ReadTask.Exception}");
        await UntilAsync(() => peer1.Tracker.Snapshot.Metadata.Name == "更新後タイトル");
        Assert.Equal("ゲーム", peer1.Tracker.Snapshot.Metadata.Genre);
        Assert.Equal("更新後の詳細", peer1.Tracker.Snapshot.Metadata.Description);
        Assert.Equal("配信中に変更したコメント", peer1.Tracker.Snapshot.Metadata.Comment);
        Assert.Equal("https://example.invalid/updated", peer1.Tracker.Snapshot.Metadata.ContactUrl);
        Assert.Equal(2500, peer1.Tracker.Snapshot.Metadata.BitrateKbps);

        // 3. 更新後に新規接続した第 2 下流ピアも最初から更新後のメタデータを受信する
        await using var peer2 = await ConnectDownstreamPeerAsync(host.RelayEndPoint, host.ChannelId);
        await UntilAsync(() => peer2.Tracker.Snapshot.Metadata.Name == "更新後タイトル");
        Assert.Equal("配信中に変更したコメント", peer2.Tracker.Snapshot.Metadata.Comment);
    }

    private static async Task<DownstreamPeerHarness> ConnectDownstreamPeerAsync(
        IPEndPoint relayEndPoint,
        ChannelId channelId)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var connection = await new TcpTransportConnector().ConnectAsync(
            relayEndPoint.Address.ToString(),
            relayEndPoint.Port,
            cts.Token);
        var pipeReader = PipeReader.Create(
            connection.TransportStream,
            new StreamPipeReaderOptions(leaveOpen: true));

        var handshake = await PcpRelayHandshakeClient.NegotiateAsync(
            connection,
            pipeReader,
            relayEndPoint.Address.ToString(),
            relayEndPoint.Port,
            channelId.Value,
            Guid.NewGuid(),
            streamPosition: 0,
            pcpVersion: 1,
            new PcpRelayHandshakeSettings(
                MaxHttpHeaderBytes: 32 * 1024,
                MaxHandshakeAtomBytes: 64 * 1024,
                MaxAtomsBeforeTerminal: 16,
                UserAgent: "PeerCastNova/Test",
                ServantVersion: PcpHeloCodec.LegacyServantVersion),
            cts.Token);

        Assert.Equal(PcpCompatibilityOutcome.Accepted, handshake.Outcome);
        Assert.Equal(200, handshake.HttpStatusCode);

        var tracker = new ChannelStatusTracker(channelId, new ChannelSessionId(Guid.NewGuid()));
        tracker.TransitionTo(ChannelSessionState.Connecting);
        tracker.TransitionTo(ChannelSessionState.Negotiating);
        tracker.TransitionTo(ChannelSessionState.Receiving);

        var reader = new PcpChannelStreamReader(
            pipeReader,
            new PcpChannelStateAdapter(tracker),
            new NoOpPacketConsumer());
        var lifetime = new CancellationTokenSource();
        var readTask = reader.ReadToEndAsync(lifetime.Token);
        return new DownstreamPeerHarness(connection, pipeReader, tracker, lifetime, readTask);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Condition was not satisfied within timeout.");
            }

            await Task.Delay(15);
        }
    }

    private sealed class NoOpPacketConsumer : IPcpChannelPacketConsumer
    {
        public ValueTask ConsumeAsync(PcpChannelPacket packet, CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;
    }

    private sealed class DownstreamPeerHarness(
        TcpTransportConnection connection,
        PipeReader pipeReader,
        ChannelStatusTracker tracker,
        CancellationTokenSource lifetime,
        Task readTask) : IAsyncDisposable
    {
        public ChannelStatusTracker Tracker { get; } = tracker;
        public Task ReadTask { get; } = readTask;

        public async ValueTask DisposeAsync()
        {
            await lifetime.CancelAsync();
            await connection.DisposeAsync();
            await pipeReader.CompleteAsync();
            try
            {
                await ReadTask;
            }
            catch
            {
            }

            lifetime.Dispose();
        }
    }
}
