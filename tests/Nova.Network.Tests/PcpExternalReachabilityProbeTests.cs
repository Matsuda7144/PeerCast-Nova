using System.Buffers;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using PeerCast.Nova.Network.Pcp;
using PeerCast.Nova.Network.Publishing;
using PeerCast.Nova.Protocol.Pcp;

namespace PeerCast.Nova.Network.Tests;

public sealed class PcpExternalReachabilityProbeTests
{
    [Fact]
    public async Task ProbeCoreAsync_ParsesPublicAddressAndOpenPortFromOleh()
    {
        var connector = new ProbeConnector(IPAddress.Parse("198.41.0.5"), "198.41.0.4", 17144);
        var result = await PcpExternalReachabilityProbe.ProbeCoreAsync(
            PcpAnnounceEndpoint.Parse("pcp://198.41.0.5:7144"),
            17144,
            Guid.NewGuid(),
            PcpAnnounceOwner.NormalizeOrCreateBroadcastId(null),
            connector,
            (_, _) => throw new InvalidOperationException("Numeric endpoint must not resolve DNS."),
            TimeSpan.FromSeconds(5),
            CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("198.41.0.4", result.ExternalAddress);
        Assert.True(result.PortReachable);
        Assert.Null(result.FailureReason);

        var handshake = await connector.Connection.NextWriteAsync();
        var helo = PcpHeloCodec.ParseHelo(AnnounceTestData.Decode(handshake[PcpPreamble.Size..]));
        Assert.Equal((ushort)17144, helo.PingPort);
    }

    [Fact]
    public async Task ProbeCoreAsync_ReportsUnreachableWhenOlehPortIsZero()
    {
        var connector = new ProbeConnector(IPAddress.Parse("198.41.0.5"), "198.41.0.4", 0);
        var result = await PcpExternalReachabilityProbe.ProbeCoreAsync(
            PcpAnnounceEndpoint.Parse("pcp://tracker.example:7144"),
            17144,
            Guid.NewGuid(),
            PcpAnnounceOwner.NormalizeOrCreateBroadcastId(null),
            connector,
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("198.41.0.5") }),
            TimeSpan.FromSeconds(5),
            CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("198.41.0.4", result.ExternalAddress);
        Assert.False(result.PortReachable);
    }

    [Fact]
    public async Task ProbeCoreAsync_IpOnlyProbeLeavesPortReachableNullAndFiltersPrivateAddress()
    {
        var publicConnector = new ProbeConnector(IPAddress.Parse("198.41.0.5"), "198.41.0.4", 0);
        var ipOnly = await PcpExternalReachabilityProbe.ProbeCoreAsync(
            PcpAnnounceEndpoint.Parse("pcp://198.41.0.5:7144"),
            0,
            Guid.NewGuid(),
            PcpAnnounceOwner.NormalizeOrCreateBroadcastId(null),
            publicConnector,
            (_, _) => throw new InvalidOperationException(),
            TimeSpan.FromSeconds(5),
            CancellationToken.None);

        Assert.True(ipOnly.Succeeded);
        Assert.Equal("198.41.0.4", ipOnly.ExternalAddress);
        Assert.Null(ipOnly.PortReachable);

        var privateConnector = new ProbeConnector(IPAddress.Parse("198.41.0.5"), "192.168.1.50", 0);
        var filtered = await PcpExternalReachabilityProbe.ProbeCoreAsync(
            PcpAnnounceEndpoint.Parse("pcp://198.41.0.5:7144"),
            0,
            Guid.NewGuid(),
            PcpAnnounceOwner.NormalizeOrCreateBroadcastId(null),
            privateConnector,
            (_, _) => throw new InvalidOperationException(),
            TimeSpan.FromSeconds(5),
            CancellationToken.None);

        Assert.False(filtered.Succeeded);
        Assert.Null(filtered.ExternalAddress);
        Assert.Null(filtered.PortReachable);
    }

    [Fact]
    public async Task ProbeCoreAsync_ReturnsFailureReasonWhenTrackerSendsQuitOrFailsToConnect()
    {
        var quitConnector = new ProbeConnector(IPAddress.Parse("198.41.0.5"), null, null, sendQuit: true);
        var quitResult = await PcpExternalReachabilityProbe.ProbeCoreAsync(
            PcpAnnounceEndpoint.Parse("pcp://198.41.0.5:7144"),
            17144,
            Guid.NewGuid(),
            PcpAnnounceOwner.NormalizeOrCreateBroadcastId(null),
            quitConnector,
            (_, _) => throw new InvalidOperationException(),
            TimeSpan.FromSeconds(5),
            CancellationToken.None);

        Assert.False(quitResult.Succeeded);
        Assert.NotNull(quitResult.FailureReason);

        var failingConnector = new FailingConnector();
        var connectError = await PcpExternalReachabilityProbe.ProbeCoreAsync(
            PcpAnnounceEndpoint.Parse("pcp://198.41.0.5:7144"),
            17144,
            Guid.NewGuid(),
            PcpAnnounceOwner.NormalizeOrCreateBroadcastId(null),
            failingConnector,
            (_, _) => throw new InvalidOperationException(),
            TimeSpan.FromSeconds(5),
            CancellationToken.None);

        Assert.False(connectError.Succeeded);
        Assert.NotNull(connectError.FailureReason);
    }

    [Fact]
    public async Task HandleTemporaryPingStreamAsync_RepliesWithOlehForValidHelo()
    {
        var serverSessionId = Guid.NewGuid();
        var clientSessionId = Guid.NewGuid();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var serverTask = Task.Run(async () =>
        {
            using var accepted = await listener.AcceptTcpClientAsync(cts.Token);
            using var serverStream = accepted.GetStream();
            return await PcpExternalReachabilityProbe.HandleTemporaryPingStreamAsync(serverStream, serverSessionId, cts.Token);
        }, cts.Token);

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, cts.Token);
        using var stream = client.GetStream();

        var preamble = new byte[PcpPreamble.Size];
        PcpPreamble.Write(preamble);
        var helo = PcpHeloCodec.CreateHelo("FakeTracker/1.0", clientSessionId);
        var payload = preamble.Concat(PcpAnnounceDocument.EncodeAtom(helo)).ToArray();
        await stream.WriteAsync(payload, cts.Token);
        await stream.FlushAsync(cts.Token);

        var pipe = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        await using var reader = new PcpAtomPipeMessageReader(
            pipe,
            new PcpProtocolLimits { MaxContentLength = 4096, MaxChildCount = 32, MaxNestingDepth = 4 },
            4096);
        var reply = await reader.ReadNextAsync(cts.Token);

        Assert.True(await serverTask);
        Assert.Equal(PcpKnownAtomNames.Oleh, reply.Name);
        Assert.Equal(serverSessionId, PcpHeloCodec.ParseOleh(reply).SessionId);
    }

    [Fact]
    public async Task HandleTemporaryPingStreamAsync_RepliesToSplitPreambleAndSidOnlyHelo()
    {
        var serverSessionId = Guid.NewGuid();
        var clientSessionId = Guid.NewGuid();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var serverTask = Task.Run(async () =>
        {
            using var accepted = await listener.AcceptTcpClientAsync(cts.Token);
            using var serverStream = accepted.GetStream();
            return await PcpExternalReachabilityProbe.HandleTemporaryPingStreamAsync(serverStream, serverSessionId, cts.Token);
        }, cts.Token);

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, cts.Token);
        using var stream = client.GetStream();

        var preamble = new byte[PcpPreamble.Size];
        PcpPreamble.Write(preamble);
        await stream.WriteAsync(preamble.AsMemory(0, 4), cts.Token);
        await stream.FlushAsync(cts.Token);

        var sidOnlyHelo = PcpAtom.Parent(
            PcpKnownAtomNames.Helo,
            PcpAtom.Leaf(PcpKnownAtomNames.HeloSessionId, PcpWireValueCodec.EncodeGuid(clientSessionId)));
        var remaining = preamble.AsSpan(4).ToArray().Concat(PcpAnnounceDocument.EncodeAtom(sidOnlyHelo)).ToArray();
        await stream.WriteAsync(remaining, cts.Token);
        await stream.FlushAsync(cts.Token);

        var pipe = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        await using var reader = new PcpAtomPipeMessageReader(
            pipe,
            new PcpProtocolLimits { MaxContentLength = 4096, MaxChildCount = 32, MaxNestingDepth = 4 },
            4096);
        var reply = await reader.ReadNextAsync(cts.Token);

        Assert.True(await serverTask);
        Assert.Equal(PcpKnownAtomNames.Oleh, reply.Name);
        Assert.Equal(serverSessionId, PcpHeloCodec.ParseOleh(reply).SessionId);
    }

    [Fact]
    public async Task ProbePortWithFallbackListenerAsync_MatchesActiveListenerPingSessionIdWhenPortIsAlreadyBound()
    {
        var wanOptions = new PcpWanIngressOptions
        {
            SourceAllowed = static address => address is not null && IPAddress.IsLoopback(address),
        };
        await using var relayListener = new PcpSharedDownstreamRelayListener(
            new IPEndPoint(IPAddress.Any, 0),
            static (_, _) => null,
            wanOptions: wanOptions);
        Assert.NotEqual(Guid.Empty, relayListener.PingSessionId);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var relayRunTask = relayListener.StartAsync(cts.Token);
        var boundPort = relayListener.LocalEndPoint.Port;

        using var mockTracker = new TcpListener(IPAddress.Loopback, 0);
        mockTracker.Start();
        var trackerPort = ((IPEndPoint)mockTracker.LocalEndpoint).Port;
        var trackerEndpoint = $"pcp://127.0.0.1:{trackerPort}/";

        var trackerTask = Task.Run(async () =>
        {
            for (var i = 0; i < 2; i++)
            {
                using var accepted = await mockTracker.AcceptTcpClientAsync(cts.Token);
                using var stream = accepted.GetStream();
                var pipe = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
                await using var reader = new PcpAtomPipeMessageReader(
                    pipe,
                    new PcpProtocolLimits { MaxContentLength = 4096, MaxChildCount = 32, MaxNestingDepth = 4 },
                    4096);

                Assert.True(await PcpWanProtocolIngress.IsDirectPcpAsync(pipe, cts.Token));
                var clientHelo = PcpHeloCodec.ParseHelo(await reader.ReadNextAsync(cts.Token));
                var pingPort = clientHelo.PingPort ?? 0;

                ushort verifiedPort = 0;
                if (pingPort > 0)
                {
                    using var pingClient = new TcpClient();
                    await pingClient.ConnectAsync(IPAddress.Loopback, pingPort, cts.Token);
                    using var pingStream = pingClient.GetStream();

                    var preamble = new byte[PcpPreamble.Size];
                    PcpPreamble.Write(preamble);
                    var sidOnlyHelo = PcpAtom.Parent(
                        PcpKnownAtomNames.Helo,
                        PcpAtom.Leaf(PcpKnownAtomNames.HeloSessionId, PcpWireValueCodec.EncodeGuid(Guid.NewGuid())));
                    var pingPayload = preamble.Concat(PcpAnnounceDocument.EncodeAtom(sidOnlyHelo)).ToArray();
                    await pingStream.WriteAsync(pingPayload, cts.Token);
                    await pingStream.FlushAsync(cts.Token);

                    var pingPipe = PipeReader.Create(pingStream, new StreamPipeReaderOptions(leaveOpen: true));
                    await using var pingReader = new PcpAtomPipeMessageReader(
                        pingPipe,
                        new PcpProtocolLimits { MaxContentLength = 4096, MaxChildCount = 32, MaxNestingDepth = 4 },
                        4096);
                    var pingOleh = PcpHeloCodec.ParseOleh(await pingReader.ReadNextAsync(cts.Token));
                    if (pingOleh.SessionId == clientHelo.SessionId)
                    {
                        verifiedPort = pingPort;
                    }
                }

                var oleh = PcpHeloCodec.CreateOleh(
                    "MockTracker/1.0",
                    Guid.NewGuid(),
                    remoteIp: IPAddress.Parse("198.41.0.4"),
                    openPort: verifiedPort > 0 ? verifiedPort : null);
                await stream.WriteAsync(PcpAnnounceDocument.EncodeAtom(oleh), cts.Token);
                await stream.FlushAsync(cts.Token);
            }
        }, cts.Token);

        try
        {
            var matched = await PcpExternalReachabilityProbe.ProbePortWithFallbackListenerCoreAsync(
                trackerEndpoint,
                boundPort,
                new PcpAnnounceLoopbackConnector(),
                sessionId: relayListener.PingSessionId,
                timeout: TimeSpan.FromSeconds(5),
                cancellationToken: cts.Token);
            Assert.True(matched.Succeeded, matched.FailureReason);
            Assert.Equal("198.41.0.4", matched.ExternalAddress);
            Assert.True(matched.PortReachable);

            var mismatched = await PcpExternalReachabilityProbe.ProbePortWithFallbackListenerCoreAsync(
                trackerEndpoint,
                boundPort,
                new PcpAnnounceLoopbackConnector(),
                sessionId: Guid.NewGuid(),
                timeout: TimeSpan.FromSeconds(5),
                cancellationToken: cts.Token);
            Assert.True(mismatched.Succeeded, mismatched.FailureReason);
            Assert.False(mismatched.PortReachable);

            await trackerTask;
            Assert.Equal(2, relayListener.WanIngress!.PingResponses);
        }
        finally
        {
            mockTracker.Stop();
            await relayListener.StopAsync(CancellationToken.None);
            await relayRunTask;
        }
    }

    private sealed class ProbeConnector : IPcpAnnounceConnector
    {
        private readonly IPAddress _expectedAddress;
        internal AnnounceFakeConnection Connection { get; } = new();

        public ProbeConnector(IPAddress expectedAddress, string? remoteIp, int? remotePort, bool sendQuit = false)
        {
            _expectedAddress = expectedAddress;
            if (sendQuit)
            {
                Connection.ReplaceHandshake(PcpAnnounceCodec.CreateQuit());
                return;
            }

            var oleh = PcpHeloCodec.CreateOleh("fake tracker", Guid.NewGuid());
            var fields = oleh.Children.ToList();
            if (remoteIp is not null)
            {
                fields.Add(PcpAtom.Leaf(PcpKnownAtomNames.HeloRemoteIp, PcpWireValueCodec.EncodeLegacyIpv4(IPAddress.Parse(remoteIp))));
            }

            if (remotePort is { } port)
            {
                fields.Add(PcpAtom.Leaf(PcpKnownAtomNames.HeloPort, PcpWireValueCodec.EncodeUInt16((ushort)port)));
            }

            Connection.ReplaceHandshake(PcpAtom.Parent(oleh.Name, fields));
        }

        public Task<IPcpAnnounceConnection> ConnectAsync(IPEndPoint endpoint, CancellationToken cancellationToken)
        {
            Assert.Equal(_expectedAddress, endpoint.Address);
            return Task.FromResult<IPcpAnnounceConnection>(Connection);
        }
    }

    private sealed class FailingConnector : IPcpAnnounceConnector
    {
        public Task<IPcpAnnounceConnection> ConnectAsync(IPEndPoint endpoint, CancellationToken cancellationToken) =>
            Task.FromException<IPcpAnnounceConnection>(new IOException("Connection refused"));
    }
}
