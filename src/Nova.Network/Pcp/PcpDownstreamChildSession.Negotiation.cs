using System.Buffers;
using System.IO.Pipelines;
using System.Net.Sockets;
using PeerCast.Nova.Protocol.Pcp;

namespace PeerCast.Nova.Network.Pcp;

public sealed partial class PcpDownstreamChildSession
{
    private async Task<PcpDownstreamChildResult> RunCoreAsync(
        CancellationToken cancellationToken)
    {
        using var operationSource =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _lifetimeSource.Token);
        _operationToken = operationSource.Token;

        var pipeReader = _borrowedPipeReader ?? PipeReader.Create(
            _connection.TransportStream,
            new StreamPipeReaderOptions(
                bufferSize: _options.PipeBufferSize,
                minimumReadSize: _options.PipeMinimumReadSize,
                leaveOpen: true));

        await using var atomReader = new PcpAtomPipeMessageReader(
            pipeReader,
            _wanIngress is null ? _options.CreateControlLimits() : new PcpProtocolLimits { MaxContentLength = 4096, MaxChildCount = 32, MaxNestingDepth = 4 },
            _wanIngress is null ? _options.MaxControlAtomBytes : 4096);

        PcpDownstreamChildEndReason endReason;
        var cleanupCompleted = true;

        try
        {
            endReason = await NegotiateAndMonitorAsync(
                pipeReader,
                atomReader,
                operationSource).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (operationSource.IsCancellationRequested)
        {
            endReason = PcpDownstreamChildEndReason.Stopped;
        }
        catch (OperationCanceledException)
        {
            endReason = PcpDownstreamChildEndReason.HandshakeTimedOut;
        }
        catch (TimeoutException)
        {
            endReason = PcpDownstreamChildEndReason.WriteTimedOut;
        }
        catch (PcpPacingLimitException)
        {
            endReason = PcpDownstreamChildEndReason.PacingLimited;
        }
        catch (PcpProtocolException exception)
            when (exception.Error == PcpParseError.UnexpectedEndOfStream)
        {
            endReason = PcpDownstreamChildEndReason.ConnectionEnded;
        }
        catch (PcpProtocolException)
        {
            endReason = PcpDownstreamChildEndReason.ProtocolRejected;
        }
        catch (EndOfStreamException)
        {
            endReason = PcpDownstreamChildEndReason.ConnectionEnded;
        }
        catch (InvalidDataException) when (_wanIngress is not null || _isPushSession)
        {
            endReason = PcpDownstreamChildEndReason.ProtocolRejected;
        }
        catch (IOException)
        {
            endReason = PcpDownstreamChildEndReason.ConnectionEnded;
        }
        catch (SocketException)
        {
            endReason = PcpDownstreamChildEndReason.ConnectionEnded;
        }
        finally
        {
            try
            {
                Volatile.Write(ref _observationClosing, 1);
                Interlocked.Exchange(ref _relayActive, 0);
                _handshakeReady.TrySetCanceled(operationSource.Token);
                CancelBestEffort(operationSource);

                var stopped = true;
                if (_registration is not null)
                {
                    stopped = await _registration.StopAsync(
                        CancellationToken.None)
                        .ConfigureAwait(false);
                }

                if (_ownsTransport)
                {
                    try
                    {
                        await pipeReader.CompleteAsync().ConfigureAwait(false);
                    }
                    finally
                    {
                        await _connection.DisposeAsync().ConfigureAwait(false);
                    }
                }

                if (!stopped && _registration is not null)
                {
                    cleanupCompleted = await _registration.StopAsync(
                        CancellationToken.None).ConfigureAwait(false);
                }
            }
            finally
            {
                var reservation = Interlocked.Exchange(ref _admissionReservation, null);
                if (reservation is not null)
                    _admissionCleanup = ReleaseAdmissionAfterCleanupAsync(
                        reservation, _connection.CleanupCompletion,
                        _registration?.Completion ?? Task.CompletedTask);
                if (_pingWrite is { } pingWrite)
                    _admissionCleanup = ObservePingCleanupAsync(pingWrite, _connection.CleanupCompletion);
                if (Interlocked.Exchange(ref _peerLease, null) is { } peerLease)
                    _admissionCleanup = ReleasePeerAfterCleanupAsync(
                        peerLease, _connection.CleanupCompletion, _admissionCleanup);
            }
        }

        var snapshot = _registration?.Snapshot;
        // Callback success is separate from actual worker/transport termination
        // and the existing reservation-release proof chain.
        cleanupCompleted &= snapshot?.CleanupFailed != true;
        cleanupCompleted &= _pingWrite?.IsCompleted != false;
        return new PcpDownstreamChildResult(
            endReason,
            _httpStatusCode == 0 ? null : _httpStatusCode,
            Volatile.Read(ref _handshakeAccepted) != 0,
            cleanupCompleted,
            snapshot?.DeliveredPacketCount ?? 0,
            snapshot?.DeliveredByteCount ?? 0,
            snapshot?.DiscardedPacketCount ?? 0,
            snapshot?.DiscardedByteCount ?? 0)
        {
            Quit = _remoteQuit,
            Traffic = _traffic?.Snapshot,
            TrafficFinal = _connection.CleanupCompletion.IsCompletedSuccessfully &&
                (_registration?.Completion.IsCompleted ?? true) && _pingWrite?.IsCompleted != false,
        };
    }

    private async Task<PcpDownstreamChildEndReason>
        NegotiateAndMonitorAsync(
            PipeReader pipeReader,
            PcpAtomPipeMessageReader atomReader,
            CancellationTokenSource operationSource)
    {
        using var handshakeTimeoutSource = new CancellationTokenSource(
            _wanIngress?.Remaining(_options.HandshakeTimeout) ?? _options.HandshakeTimeout,
            _wanIngress?.Clock ?? TimeProvider.System);
        using var handshakeSource =
            CancellationTokenSource.CreateLinkedTokenSource(
                operationSource.Token,
                handshakeTimeoutSource.Token);
        var handshakeToken = handshakeSource.Token;

        if (_wanIngress is { } ingress && _preRoutedRequest is null)
        {
            using var identify = new CancellationTokenSource(ingress.Remaining(ingress.IdentificationTimeout), ingress.Clock);
            using var identifyLinked = CancellationTokenSource.CreateLinkedTokenSource(handshakeToken, identify.Token);
            if (await PcpWanProtocolIngress.IsDirectPcpAsync(pipeReader, identifyLinked.Token).ConfigureAwait(false))
                return await PcpWanProtocolIngress.RunPingAsync(atomReader, _localSessionId, ingress,
                    WritePingAsync, operationSource.Token).ConfigureAwait(false);
        }

        var isDirectPcp = false;
        PcpDownstreamRelayRequest relayRequest;

        if (_isPushSession)
        {
            isDirectPcp = await PcpWanProtocolIngress.IsDirectPcpAsync(pipeReader, handshakeToken).ConfigureAwait(false);
        }

        if (isDirectPcp)
        {
            relayRequest = new PcpDownstreamRelayRequest(_channelId.Value, 0);
        }
        else if (_preRoutedRequest is null)
        {
            PcpDownstreamRelayRequestValidation validation;

            try
            {
                validation = await PcpDownstreamRelayRequestReader.ReadAsync(
                    pipeReader,
                    _options.MaxHttpHeaderBytes,
                    _options.PcpVersion,
                    handshakeToken).ConfigureAwait(false);
            }
            catch (InvalidDataException)
            {
                _httpStatusCode = 400;
                await TryWriteControlAsync(
                    PcpDownstreamHttpResponse.CreateRejection(
                        400,
                        _options.UserAgent),
                    operationSource.Token).ConfigureAwait(false);
                return PcpDownstreamChildEndReason.ProtocolRejected;
            }

            if (!validation.IsAccepted || validation.Request is null)
            {
                _httpStatusCode = validation.StatusCode;
                await WriteControlAsync(
                    PcpDownstreamHttpResponse.CreateRejection(
                        validation.StatusCode,
                        _options.UserAgent),
                    handshakeToken).ConfigureAwait(false);
                return PcpDownstreamChildEndReason.ProtocolRejected;
            }

            relayRequest = validation.Request;
        }
        else
        {
            relayRequest = _preRoutedRequest;
        }

        if (relayRequest.ChannelId != _channelId.Value)
        {
            _httpStatusCode = 404;
            await WriteControlAsync(
                PcpDownstreamHttpResponse.CreateRejection(
                    404,
                    _options.UserAgent),
                handshakeToken).ConfigureAwait(false);
            return PcpDownstreamChildEndReason.ProtocolRejected;
        }

        // Request format and ChannelId are already validated. A remote loopback
        // address is still a PCP relay role, not an internal media consumer.
        Volatile.Write(ref _identifiedRelay, 1);
        if (_childAdmission?.IsClosed == true)
        {
            if (isDirectPcp)
            {
                _httpStatusCode = 503;
                await TryWriteControlAsync(EncodeQuitOnly(), operationSource.Token).ConfigureAwait(false);
                return PcpDownstreamChildEndReason.AdmissionClosed;
            }

            return await RejectClosedAdmissionAsync(handshakeToken).ConfigureAwait(false);
        }
        if (_quiescenceObserver is not null)
            await _quiescenceObserver.ObserveAsync(PcpRelayQuiescencePoint.BeforeReserve).ConfigureAwait(false);
        var policyAccepted = _admission is null ||
            _admission.TryReserve(_connection.ConnectionId, out _admissionReservation, handshakeToken);
        if (policyAccepted && _quiescenceObserver is not null)
            await _quiescenceObserver.ObserveAsync(PcpRelayQuiescencePoint.AfterReserve).ConfigureAwait(false);
        PcpRelayChildRegistration? registration = null;
        var registered = policyAccepted && (_childAdmission is null
            ? _fanout.TryAddChild(this, out registration)
            : _childAdmission.TryAddChild(_fanout, this, out registration));
        if (!registered)
        {
            if (_childAdmission?.IsClosed == true)
            {
                if (isDirectPcp)
                {
                    _httpStatusCode = 503;
                    await TryWriteControlAsync(EncodeQuitOnly(), operationSource.Token).ConfigureAwait(false);
                    return PcpDownstreamChildEndReason.AdmissionClosed;
                }

                return await RejectClosedAdmissionAsync(handshakeToken).ConfigureAwait(false);
            }
            _httpStatusCode = 503;
            if (!isDirectPcp)
            {
                await WriteControlAsync(
                    PcpDownstreamHttpResponse.CreatePcp(
                        503,
                        _options.UserAgent,
                        _options.PcpVersion,
                        relayRequest.StreamPosition),
                    handshakeToken).ConfigureAwait(false);
            }

            var heloResult = await ReadAndValidateHeloAsync(
                atomReader,
                handshakeToken).ConfigureAwait(false);
            if (heloResult != PcpDownstreamChildEndReason.Stopped)
            {
                return heloResult;
            }

            await WriteControlAsync(
                EncodeHandshakeReply(accepted: false),
                handshakeToken).ConfigureAwait(false);
            return PcpDownstreamChildEndReason.RelayFull;
        }

        _registration = registration ?? throw new InvalidOperationException("Missing admitted relay child.");
        _httpStatusCode = 200;

        if (!isDirectPcp)
        {
            await WriteControlAsync(
                PcpDownstreamHttpResponse.CreatePcp(
                    200,
                    _options.UserAgent,
                    _options.PcpVersion,
                    relayRequest.StreamPosition),
                handshakeToken).ConfigureAwait(false);
        }

        var heloEndReason = await ReadAndValidateHeloAsync(
            atomReader,
            handshakeToken).ConfigureAwait(false);
        if (heloEndReason != PcpDownstreamChildEndReason.Stopped)
        {
            if (heloEndReason ==
                PcpDownstreamChildEndReason.ProtocolRejected)
            {
                await TryWriteControlAsync(
                    EncodeQuitOnly(),
                    operationSource.Token).ConfigureAwait(false);
            }

            return heloEndReason;
        }

        if (_peers is not null && _remotePeer is not null)
            _peerLease = _peers.TrackDownstream(_connection.ConnectionId, _remotePeer);
        await WriteControlAsync(
            EncodeHandshakeReply(accepted: true),
            handshakeToken).ConfigureAwait(false);

        // Media workers wait on _handshakeReady. Complete the immutable
        // generation's control information first, using existing write deadlines.
        if (_liveMetadata is not null)
        {
            var (version, payload) = _liveMetadata.Current;
            if (!payload.IsEmpty)
            {
                await WriteControlAsync(payload, handshakeToken, _packetWriter).ConfigureAwait(false);
            }

            _sentMetadataVersion = version;
        }
        else if (!_initialMetadata.IsEmpty)
        {
            await WriteControlAsync(_initialMetadata, handshakeToken, _packetWriter).ConfigureAwait(false);
        }

        using var trafficObservation = _connection.ObservePcpSession();
        Interlocked.Exchange(ref _handshakeAccepted, 1);
        Interlocked.Exchange(ref _relayActive, 1);
        _wanIngress?.Handshaken();
        _handshakeReady.TrySetResult();
        handshakeTimeoutSource.CancelAfter(Timeout.InfiniteTimeSpan);

        var monitorTask = MonitorRemoteControlAsync(
            atomReader,
            operationSource.Token);
        var completionTask = _registration.Completion;
        var cancellationTask = Task.Delay(
            Timeout.InfiniteTimeSpan,
            operationSource.Token);

        var completed = await Task.WhenAny(
            monitorTask,
            completionTask,
            cancellationTask).ConfigureAwait(false);

        if (completed == completionTask)
        {
            if (_registration.Snapshot.EndReason == PcpRelayChildEndReason.UpstreamChanged &&
                Volatile.Read(ref _packetWriteIncomplete) == 0)
            {
                // Never append a control atom to a canceled partial media atom.
                // In that case transport close is the only safe terminal signal.
                var quit = new ArrayBufferWriter<byte>();
                PcpAtomTreeCodec.Write(quit, PcpQuitCodec.Create(PcpQuitCodec.UnavailableCode));
                await TryWriteControlAsync(quit.WrittenMemory, operationSource.Token).ConfigureAwait(false);
            }
            var result = MapRegistrationEndReason(_registration.Snapshot);
            CancelBestEffort(operationSource);
            await IgnoreExpectedCancellationAsync(monitorTask)
                .ConfigureAwait(false);
            return result;
        }

        if (completed == monitorTask)
        {
            var result = await monitorTask.ConfigureAwait(false);
            CancelBestEffort(operationSource);
            return result;
        }

        operationSource.Token.ThrowIfCancellationRequested();
        throw new InvalidOperationException(
            "The downstream cancellation task completed unexpectedly.");
    }
}
