using System.Buffers;
using System.Net.Sockets;
using PeerCast.Nova.Protocol.Pcp;

namespace PeerCast.Nova.Network.Pcp;

public sealed partial class PcpDownstreamChildSession
{
    private async Task<PcpDownstreamChildEndReason> RejectClosedAdmissionAsync(CancellationToken cancellationToken)
    {
        _httpStatusCode = 503;
        if (_quiescenceObserver is not null)
            await _quiescenceObserver.ObserveAsync(PcpRelayQuiescencePoint.BeforeClosedResponse).ConfigureAwait(false);
        await WriteControlAsync(PcpDownstreamHttpResponse.CreateRejection(503, _options.UserAgent),
            cancellationToken).ConfigureAwait(false);
        return PcpDownstreamChildEndReason.AdmissionClosed;
    }

    internal static async Task<bool> ReleaseAdmissionAfterCleanupAsync(
        IDisposable reservation, Task transportCleanup, Task childCompletion)
    {
        try { await transportCleanup.ConfigureAwait(false); }
        catch
        {
            // Keep the occupied slot if closing the actual transport is unproven.
            return false;
        }
        try { await childCompletion.ConfigureAwait(false); }
        catch
        {
            // A terminal worker fault still means its callback has returned.
        }
        reservation.Dispose();
        return true;
    }

    private async ValueTask WritePingAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        _pingWrite = WriteControlAsync(bytes, token, _packetWriter).AsTask();
        await _pingWrite.WaitAsync(token).ConfigureAwait(false);
    }

    private static async Task<bool> ObservePingCleanupAsync(Task write, Task transport)
    {
        try { await transport.ConfigureAwait(false); }
        catch { return false; }
        try { await write.ConfigureAwait(false); }
        catch { /* An ended faulted write is distinct from a retained worker. */ }
        return true;
    }

    private async Task<PcpDownstreamChildEndReason>
        ReadAndValidateHeloAsync(
        PcpAtomPipeMessageReader atomReader,
        CancellationToken cancellationToken)
    {
        try
        {
            var helo = await atomReader.ReadNextAsync(
                cancellationToken).ConfigureAwait(false);
            var peer = PcpHeloCodec.ParseHelo(helo);
            if (_wanIngress is not null && peer.SessionId == Guid.Empty)
                return PcpDownstreamChildEndReason.ProtocolRejected;
            _remotePeer = new(peer.SessionId,
                new(_connection.RemoteEndPoint.Address, _connection.RemoteEndPoint.Port),
                peer.OpenPort is > 0 ? new(_connection.RemoteEndPoint.Address, peer.OpenPort.Value) : null);
            return PcpDownstreamChildEndReason.Stopped;
        }
        catch (PcpProtocolException exception)
            when (exception.Error == PcpParseError.UnexpectedEndOfStream)
        {
            return PcpDownstreamChildEndReason.ConnectionEnded;
        }
        catch (PcpProtocolException)
        {
            return PcpDownstreamChildEndReason.ProtocolRejected;
        }
        catch (InvalidDataException)
        {
            return PcpDownstreamChildEndReason.ProtocolRejected;
        }
    }

    private async Task<PcpDownstreamChildEndReason>
        MonitorRemoteControlAsync(
            PcpAtomPipeMessageReader atomReader,
            CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                var atom = await atomReader.ReadNextAsync(
                    cancellationToken).ConfigureAwait(false);

                if (atom.Name == PcpKnownAtomNames.Quit)
                {
                    _remoteQuit = PcpQuitCodec.Parse(atom);
                    return PcpDownstreamChildEndReason.QuitReceived;
                }
                if (CanUsePeers && atom.Name == PcpKnownAtomNames.Host &&
                    PcpRelayHostCandidateParser.TryParse(atom) is { } host)
                    _peers!.Observe(host, new(PcpPeerSourceKind.DownstreamControl, _connection.ConnectionId));
                if (CanUsePeers && atom.Name == PcpBroadcastHostReader.Broadcast)
                    foreach (var reported in PcpBroadcastHostReader.Read(atom, _peers!.ChannelId, _localSessionId))
                        _peers.ObserveReport(reported, new(PcpPeerSourceKind.DownstreamControl, _connection.ConnectionId));
            }
            catch (InvalidDataException)
            {
                return PcpDownstreamChildEndReason.ProtocolRejected;
            }
            catch (PcpProtocolException exception)
                when (exception.Error ==
                    PcpParseError.UnexpectedEndOfStream)
            {
                return PcpDownstreamChildEndReason.ConnectionEnded;
            }
            catch (PcpProtocolException)
            {
                return PcpDownstreamChildEndReason.ProtocolRejected;
            }
        }
    }

    private static async Task<bool> ReleasePeerAfterCleanupAsync(
        IDisposable lease, Task transportCleanup, Task<bool> previousCleanup)
    {
        try
        {
            await transportCleanup.ConfigureAwait(false);
            if (!await previousCleanup.ConfigureAwait(false)) return false;
            lease.Dispose();
            return true;
        }
        catch { return false; }
    }

    private bool CanUsePeers => _peers?.IsActive == true &&
        !_operationToken.IsCancellationRequested && _childAdmission?.IsClosed != true &&
        (_admission is null || _admission is IPcpDownstreamRelayCapacity { IsCurrent: true });

    private byte[] EncodeHandshakeReply(bool accepted)
    {
        var writer = new ArrayBufferWriter<byte>();
        var openPort = _remotePeer?.ListeningEndpoint?.Port is > 0 and <= ushort.MaxValue
            ? (ushort?)_remotePeer.ListeningEndpoint.Port
            : null;
        PcpAtomTreeCodec.Write(
            writer,
            PcpHeloCodec.CreateOleh(
                _options.UserAgent,
                _localSessionId,
                _options.ServantVersion,
                remoteIp: _connection.RemoteEndPoint.Address,
                openPort: openPort));
        if (!accepted && CanUsePeers && _remotePeer is not null)
            foreach (var peer in PcpReferralPlanner.Select(_peers!, _remotePeer))
                PcpAtomTreeCodec.Write(writer, PcpReferralPlanner.CreateHost(peer));
        PcpAtomTreeCodec.Write(
            writer,
            accepted
                ? PcpAtom.Leaf(PcpKnownAtomNames.Okay, PcpWireValueCodec.EncodeUInt32(AcceptedCode))
                : PcpQuitCodec.Create(PcpQuitCodec.UnavailableCode));
        return writer.WrittenSpan.ToArray();
    }

    private static byte[] EncodeQuitOnly()
    {
        var writer = new ArrayBufferWriter<byte>();
        PcpAtomTreeCodec.Write(
            writer,
            PcpQuitCodec.Create(GenericQuitCode));
        return writer.WrittenSpan.ToArray();
    }

    private async ValueTask WriteControlAsync(
        ReadOnlyMemory<byte> bytes,
        CancellationToken cancellationToken,
        IPcpDownstreamPacketWriter? writer = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _pacing?.ConsumeControl(bytes.Length);
        using var timeoutSource = new CancellationTokenSource(
            _options.WriteTimeout, _pacing?.Clock ?? TimeProvider.System);
        using var linkedSource =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                timeoutSource.Token);

        try
        {
            if (writer is null)
                await _connection.WriteAsync(bytes, linkedSource.Token).ConfigureAwait(false);
            else
                await writer.WriteAsync(bytes, linkedSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception)
            when (timeoutSource.IsCancellationRequested &&
                !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                "The bounded downstream control write timed out.",
                exception);
        }
    }

    private async ValueTask TryWriteControlAsync(
        ReadOnlyMemory<byte> bytes,
        CancellationToken cancellationToken)
    {
        try
        {
            await WriteControlAsync(bytes, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is
            OperationCanceledException or
            TimeoutException or
            IOException or
            SocketException or
            ObjectDisposedException)
        {
            // A diagnostic rejection is best effort and remains bounded.
        }
    }

    private PcpDownstreamChildEndReason MapRegistrationEndReason(
        PcpRelayChildStatusSnapshot snapshot)
    {
        return snapshot.EndReason switch
        {
            PcpRelayChildEndReason.FanoutStopped =>
                PcpDownstreamChildEndReason.FanoutStopped,
            PcpRelayChildEndReason.SlowConsumer =>
                PcpDownstreamChildEndReason.SlowConsumer,
            PcpRelayChildEndReason.PacingLimited => PcpDownstreamChildEndReason.PacingLimited,
            PcpRelayChildEndReason.SinkFailed when Volatile.Read(ref _pacingLimited) != 0 =>
                PcpDownstreamChildEndReason.PacingLimited,
            PcpRelayChildEndReason.SinkFailed
                when Volatile.Read(ref _writeTimedOut) != 0 =>
                    PcpDownstreamChildEndReason.WriteTimedOut,
            PcpRelayChildEndReason.SinkFailed
                when Volatile.Read(ref _writeFailed) != 0 =>
                    PcpDownstreamChildEndReason.WriteFailed,
            PcpRelayChildEndReason.SinkFailed
                when _operationToken.IsCancellationRequested =>
                    PcpDownstreamChildEndReason.Stopped,
            PcpRelayChildEndReason.SinkFailed =>
                PcpDownstreamChildEndReason.WriteFailed,
            _ => PcpDownstreamChildEndReason.Stopped,
        };
    }

    private static async Task IgnoreExpectedCancellationAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static void CancelBestEffort(
        CancellationTokenSource source)
    {
        try
        {
            source.Cancel();
        }
        catch (AggregateException)
        {
            // A cancellation callback cannot change session ownership.
        }
    }
}
