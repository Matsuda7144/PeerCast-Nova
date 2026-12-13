using System.Runtime.ExceptionServices;

namespace PeerCast.Nova.Core.Recording;

public sealed partial class RecordingFileSink
{
    private sealed class ActiveRecording : IDisposable
    {
        private readonly RecordingSinkStartRequest startRequest;
        private readonly IRecordingSessionTerminalObserver? terminalObserver;
        private readonly TimeProvider observationTimeProvider;
        private readonly IRecordingDiagnosticObserver? diagnosticObserver;
        private RecordingTransformFailure transformFailure;
        private bool transformFailed;
        private DateTimeOffset? admissionObservedAtUtc;
        private readonly object gate = new();
        private readonly CancellationTokenSource stopping = new();
        private readonly TaskCompletionSource<Task<RecordingFileWriteOutcome>?>
            startCompletion = new(
                TaskCreationOptions.RunContinuationsAsynchronously);
        private Task<RecordingFileWriteOutcome>? writeTask;
        private RecordingLiveFileHandle? liveFileHandle;
        private RecordingFileWriteOutcome? writeOutcome;
        private RecordingFaultDescriptor? fault;
        private Exception? startFailure;
        private bool faulted;
        private bool stopRequested;
        private bool isDisposed;
        private bool terminalCommitted;
        private RecordingSinkStopAdmission? admission;
        private readonly TaskCompletionSource<RecordingSinkStopResult> stopCompletion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task? ownedStop;

        public RecordingSinkStopAdmission? Admission
        {
            get
            {
                lock (gate)
                {
                    return admission;
                }
            }
        }

        public RecordingSinkStopAdmissionResult RequestStopAdmission(CancellationToken token)
        {
            lock (gate)
            {
                if (token.IsCancellationRequested)
                {
                    return RecordingSinkStopAdmissionResult.NotAdmitted(
                        RecordingSinkStopNotAdmittedReason.CancelledBeforeAdmission);
                }

                if (terminalCommitted || isDisposed)
                {
                    return RecordingSinkStopAdmissionResult.NotAdmitted(
                        RecordingSinkStopNotAdmittedReason.AlreadyTerminal);
                }

                if (stopRequested)
                {
                    return RecordingSinkStopAdmissionResult.NotAdmitted(
                        RecordingSinkStopNotAdmittedReason.AlreadyStoppingByOtherOperation);
                }

                admission = new RecordingSinkStopAdmission(Session, stopCompletion.Task);
                // Linearization: the canonical receipt and irreversible effect
                // are committed under the same authority as terminal publication.
                stopRequested = true;
                return RecordingSinkStopAdmissionResult.Admitted(admission);
            }
        }

        public void StartOwnedStop(Func<Task> complete)
        {
            lock (gate)
            {
                ownedStop ??= Task.Run(async () =>
                {
                    try
                    {
                        await complete().ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        // Unexpected cleanup failure is not terminal proof.
                        // Keep the receipt pending and expose a bounded error.
                        admission!.RecordResolutionFault(exception);
                    }
                });
            }
        }

        public async Task<RecordingFaultDescriptor?> NotifyStopAsync()
        {
            try
            {
                await stopping.CancelAsync().ConfigureAwait(false);
                return null;
            }
            catch (Exception exception)
            {
                return RecordingFaultDescriptor.FromException(exception);
            }
        }

        public void PublishStopCompletion(RecordingSinkStopResult result) =>
            stopCompletion.TrySetResult(result);

        public ActiveRecording(
            RecordingSinkSession session,
            RecordingSinkStartRequest startRequest,
            IRecordingSessionTerminalObserver? terminalObserver,
            TimeProvider observationTimeProvider,
            IRecordingDiagnosticObserver? diagnosticObserver)
        {
            Session = session;
            this.startRequest = startRequest;
            this.terminalObserver = terminalObserver;
            this.observationTimeProvider = observationTimeProvider;
            this.diagnosticObserver = diagnosticObserver;
        }

        public RecordingSinkSession Session { get; }

        public CancellationToken StoppingToken => stopping.Token;

        public bool StopRequested
        {
            get
            {
                lock (gate)
                {
                    return stopRequested;
                }
            }
        }

        public RecordingLiveFileHandle? LiveFileHandle
        {
            get
            {
                lock (gate)
                {
                    return liveFileHandle;
                }
            }
        }

        public bool TryStart(
            Stream source,
            string path,
            RecordingLiveFileHandle? liveHandle = null)
        {
            ArgumentNullException.ThrowIfNull(source);
            ArgumentException.ThrowIfNullOrWhiteSpace(path);

            lock (gate)
            {
                if (isDisposed || stopRequested)
                {
                    return false;
                }

                if (writeTask is not null)
                {
                    throw new InvalidOperationException(
                        "The recording file session has already started.");
                }

                // Only a writer admitted here produces a terminal history fact.
                // Source acquisition failures/cancellations remain start attempts.
                if (terminalObserver is not null)
                {
                    try
                    {
                        admissionObservedAtUtc = observationTimeProvider.GetUtcNow();
                    }
                    catch (Exception)
                    {
                        ReportPublicationFailure();
                    }
                }

                liveFileHandle = liveHandle;
                ObserveDiagnostic(RecordingDiagnosticEventKind.WriterAdmitted);
                writeTask = RunAsync(
                    source,
                    path,
                    liveHandle);
                startCompletion.TrySetResult(writeTask);
                return true;
            }
        }

        public void CompleteStartWithoutWrite()
        {
            lock (gate)
            {
                if (writeTask is null)
                {
                    terminalCommitted = true;
                    startCompletion.TrySetResult(null);
                }
            }
        }

        public void CompleteStartFailure(Exception exception)
        {
            ArgumentNullException.ThrowIfNull(exception);

            lock (gate)
            {
                if (writeTask is null)
                {
                    terminalCommitted = true;
                    startFailure = exception;
                    fault = RecordingFaultDescriptor.FromException(exception);
                    startCompletion.TrySetResult(null);
                }
            }
        }

        public void RequestStop()
        {
            lock (gate)
            {
                if (isDisposed || admission is not null)
                {
                    return;
                }

                stopRequested = true;
            }

            try
            {
                stopping.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // A concurrent completion may dispose the token source.
            }
        }

        public async ValueTask WaitForCompletionAsync(
            CancellationToken cancellationToken)
        {
            var task = await startCompletion.Task.WaitAsync(
                cancellationToken).ConfigureAwait(false);

            if (task is null)
            {
                Exception? failure;

                lock (gate)
                {
                    failure = startFailure;
                }

                if (failure is not null)
                {
                    ExceptionDispatchInfo.Capture(failure).Throw();
                }

                return;
            }

            _ = await task.WaitAsync(
                cancellationToken).ConfigureAwait(false);
        }

        public RecordingFileSinkSessionStatus GetStatus()
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(
                    isDisposed,
                    this);

                if (writeTask is null)
                {
                    return new RecordingFileSinkSessionStatus(
                        Session,
                        RecordingFileSinkSessionStatusKind.Starting,
                        writeResult: null);
                }

                if (!writeTask.IsCompleted)
                {
                    return new RecordingFileSinkSessionStatus(
                        Session,
                        RecordingFileSinkSessionStatusKind.Writing,
                        writeResult: null);
                }

                if (faulted)
                {
                    return new RecordingFileSinkSessionStatus(
                        Session,
                        RecordingFileSinkSessionStatusKind.Faulted,
                        writeResult: null,
                        fault);
                }

                if (writeOutcome?.IsNoDecodableVideoStart == true)
                {
                    return new RecordingFileSinkSessionStatus(
                        Session,
                        RecordingFileSinkSessionStatusKind.NoDecodableVideoStart,
                        writeResult: null);
                }

                return new RecordingFileSinkSessionStatus(
                    Session,
                    RecordingFileSinkSessionStatusKind.Completed,
                    writeOutcome?.WriteResult);
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (isDisposed)
                {
                    return;
                }

                isDisposed = true;
            }

            stopping.Dispose();
        }

        public RecordingFaultDescriptor? GetFault()
        {
            lock (gate)
            {
                return fault;
            }
        }

        public bool NoDecodableVideoStart
        {
            get
            {
                lock (gate)
                {
                    return writeOutcome?.IsNoDecodableVideoStart == true;
                }
            }
        }

        private async Task<RecordingFileWriteOutcome> RunAsync(
            Stream source,
            string path,
            RecordingLiveFileHandle? liveHandle)
        {
            try
            {
                await using (source.ConfigureAwait(false))
                {
                    var result = await RecordingStreamFileWriter.WriteForFileSinkAsync(
                        source,
                        path,
                        (stage, exception) =>
                        {
                            lock (gate)
                            {
                                fault = RecordingFaultDescriptor.FromException(
                                    stage,
                                    exception);
                                if (diagnosticObserver is not null && exception is RecordingStreamTransformException transformException)
                                {
                                    transformFailure = transformException.Diagnostic;
                                    transformFailed = true;
                                    ObserveDiagnostic(RecordingDiagnosticEventKind.TransformFailed);
                                }
                            }
                        },
                        stopping.Token,
                        liveHandle).ConfigureAwait(false);

                    lock (gate)
                    {
                        writeOutcome = result;
                    }

                    return result;
                }
            }
            catch (Exception exception)
            {
                lock (gate)
                {
                    faulted = true;
                    fault ??= RecordingFaultDescriptor.FromException(exception);
                }

                throw;
            }
            finally
            {
                // RunAsync's await-using has disposed the source before this
                // publication. Admission races this marker under the same gate.
                lock (gate)
                {
                    terminalCommitted = true;
                }

                PublishTerminalFact();
                ObserveDiagnostic(RecordingDiagnosticEventKind.Terminal);
            }
        }

        private void ObserveDiagnostic(RecordingDiagnosticEventKind kind)
        {
            if (diagnosticObserver is null)
                return;

            // Session is the existing sink-owned identity, even if Start has
            // not returned yet. Diagnostics never participate in History.
            var diagnostic = new RecordingDiagnosticEvent(
                Session.SessionId.Value,
                kind,
                transformFailure.Phase,
                transformFailure.Site,
                transformFailure.Reason,
                fault?.Stage ?? RecordingFailureStage.Unknown,
                transformFailed ? RecordingDiagnosticExceptionType.RecordingStreamTransformException : RecordingDiagnosticExceptionType.Unknown,
                kind == RecordingDiagnosticEventKind.Terminal
                    ? faulted ? RecordingSinkSessionLifecycleKind.Faulted
                        : writeOutcome?.IsNoDecodableVideoStart == true ? RecordingSinkSessionLifecycleKind.NoDecodableVideoStart
                        : RecordingSinkSessionLifecycleKind.Completed
                    : null);
            try
            {
                _ = diagnosticObserver.TryObserve(in diagnostic);
            }
            catch (Exception)
            {
                // Optional evidence must never replace a writer exception,
                // delay cleanup, or change the terminal outcome.
            }
        }

        private void PublishTerminalFact()
        {
            if (terminalObserver is null)
            {
                return;
            }

            try
            {
                if (admissionObservedAtUtc is not { } admittedAt)
                {
                    // The observation clock failed at admission. The gap was
                    // reported then; never invent an admission timestamp.
                    return;
                }

                // The writer task does not finish (and cleanup cannot remove it)
                // until this bounded application capture has completed.
                // All facts are self-contained, even if Start has not returned.
                var kind = faulted
                    ? RecordingSinkSessionLifecycleKind.Faulted
                    : writeOutcome?.IsNoDecodableVideoStart == true
                        ? RecordingSinkSessionLifecycleKind.NoDecodableVideoStart
                        : RecordingSinkSessionLifecycleKind.Completed;
                var metadata = startRequest.Candidate.Metadata;
                terminalObserver.ObserveTerminal(new RecordingSessionTerminalFact(
                    Session,
                    metadata.Name,
                    metadata.StreamType,
                    metadata.StreamExtension,
                    admittedAt,
                    observationTimeProvider.GetUtcNow(),
                    kind,
                    writeOutcome?.WriteResult,
                    faulted ? fault : null));
            }
            catch (Exception)
            {
                ReportPublicationFailure();
            }
        }

        private void ReportPublicationFailure()
        {
            try
            {
                terminalObserver?.RecordPublicationFailure();
            }
            catch (Exception)
            {
                // Even a broken secondary failure reporter cannot replace EOF,
                // successful Stop, or the original recorder fault.
            }
        }
    }
}
