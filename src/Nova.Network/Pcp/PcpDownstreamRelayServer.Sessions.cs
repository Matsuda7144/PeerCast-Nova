using System.Net;
using System.Net.Sockets;
using PeerCast.Nova.Network.Transport;
using PeerCast.Nova.Protocol.Pcp;

namespace PeerCast.Nova.Network.Pcp;

public sealed partial class PcpDownstreamRelayServer
{
    private async Task<PcpDownstreamRelayServerResult> RunCoreAsync(
        CancellationToken cancellationToken)
    {
        using var operationSource =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _stopSource.Token);
        var operationToken = operationSource.Token;
        _operationToken = operationToken;
        using var accepts = CancellationTokenSource.CreateLinkedTokenSource(operationToken, _acceptStop.Token);
        var endReason = PcpDownstreamRelayServerEndReason.Stopped;

        try
        {
            while (true)
            {
                if (QuiescenceObserver is not null)
                    await QuiescenceObserver.ObserveAsync(PcpRelayQuiescencePoint.BeforeAccept).ConfigureAwait(false);
                var connection = await _listener.AcceptAsync(accepts.Token).ConfigureAwait(false);
                if (!StartSession(connection, operationToken))
                    await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
            when (_acceptStop.IsCancellationRequested && !operationSource.IsCancellationRequested)
        {
            endReason = PcpDownstreamRelayServerEndReason.Quiesced;
        }
        catch (OperationCanceledException)
            when (operationSource.IsCancellationRequested)
        {
            endReason = cancellationToken.IsCancellationRequested &&
                !_stopSource.IsCancellationRequested
                    ? PcpDownstreamRelayServerEndReason.CallerCanceled
                    : PcpDownstreamRelayServerEndReason.Stopped;
        }
        catch (SocketException)
        {
            endReason = PcpDownstreamRelayServerEndReason.AcceptFailed;
        }
        catch (IOException)
        {
            endReason = PcpDownstreamRelayServerEndReason.AcceptFailed;
        }
        catch (InvalidOperationException)
            when (_acceptStop.IsCancellationRequested && !operationSource.IsCancellationRequested)
        {
            endReason = PcpDownstreamRelayServerEndReason.Quiesced;
        }
        catch (InvalidOperationException)
        {
            endReason = PcpDownstreamRelayServerEndReason.AcceptFailed;
        }
        finally
        {
            _wanIngress?.Close();
            Peers.Dispose();
            var closed = false;
            try
            {
                await _listener.StopAsync().ConfigureAwait(false);
                Interlocked.Exchange(ref _publicMappingOwner, null)?.Dispose();
                closed = true;
            }
            catch
            {
                endReason = PcpDownstreamRelayServerEndReason.AcceptFailed;
                lock (_gate) { _admissionCloseFailedCount = 1; }
            }
            finally { _acceptClosed.TrySetResult(closed && endReason != PcpDownstreamRelayServerEndReason.AcceptFailed); }
            if (closed && endReason == PcpDownstreamRelayServerEndReason.Quiesced && !operationSource.IsCancellationRequested)
            {
                lock (_gate) { _state = PcpDownstreamRelayServerState.Quiescent; }
                try { await Task.Delay(Timeout.InfiniteTimeSpan, operationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) when (operationSource.IsCancellationRequested) { }
            }
            lock (_gate)
            {
                _state = PcpDownstreamRelayServerState.Stopping;
            }

            CancelBestEffort(operationSource);
            await _listener.StopAsync().ConfigureAwait(false);
            Interlocked.Exchange(ref _publicMappingOwner, null)?.Dispose();
            await WaitForSessionsAsync().ConfigureAwait(false);

            lock (_gate)
            {
                _state = PcpDownstreamRelayServerState.Stopped;
                _endReason = endReason;
            }
        }

        var snapshot = Snapshot;
        return new PcpDownstreamRelayServerResult(endReason, snapshot);
    }

    internal Task<bool> TryStartPushRelaySessionAsync(
        IPEndPoint targetEndPoint,
        Func<IPEndPoint, CancellationToken, Task<TcpTransportConnection>>? connectAsync = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetEndPoint);

        lock (_gate)
        {
            if (_state != PcpDownstreamRelayServerState.Running ||
                _childAdmission.IsClosed ||
                _stopSource.IsCancellationRequested ||
                _callerCancellation.IsCancellationRequested ||
                cancellationToken.IsCancellationRequested ||
                _activePushTargets.Count >= MaxConcurrentPushSessions ||
                _activeConnectionCount + _pendingPushAttempts.Count >= _listener.MaxConcurrentConnections ||
                !_activePushTargets.Add(targetEndPoint))
            {
                return Task.FromResult(false);
            }

            _pushRelayRequestedCount = checked(_pushRelayRequestedCount + 1);
            var attempt = ExecutePushAttemptAsync(targetEndPoint, connectAsync, cancellationToken);
            _pendingPushAttempts.Add(attempt);
            _ = attempt.ContinueWith(completed =>
            {
                lock (_gate)
                {
                    _pendingPushAttempts.Remove(completed);
                }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return attempt;
        }
    }

    private async Task<bool> ExecutePushAttemptAsync(
        IPEndPoint targetEndPoint,
        Func<IPEndPoint, CancellationToken, Task<TcpTransportConnection>>? connectAsync,
        CancellationToken cancellationToken)
    {
        await Task.Yield();
        TcpTransportConnection? connection = null;
        var sessionStarted = false;
        try
        {
            using var timeoutSource = new CancellationTokenSource(_childOptions.HandshakeTimeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                _operationToken,
                _stopSource.Token,
                _callerCancellation,
                cancellationToken,
                timeoutSource.Token);

            connection = connectAsync is not null
                ? await connectAsync(targetEndPoint, linked.Token).ConfigureAwait(false)
                : await new TcpTransportConnector().ConnectAsync(targetEndPoint, linked.Token).ConfigureAwait(false);

            var giv = PcpAnnounceCodec.EncodeGivRequest(_channelId.Value);
            await connection.WriteAsync(giv, linked.Token).ConfigureAwait(false);

            if (!StartPushSession(connection, targetEndPoint, _operationToken))
            {
                return false;
            }

            sessionStarted = true;
            lock (_gate)
            {
                _pushRelayAcceptedCount = checked(_pushRelayAcceptedCount + 1);
            }
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (!sessionStarted)
            {
                if (connection is not null)
                {
                    try
                    {
                        await connection.DisposeAsync().ConfigureAwait(false);
                    }
                    catch
                    {
                        // 接続破棄失敗はシャットダウン時の全体クリーンアップに任せる。
                    }
                }

                lock (_gate)
                {
                    _activePushTargets.Remove(targetEndPoint);
                    _pushRelayFailedCount = checked(_pushRelayFailedCount + 1);
                }
            }
        }
    }

    private bool StartPushSession(
        TcpTransportConnection connection,
        IPEndPoint pushTarget,
        CancellationToken cancellationToken)
    {
        var entry = new SessionEntry(connection) { PushTarget = pushTarget };
        lock (_gate)
        {
            if (_state != PcpDownstreamRelayServerState.Running ||
                _childAdmission.IsClosed ||
                _stopSource.IsCancellationRequested ||
                cancellationToken.IsCancellationRequested ||
                _activeConnectionCount >= _listener.MaxConcurrentConnections)
            {
                return false;
            }

            _sessions.Add(entry);
            _acceptedConnectionCount = checked(_acceptedConnectionCount + 1);
            _activeConnectionCount = checked(_activeConnectionCount + 1);
            entry.Task = Task.Run(() => RunSessionAsync(entry, cancellationToken), CancellationToken.None);
            return true;
        }
    }

    private bool StartSession(
        TcpTransportConnection connection,
        CancellationToken cancellationToken)
    {
        if (_wanIngress is not null && cancellationToken.IsCancellationRequested) return false;
        // Gate before any HTTP/PCP read, reply or metadata disclosure.
        if (_acceptRemoteAddress is not null)
        {
            try { if (!_acceptRemoteAddress(connection.RemoteEndPoint?.Address)) return false; }
            catch { return false; }
        }
        var lease = _wanIngress?.TryAccept(connection.RemoteEndPoint?.Address);
        if (_wanIngress is not null && lease is null) return false;
        var entry = new SessionEntry(connection) { WanLease = lease };

        lock (_gate)
        {
            if (_childAdmission.IsClosed)
            {
                if (lease is not null) TrackAdmissionCleanup(ReleaseWanAfterCleanupAsync(lease, connection.CleanupCompletion));
                return false;
            }
            _sessions.Add(entry);
            _acceptedConnectionCount = checked(
                _acceptedConnectionCount + 1);
            _activeConnectionCount = checked(
                _activeConnectionCount + 1);
            // Never run external policy callbacks while holding the server lock.
            entry.Task = Task.Run(() => RunSessionAsync(entry, cancellationToken), CancellationToken.None);
            return true;
        }
    }

    private async Task RunSessionAsync(
        SessionEntry entry,
        CancellationToken cancellationToken)
    {
        PcpDownstreamChildResult? result = null;
        var internalFailure = false;
        PcpDownstreamChildSession? session = null;

        try
        {
            session = new PcpDownstreamChildSession(
                entry.Connection,
                _fanout,
                _channelId,
                _localSessionId,
                _childOptions,
                packetWriter: PacketWriterFactory?.Invoke(entry.Connection),
                admission: _admission,
                childAdmission: _childAdmission,
                quiescenceObserver: QuiescenceObserver,
                initialMetadata: ResolveInitialMetadata(),
                wanIngress: entry.WanLease,
                peers: Peers,
                traffic: TrafficScope,
                isPushSession: entry.PushTarget is not null,
                liveMetadata: _liveMetadata);
            lock (_gate) entry.Session = session;
            using var sessionLifetime = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                entry.RecoveryStop.Token);
            result = await session.RunAsync(
                sessionLifetime.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            internalFailure = true;

            try
            {
                await entry.Connection.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The fixed internal-failure counter is the terminal signal.
            }
        }
        finally
        {
            try
            {
                if (session is not null) await session.DisposeAsync().ConfigureAwait(false);
            }
            catch { internalFailure = true; }
            if (session is not null) TrackAdmissionCleanup(session.AdmissionCleanupCompletion);
            if (entry.WanLease is { } lease) TrackAdmissionCleanup(ReleaseWanAfterCleanupAsync(lease, entry.Connection.CleanupCompletion,
                session?.AdmissionCleanupCompletion));
            CompleteSessionEntry(entry, result, internalFailure);
            entry.RecoveryStop.Dispose();
        }
    }

    private async Task WaitForSessionsAsync()
    {
        Task[] tasks;

        lock (_gate)
        {
            tasks = _sessions
                .Select(entry => entry.Task ?? Task.CompletedTask)
                .Concat(_pendingPushAttempts)
                .ToArray();
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private static async Task<bool> ReleaseWanAfterCleanupAsync(PcpWanIngressPolicy.Lease lease, Task transportCleanup, Task<bool>? workerCleanup = null)
    {
        try
        {
            await transportCleanup.ConfigureAwait(false);
            if (workerCleanup is not null && !await workerCleanup.ConfigureAwait(false)) return false;
            lease.Dispose(); return true;
        }
        catch { return false; }
    }

    private void RecordResultLocked(PcpDownstreamChildResult result)
    {
        if (result.HandshakeAccepted)
        {
            _acceptedHandshakeCount = checked(
                _acceptedHandshakeCount + 1);
        }

        if (!result.CleanupCompleted)
        {
            _cleanupIncompleteCount = checked(
                _cleanupIncompleteCount + 1);
        }

        _deliveredPacketCount = checked(
            _deliveredPacketCount + result.DeliveredPacketCount);
        _deliveredByteCount = checked(
            _deliveredByteCount + result.DeliveredByteCount);
        _discardedPacketCount = checked(
            _discardedPacketCount + result.DiscardedPacketCount);
        _discardedByteCount = checked(
            _discardedByteCount + result.DiscardedByteCount);

        switch (result.EndReason)
        {
            case PcpDownstreamChildEndReason.AdmissionClosed:
                _admissionClosedCount = checked(_admissionClosedCount + 1);
                break;
            case PcpDownstreamChildEndReason.Stopped:
                _stoppedCount = checked(_stoppedCount + 1);
                break;
            case PcpDownstreamChildEndReason.RelayFull:
                _relayFullCount = checked(_relayFullCount + 1);
                break;
            case PcpDownstreamChildEndReason.ProtocolRejected:
                _protocolRejectedCount = checked(
                    _protocolRejectedCount + 1);
                break;
            case PcpDownstreamChildEndReason.HandshakeTimedOut:
                _handshakeTimedOutCount = checked(
                    _handshakeTimedOutCount + 1);
                break;
            case PcpDownstreamChildEndReason.QuitReceived:
                _quitReceivedCount = checked(_quitReceivedCount + 1);
                break;
            case PcpDownstreamChildEndReason.ConnectionEnded:
                _connectionEndedCount = checked(
                    _connectionEndedCount + 1);
                break;
            case PcpDownstreamChildEndReason.FanoutStopped:
                _fanoutStoppedCount = checked(_fanoutStoppedCount + 1);
                break;
            case PcpDownstreamChildEndReason.SlowConsumer:
                _slowConsumerCount = checked(_slowConsumerCount + 1);
                break;
            case PcpDownstreamChildEndReason.WriteTimedOut:
                _writeTimedOutCount = checked(_writeTimedOutCount + 1);
                break;
            case PcpDownstreamChildEndReason.WriteFailed:
                _writeFailedCount = checked(_writeFailedCount + 1);
                break;
            case PcpDownstreamChildEndReason.PingCompleted:
                break;
            case PcpDownstreamChildEndReason.PacingLimited:
                _pacingLimitedCount = checked(_pacingLimitedCount + 1);
                break;
            default:
                throw new InvalidOperationException(
                    "Unknown downstream child end reason.");
        }
    }

    private PcpDownstreamRelayServerSnapshot CreateSnapshotLocked()
    {
        PruneAdmissionCleanupLocked();
        return new PcpDownstreamRelayServerSnapshot(
            _state,
            _endReason,
            _acceptedConnectionCount,
            _activeConnectionCount,
            _completedConnectionCount,
            _acceptedHandshakeCount,
            _relayFullCount,
            _protocolRejectedCount,
            _handshakeTimedOutCount,
            _quitReceivedCount,
            _connectionEndedCount,
            _fanoutStoppedCount,
            _slowConsumerCount,
            _writeTimedOutCount,
            _writeFailedCount,
            _stoppedCount,
            _cleanupIncompleteCount,
            _deliveredPacketCount,
            _deliveredByteCount,
            _discardedPacketCount,
            _discardedByteCount,
            _internalFailureCount)
        {
            AdmissionClosedCount = _admissionClosedCount,
            AdmissionCloseFailedCount = _admissionCloseFailedCount,
            AdmissionCleanupPendingCount = _pendingAdmissionCleanup.Count,
            AdmissionCleanupFailedCount = _admissionCleanupFailedCount,
            WanIngress = _wanIngress?.Snapshot,
            Traffic = TrafficScope.Snapshot,
            PacingLimitedCount = _pacingLimitedCount,
            PushRelayRequestedCount = _pushRelayRequestedCount,
            PushRelayAcceptedCount = _pushRelayAcceptedCount,
            PushRelayFailedCount = _pushRelayFailedCount,
        };
    }

    private static void CancelBestEffort(CancellationTokenSource source)
    {
        try
        {
            source.Cancel();
        }
        catch (AggregateException)
        {
            // A cancellation callback cannot change server ownership.
        }
        catch (ObjectDisposedException) { /* Concurrent completed Dispose owns cleanup. */ }
    }

    private sealed class SessionEntry
    {
        public SessionEntry(TcpTransportConnection connection)
        {
            Connection = connection;
        }

        public TcpTransportConnection Connection { get; }
        public Guid ChildInstanceId { get; } = Guid.NewGuid();
        public CancellationTokenSource RecoveryStop { get; } = new();
        public PendingDisconnect? Disconnect { get; set; }
        public bool CleanupConfirmed { get; set; }

        public PcpDownstreamChildSession? Session;
        public Task? Task { get; set; }
        public PcpWanIngressPolicy.Lease? WanLease { get; init; }
        public IPEndPoint? PushTarget { get; init; }
        public bool Shared { get; init; }
    }
}
