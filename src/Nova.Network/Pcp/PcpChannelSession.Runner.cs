using System.Collections.Immutable;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Network.Transport;
using PeerCast.Nova.Protocol.Pcp;

namespace PeerCast.Nova.Network.Pcp;

public sealed partial class PcpChannelSession
{
    private async Task<PcpChannelSessionResult> RunCoreAsync(
        string host,
        int port,
        long initialStreamPosition,
        CancellationToken callerCancellationToken)
    {
        if (_options.SmartRelay is not null)
            return await RunSmartRelayAsync(host, port, initialStreamPosition, callerCancellationToken).ConfigureAwait(false);
        using var linkedSource =
            CancellationTokenSource.CreateLinkedTokenSource(
                callerCancellationToken,
                _stopSource.Token);
        var token = linkedSource.Token;
        var progress = new SessionProgress();
        PcpRelayHostEndpoint? current = null;
        Guid? currentSessionId = null;
        var countingConsumer = new CountingPacketConsumer(_packetConsumer, packet =>
        {
            if (packet.Type == DataPacketType && !packet.Payload.IsEmpty && current is not null)
            {
                _peers?.RecordMediaProgress(current, currentSessionId);
            }
        });
        var attemptCount = 0;
        var reconnectCount = 0;
        var redirectAttemptCount = 0;
        var attemptedEndpoints = new HashSet<PcpRelayHostEndpoint>();
        var startupRedirectPlan = ImmutableArray<PcpRelayRedirectPlanEntry>.Empty;
        var startupRedirectPlanIndex = 0;
        var startupRedirectActive = false;
        var hasEverAccepted = false;
        PcpRelayHandshakeResult? originalRelayFull = null;
        var attemptTarget = new AttemptTarget(host, port, RedirectEndpoint: null);

        try
        {
            _statusTracker.TransitionTo(ChannelSessionState.Connecting);

            while (true)
            {
                token.ThrowIfCancellationRequested();
                attemptCount = checked(attemptCount + 1);
                var attempt = await RunAttemptAsync(
                    attemptTarget.Host,
                    attemptTarget.Port,
                    attemptTarget.RedirectEndpoint,
                    initialStreamPosition,
                    countingConsumer,
                    progress,
                    token,
                    accepted: (endpoint, sessionId) =>
                    {
                        current = attemptTarget.RedirectEndpoint is { } logical
                            ? new(logical.Address, logical.Port)
                            : endpoint;
                        currentSessionId = sessionId;
                    }).ConfigureAwait(false);

                var observedEndpoint = attemptTarget.RedirectEndpoint is { } redirected
                    ? new PcpRelayHostEndpoint(redirected.Address, redirected.Port) : attempt.ConnectedEndpoint;
                var observedSessionId = attempt.Handshake?.RemotePeer?.SessionId ?? currentSessionId;
                current = null;
                currentSessionId = null;
                if (observedEndpoint is not null)
                    _peers?.RecordConnectionResult(observedEndpoint,
                        attempt.RetryableFailure is null && attempt.Handshake?.Outcome == PcpCompatibilityOutcome.Accepted,
                        observedSessionId);

                if (attempt.ReachedAccepted)
                {
                    hasEverAccepted = true;
                    startupRedirectActive = false;
                    startupRedirectPlan = ImmutableArray<PcpRelayRedirectPlanEntry>.Empty;
                    originalRelayFull = null;
                }

                if (attempt.RetryableFailure is not null)
                {
                    if (!hasEverAccepted && startupRedirectActive)
                    {
                        if (TrySelectNextRedirectTarget(
                                startupRedirectPlan,
                                ref startupRedirectPlanIndex,
                                ref redirectAttemptCount,
                                attemptedEndpoints) is { } nextTarget)
                        {
                            attemptTarget = nextTarget;
                            continue;
                        }

                        var originalHandshake = originalRelayFull ??
                            throw new InvalidOperationException(
                                "A startup redirect has no original RelayFull handshake.");
                        return CompleteOriginalRelayFull(
                            originalHandshake,
                            attemptCount,
                            reconnectCount,
                            progress,
                            countingConsumer);
                    }

                    if (CanReconnect(reconnectCount))
                    {
                        reconnectCount = checked(reconnectCount + 1);
                        await PrepareReconnectAsync(token).ConfigureAwait(false);
                        continue;
                    }

                    var failureStage = attempt.FailureStage ??
                        throw new InvalidOperationException(
                            "A retryable channel failure has no stage.");
                    RecordFault(CreateFaultSnapshot(
                        attempt.RetryableFailure,
                        failureStage,
                        attemptCount,
                        reconnectCount));
                    throw attempt.RetryableFailure;
                }

                var handshake = attempt.Handshake ??
                    throw new InvalidOperationException(
                        "A completed channel attempt has no handshake result.");

                if (handshake.Outcome != PcpCompatibilityOutcome.Accepted)
                {
                    // Only capacity refusals advance the startup referral plan.
                    // An explicit protocol/auth rejection must retain its own
                    // terminal reason instead of becoming the original RelayFull.
                    if (!hasEverAccepted && startupRedirectActive &&
                        handshake.Outcome == PcpCompatibilityOutcome.RelayFull)
                    {
                        if (TrySelectNextRedirectTarget(
                                startupRedirectPlan,
                                ref startupRedirectPlanIndex,
                                ref redirectAttemptCount,
                                attemptedEndpoints) is { } nextTarget)
                        {
                            attemptTarget = nextTarget;
                            continue;
                        }

                        var originalHandshake = originalRelayFull ??
                            throw new InvalidOperationException(
                                "A startup redirect has no original RelayFull handshake.");
                        return CompleteOriginalRelayFull(
                            originalHandshake,
                            attemptCount,
                            reconnectCount,
                            progress,
                            countingConsumer);
                    }

                    if (!hasEverAccepted &&
                        handshake.Outcome == PcpCompatibilityOutcome.RelayFull)
                    {
                        originalRelayFull = handshake;
                        if (attempt.ConnectedEndpoint is { } originalEndpoint)
                        {
                            attemptedEndpoints.Add(originalEndpoint);
                        }

                        startupRedirectPlan =
                            PcpRelayRedirectPlanner.CreatePlan(
                                handshake.RelayHostCandidates.Where(h =>
                                    (h.ChannelId is null || h.ChannelId == _statusTracker.Snapshot.ChannelId.Value) &&
                                    h.PeerSessionId != _statusTracker.Snapshot.SessionId.Value &&
                                    _peers?.IsKnownLoop(h) != true).ToImmutableArray(),
                                attemptedEndpoints);
                        startupRedirectPlanIndex = 0;
                        startupRedirectActive = true;

                        if (TrySelectNextRedirectTarget(
                                startupRedirectPlan,
                                ref startupRedirectPlanIndex,
                                ref redirectAttemptCount,
                                attemptedEndpoints) is { } nextTarget)
                        {
                            attemptTarget = nextTarget;
                            continue;
                        }

                        return CompleteOriginalRelayFull(
                            handshake,
                            attemptCount,
                            reconnectCount,
                            progress,
                            countingConsumer);
                    }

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

                var stream = attempt.Stream ??
                    throw new InvalidOperationException(
                        "An accepted channel attempt has no stream result.");

                if (stream.EndReason == PcpChannelStreamEndReason.QuitReceived)
                {
                    RecordFault(new ChannelFaultSnapshot(
                        ChannelFaultCategory.RemoteEnded,
                        ChannelFaultStage.Receiving,
                        attemptCount,
                        reconnectCount));
                    return CreateResult(
                        PcpChannelSessionEndReason.QuitReceived,
                        attemptCount,
                        reconnectCount,
                        handshake.HttpStatusCode,
                        progress.ChannelMessageCount,
                        countingConsumer) with
                    { Quit = stream.Quit };
                }

                if (CanReconnect(reconnectCount))
                {
                    reconnectCount = checked(reconnectCount + 1);
                    await PrepareReconnectAsync(token).ConfigureAwait(false);
                    continue;
                }

                RecordFault(new ChannelFaultSnapshot(
                    ChannelFaultCategory.RemoteEnded,
                    ChannelFaultStage.Receiving,
                    attemptCount,
                    reconnectCount));
                return CreateResult(
                    PcpChannelSessionEndReason.ConnectionEnded,
                    attemptCount,
                    reconnectCount,
                    handshake.HttpStatusCode,
                    progress.ChannelMessageCount,
                    countingConsumer);
            }
        }
        catch (OperationCanceledException)
            when (_stopSource.IsCancellationRequested)
        {
            _negotiation.TrySetCanceled(_stopSource.Token);
            TransitionToStopped();
            return CreateResult(
                PcpChannelSessionEndReason.Stopped,
                attemptCount,
                reconnectCount,
                progress.LastHttpStatusCode,
                progress.ChannelMessageCount,
                countingConsumer);
        }
        catch (OperationCanceledException)
            when (callerCancellationToken.IsCancellationRequested)
        {
            _negotiation.TrySetCanceled(callerCancellationToken);
            TransitionToStopped();
            throw;
        }
        catch (Exception exception)
        {
            if (_statusTracker.Snapshot.State is not (
                ChannelSessionState.Faulted or
                ChannelSessionState.Stopping or
                ChannelSessionState.Stopped))
            {
                RecordFault(CreateFaultSnapshot(
                    exception,
                    InferFaultStage(_statusTracker.Snapshot.State),
                    attemptCount,
                    reconnectCount));
            }

            _negotiation.TrySetException(exception);

            throw;
        }
    }

    private async Task<AttemptResult> RunAttemptAsync(
        string host,
        int port,
        IPEndPoint? redirectEndpoint,
        long initialStreamPosition,
        CountingPacketConsumer countingConsumer,
        SessionProgress progress,
        CancellationToken cancellationToken,
        CancellationToken? negotiationCancellation = null,
        Action<PcpRelayHostEndpoint, Guid?>? accepted = null)
    {
        TcpTransportConnection connection;
        // Admission cannot reuse a previous upstream attempt's declaration.
        // Existing user-visible metadata and media positions remain untouched.
        _stateAdapter.BeginAttempt();
        ObserveConnection(null, PcpRelayConnectionPhase.Connecting);
        var negotiationToken = negotiationCancellation ?? cancellationToken;

        try
        {
            connection = redirectEndpoint is null
                ? await _connector.ConnectOriginalAsync(
                    host,
                    port,
                    negotiationToken).ConfigureAwait(false)
                : await _connector.ConnectRedirectAsync(
                    redirectEndpoint,
                    negotiationToken).ConfigureAwait(false);
        }
        catch (TimeoutException exception)
        {
            ObserveConnection(null, PcpRelayConnectionPhase.Disconnected);
            return AttemptResult.FromRetryableFailure(
                exception,
                ChannelFaultStage.Connecting);
        }
        catch (SocketException exception)
        {
            ObserveConnection(null, PcpRelayConnectionPhase.Disconnected);
            return AttemptResult.FromRetryableFailure(
                exception,
                ChannelFaultStage.Connecting);
        }
        catch (IOException exception)
        {
            ObserveConnection(null, PcpRelayConnectionPhase.Disconnected);
            return AttemptResult.FromRetryableFailure(
                exception,
                ChannelFaultStage.Connecting);
        }
        catch
        {
            ObserveConnection(null, PcpRelayConnectionPhase.Disconnected);
            throw;
        }

        var connectedEndpoint = new PcpRelayHostEndpoint(
            connection.RemoteEndPoint.Address,
            connection.RemoteEndPoint.Port);

        using var observation = ObserveConnectionLifetime(connection);

        await using (IAsyncDisposable lifetime = _options.SmartRelay is { } smart
            ? new PcpSmartRelayTransportLifetime(connection, smart, () => Interlocked.Exchange(ref _smartCleanupFailed, 1)) : connection)
        {
            var pipeReader = PipeReader.Create(
                connection.TransportStream,
                new StreamPipeReaderOptions(
                    bufferSize: _options.StreamPipeBufferSize,
                    minimumReadSize: _options.StreamPipeMinimumReadSize,
                    leaveOpen: true));
            Exception? failure = null;
            PcpRelayHostEndpoint? acceptedEndpoint = null;
            Guid? acceptedSessionId = null;

            try
            {
                _statusTracker.TransitionTo(ChannelSessionState.Negotiating);
                if (_options.SmartRelay is not null) SmartState(PcpSmartRelayState.Negotiating);

                PcpRelayHandshakeResult handshake;

                try
                {
                    handshake = await PerformHandshakeAsync(
                        connection,
                        pipeReader,
                        host,
                        port,
                        _options.SmartRelay is not null ? _smartMedia?.Cursor ?? (_smartMedia?.Generation > 0 ? 0 : initialStreamPosition) : _statusTracker.Snapshot.StreamPosition ??
                            initialStreamPosition,
                        negotiationToken).ConfigureAwait(false);
                }
                catch (TimeoutException exception)
                {
                    return AttemptResult.FromRetryableFailure(
                        exception,
                        ChannelFaultStage.Negotiating, connectedEndpoint);
                }
                catch (IOException exception)
                {
                    return AttemptResult.FromRetryableFailure(
                        exception,
                        ChannelFaultStage.Negotiating, connectedEndpoint);
                }
                catch (PcpProtocolException exception)
                    when (exception.Error ==
                        PcpParseError.UnexpectedEndOfStream)
                {
                    return AttemptResult.FromRetryableFailure(
                        exception,
                        ChannelFaultStage.Negotiating, connectedEndpoint);
                }

                progress.ObserveHttpStatus(handshake.HttpStatusCode);

                if (handshake.Outcome != PcpCompatibilityOutcome.Accepted)
                {
                    return new AttemptResult(
                        handshake,
                        Stream: null,
                        RetryableFailure: null,
                        FailureStage: null,
                        ConnectedEndpoint: connectedEndpoint);
                }

                cancellationToken.ThrowIfCancellationRequested();
                acceptedEndpoint = redirectEndpoint is null
                    ? connectedEndpoint
                    : new(redirectEndpoint.Address, redirectEndpoint.Port);
                acceptedSessionId = handshake.RemotePeer?.SessionId;
                accepted?.Invoke(connectedEndpoint, acceptedSessionId);
                _peers?.RecordConnectionResult(acceptedEndpoint, succeeded: true, acceptedSessionId);
                using var trafficObservation = connection.ObservePcpSession();
                ObserveConnection(connection.ConnectionId, PcpRelayConnectionPhase.Connected);
                Volatile.Write(ref _observedLocalConnection, new(connection.ConnectionId,
                    new(handshake.RemotePeer?.SessionId, PcpLocalRelayEndpoint.Copy(new(connection.RemoteEndPoint.Address, connection.RemoteEndPoint.Port)))));
                _statusTracker.TransitionTo(ChannelSessionState.Receiving);
                _negotiation.TrySetResult(new(
                    PcpChannelSessionNegotiationOutcome.Accepted,
                    handshake.HttpStatusCode,
                    handshake.Outcome));

                var streamReader = new PcpChannelStreamReader(
                    pipeReader,
                    _stateAdapter,
                    countingConsumer,
                    _options.Stream,
                    completeReader: false,
                    initialPacketSequence: countingConsumer.PacketCount,
                    progress.ObserveChannelMessage,
                    hostObserved: _peers is null ? null : host => _peers.Observe(host,
                        new(PcpPeerSourceKind.UpstreamStream, connection.ConnectionId)),
                    broadcastHosts: _peers is null ? null : new(_peers.ChannelId, _peers.LocalSessionId,
                        host =>
                        {
                            var source = new PcpPeerSource(PcpPeerSourceKind.UpstreamStream, connection.ConnectionId);
                            _peers.ObserveReport(host, source);
                            if (_options.SmartRelay is not null)
                            {
                                _peers.Observe(host, source, recordReport: false);
                            }
                        }));

                try
                {
                    var stream = await ReadSmartStreamAsync(streamReader,
                        cancellationToken).ConfigureAwait(false);

                    return new AttemptResult(
                        handshake,
                        stream,
                        RetryableFailure: null,
                        FailureStage: null,
                        ConnectedEndpoint: connectedEndpoint,
                        ReachedAccepted: true);
                }
                catch (TimeoutException exception)
                {
                    return AttemptResult.FromRetryableFailure(
                        exception,
                        ChannelFaultStage.Receiving,
                        connectedEndpoint,
                        reachedAccepted: true);
                }
                catch (PcpChannelConsumerException exception) when (exception.InnerException is PcpSmartRelayDiscontinuityException)
                {
                    return AttemptResult.FromRetryableFailure(exception.InnerException, ChannelFaultStage.Receiving,
                        connectedEndpoint, reachedAccepted: true);
                }
                catch (IOException exception)
                {
                    return AttemptResult.FromRetryableFailure(
                        exception,
                        ChannelFaultStage.Receiving,
                        connectedEndpoint,
                        reachedAccepted: true);
                }
                catch (PcpProtocolException exception)
                    when (exception.Error ==
                        PcpParseError.UnexpectedEndOfStream)
                {
                    return AttemptResult.FromRetryableFailure(
                        exception,
                        ChannelFaultStage.Receiving,
                        connectedEndpoint,
                        reachedAccepted: true);
                }
            }
            catch (Exception exception)
            {
                failure = exception;
                throw;
            }
            finally
            {
                if (acceptedEndpoint is not null)
                {
                    _peers?.ClearReportMediaProgress(acceptedEndpoint, acceptedSessionId);
                }
                ObserveConnection(connection.ConnectionId, PcpRelayConnectionPhase.Closing);
                try
                {
                    await pipeReader.CompleteAsync(failure).ConfigureAwait(false);
                }
                catch when (failure is not null)
                {
                    // Preserve the primary session failure.
                }
            }
        }
    }

    private async ValueTask<PcpRelayHandshakeResult> PerformHandshakeAsync(
        TcpTransportConnection connection,
        PipeReader pipeReader,
        string host,
        int port,
        long streamPosition,
        CancellationToken cancellationToken)
    {
        using var timeoutSource = new CancellationTokenSource(
            _options.HandshakeTimeout);
        using var linkedSource =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                timeoutSource.Token);

        try
        {
            return await PcpRelayHandshakeClient.NegotiateAsync(
                connection,
                pipeReader,
                host,
                port,
                _statusTracker.Snapshot.ChannelId.Value,
                _statusTracker.Snapshot.SessionId.Value,
                streamPosition,
                _options.PcpVersion,
                _options.CreateHandshakeSettings(),
                linkedSource.Token,
                hostObserved: _peers is null ? null : host => _peers.Observe(host,
                    new(PcpPeerSourceKind.UpstreamHandshake, connection.ConnectionId))).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception)
            when (timeoutSource.IsCancellationRequested &&
                !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"The PCP relay handshake exceeded {_options.HandshakeTimeout}.",
                exception);
        }
    }

    private AttemptTarget? TrySelectNextRedirectTarget(
        ImmutableArray<PcpRelayRedirectPlanEntry> plan,
        ref int planIndex,
        ref int redirectAttemptCount,
        HashSet<PcpRelayHostEndpoint> attemptedEndpoints)
    {
        while (planIndex < plan.Length)
        {
            var entry = plan[planIndex++];
            var eligibility = PcpRelayRedirectPolicy.Evaluate(
                entry,
                redirectAttemptCount);
            if (!eligibility.IsEligible ||
                !attemptedEndpoints.Add(entry.Endpoint))
            {
                continue;
            }

            redirectAttemptCount = checked(redirectAttemptCount + 1);
            _statusTracker.TransitionTo(ChannelSessionState.Reconnecting);

            var endpoint = new IPEndPoint(
                entry.Endpoint.Address,
                entry.Endpoint.Port);
            return new AttemptTarget(
                entry.Endpoint.Address.ToString(),
                entry.Endpoint.Port,
                endpoint);
        }

        return null;
    }

    private bool CanReconnect(int reconnectCount)
    {
        return reconnectCount < _options.MaxReconnectAttempts;
    }

    private async Task PrepareReconnectAsync(
        CancellationToken cancellationToken)
    {
        _statusTracker.TransitionTo(ChannelSessionState.Reconnecting);

        if (_options.ReconnectDelay > TimeSpan.Zero)
        {
            await Task.Delay(
                _options.ReconnectDelay,
                cancellationToken).ConfigureAwait(false);
        }
    }
}
