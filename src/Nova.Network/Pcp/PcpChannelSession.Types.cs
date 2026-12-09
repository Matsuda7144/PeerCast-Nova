using System.Net;
using PeerCast.Nova.Core.Channels;

namespace PeerCast.Nova.Network.Pcp;

public sealed partial class PcpChannelSession
{
    private sealed record AttemptResult(
        PcpRelayHandshakeResult? Handshake,
        PcpChannelStreamResult? Stream,
        Exception? RetryableFailure,
        ChannelFaultStage? FailureStage,
        PcpRelayHostEndpoint? ConnectedEndpoint,
        bool ReachedAccepted = false)
    {
        public static AttemptResult FromRetryableFailure(
            Exception exception,
            ChannelFaultStage stage,
            PcpRelayHostEndpoint? connectedEndpoint = null,
            bool reachedAccepted = false)
        {
            return new AttemptResult(
                Handshake: null,
                Stream: null,
                RetryableFailure: exception,
                FailureStage: stage,
                ConnectedEndpoint: connectedEndpoint,
                ReachedAccepted: reachedAccepted);
        }
    }

    private sealed record AttemptTarget(
        string Host,
        int Port,
        IPEndPoint? RedirectEndpoint);

    private sealed class CountingPacketConsumer : IPcpChannelPacketConsumer
    {
        private readonly IPcpChannelPacketConsumer _inner;
        private readonly Action<PcpChannelPacket>? _onConsumed;
        public CountingPacketConsumer(IPcpChannelPacketConsumer inner, Action<PcpChannelPacket>? onConsumed = null)
        {
            _inner = inner;
            _onConsumed = onConsumed;
        }

        public long PacketCount { get; private set; }

        public long PayloadByteCount { get; private set; }

        public async ValueTask ConsumeAsync(
            PcpChannelPacket packet,
            CancellationToken cancellationToken)
        {
            await _inner.ConsumeAsync(
                packet,
                cancellationToken).ConfigureAwait(false);

            PacketCount = checked(PacketCount + 1);
            PayloadByteCount = checked(
                PayloadByteCount + packet.Payload.Length);
            _onConsumed?.Invoke(packet);
        }
    }

    private sealed class SessionProgress
    {
        public int? LastHttpStatusCode { get; private set; }

        public long ChannelMessageCount { get; private set; }

        public void ObserveHttpStatus(int httpStatusCode)
        {
            LastHttpStatusCode = httpStatusCode;
        }

        public void ObserveChannelMessage()
        {
            ChannelMessageCount = checked(ChannelMessageCount + 1);
        }
    }
}
