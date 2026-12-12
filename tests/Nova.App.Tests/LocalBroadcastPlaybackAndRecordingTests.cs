using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using PeerCast.Nova.Network.Pcp;
using PeerCast.Nova.Network.Policies;
using PeerCast.Nova.Network.Publishing;
using PeerCast.Nova.Network.Rtmp;

namespace PeerCast.Nova.App.Tests;

public sealed class LocalBroadcastPlaybackAndRecordingTests
{
    private static readonly byte[] Av1Seq = [0x90, .. "av01"u8, 0x81, 0x00, 0x0C, 0x00];
    private static readonly byte[] Av1Idr = [0x93, .. "av01"u8, 0x12, 0x00, 0x01];
    private static readonly byte[] Av1Inter = [0xA3, .. "av01"u8, 0x22, 0x00, 0x02];
    private static readonly byte[] AacSeq = [0xAF, 0x00, 0x12, 0x10];
    private static readonly byte[] AacRaw = [0xAF, 0x01, 0x21, 0x10];

    [Fact]
    public async Task AttachPlaybackAsync_PlaysLocalBroadcastDirectlyWithoutRetiringBroadcastOwner()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var fixture = await PublicChannelTestFixture.CreateAsync();
        GenesisDownstreamRelayOwnerRegistry.Owner? broadcastRegistration = null;

        await using var host = new ObsPublishChannelHost(
            new ObsPublishChannelOptions
            {
                Ingest = new ObsRtmpIngestOptions { Port = 0 },
                Http = new PcpHttpFlvPlaybackOptions { Port = 0 },
            },
            registerRelay: (id, session, fanout) =>
                broadcastRegistration = fixture.State.DownstreamRelays.Register(
                    id,
                    session,
                    RelayChannelKind.Broadcast,
                    fanout),
            useLoopbackAdmission: true);

        using var publisher = new LocalRtmpPublisher();
        using var tempDir = new TempDirectory("local-broadcast-playback");
        await using var composition = new PcpRecordingRuntimeComposition(tempDir.Path);
        await using var runtime = new GenesisSharedPcpPlaybackRuntime(composition, fixture.Channels);

        var streamUrlReady = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var playbackHost = new PcpHttpFlvPlaybackHost(
            new PcpHttpFlvPlaybackOptions { Port = 0 },
            streamUrlReady: url => streamUrlReady.TrySetResult(url));
        playbackHost.Start();

        host.Start(timeout.Token);
        await publisher.ConnectAndPublishAsync(host.IngestEndPoint, timeout.Token);

        await publisher.SendAudioAsync(0, AacSeq, timeout.Token);
        await publisher.SendVideoAsync(0, Av1Seq, timeout.Token);
        await publisher.SendVideoAsync(33, Av1Idr, timeout.Token);
        await publisher.SendAudioAsync(33, AacRaw, timeout.Token);

        Assert.True(await host.HeadAvailable.WaitAsync(timeout.Token));
        Assert.NotNull(broadcastRegistration);
        Assert.True(broadcastRegistration!.IsCurrent);
        Assert.True(broadcastRegistration.CanReserve);

        var source = new DailyPcpPlaybackSource("198.51.100.10", 17146, host.ChannelId);
        var attachment = await runtime.AttachPlaybackAsync(
            source,
            (ch, sid) => playbackHost.Create(ch, sid),
            timeout.Token);

        var streamUrl = await streamUrlReady.Task.WaitAsync(timeout.Token);
        using var http = new HttpClient();
        using var response = await http.GetAsync(streamUrl, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();

        await using (var responseStream = await response.Content.ReadAsStreamAsync(timeout.Token))
        {
            var header = new byte[13];
            await responseStream.ReadExactlyAsync(header, timeout.Token);
            Assert.Equal("FLV"u8.ToArray(), header[..3]);
        }

        // 自局再生中でも Broadcast オーナーが保護され、配信が継続していること。
        Assert.True(broadcastRegistration.IsCurrent);
        Assert.True(broadcastRegistration.CanReserve);
        Assert.False(host.Completion.IsCompleted);

        await attachment.Registration.DisposeAsync();
        await attachment.Consumer.DisposeAsync();

        // 再生終了後も Broadcast オーナーが維持されていること。
        Assert.True(broadcastRegistration.IsCurrent);
        Assert.True(broadcastRegistration.CanReserve);
        Assert.False(host.Completion.IsCompleted);

        publisher.EndInput();
        var hostResult = await host.Completion.WaitAsync(timeout.Token);
        var ownerResult = await attachment.OwnerCompletion.WaitAsync(timeout.Token);
        Assert.Equal(ObsPublishChannelEndReason.Disconnected, hostResult.EndReason);
        Assert.Equal(PcpRelayCoordinatorEndReason.Stopped, ownerResult.EndReason);
    }

    [Fact]
    public async Task ManualRecordingController_RecordsLocalBroadcastDirectlyWithoutRetiringBroadcastOwner()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var fixture = await PublicChannelTestFixture.CreateAsync();
        GenesisDownstreamRelayOwnerRegistry.Owner? broadcastRegistration = null;

        await using var host = new ObsPublishChannelHost(
            new ObsPublishChannelOptions
            {
                ChannelName = "testb",
                Ingest = new ObsRtmpIngestOptions { Port = 0 },
                Http = new PcpHttpFlvPlaybackOptions { Port = 0 },
            },
            registerRelay: (id, session, fanout) =>
                broadcastRegistration = fixture.State.DownstreamRelays.Register(
                    id,
                    session,
                    RelayChannelKind.Broadcast,
                    fanout),
            useLoopbackAdmission: true);

        using var publisher = new LocalRtmpPublisher();
        using var tempDir = new TempDirectory("local-broadcast-recording");
        await using var composition = new PcpRecordingRuntimeComposition(tempDir.Path);
        await using var runtime = new GenesisSharedPcpPlaybackRuntime(composition, fixture.Channels);
        await using var manualController = new GenesisManualRecordingSessionController(
            runtime,
            composition.Recording);

        host.Start(timeout.Token);
        await publisher.ConnectAndPublishAsync(host.IngestEndPoint, timeout.Token);

        await publisher.SendAudioAsync(0, AacSeq, timeout.Token);
        await publisher.SendVideoAsync(0, Av1Seq, timeout.Token);
        await publisher.SendVideoAsync(33, Av1Idr, timeout.Token);
        await publisher.SendAudioAsync(33, AacRaw, timeout.Token);

        Assert.True(await host.HeadAvailable.WaitAsync(timeout.Token));
        Assert.NotNull(broadcastRegistration);

        var channelItem = new GenesisChannelItem(
            "testb",
            $"pcp://198.51.100.10:17146/channel/{host.ChannelId.Value:N}",
            Type: "FLV",
            ChannelId: host.ChannelId.Value.ToString("N"));

        var startOutcome = await manualController.StartAsync(channelItem, timeout.Token);
        Assert.Equal(GenesisManualRecordingCommandKind.Started, startOutcome.Kind);

        // 録画中のメディアフレームを流してから停止する。
        await publisher.SendVideoAsync(66, Av1Inter, timeout.Token);
        await publisher.SendAudioAsync(66, AacRaw, timeout.Token);
        await publisher.SendVideoAsync(100, Av1Idr, timeout.Token);
        await Task.Delay(50, timeout.Token);

        Assert.True(broadcastRegistration!.IsCurrent);
        Assert.True(broadcastRegistration.CanReserve);
        Assert.False(host.Completion.IsCompleted);

        var stopOutcome = await manualController.StopAsync(channelItem, timeout.Token);
        Assert.Equal(GenesisManualRecordingCommandKind.Stopped, stopOutcome.Kind);

        // 録画ファイルが 0 バイトではなく有効な FLV として保存されていること。
        var flvFiles = Directory.GetFiles(tempDir.Path, "*.flv", SearchOption.AllDirectories);
        var recordedFile = Assert.Single(flvFiles);
        var bytes = await File.ReadAllBytesAsync(recordedFile, timeout.Token);
        Assert.True(bytes.Length > 13, $"Expected non-empty FLV recording, got {bytes.Length} bytes.");
        Assert.Equal("FLV"u8.ToArray(), bytes[..3]);

        // 録画停止後も Broadcast オーナーが維持されていること。
        Assert.True(broadcastRegistration.IsCurrent);
        Assert.True(broadcastRegistration.CanReserve);
        Assert.False(host.Completion.IsCompleted);

        publisher.EndInput();
        var hostResult = await host.Completion.WaitAsync(timeout.Token);
        Assert.Equal(ObsPublishChannelEndReason.Disconnected, hostResult.EndReason);
    }

    private sealed class LocalRtmpPublisher : IDisposable
    {
        private readonly TcpClient _client = new(AddressFamily.InterNetwork);
        private NetworkStream _stream = null!;
        private RtmpChunkReader _responses = null!;

        public async Task ConnectAndPublishAsync(IPEndPoint endpoint, CancellationToken cancellationToken)
        {
            await _client.ConnectAsync(endpoint, cancellationToken);
            _stream = _client.GetStream();

            var hello = new byte[1537];
            hello[0] = 3;
            for (var i = 9; i < hello.Length; i++)
            {
                hello[i] = (byte)i;
            }

            await _stream.WriteAsync(hello, cancellationToken);
            var server = new byte[3073];
            await _stream.ReadExactlyAsync(server.AsMemory(0, 1537), cancellationToken);
            var echo = server.AsSpan(1, 1536).ToArray();
            echo[4] = 0x12;
            await _stream.WriteAsync(echo, cancellationToken);
            await _stream.ReadExactlyAsync(server.AsMemory(1537), cancellationToken);
            _responses = new RtmpChunkReader(_stream, new ObsRtmpIngestOptions(), (_, _) => ValueTask.CompletedTask);

            await SendCommandAsync(0, "connect", 1.0, new Dictionary<string, object?>
            {
                ["app"] = "live",
                ["flashVer"] = "OBS/31.0 (Enhanced RTMP v2)",
                ["objectEncoding"] = 0.0,
                ["fourCcList"] = new object?[] { "av01" },
            }, cancellationToken);
            _ = await _responses.ReadAsync(cancellationToken); // Window Ack Size
            _ = await _responses.ReadAsync(cancellationToken); // Set Peer Bandwidth
            _ = await _responses.ReadAsync(cancellationToken); // _result

            await SendCommandAsync(0, "releaseStream", 2.0, null, "nova", cancellationToken);
            _ = await _responses.ReadAsync(cancellationToken);
            await SendCommandAsync(0, "FCPublish", 3.0, null, "nova", cancellationToken);
            _ = await _responses.ReadAsync(cancellationToken);
            await SendCommandAsync(0, "createStream", 4.0, null, cancellationToken);
            _ = await _responses.ReadAsync(cancellationToken);
            await SendCommandAsync(1, "publish", 0.0, null, "nova", "live", cancellationToken);
            _ = await _responses.ReadAsync(cancellationToken); // Stream Begin
            _ = await _responses.ReadAsync(cancellationToken); // onStatus
        }

        public Task SendAudioAsync(uint timestamp, byte[] payload, CancellationToken cancellationToken) =>
            SendMessageAsync(8, 1, timestamp, payload, id: 4, cancellationToken);

        public Task SendVideoAsync(uint timestamp, byte[] payload, CancellationToken cancellationToken) =>
            SendMessageAsync(9, 1, timestamp, payload, id: 6, cancellationToken);

        public void EndInput() => _client.Client.Shutdown(SocketShutdown.Send);

        public void Dispose() => _client.Dispose();

        private Task SendCommandAsync(uint streamId, params object?[] argsAndToken)
        {
            var cancellationToken = (CancellationToken)argsAndToken[^1]!;
            var values = argsAndToken[..^1];
            return SendMessageAsync(20, streamId, 0, RtmpAmf0.Encode(values), id: 3, cancellationToken);
        }

        private async Task SendMessageAsync(
            byte type,
            uint streamId,
            uint timestamp,
            byte[] payload,
            int id,
            CancellationToken cancellationToken)
        {
            const int chunkBytes = 128;
            using var output = new MemoryStream();
            output.WriteByte((byte)id);
            Write24(output, Math.Min(timestamp, 0xFFFFFF));
            Write24(output, (uint)payload.Length);
            output.WriteByte(type);
            var streamIdBytes = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(streamIdBytes, streamId);
            output.Write(streamIdBytes);

            for (var offset = 0; offset < payload.Length;)
            {
                if (offset > 0)
                {
                    output.WriteByte((byte)(0xC0 | id));
                }

                if (timestamp >= 0xFFFFFF)
                {
                    var ext = new byte[4];
                    BinaryPrimitives.WriteUInt32BigEndian(ext, timestamp);
                    output.Write(ext);
                }

                var length = Math.Min(chunkBytes, payload.Length - offset);
                output.Write(payload, offset, length);
                offset += length;
            }

            await _stream.WriteAsync(output.ToArray(), cancellationToken);
        }

        private static void Write24(Stream output, uint value)
        {
            output.WriteByte((byte)(value >> 16));
            output.WriteByte((byte)(value >> 8));
            output.WriteByte((byte)value);
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory(string prefix)
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"{prefix}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, recursive: true);
                }
            }
            catch
            {
                // テスト終了時のクリーンアップ失敗は無視する。
            }
        }
    }
}
