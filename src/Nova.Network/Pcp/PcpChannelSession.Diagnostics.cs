using System.Net.Sockets;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Protocol.Pcp;

namespace PeerCast.Nova.Network.Pcp;

public sealed partial class PcpChannelSession
{
    private PcpChannelSessionResult CompleteOriginalRelayFull(
        PcpRelayHandshakeResult handshake,
        int attemptCount,
        int reconnectCount,
        SessionProgress progress,
        CountingPacketConsumer countingConsumer)
    {
        RecordFault(CreateHandshakeFaultSnapshot(
            handshake.Outcome,
            attemptCount,
            reconnectCount));
        _negotiation.TrySetResult(new(
            PcpChannelSessionNegotiationOutcome.Rejected,
            handshake.HttpStatusCode,
            handshake.Outcome));
        return CreateTerminalHandshakeResult(
            handshake,
            attemptCount,
            reconnectCount,
            progress,
            countingConsumer);
    }

    private static PcpChannelSessionResult CreateTerminalHandshakeResult(
        PcpRelayHandshakeResult handshake,
        int attemptCount,
        int reconnectCount,
        SessionProgress progress,
        CountingPacketConsumer countingConsumer)
    {
        var endReason = handshake.Outcome switch
        {
            PcpCompatibilityOutcome.RelayFull =>
                PcpChannelSessionEndReason.RelayFull,
            PcpCompatibilityOutcome.HttpRejected =>
                PcpChannelSessionEndReason.HttpRejected,
            PcpCompatibilityOutcome.ProtocolRejected =>
                PcpChannelSessionEndReason.ProtocolRejected,
            _ => throw new InvalidOperationException(
                "An accepted handshake is not a terminal result."),
        };

        return CreateResult(
            endReason,
            attemptCount,
            reconnectCount,
            handshake.HttpStatusCode,
            progress.ChannelMessageCount,
            countingConsumer) with
        { Quit = handshake.Quit };
    }

    private static PcpChannelSessionResult CreateResult(
        PcpChannelSessionEndReason endReason,
        int attemptCount,
        int reconnectCount,
        int? httpStatusCode,
        long channelMessageCount,
        CountingPacketConsumer countingConsumer)
    {
        return new PcpChannelSessionResult(
            endReason,
            attemptCount,
            reconnectCount,
            httpStatusCode,
            channelMessageCount,
            countingConsumer.PacketCount,
            countingConsumer.PayloadByteCount);
    }

    private static ChannelFaultSnapshot CreateHandshakeFaultSnapshot(
        PcpCompatibilityOutcome outcome,
        int attemptCount,
        int reconnectCount)
    {
        var category = outcome switch
        {
            PcpCompatibilityOutcome.RelayFull =>
                ChannelFaultCategory.RemoteUnavailable,
            PcpCompatibilityOutcome.HttpRejected or
            PcpCompatibilityOutcome.ProtocolRejected =>
                ChannelFaultCategory.RemoteRejected,
            _ => throw new InvalidOperationException(
                "An accepted handshake cannot create a terminal fault."),
        };

        return new ChannelFaultSnapshot(
            category,
            ChannelFaultStage.Negotiating,
            attemptCount,
            reconnectCount);
    }

    private static ChannelFaultSnapshot CreateFaultSnapshot(
        Exception exception,
        ChannelFaultStage stage,
        int attemptCount,
        int reconnectCount)
    {
        var category = exception switch
        {
            PcpChannelConsumerException =>
                ChannelFaultCategory.ConsumerFailed,
            TimeoutException =>
                ChannelFaultCategory.TimedOut,
            PcpProtocolException protocolException
                when IsResourceLimit(protocolException.Error) =>
                    ChannelFaultCategory.ResourceLimitExceeded,
            PcpProtocolException protocolException
                when protocolException.Error ==
                    PcpParseError.UnexpectedEndOfStream =>
                    ChannelFaultCategory.ConnectionFailed,
            PcpProtocolException =>
                ChannelFaultCategory.ProtocolViolation,
            InvalidDataException =>
                ChannelFaultCategory.ProtocolViolation,
            OverflowException =>
                ChannelFaultCategory.ResourceLimitExceeded,
            SocketException or IOException =>
                ChannelFaultCategory.ConnectionFailed,
            _ => ChannelFaultCategory.InternalFailure,
        };
        var effectiveStage = exception is PcpChannelConsumerException
            ? ChannelFaultStage.Consuming
            : stage;

        return new ChannelFaultSnapshot(
            category,
            effectiveStage,
            attemptCount,
            reconnectCount);
    }

    private static bool IsResourceLimit(PcpParseError error)
    {
        return error is
            PcpParseError.ContentLengthLimitExceeded or
            PcpParseError.ChildCountLimitExceeded or
            PcpParseError.NestingDepthLimitExceeded;
    }

    private static ChannelFaultStage InferFaultStage(
        ChannelSessionState state)
    {
        return state switch
        {
            ChannelSessionState.Connecting or
            ChannelSessionState.Reconnecting =>
                ChannelFaultStage.Connecting,
            ChannelSessionState.Negotiating =>
                ChannelFaultStage.Negotiating,
            _ => ChannelFaultStage.Receiving,
        };
    }

    private void RecordFault(ChannelFaultSnapshot fault)
    {
        var state = _statusTracker.Snapshot.State;

        if (state is not (
            ChannelSessionState.Faulted or
            ChannelSessionState.Stopping or
            ChannelSessionState.Stopped))
        {
            _statusTracker.RecordFault(fault);
        }
    }

    private void TransitionToStopped()
    {
        var state = _statusTracker.Snapshot.State;

        if (state == ChannelSessionState.Stopped)
        {
            return;
        }

        if (state != ChannelSessionState.Stopping)
        {
            _statusTracker.TransitionTo(ChannelSessionState.Stopping);
        }

        _statusTracker.TransitionTo(ChannelSessionState.Stopped);
    }
}





