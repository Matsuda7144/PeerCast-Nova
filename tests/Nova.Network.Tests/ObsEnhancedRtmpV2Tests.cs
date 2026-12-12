using System.Net.Sockets;
using System.Text;
using PeerCast.Nova.Core.Media;
using PeerCast.Nova.Network.Pcp;
using PeerCast.Nova.Network.Rtmp;

namespace PeerCast.Nova.Network.Tests;

public sealed class ObsEnhancedRtmpV2Tests
{
    private static readonly byte[] HevcSeq = [0x90, .. "hvc1"u8, 0x01, 0x01, 0x60, 0x00];
    private static readonly byte[] HevcIdr = [0x93, .. "hvc1"u8, 0x26, 0x01, 0xAF];
    private static readonly byte[] HevcInter = [0xA3, .. "hvc1"u8, 0x02, 0x01, 0xBB];
    private static readonly byte[] Av1Seq = [0x90, .. "av01"u8, 0x81, 0x00, 0x0C, 0x00];
    private static readonly byte[] Av1Idr = [0x93, .. "av01"u8, 0x12, 0x00, 0x01];
    private static readonly byte[] Av1HdrMeta = [0x84, .. "av01"u8, 0x02, 0x00, 0x09, .. "colorInfo"u8, 0x05];
    private static readonly byte[] Vp9Seq = [0x90, .. "vp09"u8, 0x01, 0x00];
    private static readonly byte[] Vp9Idr = [0x93, .. "vp09"u8, 0x82, 0x49, 0x83, 0x42];
    private static readonly byte[] OpusSeq = [0x90, .. "Opus"u8, 0x4F, 0x70, 0x75, 0x73, 0x48, 0x65, 0x61, 0x64];
    private static readonly byte[] OpusFrame = [0x91, .. "Opus"u8, 0xFC, 0x11, 0x22];
    private static readonly byte[] ExAacSeq = [0x90, .. "mp4a"u8, 0x12, 0x10];
    private static readonly byte[] ExAacFrame = [0x91, .. "mp4a"u8, 0x21, 0x11];
    private static readonly byte[] FlacSeq = [0x90, .. "fLaC"u8, 0x66, 0x4C, 0x61, 0x43];
    private static readonly byte[] FlacMultichannel = [0x94, .. "fLaC"u8, 0x01, 0x02];
    private static readonly byte[] FlacFrame = [0x91, .. "fLaC"u8, 0xFF, 0xF8];

    [Fact]
    public async Task Connect_negotiation_returns_PeerCastStation_compatible_FourCc_and_ExtendedCapabilities()
    {
        var consumer = new ObsRtmpTestConsumer();
        await using var host = CreateHost(consumer);
        host.Start();

        using var client = new ObsRtmpTestClient();
        await client.ConnectAsync(host.LocalEndPoint);

        var connectCommand = RtmpAmf0.Encode(
            "connect",
            1.0,
            new Dictionary<string, object?>
            {
                ["app"] = "live",
                ["flashVer"] = "OBS/31.0 (Enhanced RTMP v2)",
                ["objectEncoding"] = 0.0,
                ["capsEx"] = (double)(int)(
                    EnhancedRtmpCapsExMask.Reconnect |
                    EnhancedRtmpCapsExMask.Multitrack |
                    EnhancedRtmpCapsExMask.ModEx |
                    EnhancedRtmpCapsExMask.TimestampNanoOffset),
                ["fourCcList"] = new object?[] { "hvc1", "av01", "Opus", "mp4a" },
                ["videoFourCcInfoMap"] = new Dictionary<string, object?>
                {
                    ["hvc1"] = (double)(int)(EnhancedRtmpFourCcInfoMask.CanEncode | EnhancedRtmpFourCcInfoMask.CanDecode),
                    ["av01"] = (double)(int)EnhancedRtmpFourCcInfoMask.CanEncode,
                },
                ["audioFourCcInfoMap"] = new Dictionary<string, object?>
                {
                    ["Opus"] = (double)(int)EnhancedRtmpFourCcInfoMask.CanEncode,
                    ["mp4a"] = (double)(int)EnhancedRtmpFourCcInfoMask.CanEncode,
                },
            });

        await client.SendAsync(20, 0, 0, connectCommand, id: 3);
        Assert.Equal(5, (await client.ReadAsync()).Type);
        Assert.Equal(6, (await client.ReadAsync()).Type);
        var result = await client.ReadAsync();
        Assert.Equal(20, result.Type);

        var values = RtmpAmf0.Decode(result.Payload);
        Assert.Equal("_result", values[0]);
        Assert.Equal(1.0, values[1]);
        var props = Assert.IsType<Dictionary<string, object?>>(values[3]);
        Assert.Equal("NetConnection.Connect.Success", props["code"]);

        var fourCcList = Assert.IsType<object?[]>(props["fourCcList"]);
        Assert.Contains("hvc1", fourCcList);
        Assert.Contains("av01", fourCcList);
        Assert.Contains("Opus", fourCcList);
        Assert.Contains("mp4a", fourCcList);

        var videoMap = Assert.IsType<Dictionary<string, object?>>(props["videoFourCcInfoMap"]);
        Assert.Equal((double)(int)EnhancedRtmpFourCcInfoMask.CanForward, videoMap["hvc1"]);
        Assert.Equal((double)(int)EnhancedRtmpFourCcInfoMask.CanForward, videoMap["vvc1"]);

        var audioMap = Assert.IsType<Dictionary<string, object?>>(props["audioFourCcInfoMap"]);
        Assert.Equal((double)(int)EnhancedRtmpFourCcInfoMask.CanForward, audioMap["Opus"]);
        Assert.Equal((double)(int)EnhancedRtmpFourCcInfoMask.CanForward, audioMap[".mp3"]);

        // Reconnect ビットは返さず、Multitrack | ModEx | TimestampNanoOffset のみ返す
        var negotiatedCaps = (EnhancedRtmpCapsExMask)(uint)Assert.IsType<double>(props["capsEx"]);
        Assert.False(negotiatedCaps.HasFlag(EnhancedRtmpCapsExMask.Reconnect));
        Assert.True(negotiatedCaps.HasFlag(EnhancedRtmpCapsExMask.Multitrack));
        Assert.True(negotiatedCaps.HasFlag(EnhancedRtmpCapsExMask.ModEx));
        Assert.True(negotiatedCaps.HasFlag(EnhancedRtmpCapsExMask.TimestampNanoOffset));
    }

    [Fact]
    public async Task Hevc_and_Opus_stream_publishes_and_replays_bootstrap_for_late_HTTP_FLV_viewer()
    {
        await using var http = new PcpHttpFlvPlaybackHost();
        http.Start();
        await using var source = http.Create(ObsFlvPublishingSessionTests.Channel, ObsFlvPublishingSessionTests.Session);
        var consumer = new ObsRtmpTestConsumer { BeforeAccept = source.ConsumeAsync };
        await using var host = CreateHost(consumer);
        host.Start();

        using var client = new ObsRtmpTestClient();
        await client.ConnectAsync(host.LocalEndPoint);
        await client.PublishAsync();
        await client.SendAsync(9, 1, 0, HevcSeq);
        await client.SendAsync(8, 1, 0, OpusSeq);
        await consumer.WaitForCountAsync(1);

        // 途中参加 HTTP-FLV クライアント
        using var viewer = new TcpClient(AddressFamily.InterNetwork);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await viewer.ConnectAsync(http.LocalEndPoint, deadline.Token);
        var stream = viewer.GetStream();
        await stream.WriteAsync(
            Encoding.ASCII.GetBytes($"GET /stream/{ObsFlvPublishingSessionTests.Channel} HTTP/1.1\r\nHost: localhost\r\n\r\n"),
            deadline.Token);

        var responseHeader = await ReadHttpHeaderAsync(stream, deadline.Token);
        Assert.StartsWith("HTTP/1.1 200 OK", responseHeader);

        var retained = new PcpFlvBootstrapRetention();
        retained.Observe(Assert.Single(consumer.Packets).Payload);
        var bootstrap = retained.Snapshot();
        Assert.Equal(HevcSeq, bootstrap.VideoConfiguration.Span[11..^4].ToArray());
        Assert.Equal(OpusSeq, bootstrap.AudioConfiguration.Span[11..^4].ToArray());

        var expectedHead = bootstrap.Header.ToArray()
            .Concat(bootstrap.VideoConfiguration.ToArray())
            .Concat(bootstrap.AudioConfiguration.ToArray())
            .ToArray();
        var actualHead = new byte[expectedHead.Length];
        await stream.ReadExactlyAsync(actualHead, deadline.Token);
        Assert.Equal(expectedHead, actualHead);

        await client.SendAsync(9, 1, 33, HevcIdr);
        await client.SendAsync(8, 1, 40, OpusFrame);
        await client.SendAsync(9, 1, 66, HevcInter);
        await consumer.WaitForCountAsync(4);

        var expectedLive = consumer.Packets.Skip(1).SelectMany(p => p.Payload).ToArray();
        var actualLive = new byte[expectedLive.Length];
        await stream.ReadExactlyAsync(actualLive, deadline.Token);
        Assert.Equal(expectedLive, actualLive);

        await client.SendCommandAsync(0, "FCUnpublish", 5.0, null, "nova");
        var result = await host.Completion.WaitAsync(deadline.Token);
        Assert.Equal(ObsRtmpIngestEndReason.PublisherStopped, result.EndReason);
    }

    [Fact]
    public async Task Av1_HdrMetadata_and_Flac_MultichannelConfig_are_retained_in_bootstrap_for_HTTP_FLV()
    {
        await using var http = new PcpHttpFlvPlaybackHost();
        http.Start();
        await using var source = http.Create(ObsFlvPublishingSessionTests.Channel, ObsFlvPublishingSessionTests.Session);
        var consumer = new ObsRtmpTestConsumer { BeforeAccept = source.ConsumeAsync };
        var publisher = new ObsFlvPublishingSession(
            ObsFlvPublishingSessionTests.Channel,
            ObsFlvPublishingSessionTests.Session,
            consumer,
            new ObsRtmpIngestOptions());

        await publisher.AcceptAsync(ObsFlvPublishingSessionTests.Message(9, Av1Seq), CancellationToken.None);
        await publisher.AcceptAsync(ObsFlvPublishingSessionTests.Message(9, Av1HdrMeta), CancellationToken.None);
        await publisher.AcceptAsync(ObsFlvPublishingSessionTests.Message(8, FlacSeq), CancellationToken.None);
        await publisher.AcceptAsync(ObsFlvPublishingSessionTests.Message(8, FlacMultichannel), CancellationToken.None);
        await publisher.AcceptAsync(ObsFlvPublishingSessionTests.Message(9, Av1Idr, 33), CancellationToken.None);
        await publisher.AcceptAsync(ObsFlvPublishingSessionTests.Message(8, FlacFrame, 40), CancellationToken.None);

        var retained = new PcpFlvBootstrapRetention();
        foreach (var packet in consumer.Packets)
        {
            retained.Observe(packet.Payload);
        }
        var snapshot = retained.Snapshot();
        Assert.Equal(Av1Seq, snapshot.VideoConfiguration.Span[11..^4].ToArray());
        Assert.Equal(Av1HdrMeta, snapshot.VideoMetadata.Span[11..^4].ToArray());
        Assert.Equal(FlacSeq, snapshot.AudioConfiguration.Span[11..^4].ToArray());
        Assert.Equal(FlacMultichannel, snapshot.AudioMultichannelConfiguration.Span[11..^4].ToArray());

        // HTTP-FLV 途中参加でも VideoMetadata と AudioMultichannelConfiguration が届く
        using var viewer = new TcpClient(AddressFamily.InterNetwork);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await viewer.ConnectAsync(http.LocalEndPoint, deadline.Token);
        var stream = viewer.GetStream();
        await stream.WriteAsync(
            Encoding.ASCII.GetBytes($"GET /stream/{ObsFlvPublishingSessionTests.Channel} HTTP/1.1\r\nHost: localhost\r\n\r\n"),
            deadline.Token);
        _ = await ReadHttpHeaderAsync(stream, deadline.Token);

        var expectedHead = snapshot.Header.ToArray()
            .Concat(snapshot.VideoConfiguration.ToArray())
            .Concat(snapshot.VideoMetadata.ToArray())
            .Concat(snapshot.AudioConfiguration.ToArray())
            .Concat(snapshot.AudioMultichannelConfiguration.ToArray())
            .ToArray();
        var actualHead = new byte[expectedHead.Length];
        await stream.ReadExactlyAsync(actualHead, deadline.Token);
        Assert.Equal(expectedHead, actualHead);
    }

    [Theory]
    [InlineData(".mp3")]
    [InlineData("ac-3")]
    [InlineData("ec-3")]
    public async Task Implicit_sequence_start_audio_codecs_publish_without_SequenceStart(string fourCc)
    {
        var consumer = new ObsRtmpTestConsumer();
        var publisher = ObsFlvPublishingSessionTests.Create(consumer);
        byte[] audioFrame = [0x91, .. Encoding.ASCII.GetBytes(fourCc), 0xFF, 0xFB];

        await publisher.AcceptAsync(ObsFlvPublishingSessionTests.Message(9, Vp9Seq, 0), CancellationToken.None);
        await publisher.AcceptAsync(ObsFlvPublishingSessionTests.Message(8, audioFrame, 10), CancellationToken.None);
        await publisher.AcceptAsync(ObsFlvPublishingSessionTests.Message(9, Vp9Idr, 33), CancellationToken.None);
        await publisher.AcceptAsync(ObsFlvPublishingSessionTests.Message(8, audioFrame, 40), CancellationToken.None);

        var packets = consumer.Packets.ToArray();
        Assert.Equal(3, packets.Length);
        Assert.Equal(0x64616568U, packets[0].Type);
        Assert.Equal(0x05, packets[0].Payload[4]); // audio + video
        Assert.Equal(Vp9Idr, packets[1].Payload[11..^4]);
        Assert.Equal(audioFrame, packets[2].Payload[11..^4]);
    }

    [Fact]
    public async Task ModEx_and_Multitrack_and_Hybrid_streams_are_forwarded_and_validated()
    {
        // ModEx (TimestampOffsetNano) + Multitrack (OneTrack / ManyTracks / ManyTracksManyCodecs)
        var consumer = new ObsRtmpTestConsumer();
        var publisher = ObsFlvPublishingSessionTests.Create(consumer);

        byte[] seqTrack0 = [0x96, 0x00, .. "hvc1"u8, 0x00, 0x01, 0x01];
        byte[] seqTrack1 = [0x96, 0x00, .. "hvc1"u8, 0x01, 0x01, 0x02];
        byte[] audioModExSeq = [0x97, 0x02, 0x00, 0x00, 0x01, 0x00, .. "Opus"u8, 0x4F, 0x70];
        byte[] modExIdr = [0x97, 0x02, 0x00, 0x10, 0x00, 0x03, .. "hvc1"u8, 0x26, 0x01];
        byte[] manyTracksManyCodecs =
        [
            0x96, 0x23,
            .. "hvc1"u8, 0x00, 0x00, 0x00, 0x01, 0x26,
            .. "av01"u8, 0x01, 0x00, 0x00, 0x01, 0x12,
        ];

        await publisher.AcceptAsync(ObsFlvPublishingSessionTests.Message(9, seqTrack0, 0), CancellationToken.None);
        await publisher.AcceptAsync(ObsFlvPublishingSessionTests.Message(9, seqTrack1, 0), CancellationToken.None);
        await publisher.AcceptAsync(ObsFlvPublishingSessionTests.Message(8, audioModExSeq, 0), CancellationToken.None);
        await publisher.AcceptAsync(ObsFlvPublishingSessionTests.Message(9, modExIdr, 33), CancellationToken.None);
        await publisher.AcceptAsync(ObsFlvPublishingSessionTests.Message(9, manyTracksManyCodecs, 66), CancellationToken.None);

        var packets = consumer.Packets.ToArray();
        Assert.Equal(3, packets.Length);
        Assert.Equal(modExIdr, packets[1].Payload[11..^4]);
        Assert.Equal(manyTracksManyCodecs, packets[2].Payload[11..^4]);

        // ハイブリッド: ExVideo (hvc1) + Classic AAC
        var hybrid1 = ObsFlvPublishingSessionTests.Create(new());
        await hybrid1.AcceptAsync(ObsFlvPublishingSessionTests.Message(9, HevcSeq, 0), CancellationToken.None);
        await hybrid1.AcceptAsync(ObsFlvPublishingSessionTests.Message(8, ObsFlvPublishingSessionTests.AudioConfiguration, 0), CancellationToken.None);
        await hybrid1.AcceptAsync(ObsFlvPublishingSessionTests.Message(9, HevcIdr, 33), CancellationToken.None);

        // ハイブリッド: Classic AVC + ExAudio (mp4a)
        var hybrid2 = ObsFlvPublishingSessionTests.Create(new());
        await hybrid2.AcceptAsync(ObsFlvPublishingSessionTests.Message(9, ObsFlvPublishingSessionTests.VideoConfiguration, 0), CancellationToken.None);
        await hybrid2.AcceptAsync(ObsFlvPublishingSessionTests.Message(8, ExAacSeq, 0), CancellationToken.None);
        await hybrid2.AcceptAsync(ObsFlvPublishingSessionTests.Message(9, ObsFlvPublishingSessionTests.Idr, 33), CancellationToken.None);
        await hybrid2.AcceptAsync(ObsFlvPublishingSessionTests.Message(8, ExAacFrame, 40), CancellationToken.None);
    }

    [Fact]
    public async Task Invalid_Enhanced_RTMP_packets_and_encoded_consumer_are_rejected()
    {
        // 未知 FourCC
        var unknownVideo = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await ObsFlvPublishingSessionTests.Create(new()).AcceptAsync(
                ObsFlvPublishingSessionTests.Message(9, [0x90, .. "xxxx"u8, 0x01]), CancellationToken.None));
        Assert.Equal(ObsRtmpRejectionReason.UnsupportedVideoPacket, ObsRtmpRejection.Get(unknownVideo).Reason);

        var unknownAudio = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await ObsFlvPublishingSessionTests.Create(new()).AcceptAsync(
                ObsFlvPublishingSessionTests.Message(8, [0x90, .. "xxxx"u8, 0x01]), CancellationToken.None));
        Assert.Equal(ObsRtmpRejectionReason.UnsupportedAudioPacket, ObsRtmpRejection.Get(unknownAudio).Reason);

        // 構成前メディア
        var missingVideo = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await ObsFlvPublishingSessionTests.Create(new()).AcceptAsync(
                ObsFlvPublishingSessionTests.Message(9, HevcIdr), CancellationToken.None));
        Assert.Equal(ObsRtmpRejectionReason.MissingVideoConfiguration, ObsRtmpRejection.Get(missingVideo).Reason);

        var missingAudio = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await ObsFlvPublishingSessionTests.Create(new()).AcceptAsync(
                ObsFlvPublishingSessionTests.Message(8, OpusFrame), CancellationToken.None));
        Assert.Equal(ObsRtmpRejectionReason.MissingAudioConfiguration, ObsRtmpRejection.Get(missingAudio).Reason);

        // 暗黙音声開始後の遅れた SequenceStart は CodecReplacement
        var implicitThenSeq = ObsFlvPublishingSessionTests.Create(new());
        await implicitThenSeq.AcceptAsync(ObsFlvPublishingSessionTests.Message(9, Vp9Seq, 0), CancellationToken.None);
        await implicitThenSeq.AcceptAsync(ObsFlvPublishingSessionTests.Message(8, [0x91, .. ".mp3"u8, 0xFF], 10), CancellationToken.None);
        var replacementEx = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await implicitThenSeq.AcceptAsync(ObsFlvPublishingSessionTests.Message(8, OpusSeq, 20), CancellationToken.None));
        Assert.Equal(ObsRtmpRejectionReason.CodecReplacement, ObsRtmpRejection.Get(replacementEx).Reason);

        // IObsRtmpEncodedMediaConsumer は Enhanced RTMP を拒否
        var encodedPublisher = new ObsFlvPublishingSession(
            ObsFlvPublishingSessionTests.Channel,
            ObsFlvPublishingSessionTests.Session,
            consumer: null,
            new ObsRtmpIngestOptions(),
            encodedConsumer: new DummyEncodedConsumer());
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await encodedPublisher.AcceptAsync(ObsFlvPublishingSessionTests.Message(9, HevcSeq), CancellationToken.None));
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await encodedPublisher.AcceptAsync(ObsFlvPublishingSessionTests.Message(8, OpusSeq), CancellationToken.None));
    }

    private static ObsRtmpIngestHost CreateHost(ObsRtmpTestConsumer consumer) =>
        new(ObsFlvPublishingSessionTests.Channel, ObsFlvPublishingSessionTests.Session, consumer,
            new ObsRtmpIngestOptions { Port = 0 });

    private static async Task<string> ReadHttpHeaderAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new List<byte>();
        var one = new byte[1];
        while (buffer.Count < 4 || !buffer.TakeLast(4).SequenceEqual(new byte[] { 13, 10, 13, 10 }))
        {
            await stream.ReadExactlyAsync(one, cancellationToken);
            buffer.Add(one[0]);
        }

        return Encoding.ASCII.GetString(buffer.ToArray());
    }

    private sealed class DummyEncodedConsumer : IObsRtmpEncodedMediaConsumer
    {
        public void Configure(ReadOnlySpan<byte> avcDecoderConfiguration, ReadOnlySpan<byte> aacAudioSpecificConfig)
        {
        }

        public void AcceptAudio(uint timestampMilliseconds, ReadOnlySpan<byte> accessUnit)
        {
        }

        public void AcceptVideo(
            uint decodeTimestampMilliseconds,
            int compositionOffsetMilliseconds,
            bool isIdr,
            ReadOnlySpan<byte> accessUnit)
        {
        }
    }
}
