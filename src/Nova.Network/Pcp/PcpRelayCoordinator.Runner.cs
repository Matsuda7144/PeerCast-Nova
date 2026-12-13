using PeerCast.Nova.Core.Channels;

namespace PeerCast.Nova.Network.Pcp;

public sealed partial class PcpRelayCoordinator
{
    private async Task<PcpRelayCoordinatorResult> RunCoreAsync(
        string upstreamHost,
        int upstreamPort,
        long initialStreamPosition,
        CancellationToken callerCancellationToken)
    {
        using var cancellationRegistration =
            callerCancellationToken.Register(CancelFromCaller);

        Task<PcpChannelSessionResult>? upstreamTask = null;
        Task<PcpDownstreamRelayServerResult>? downstreamTask = null;
        PcpChannelSessionResult? upstreamResult = null;
        PcpDownstreamRelayServerResult? downstreamResult = null;
        var upstreamObserved = false;
        var downstreamObserved = false;
        var upstreamFailed = false;
        var downstreamFailed = false;
        var downstreamCompletedFirst = false;
        var internalFailure = false;
        var shutdownCompleted = true;
        var drainOutcome = PcpRelayDrainOutcome.NotRequired;

        try
        {
            if (!_stopSource.IsCancellationRequested)
            {
                try
                {
                    downstreamTask = _downstreamServer.RunAsync(
                        CancellationToken.None);
                }
                catch (Exception)
                {
                    downstreamFailed = true;
                    _readinessSource.TrySetResult(
                        PcpRelayCoordinatorReadinessOutcome.Failed);
                }
            }

            if (downstreamTask is not null &&
                !_stopSource.IsCancellationRequested)
            {
                try
                {
                    upstreamTask = _upstreamSession.RunAsync(
                        upstreamHost,
                        upstreamPort,
                        initialStreamPosition,
                        CancellationToken.None);

                    if (!_stopSource.IsCancellationRequested)
                    {
                        StartRecordingSourcePublication();
                        _readinessSource.TrySetResult(
                            PcpRelayCoordinatorReadinessOutcome.Ready);
                    }
                }
                catch (Exception)
                {
                    upstreamFailed = true;
                }
            }

            if (upstreamTask is not null && downstreamTask is not null)
            {
                var first = await Task.WhenAny(
                    upstreamTask,
                    downstreamTask).ConfigureAwait(false);

                if (ReferenceEquals(first, upstreamTask))
                {
                    RemoveRecordingSourceRegistration();
                    var observation = await ObserveUpstreamAsync(
                        upstreamTask).ConfigureAwait(false);
                    upstreamResult = observation.Result;
                    upstreamFailed = observation.Failed;
                    upstreamObserved = true;

                    if (!_stopSource.IsCancellationRequested)
                    {
                        try
                        {
                            drainOutcome = await _fanout.WaitForIdleAsync(
                                _drainTimeout,
                                _stopSource.Token).ConfigureAwait(false)
                                    ? PcpRelayDrainOutcome.Completed
                                    : PcpRelayDrainOutcome.TimedOut;
                        }
                        catch (OperationCanceledException)
                            when (_stopSource.IsCancellationRequested)
                        {
                            drainOutcome = PcpRelayDrainOutcome.Canceled;
                        }
                        catch (Exception)
                        {
                            internalFailure = true;
                        }
                    }

                    RequestDownstreamStopBestEffort();
                }
                else
                {
                    RemoveRecordingSourceRegistration();
                    downstreamCompletedFirst = true;
                    var observation = await ObserveDownstreamAsync(
                        downstreamTask).ConfigureAwait(false);
                    downstreamResult = observation.Result;
                    downstreamFailed = observation.Failed;
                    downstreamObserved = true;
                    RequestUpstreamStopBestEffort();
                }
            }
        }
        catch (Exception)
        {
            internalFailure = true;
        }
        finally
        {
            CloseConsumerLeaseAdmission();
            RemoveRecordingSourceRegistration();
            _readinessSource.TrySetResult(
                _stopSource.IsCancellationRequested
                    ? PcpRelayCoordinatorReadinessOutcome.Stopped
                    : PcpRelayCoordinatorReadinessOutcome.Failed);
            RequestOwnedStopBestEffort();

            if (upstreamTask is null)
            {
                try
                {
                    await _upstreamSession.StopAsync(
                        CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    shutdownCompleted = false;
                }
            }
            else if (!upstreamObserved)
            {
                var observation = await ObserveUpstreamAsync(
                    upstreamTask).ConfigureAwait(false);
                upstreamResult = observation.Result;
                upstreamFailed |= observation.Failed;
            }

            if (downstreamTask is null)
            {
                try
                {
                    await _downstreamServer.StopAsync(
                        CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    shutdownCompleted = false;
                }
            }
            else if (!downstreamObserved)
            {
                var observation = await ObserveDownstreamAsync(
                    downstreamTask).ConfigureAwait(false);
                downstreamResult = observation.Result;
                downstreamFailed |= observation.Failed;
            }

            var recordingDrainCompleted =
                drainOutcome == PcpRelayDrainOutcome.Completed;

            if (!recordingDrainCompleted)
            {
                try
                {
                    recordingDrainCompleted = await _fanout.WaitForIdleAsync(
                        _drainTimeout,
                        CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    recordingDrainCompleted = false;
                }
            }

            var hasNonRemoteEndFault =
                _statusTracker.Snapshot.Fault is
                {
                    Category: not ChannelFaultCategory.RemoteEnded,
                };

            var recordingTerminalFault =
                !recordingDrainCompleted ||
                upstreamFailed ||
                downstreamFailed ||
                (downstreamCompletedFirst &&
                    Volatile.Read(ref _stopRequested) == 0 &&
                    Volatile.Read(ref _callerCanceled) == 0) ||
                internalFailure ||
                hasNonRemoteEndFault
                    ? new IOException(
                        recordingDrainCompleted
                            ? "The channel owner ended with a terminal fault."
                            : "The channel owner stopped before recording packets drained.")
                    : null;

            try
            {
                await _recordingSourceLeaseFactory.CompleteAsync(
                    recordingTerminalFault).ConfigureAwait(false);
            }
            catch (Exception)
            {
                shutdownCompleted = false;
            }

            try
            {
                await _fanout.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                shutdownCompleted = false;
            }

            if (downstreamResult?.Snapshot.CleanupIncompleteCount > 0)
            {
                shutdownCompleted = false;
            }
            if (_upstreamSession.SmartRelayEnabled && (!_upstreamSession.SmartRelayCleanupConfirmed ||
                _fanout.Evidence.RemainingChildCount != 0 || _fanout.Evidence.CleanupFailedChildCount != 0))
                shutdownCompleted = false;

            lock (_gate)
            {
                _state = PcpRelayCoordinatorState.Stopped;
            }
        }

        var endReason = DetermineEndReason(
            upstreamResult,
            downstreamResult,
            upstreamFailed,
            downstreamFailed,
            downstreamCompletedFirst,
            internalFailure);

        return new PcpRelayCoordinatorResult(
            endReason,
            drainOutcome,
            _ingress.Snapshot,
            upstreamResult,
            downstreamResult,
            shutdownCompleted);
    }

    private PcpRelayCoordinatorEndReason DetermineEndReason(
        PcpChannelSessionResult? upstreamResult,
        PcpDownstreamRelayServerResult? downstreamResult,
        bool upstreamFailed,
        bool downstreamFailed,
        bool downstreamCompletedFirst,
        bool internalFailure)
    {
        if (Volatile.Read(ref _callerCanceled) != 0)
        {
            return PcpRelayCoordinatorEndReason.CallerCanceled;
        }

        if (Volatile.Read(ref _stopRequested) != 0)
        {
            return PcpRelayCoordinatorEndReason.Stopped;
        }

        if (internalFailure)
        {
            return PcpRelayCoordinatorEndReason.InternalFailure;
        }

        if (downstreamFailed ||
            downstreamCompletedFirst ||
            downstreamResult?.EndReason ==
                PcpDownstreamRelayServerEndReason.AcceptFailed ||
            downstreamResult?.Snapshot.InternalFailureCount > 0)
        {
            return PcpRelayCoordinatorEndReason.DownstreamFailed;
        }

        if (upstreamFailed || upstreamResult is null)
        {
            return PcpRelayCoordinatorEndReason.UpstreamFailed;
        }

        return PcpRelayCoordinatorEndReason.UpstreamEnded;
    }

    private void CancelFromCaller()
    {
        CloseConsumerLeaseAdmission();
        RemoveRecordingSourceRegistration();
        Interlocked.Exchange(ref _callerCanceled, 1);
        _readinessSource.TrySetResult(
            PcpRelayCoordinatorReadinessOutcome.Stopped);
        SetStoppingState();
        CancelBestEffort(_stopSource);
        RequestOwnedStopBestEffort();
    }

    private void StartRecordingSourcePublication()
    {
        lock (_gate)
        {
            _recordingSourceLeaseFactory.StartAccepting();

            if (_recordingSourceLeaseRegistry is null)
            {
                return;
            }

            try
            {
                _recordingSourceRegistration =
                    _recordingSourceLeaseRegistry.Register(
                        _statusTracker.Snapshot.ChannelId,
                        _recordingSourceLeaseFactory);
            }
            catch (InvalidOperationException)
            {
                // Recording is optional; registry capacity must not stop the
                // existing PCP relay owner.
                _recordingSourceLeaseFactory.StopAccepting();
            }
        }
    }

    private void RemoveRecordingSourceRegistration()
    {
        lock (_gate)
        {
            _recordingSourceLeaseFactory.StopAccepting();
            var registration = _recordingSourceRegistration;
            _recordingSourceRegistration = null;
            registration?.Dispose();
        }
    }

    private void SetStoppingState()
    {
        lock (_gate)
        {
            if (_state == PcpRelayCoordinatorState.Running)
            {
                _state = PcpRelayCoordinatorState.Stopping;
            }
        }
    }

    private void RequestOwnedStopBestEffort()
    {
        RequestUpstreamStopBestEffort();
        RequestDownstreamStopBestEffort();
    }

    private void RequestUpstreamStopBestEffort()
    {
        try
        {
            _upstreamSession.RequestStop();
        }
        catch (ObjectDisposedException)
        {
            // Coordinator disposal already owns the completed shutdown.
        }
    }

    private void RequestDownstreamStopBestEffort()
    {
        try
        {
            _downstreamServer.RequestStop();
        }
        catch (ObjectDisposedException)
        {
            // Coordinator disposal already owns the completed shutdown.
        }
    }

    private async Task StopUnstartedOwnedAsync(
        CancellationToken cancellationToken)
    {
        await _upstreamSession.StopAsync(
            cancellationToken).ConfigureAwait(false);
        await _downstreamServer.StopAsync(
            cancellationToken).ConfigureAwait(false);
        await _fanout.DisposeAsync().AsTask().WaitAsync(
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<UpstreamObservation> ObserveUpstreamAsync(
        Task<PcpChannelSessionResult> task)
    {
        try
        {
            return new UpstreamObservation(
                await task.ConfigureAwait(false),
                Failed: false);
        }
        catch (Exception)
        {
            return new UpstreamObservation(Result: null, Failed: true);
        }
    }

    private static async Task<DownstreamObservation> ObserveDownstreamAsync(
        Task<PcpDownstreamRelayServerResult> task)
    {
        try
        {
            return new DownstreamObservation(
                await task.ConfigureAwait(false),
                Failed: false);
        }
        catch (Exception)
        {
            return new DownstreamObservation(Result: null, Failed: true);
        }
    }

    private static void CancelBestEffort(CancellationTokenSource source)
    {
        try
        {
            source.Cancel();
        }
        catch (AggregateException)
        {
            // A cancellation callback cannot change coordinator ownership.
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposed) != 0,
            this);
    }

    private sealed record UpstreamObservation(
        PcpChannelSessionResult? Result,
        bool Failed);

    private sealed record DownstreamObservation(
        PcpDownstreamRelayServerResult? Result,
        bool Failed);
}
