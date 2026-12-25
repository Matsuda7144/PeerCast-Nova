using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Network.Pcp;

namespace PeerCast.Nova.Network.Tests;

public sealed class PcpHttpFlvPlaybackTests
{
    private const uint HeadPacketType = 0x64616568;
    private const uint DataPacketType = 0x61746164;

    private static readonly ChannelId ChannelId = new(
        Guid.ParseExact("531DC8DFC7FB42928AC2C0A626517A87", "N"));

    private static readonly ChannelSessionId SessionId = new(
        Guid.ParseExact("3F2504E04F8911D39A0C0305E82C3301", "N"));

    [Fact]
    public async Task Stream_SendsHttpHeadersThenOrderedBootstrapAndOwnedLivePackets()
    {
        string? readyUrl = null;
        await using var host = new PcpHttpFlvPlaybackHost(
            streamUrlReady: url => readyUrl = url);
        host.Start();
        await using var source = host.Create(ChannelId, SessionId);
        Assert.Null(readyUrl);

        byte[] header = CreateFlvHeader();
        byte[] metadata = CreateTag(18, [0x02, 0, 0, 0]);
        byte[] audioConfiguration = CreateTag(8, [0xAF, 0, 0x12, 0x10]);
        byte[] videoConfiguration = CreateTag(
            9,
            [0x17, 0, 0, 0, 0, 1, 0x64]);
        byte[] sourceHead = Combine(
            header,
            metadata,
            audioConfiguration,
            videoConfiguration);

        await source.ConsumeAsync(
            CreatePacket(0, HeadPacketType, sourceHead),
            CancellationToken.None);
        Assert.Equal(host.StreamUrlFor(ChannelId), readyUrl);

        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, host.LocalEndPoint.Port);
        var stream = client.GetStream();
        var request = Encoding.ASCII.GetBytes(
            $"GET /stream/{ChannelId} HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n");
        await stream.WriteAsync(request);

        string responseHeader = await ReadHttpHeaderAsync(stream);
        Assert.StartsWith("HTTP/1.1 200 OK\r\n", responseHeader);
        Assert.Contains("Content-Type: video/x-flv\r\n", responseHeader);

        byte[] expectedBootstrap = Combine(
            header,
            metadata,
            videoConfiguration,
            audioConfiguration);
        byte[] actualBootstrap = await ReadExactlyAsync(
            stream,
            expectedBootstrap.Length);
        Assert.Equal(expectedBootstrap, actualBootstrap);

        byte[] firstLivePacket = CreateTag(8, [0xAF, 1, 0x11, 0x22]);
        byte[] secondLivePacket = CreateTag(
            9,
            [0x27, 1, 0, 0, 0, 0x65],
            timestamp: 12_345);
        byte[] thirdLivePacket = CreateTag(
            9,
            [0x27, 1, 0, 0, 0, 0x41],
            timestamp: 24_690);
        await source.ConsumeAsync(
            CreatePacket(1, DataPacketType, firstLivePacket),
            CancellationToken.None);
        firstLivePacket.AsSpan().Fill(0xEE);
        await source.ConsumeAsync(
            CreatePacket(2, DataPacketType, secondLivePacket),
            CancellationToken.None);
        await source.ConsumeAsync(
            CreatePacket(3, DataPacketType, thirdLivePacket),
            CancellationToken.None);

        byte[] actualFirstLivePacket = await ReadExactlyAsync(
            stream,
            CreateTag(8, [0xAF, 1, 0x11, 0x22]).Length);
        byte[] actualSecondLivePacket = await ReadExactlyAsync(
            stream,
            secondLivePacket.Length);
        byte[] actualThirdLivePacket = await ReadExactlyAsync(
            stream,
            thirdLivePacket.Length);

        Assert.Equal(
            CreateTag(8, [0xAF, 1, 0x11, 0x22]),
            actualFirstLivePacket);
        Assert.Equal(secondLivePacket, actualSecondLivePacket);
        Assert.Equal(thirdLivePacket, actualThirdLivePacket);
        Assert.Equal(IPAddress.Loopback, host.LocalEndPoint.Address);
    }

    [Fact]
    public async Task Stream_ClientDisconnectReleasesItsBoundedChild()
    {
        await using var host = new PcpHttpFlvPlaybackHost();
        host.Start();
        await using var source = host.Create(ChannelId, SessionId);
        await source.ConsumeAsync(
            CreatePacket(0, HeadPacketType, CreateFlvHeader()),
            CancellationToken.None);

        var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, host.LocalEndPoint.Port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"GET /stream/{ChannelId} HTTP/1.1\r\nHost: localhost\r\n\r\n"));
        var response = await ReadHttpHeaderAsync(stream);
        Assert.StartsWith("HTTP/1.1 200 OK\r\n", response);
        _ = await ReadExactlyAsync(stream, 13);
        await WaitUntilAsync(() => host.ActiveStreamClientCount == 1);

        client.Dispose();
        await WaitUntilAsync(() =>
            host.ActiveStreamClientCount == 0 && host.ActiveConnectionCount == 0);
    }

    [Fact]
    public async Task Stream_UpstreamStopClosesEstablishedHttpClient()
    {
        await using var host = new PcpHttpFlvPlaybackHost();
        host.Start();
        var source = host.Create(ChannelId, SessionId);
        await source.ConsumeAsync(
            CreatePacket(0, HeadPacketType, CreateFlvHeader()),
            CancellationToken.None);

        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, host.LocalEndPoint.Port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"GET /stream/{ChannelId} HTTP/1.1\r\nHost: localhost\r\n\r\n"));
        var response = await ReadHttpHeaderAsync(stream);
        Assert.StartsWith("HTTP/1.1 200 OK\r\n", response);
        _ = await ReadExactlyAsync(stream, 13);
        await WaitUntilAsync(() => host.ActiveStreamClientCount == 1);

        await source.DisposeAsync();

        var buffer = new byte[1];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var read = await stream.ReadAsync(buffer, timeout.Token);
        Assert.Equal(0, read);
        Assert.Equal(0, host.ActiveStreamClientCount);
    }

    [Fact]
    public async Task Stream_RejectsClientsBeyondBoundAndReleasesSlotAfterDisconnect()
    {
        await using var host = new PcpHttpFlvPlaybackHost(
            new PcpHttpFlvPlaybackOptions
            {
                MaximumConcurrentStreamClients = 1,
                Transport = new PeerCast.Nova.Network.Transport.TcpTransportOptions
                {
                    MaxConcurrentConnections = 2,
                },
            });
        host.Start();
        await using var source = host.Create(ChannelId, SessionId);
        await source.ConsumeAsync(
            CreatePacket(0, HeadPacketType, CreateFlvHeader()),
            CancellationToken.None);

        using var firstClient = new TcpClient(AddressFamily.InterNetwork);
        await firstClient.ConnectAsync(IPAddress.Loopback, host.LocalEndPoint.Port);
        var firstStream = firstClient.GetStream();
        await firstStream.WriteAsync(Encoding.ASCII.GetBytes(
            $"GET /stream/{ChannelId} HTTP/1.1\r\nHost: localhost\r\n\r\n"));
        var firstResponse = await ReadHttpHeaderAsync(firstStream);
        Assert.StartsWith("HTTP/1.1 200 OK\r\n", firstResponse);
        _ = await ReadExactlyAsync(firstStream, 13);
        await WaitUntilAsync(() => host.ActiveStreamClientCount == 1);

        using var rejectedClient = new TcpClient(AddressFamily.InterNetwork);
        await rejectedClient.ConnectAsync(IPAddress.Loopback, host.LocalEndPoint.Port);
        var rejectedStream = rejectedClient.GetStream();
        await rejectedStream.WriteAsync(Encoding.ASCII.GetBytes(
            $"GET /stream/{ChannelId} HTTP/1.1\r\nHost: localhost\r\n\r\n"));
        var rejectedResponse = await ReadHttpHeaderAsync(rejectedStream);
        Assert.StartsWith("HTTP/1.1 503 Service Unavailable\r\n", rejectedResponse);

        firstClient.Dispose();
        await WaitUntilAsync(() =>
            host.ActiveStreamClientCount == 0 && host.ActiveConnectionCount == 0);

        using var replacementClient = new TcpClient(AddressFamily.InterNetwork);
        await replacementClient.ConnectAsync(IPAddress.Loopback, host.LocalEndPoint.Port);
        var replacementStream = replacementClient.GetStream();
        await replacementStream.WriteAsync(Encoding.ASCII.GetBytes(
            $"GET /stream/{ChannelId} HTTP/1.1\r\nHost: localhost\r\n\r\n"));
        var replacementResponse = await ReadHttpHeaderAsync(replacementStream);
        Assert.StartsWith("HTTP/1.1 200 OK\r\n", replacementResponse);
        _ = await ReadExactlyAsync(replacementStream, 13);
    }

    [Fact]
    public async Task HostDispose_CancelsIncompleteHttpRequestWithinBound()
    {
        var host = new PcpHttpFlvPlaybackHost();
        host.Start();

        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, host.LocalEndPoint.Port);
        await WaitUntilAsync(() => host.ActiveConnectionCount == 1);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await host.DisposeAsync().AsTask().WaitAsync(timeout.Token);

        Assert.Equal(0, host.ActiveConnectionCount);
        Assert.Equal(0, host.ActiveStreamClientCount);
        await host.DisposeAsync();
    }

    [Fact]
    public void Options_RejectClientBoundBeyondTransportConnectionLimit()
    {
        var options = new PcpHttpFlvPlaybackOptions
        {
            MaximumConcurrentStreamClients = 2,
            Transport = new PeerCast.Nova.Network.Transport.TcpTransportOptions
            {
                MaxConcurrentConnections = 1,
            },
        };

        Assert.Throws<ArgumentOutOfRangeException>(options.Validate);
    }

    [Theory]
    [InlineData("3026B2758E66CF11A6D900AA0062CE6C", null, "video/x-ms-wmv")]
    [InlineData("1A45DFA39F4286810142F7810142F281", null, "video/x-matroska")]
    [InlineData("1A45DFA39F4286810142F7810142F281", "WEBM", "video/webm")]
    [InlineData("000000186674797069736F3500000200", null, "video/mp4")]
    [InlineData("4F676753000200000000000000000100", null, "application/ogg")]
    public async Task Stream_NonFlvHeadAndLivePackets_ServeImmediatelyWithDetectedContentType(
        string headHex,
        string? metadataStreamType,
        string expectedContentType)
    {
        string? readyUrl = null;
        var metadata = metadataStreamType is null
            ? null
            : new ChannelMetadataSnapshot(streamType: metadataStreamType);
        await using var host = new PcpHttpFlvPlaybackHost(
            streamUrlReady: url => readyUrl = url,
            playerChannelInfo: _ => metadata is null
                ? null
                : new PcpPlayerChannelInfo(metadata));
        host.Start();
        await using var source = host.Create(ChannelId, SessionId);

        var headBytes = Convert.FromHexString(headHex);
        await source.ConsumeAsync(
            CreatePacket(0, HeadPacketType, headBytes),
            CancellationToken.None);
        Assert.Equal(host.StreamUrlFor(ChannelId), readyUrl);

        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, host.LocalEndPoint.Port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"GET /stream/{ChannelId} HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n"));

        var responseHeader = await ReadHttpHeaderAsync(stream);
        Assert.StartsWith("HTTP/1.1 200 OK\r\n", responseHeader);
        Assert.Contains($"Content-Type: {expectedContentType}\r\n", responseHeader);
        Assert.Equal(headBytes, await ReadExactlyAsync(stream, headBytes.Length));

        byte[] liveData = [0xDE, 0xAD, 0xBE, 0xEF];
        await source.ConsumeAsync(
            CreatePacket(1, DataPacketType, liveData),
            CancellationToken.None);
        Assert.Equal(liveData, await ReadExactlyAsync(stream, liveData.Length));
    }

    [Fact]
    public async Task Stream_DataOnlyMpegTsStream_ServesImmediatelyWithoutWaitingForFlvHeader()
    {
        string? readyUrl = null;
        await using var host = new PcpHttpFlvPlaybackHost(
            streamUrlReady: url => readyUrl = url);
        host.Start();
        await using var source = host.Create(ChannelId, SessionId);

        byte[] firstTsPacket = [0x47, 0x40, 0x00, 0x10, 0x00, 0x01, 0x02, 0x03];
        await source.ConsumeAsync(
            CreatePacket(0, DataPacketType, firstTsPacket),
            CancellationToken.None);
        Assert.Equal(host.StreamUrlFor(ChannelId), readyUrl);

        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, host.LocalEndPoint.Port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"GET /stream/{ChannelId} HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n"));

        var responseHeader = await ReadHttpHeaderAsync(stream);
        Assert.StartsWith("HTTP/1.1 200 OK\r\n", responseHeader);
        Assert.Contains("Content-Type: video/mp2t\r\n", responseHeader);

        byte[] nextTsPacket = [0x47, 0x01, 0x00, 0x11, 0xAA, 0xBB];
        await source.ConsumeAsync(
            CreatePacket(1, DataPacketType, nextTsPacket),
            CancellationToken.None);
        Assert.Equal(nextTsPacket, await ReadExactlyAsync(stream, nextTsPacket.Length));
    }

    [Fact]
    public async Task Stream_MidTagClientJoin_SkipsPartialTagRemainderAndStartsAtNextFlvTag()
    {
        await using var host = new PcpHttpFlvPlaybackHost();
        host.Start();
        await using var source = host.Create(ChannelId, SessionId);

        var header = CreateFlvHeader();
        var videoConfig = CreateTag(9, [0x17, 0, 0, 0, 0, 1, 0x64]);
        await source.ConsumeAsync(
            CreatePacket(0, HeadPacketType, Combine(header, videoConfig)),
            CancellationToken.None);

        // クライアント接続時点で大きな映像タグの前半のみが流れた状態を再現する。
        var partialVideoTag = CreateTag(9, Combine([0x27, 1, 0, 0, 0], Enumerable.Repeat((byte)0x5A, 200).ToArray()), timestamp: 1000);
        var splitAt = 11 + 80;
        await source.ConsumeAsync(
            CreatePacket(1, DataPacketType, partialVideoTag[..splitAt]),
            CancellationToken.None);

        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, host.LocalEndPoint.Port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"GET /stream/{ChannelId} HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n"));

        var responseHeader = await ReadHttpHeaderAsync(stream);
        Assert.StartsWith("HTTP/1.1 200 OK\r\n", responseHeader);
        var expectedBootstrap = Combine(header, videoConfig);
        Assert.Equal(expectedBootstrap, await ReadExactlyAsync(stream, expectedBootstrap.Length));

        var nextAudioTag = CreateTag(8, [0xAF, 1, 0x11, 0x22, 0x33], timestamp: 1033);
        await source.ConsumeAsync(
            CreatePacket(2, DataPacketType, Combine(partialVideoTag[splitAt..], nextAudioTag)),
            CancellationToken.None);

        Assert.Equal(nextAudioTag, await ReadExactlyAsync(stream, nextAudioTag.Length));
    }

    [Fact]
    public async Task Stream_MidTagHeaderClientJoin_SkipsSplitHeaderTagAndStartsAtNextFlvTag()
    {
        await using var host = new PcpHttpFlvPlaybackHost();
        host.Start();
        await using var source = host.Create(ChannelId, SessionId);

        var header = CreateFlvHeader();
        await source.ConsumeAsync(
            CreatePacket(0, HeadPacketType, header),
            CancellationToken.None);

        // クライアント接続時点で FLV タグヘッダ（11B）の 5B 目までしか届いていない状態を再現する。
        var splitTag = CreateTag(8, [0xAF, 1, 0xAA, 0xBB, 0xCC, 0xDD], timestamp: 500);
        await source.ConsumeAsync(
            CreatePacket(1, DataPacketType, splitTag[..5]),
            CancellationToken.None);

        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, host.LocalEndPoint.Port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"GET /stream/{ChannelId} HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n"));

        var responseHeader = await ReadHttpHeaderAsync(stream);
        Assert.StartsWith("HTTP/1.1 200 OK\r\n", responseHeader);
        Assert.Equal(header, await ReadExactlyAsync(stream, header.Length));

        var nextVideoTag = CreateTag(9, [0x17, 1, 0, 0, 0, 0x65, 0x88], timestamp: 533);
        await source.ConsumeAsync(
            CreatePacket(2, DataPacketType, Combine(splitTag[5..], nextVideoTag)),
            CancellationToken.None);

        Assert.Equal(nextVideoTag, await ReadExactlyAsync(stream, nextVideoTag.Length));
    }

    [Fact]
    public async Task Stream_UpstreamStartsMidTagWithGarbage_ResyncsToNextValidFlvTag()
    {
        await using var host = new PcpHttpFlvPlaybackHost();
        host.Start();
        await using var source = host.Create(ChannelId, SessionId);

        var header = CreateFlvHeader();
        var audioConfig = CreateTag(8, [0xAF, 0, 0x12, 0x10]);
        await source.ConsumeAsync(
            CreatePacket(0, HeadPacketType, Combine(header, audioConfig)),
            CancellationToken.None);

        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, host.LocalEndPoint.Port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"GET /stream/{ChannelId} HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n"));

        var responseHeader = await ReadHttpHeaderAsync(stream);
        Assert.StartsWith("HTTP/1.1 200 OK\r\n", responseHeader);
        var expectedBootstrap = Combine(header, audioConfig);
        Assert.Equal(expectedBootstrap, await ReadExactlyAsync(stream, expectedBootstrap.Length));

        // 偽の Video タグヘッダ（DataSize = 0xFFFFFF, StreamID = 0, 不正ボディ先頭 0x00）を含む途中ゴミチャンク＋正規音声タグ＋正規映像タグ前半
        byte[] garbage =
        [
            0x33, 0x7F, 0xFF, 0x01,
            9, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0, 0, 0, 0, 0x00,
            0x44, 0x55, 0x66,
        ];
        var validAudio = CreateTag(8, [0xAF, 1, 0x12, 0x34], timestamp: 2000);
        var validVideo = CreateTag(9, Combine([0x17, 1, 0, 0, 0], Enumerable.Repeat((byte)0x65, 100).ToArray()), timestamp: 2033);
        var videoSplit = 40;

        await source.ConsumeAsync(
            CreatePacket(1, DataPacketType, Combine(garbage, validAudio, validVideo[..videoSplit])),
            CancellationToken.None);
        await source.ConsumeAsync(
            CreatePacket(2, DataPacketType, validVideo[videoSplit..]),
            CancellationToken.None);

        var expectedLive = Combine(validAudio, validVideo);
        Assert.Equal(expectedLive, await ReadExactlyAsync(stream, expectedLive.Length));
    }

    [Fact]
    public void BootstrapRetention_CaptureAlignmentStateReturnsRemainingSkipForMidBody()
    {
        var retention = new PcpFlvBootstrapRetention();
        var header = CreateFlvHeader();
        var videoTag = CreateTag(9, Combine([0x27, 1, 0, 0, 0], new byte[120]), timestamp: 100);
        // ヘッダ13B + タグヘッダ11B + ボディ先頭40B = 64B
        retention.Observe(Combine(header, videoTag[..51]));

        var state = retention.CaptureAlignmentState();
        Assert.True(state.Enabled);
        Assert.Null(state.PartialTagHeader);
        Assert.Equal(videoTag.Length - 51, state.SkipRemainingBytes);
    }

    [Fact]
    public async Task Stream_WaitForHeaderSurvivesDiscontinuityAndExistingClientResyncs()
    {
        await using var host = new PcpHttpFlvPlaybackHost();
        host.Start();
        var source = Assert.IsType<PcpHttpFlvPlaybackSession>(host.Create(ChannelId, SessionId));

        // 1. ヘッダ待機中に Discontinuity + 新 FLV ヘッダ到着でタイムアウトせず完了すること。
        var waitTask = source.WaitForHeaderAsync(TimeSpan.FromSeconds(2), CancellationToken.None);
        var header = CreateFlvHeader();
        var audioTag1 = CreateTag(8, [0xAF, 1, 0x01, 0x02], timestamp: 100);
        await source.ConsumeAsync(
            new PcpChannelPacket(ChannelId, SessionId, 0, HeadPacketType, 100, 100, Combine(header, audioTag1),
                new PcpStreamDiscontinuity(PreviousWirePosition: 50, ObservedWirePosition: 100, AbsolutePositionBeforeObservation: 50)),
            CancellationToken.None);
        Assert.True(await waitTask);

        // 2. 接続後、同期済みクライアントへ Discontinuity（2重 FLV ヘッダ + ゴミ + 正規タグ）が流れても再同期して正規タグを届けること。
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, host.LocalEndPoint.Port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"GET /stream/{ChannelId} HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n"));
        var responseHeader = await ReadHttpHeaderAsync(stream);
        Assert.StartsWith("HTTP/1.1 200 OK\r\n", responseHeader);
        Assert.Equal(header, await ReadExactlyAsync(stream, header.Length));

        var audioTag2 = CreateTag(8, [0xAF, 1, 0xAA, 0xBB], timestamp: 200);
        await source.ConsumeAsync(
            new PcpChannelPacket(ChannelId, SessionId, 1, DataPacketType, 200, 200, Combine(header, [0x33, 0x44, 0x55], audioTag2),
                new PcpStreamDiscontinuity(PreviousWirePosition: 100, ObservedWirePosition: 200, AbsolutePositionBeforeObservation: 100)),
            CancellationToken.None);

        Assert.Equal(audioTag2, await ReadExactlyAsync(stream, audioTag2.Length));
    }

    [Fact]
    public async Task Stream_SplitFlvHeaderAcrossPackets_IsNotMisclassifiedAsNonFlv()
    {
        string? readyUrl = null;
        await using var host = new PcpHttpFlvPlaybackHost(streamUrlReady: url => readyUrl = url);
        host.Start();
        await using var source = host.Create(ChannelId, SessionId);
        var header = CreateFlvHeader();
        await source.ConsumeAsync(CreatePacket(0, HeadPacketType, header[..4]), CancellationToken.None);
        Assert.Null(readyUrl);
        await source.ConsumeAsync(CreatePacket(1, HeadPacketType, header[4..8]), CancellationToken.None);
        Assert.Null(readyUrl);
        await source.ConsumeAsync(CreatePacket(2, HeadPacketType, header[8..]), CancellationToken.None);
        Assert.Equal(host.StreamUrlFor(ChannelId), readyUrl);
    }

    [Fact]
    public async Task Requests_RejectDisallowedHostAndAnyOriginWith403AcrossAllEndpoints()
    {
        await using var host = new PcpHttpFlvPlaybackHost(
            playerChannelInfo: _ => new PcpPlayerChannelInfo(new("test-channel", contentType: "FLV")));
        host.Start();
        await using var source = host.Create(ChannelId, SessionId);
        await source.ConsumeAsync(
            CreatePacket(0, HeadPacketType, CreateFlvHeader()),
            CancellationToken.None);

        var port = host.LocalEndPoint.Port;
        var wrongPort = port == 65535 ? 65534 : port + 1;
        string[] paths =
        [
            "/admin?cmd=viewxml",
            $"/stream/{ChannelId}",
            $"/pls/{ChannelId}.pls",
        ];
        string[] disallowedHeaders =
        [
            "Host: attacker.example\r\n",
            $"Host: attacker.example:{port}\r\n",
            $"Host: 127.0.0.1:{wrongPort}\r\n",
            $"Host: localhost:{wrongPort}\r\n",
            "Host: 127.0.0.1\r\nHost: localhost\r\n",
            "Host: \r\n",
            $"Host: 127.0.0.1:{port}\r\nOrigin: https://attacker.example\r\n",
            $"Host: 127.0.0.1:{port}\r\nOrigin: http://127.0.0.1:{port}\r\n",
            $"Host: 127.0.0.1:{port}\r\nOrigin: null\r\n",
            $"Host: 127.0.0.1:{port}\r\nSec-Fetch-Site: cross-site\r\n",
            $"Host: 127.0.0.1:{port}\r\nSec-Fetch-Site: same-site\r\n",
            $"Host: 127.0.0.1:{port}\r\nSec-Fetch-Site: same-origin\r\nSec-Fetch-Site: cross-site\r\n",
        ];

        foreach (var path in paths)
        {
            foreach (var headers in disallowedHeaders)
            {
                using var client = new TcpClient(AddressFamily.InterNetwork);
                await client.ConnectAsync(IPAddress.Loopback, port);
                var stream = client.GetStream();
                await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    $"GET {path} HTTP/1.1\r\n{headers}Connection: close\r\n\r\n"));
                var responseHeader = await ReadHttpHeaderAsync(stream);
                Assert.StartsWith("HTTP/1.1 403 Forbidden\r\n", responseHeader);
            }
        }
    }

    [Fact]
    public async Task Requests_AllowValidLoopbackHostVariantsAndHttp10WithoutOrigin()
    {
        await using var host = new PcpHttpFlvPlaybackHost(
            playerChannelInfo: _ => new PcpPlayerChannelInfo(new("test-channel", contentType: "FLV")));
        host.Start();
        await using var source = host.Create(ChannelId, SessionId);
        await source.ConsumeAsync(
            CreatePacket(0, HeadPacketType, CreateFlvHeader()),
            CancellationToken.None);

        var port = host.LocalEndPoint.Port;
        string[] validRequests =
        [
            $"GET /admin?cmd=viewxml HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nConnection: close\r\n\r\n",
            $"GET /admin?cmd=viewxml HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nSec-Fetch-Site: same-origin\r\nConnection: close\r\n\r\n",
            $"GET /admin?cmd=viewxml HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nSec-Fetch-Site: none\r\nConnection: close\r\n\r\n",
            $"GET /admin?cmd=viewxml HTTP/1.1\r\nHost: localhost:{port}\r\nConnection: close\r\n\r\n",
            $"GET /admin?cmd=viewxml HTTP/1.1\r\nHost: [::1]:{port}\r\nConnection: close\r\n\r\n",
            "GET /admin?cmd=viewxml HTTP/1.0\r\n\r\n",
            $"GET /stream/{ChannelId} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nConnection: close\r\n\r\n",
            $"GET /stream/{ChannelId} HTTP/1.1\r\nHost: localhost:{port}\r\nConnection: close\r\n\r\n",
        ];

        foreach (var rawRequest in validRequests)
        {
            using var client = new TcpClient(AddressFamily.InterNetwork);
            await client.ConnectAsync(IPAddress.Loopback, port);
            var stream = client.GetStream();
            await stream.WriteAsync(Encoding.ASCII.GetBytes(rawRequest));
            var responseHeader = await ReadHttpHeaderAsync(stream);
            Assert.StartsWith("HTTP/1.1 200 OK\r\n", responseHeader);

            client.Dispose();
            await WaitUntilAsync(() =>
                host.ActiveStreamClientCount == 0 && host.ActiveConnectionCount == 0);
        }
    }

    private static PcpChannelPacket CreatePacket(
        long sequence,
        uint type,
        byte[] payload)
    {
        var wirePosition = checked((uint)(100 + sequence));
        return new PcpChannelPacket(
            ChannelId,
            SessionId,
            sequence,
            type,
            wirePosition,
            wirePosition,
            payload,
            null);
    }

    private static byte[] CreateFlvHeader() =>
    [
        (byte)'F', (byte)'L', (byte)'V', 1, 5,
        0, 0, 0, 9,
        0, 0, 0, 0,
    ];

    private static byte[] CreateTag(
        byte tagType,
        byte[] body,
        uint timestamp = 0)
    {
        var tag = new byte[11 + body.Length + 4];
        tag[0] = tagType;
        tag[1] = (byte)(body.Length >> 16);
        tag[2] = (byte)(body.Length >> 8);
        tag[3] = (byte)body.Length;
        tag[4] = (byte)(timestamp >> 16);
        tag[5] = (byte)(timestamp >> 8);
        tag[6] = (byte)timestamp;
        tag[7] = (byte)(timestamp >> 24);
        body.CopyTo(tag, 11);
        BinaryPrimitives.WriteUInt32BigEndian(
            tag.AsSpan(tag.Length - 4),
            checked((uint)(11 + body.Length)));
        return tag;
    }

    private static byte[] Combine(params byte[][] parts)
    {
        var result = new byte[parts.Sum(part => part.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }

        return result;
    }

    private static async Task<string> ReadHttpHeaderAsync(Stream stream)
    {
        var bytes = new List<byte>();
        var buffer = new byte[1];
        while (bytes.Count < 8192)
        {
            var read = await stream.ReadAsync(buffer);
            if (read == 0)
            {
                throw new EndOfStreamException(
                    "The HTTP response ended before its header was complete.");
            }

            bytes.Add(buffer[0]);
            if (bytes.Count >= 4 &&
                bytes[^4] == '\r' && bytes[^3] == '\n' &&
                bytes[^2] == '\r' && bytes[^1] == '\n')
            {
                return Encoding.ASCII.GetString(bytes.ToArray());
            }
        }

        throw new InvalidDataException("The HTTP response header exceeded the test bound.");
    }

    private static async Task<byte[]> ReadExactlyAsync(
        Stream stream,
        int length)
    {
        var result = new byte[length];
        await stream.ReadExactlyAsync(result);
        return result;
    }

    private static async Task WaitUntilAsync(
        Func<bool> condition,
        int timeoutMilliseconds = 3_000)
    {
        var deadline = Environment.TickCount64 + timeoutMilliseconds;
        while (!condition())
        {
            if (Environment.TickCount64 >= deadline)
            {
                throw new TimeoutException(
                    "The expected HTTP-FLV client state was not reached.");
            }

            await Task.Delay(10);
        }
    }
}
