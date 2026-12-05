using PeerCast.Nova.Network.Pcp;
using PeerCast.Nova.Protocol.Pcp;

namespace PeerCast.Nova.Network.Tests;

public sealed partial class PcpChannelSessionTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(4096)]
    public async Task Hosts_BcstReceivingThroughActualUpstreamPreservesMediaAndKeepsReportsOutOfReferrals(int chunkSize)
    {
        var (listener, connector) = CreateTransportPair(); await using var ownedListener = listener;
        using var timeout = new CancellationTokenSource(TestTimeout);
        var tracker = CreateTracker(); var consumer = new CollectingPacketConsumer();
        using var peers = new PcpPeerDirectory(ChannelGuid, SessionId.Value);
        await using var session = new PcpChannelSession(new TcpTransportConnectorAdapter(connector), tracker, consumer, CreateOptions(0), peers);
        var bcst = PcpReportedHostTests.Broadcast(ChannelGuid, PcpReportedHostTests.Host(ChannelGuid), PcpReportedHostTests.Host(ChannelGuid));
        var invalid = PcpReportedHostTests.Broadcast(Guid.NewGuid(), PcpReportedHostTests.Host(ChannelGuid));
        var server = RunAcceptedAttemptAsync(listener, 0, SessionId.Value,
            [CreatePacketAtom(100, [1, 2]), bcst, invalid, CreatePacketAtom(102, [3, 4]), CreateQuitAtom()], timeout.Token, httpChunkSize: chunkSize);
        var result = await session.RunAsync(listener.LocalEndPoint.Address.ToString(), listener.LocalEndPoint.Port, timeout.Token);
        await server;
        Assert.Equal(2, result.PacketCount); Assert.Equal(4, result.PayloadByteCount);
        Assert.Equal(new byte[] { 1, 2 }, consumer.Packets[0].Payload); Assert.Equal(new byte[] { 3, 4 }, consumer.Packets[1].Payload);
        Assert.Equal(2, peers.ObserveLocalTree().Reports.Count); Assert.Empty(peers.Snapshot());
        Assert.All(peers.ObserveLocalTree().Reports, r => { Assert.True(r.ViaBroadcast); Assert.Equal(PcpLocalHostSourceKind.UpstreamStream, r.Source.Kind); });
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4096)]
    public async Task Hosts_StartupAndReceivingObservationPreserveMediaAndOwner(int chunkSize)
    {
        var (listener, connector) = CreateTransportPair();
        await using var ownedListener = listener;
        using var timeout = new CancellationTokenSource(TestTimeout);
        var tracker = CreateTracker();
        var consumer = new CollectingPacketConsumer();
        using var peers = new PcpPeerDirectory(ChannelGuid, SessionId.Value);
        await using var session = new PcpChannelSession(new TcpTransportConnectorAdapter(connector),
            tracker, consumer, CreateOptions(0), peers);
        var startup = PcpPeerDirectoryTests.Host() with { ChannelId = ChannelGuid };
        var receiving = PcpPeerDirectoryTests.Host(7150) with { ChannelId = ChannelGuid };
        var malformed = PcpAtom.Parent(PcpKnownAtomNames.Host,
            PcpAtom.Leaf(PcpAtomName.FromAscii("cid"), new byte[3]));
        var oversized = PcpAtom.Parent(PcpKnownAtomNames.Host,
            PcpAtom.Leaf(PcpAtomName.FromAscii("xtra"), new byte[1024]));
        var wrongChannel = PcpPeerDirectoryTests.Host(7151) with { ChannelId = Guid.NewGuid() };
        var server = RunAcceptedAttemptAsync(listener, 0, SessionId.Value,
            [CreatePacketAtom(100, [1, 2, 3]), malformed, oversized,
             PcpReferralPlanner.CreateHost(wrongChannel), PcpReferralPlanner.CreateHost(receiving),
             CreatePacketAtom(103, [4]), CreateQuitAtom()], timeout.Token,
             httpChunkSize: chunkSize, preOkayAtoms: [PcpReferralPlanner.CreateHost(startup)]);
        var result = await session.RunAsync(listener.LocalEndPoint.Address.ToString(),
            listener.LocalEndPoint.Port, timeout.Token);
        await server;
        Assert.Equal(2, result.PacketCount);
        Assert.Equal(4, result.PayloadByteCount);
        Assert.Equal(103, tracker.Snapshot.StreamPosition);
        Assert.Equal(SessionId, tracker.Snapshot.SessionId);
        Assert.Equal(new byte[] { 1, 2, 3 }, consumer.Packets[0].Payload);
        Assert.Equal(new byte[] { 4 }, consumer.Packets[1].Payload);
        Assert.Equal(1, consumer.Packets[1].Sequence);
        var observed = peers.Snapshot();
        Assert.Equal(2, observed.Length);
        Assert.Equal(PcpPeerSourceKind.UpstreamHandshake, observed.Single(e => e.Host.PeerSessionId == startup.PeerSessionId).Source.Kind);
        Assert.Equal(PcpPeerSourceKind.UpstreamStream, observed.Single(e => e.Host.PeerSessionId == receiving.PeerSessionId).Source.Kind);
    }

    [Fact]
    public async Task Hosts_NormalSessionMediaProgressKeepsUpstreamReportAliveAcrossLifetimeAndClearsOnClose()
    {
        var (listener, connector) = CreateTransportPair();
        await using var ownedListener = listener;
        using var timeout = new CancellationTokenSource(TestTimeout);
        using var clock = new AnnounceManualTimeProvider();
        var tracker = CreateTracker();
        var upstreamSid = Guid.ParseExact("102132435465768798A9BABBDCDDEDEF", "N");
        var upstreamHost = PcpPeerDirectoryTests.Host(7144, sid: upstreamSid) with
        {
            ChannelId = ChannelGuid,
            GlobalEndpoint = new(System.Net.IPAddress.Parse("8.8.8.8"), 7144),
        };
        var idleHost = PcpPeerDirectoryTests.Host(7145) with
        {
            ChannelId = ChannelGuid,
            GlobalEndpoint = new(System.Net.IPAddress.Parse("8.8.4.4"), 7145),
        };
        using var peers = new PcpPeerDirectory(ChannelGuid, SessionId.Value, clock);
        IReadOnlyList<PcpLocalReportedHostObservation>? reportsAt20Min = null;
        IReadOnlyList<PcpPeerObservation>? candidatesAt20Min = null;
        var consumer = new AdvancingConsumer(clock, peers, packetCount =>
        {
            if (packetCount == 5)
            {
                reportsAt20Min = peers.ObserveLocalTree().Reports;
                candidatesAt20Min = peers.Snapshot();
            }
        });
        await using var session = new PcpChannelSession(new TcpTransportConnectorAdapter(connector),
            tracker, consumer, CreateOptions(0), peers);

        var server = RunAcceptedAttemptAsync(
            listener,
            0,
            SessionId.Value,
            [
                CreateMediaDataPacketAtom(100, [1]),
                CreateMediaDataPacketAtom(101, [2]),
                CreateMediaDataPacketAtom(102, [3]),
                CreateMediaDataPacketAtom(103, [4]),
                CreateMediaDataPacketAtom(104, [5]),
                CreateQuitAtom(),
            ],
            timeout.Token,
            preOkayAtoms:
            [
                PcpReferralPlanner.CreateHost(upstreamHost),
                PcpReferralPlanner.CreateHost(idleHost),
            ]);

        var result = await session.RunAsync(listener.LocalEndPoint.Address.ToString(),
            listener.LocalEndPoint.Port, timeout.Token);
        await server;

        Assert.Equal(5, result.PacketCount);
        Assert.NotNull(reportsAt20Min);
        Assert.Equal(2, reportsAt20Min!.Count);
        var activeReport = Assert.Single(reportsAt20Min, r => r.Host.PeerSessionId == upstreamSid);
        var idleReport = Assert.Single(reportsAt20Min, r => r.Host.PeerSessionId == idleHost.PeerSessionId);
        Assert.Equal(TimeSpan.FromMinutes(20), activeReport.Age);
        Assert.True(activeReport.MediaActive);
        Assert.Equal(TimeSpan.FromMinutes(20), idleReport.Age);
        Assert.False(idleReport.MediaActive);

        Assert.NotNull(candidatesAt20Min);
        var activeCandidate = Assert.Single(candidatesAt20Min!);
        Assert.Equal(upstreamSid, activeCandidate.Host.PeerSessionId);

        // 接続終了後はメディア維持が解除されるが、観測ピア自体はチャンネル存続中（Dispose まで）保持される。
        var reportsAfterQuit = peers.ObserveLocalTree().Reports;
        Assert.Equal(2, reportsAfterQuit.Count);
        Assert.All(reportsAfterQuit, r => Assert.False(r.MediaActive));
    }

    private static PcpAtom CreateMediaDataPacketAtom(uint position, byte[] payload) =>
        PcpAtom.Parent(
            PcpKnownAtomNames.Channel,
            PcpAtom.Leaf(PcpKnownAtomNames.ChannelId, PcpWireValueCodec.EncodeGuid(ChannelGuid)),
            PcpAtom.Parent(
                PcpKnownAtomNames.ChannelPacket,
                PcpAtom.Leaf(PcpKnownAtomNames.Type, PcpWireValueCodec.EncodeUInt32(0x61746164U)),
                PcpAtom.Leaf(PcpKnownAtomNames.Position, PcpWireValueCodec.EncodeUInt32(position)),
                PcpAtom.Leaf(PcpKnownAtomNames.Data, payload)));

    private sealed class AdvancingConsumer(
        AnnounceManualTimeProvider clock,
        PcpPeerDirectory peers,
        Action<int> afterCount) : IPcpChannelPacketConsumer
    {
        private int _count;

        public ValueTask ConsumeAsync(PcpChannelPacket packet, CancellationToken cancellationToken)
        {
            _count++;
            clock.Advance(TimeSpan.FromMinutes(4));
            afterCount(_count);
            _ = peers;
            return ValueTask.CompletedTask;
        }
    }
}
