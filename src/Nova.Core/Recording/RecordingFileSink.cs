using System.Runtime.CompilerServices;
using PeerCast.Nova.Core.Channels;

namespace PeerCast.Nova.Core.Recording;

/// <summary>
/// Concrete recorder backend that writes injected readable streams into
/// injected file paths. It has no PCP, playback, GUI, or default-path policy.
/// </summary>
public sealed partial class RecordingFileSink :
    IRecordingStopAdmissionSink,
    IRecordingSinkSessionMonitor
{
    public const int DefaultMaximumActiveSessionCount = 4096;

    private readonly object gate = new();
    private readonly IRecordingStreamSourceProvider sourceProvider;
    private readonly IRecordingFilePathProvider pathProvider;
    private readonly int maximumActiveSessionCount;
    private readonly IRecordingSessionTerminalObserver? terminalObserver;
    private readonly TimeProvider observationTimeProvider;
    private readonly IRecordingDiagnosticObserver? diagnosticObserver;
    private readonly Dictionary<ChannelId, ActiveRecording> activeByChannel = [];
    // Canonical session references keep recovery available even when immediate
    // completion removes the active dictionary entry. No permanent history.
    private readonly ConditionalWeakTable<RecordingSinkSession, RecordingSinkStopAdmission>
        stopAdmissions = new();

    public RecordingSinkStopAdmissionResult RequestStopAdmission(
        RecordingSinkStopRequest request,
        CancellationToken admissionToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ActiveRecording? active;
        RecordingSinkStopAdmissionResult result;
        lock (gate)
        {
            if (admissionToken.IsCancellationRequested)
            {
                return RecordingSinkStopAdmissionResult.NotAdmitted(
                    RecordingSinkStopNotAdmittedReason.CancelledBeforeAdmission);
            }

            if (!activeByChannel.TryGetValue(request.Session.ChannelId, out active) ||
                active.Session.SessionId != request.Session.SessionId)
            {
                return RecordingSinkStopAdmissionResult.NotAdmitted(
                    RecordingSinkStopNotAdmittedReason.Unavailable);
            }

            result = active.RequestStopAdmission(admissionToken);
            if (result.Admission is { } receipt)
            {
                stopAdmissions.Add(active.Session, receipt);
                if (!ReferenceEquals(active.Session, request.Session))
                {
                    stopAdmissions.Add(request.Session, receipt);
                }
            }
        }

        if (result.Admission is not null)
        {
            active.StartOwnedStop(() => CompleteAdmittedStopAsync(active));
        }

        return result;
    }

    public bool TryGetStopAdmission(
        RecordingSinkSession session,
        out RecordingSinkStopAdmission? admission)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (gate)
        {
            if (stopAdmissions.TryGetValue(session, out admission))
            {
                return true;
            }

            foreach (var pair in stopAdmissions)
            {
                if (pair.Key.ChannelId == session.ChannelId &&
                    pair.Key.SessionId == session.SessionId)
                {
                    admission = pair.Value;
                    return true;
                }
            }

            if (activeByChannel.TryGetValue(session.ChannelId, out var active) &&
                active.Session.SessionId == session.SessionId)
            {
                admission = active.Admission;
                return admission is not null;
            }

            admission = null;
            return false;
        }
    }

    private async Task CompleteAdmittedStopAsync(ActiveRecording active)
    {
        RecordingFaultDescriptor? failure = null;
        var notification = active.NotifyStopAsync();
        try
        {
            await active.WaitForCompletionAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failure = active.GetFault() ?? RecordingFaultDescriptor.FromException(exception);
        }

        // Join notification even if the writer itself failed.
        var notificationFailure = await notification.ConfigureAwait(false);
        failure ??= notificationFailure;
        var result = failure is not null
            ? RecordingSinkStopResult.FromFault(failure)
            : active.NoDecodableVideoStart
                ? RecordingSinkStopResult.NoDecodableVideoStart
                : RecordingSinkStopResult.Stopped;
        RemoveIfCurrent(active);
        active.Dispose();
        active.PublishStopCompletion(result);
    }

    public RecordingFileSink(
        IRecordingStreamSourceProvider sourceProvider,
        IRecordingFilePathProvider pathProvider,
        int maximumActiveSessionCount = DefaultMaximumActiveSessionCount,
        IRecordingSessionTerminalObserver? terminalObserver = null,
        TimeProvider? observationTimeProvider = null,
        IRecordingDiagnosticObserver? diagnosticObserver = null)
    {
        ArgumentNullException.ThrowIfNull(sourceProvider);
        ArgumentNullException.ThrowIfNull(pathProvider);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
            maximumActiveSessionCount);

        this.sourceProvider = sourceProvider;
        this.pathProvider = pathProvider;
        this.maximumActiveSessionCount = maximumActiveSessionCount;
        this.terminalObserver = terminalObserver;
        this.observationTimeProvider = observationTimeProvider ?? TimeProvider.System;
        this.diagnosticObserver = diagnosticObserver;
    }

    public async ValueTask<RecordingSinkStartResult> StartAsync(
        RecordingSinkStartRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        ActiveRecording active;

        lock (gate)
        {
            if (activeByChannel.TryGetValue(
                    request.Candidate.ChannelId,
                    out var existing))
            {
                return RecordingSinkStartResult.AlreadyRunning(
                    existing.Session);
            }

            if (activeByChannel.Count >= maximumActiveSessionCount)
            {
                throw new InvalidOperationException(
                    "The recording file sink active session limit has been reached.");
            }

            var sessionId = new RecordingSessionId(Guid.NewGuid());
            var session = request.Origin switch
            {
                RecordingSessionOrigin.Manual =>
                    RecordingSinkSession.Manual(
                        sessionId,
                        request.Candidate.ChannelId),

                RecordingSessionOrigin.AutomaticRule =>
                    new RecordingSinkSession(
                        sessionId,
                        request.Candidate.ChannelId,
                        request.RuleId ?? throw new InvalidOperationException(
                            "An automatic recording request must select a rule.")),

                _ => throw new InvalidOperationException(
                    $"Unsupported recording session origin: {request.Origin}."),
            };

            active = new ActiveRecording(
                session,
                request,
                terminalObserver,
                observationTimeProvider,
                diagnosticObserver);
            activeByChannel.Add(
                request.Candidate.ChannelId,
                active);
        }

        Stream? source = null;

        try
        {
            var path = pathProvider.GetPath(
                request,
                active.Session.SessionId);

            ArgumentException.ThrowIfNullOrWhiteSpace(path);

            var liveHandle = new RecordingLiveFileHandle(
                active.Session.SessionId,
                active.Session.ChannelId,
                System.IO.Path.GetFullPath(path));

            using (var sourceOpenLifetime =
                   CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken,
                    active.StoppingToken))
            {
                source = await sourceProvider.OpenReadAsync(
                    request,
                    sourceOpenLifetime.Token).ConfigureAwait(false);
            }

            ArgumentNullException.ThrowIfNull(source);

            if (!source.CanRead)
            {
                var unreadableSource = source;
                source = null;
                await unreadableSource.DisposeAsync().ConfigureAwait(false);
                throw new InvalidOperationException(
                    "The recording source provider returned an unreadable stream.");
            }

            if (string.Equals(
                    System.IO.Path.GetExtension(path),
                    ".flv",
                    StringComparison.OrdinalIgnoreCase))
            {
                source = new FlvRecordingTimestampNormalizingStream(
                    new FlvRecordingDecodableStartStream(source),
                    liveHandle);
            }

            if (!active.TryStart(
                source,
                path,
                liveHandle))
            {
                var stoppedSource = source;
                source = null;
                await stoppedSource.DisposeAsync().ConfigureAwait(false);

                active.CompleteStartWithoutWrite();
                CleanupUnadmittedStart(active);

                return RecordingSinkStartResult.Rejected;
            }

            source = null;

            return RecordingSinkStartResult.Started(
                active.Session);
        }
        catch (Exception exception)
        {
            var disposeFailure = source is null
                ? null
                : await TryDisposeSourceAsync(source).ConfigureAwait(false);
            source = null;

            if (exception is OperationCanceledException &&
                disposeFailure is null &&
                !cancellationToken.IsCancellationRequested &&
                active.StopRequested)
            {
                active.CompleteStartWithoutWrite();
                CleanupUnadmittedStart(active);

                return RecordingSinkStartResult.Rejected;
            }

            var failure = disposeFailure is null
                ? exception
                : new AggregateException(
                    "Recording source acquisition and disposal both failed.",
                    exception,
                    disposeFailure);

            active.CompleteStartFailure(failure);
            CleanupUnadmittedStart(active);

            if (disposeFailure is not null)
            {
                throw failure;
            }

            throw;
        }
    }

    public async ValueTask<RecordingSinkStopResult> StopAsync(
        RecordingSinkStopRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        ActiveRecording? active;

        lock (gate)
        {
            _ = activeByChannel.TryGetValue(
                request.Session.ChannelId,
                out active);

            if (active is null ||
                active.Session.SessionId != request.Session.SessionId)
            {
                return RecordingSinkStopResult.AlreadyStopped;
            }
        }

        if (active.Admission is { } admission)
        {
            return await admission.Completion.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        active.RequestStop();

        if (active.Admission is { } concurrentAdmission)
        {
            return await concurrentAdmission.Completion.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await active.WaitForCompletionAsync(
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            var fault = active.GetFault() ??
                RecordingFaultDescriptor.FromException(exception);
            RemoveIfCurrent(active);
            active.Dispose();
            return RecordingSinkStopResult.FromFault(fault);
        }

        RemoveIfCurrent(active);
        var noDecodableVideoStart = active.NoDecodableVideoStart;
        active.Dispose();

        return noDecodableVideoStart
            ? RecordingSinkStopResult.NoDecodableVideoStart
            : RecordingSinkStopResult.Stopped;
    }

    public bool TryGetLiveFileHandle(
        ChannelId channelId,
        out RecordingLiveFileHandle? handle)
    {
        ArgumentNullException.ThrowIfNull(channelId);
        lock (gate)
        {
            if (activeByChannel.TryGetValue(channelId, out var active) &&
                active.LiveFileHandle is { } liveHandle)
            {
                handle = liveHandle;
                return true;
            }
        }

        handle = null;
        return false;
    }

    public bool TryGetLiveFileHandle(
        ChannelId channelId,
        RecordingSessionId sessionId,
        out RecordingLiveFileHandle? handle)
    {
        ArgumentNullException.ThrowIfNull(channelId);
        ArgumentNullException.ThrowIfNull(sessionId);
        lock (gate)
        {
            if (activeByChannel.TryGetValue(channelId, out var active) &&
                active.Session.SessionId == sessionId &&
                active.LiveFileHandle is { } liveHandle)
            {
                handle = liveHandle;
                return true;
            }
        }

        handle = null;
        return false;
    }

    public IReadOnlyList<RecordingLiveFileHandle> GetActiveLiveFileHandles()
    {
        lock (gate)
        {
            if (activeByChannel.Count == 0)
            {
                return Array.Empty<RecordingLiveFileHandle>();
            }

            var handles = new List<RecordingLiveFileHandle>(activeByChannel.Count);
            foreach (var active in activeByChannel.Values)
            {
                if (active.LiveFileHandle is { } liveHandle)
                {
                    handles.Add(liveHandle);
                }
            }

            return Array.AsReadOnly(handles.ToArray());
        }
    }

    public bool TryGetStatus(
        RecordingSinkSession session,
        out RecordingFileSinkSessionStatus? status)
    {
        ArgumentNullException.ThrowIfNull(session);

        ActiveRecording? active;

        lock (gate)
        {
            _ = activeByChannel.TryGetValue(
                session.ChannelId,
                out active);

            if (active is null ||
                active.Session.SessionId != session.SessionId)
            {
                status = null;
                return false;
            }
        }

        status = active.GetStatus();
        return true;
    }

    public bool TryGetSessionStatus(
        RecordingSinkSession session,
        out RecordingSinkSessionLifecycleStatus? status)
    {
        if (!TryGetStatus(
                session,
                out var fileStatus))
        {
            status = null;
            return false;
        }

        var kind = fileStatus!.Kind switch
        {
            RecordingFileSinkSessionStatusKind.Starting =>
                RecordingSinkSessionLifecycleKind.Active,

            RecordingFileSinkSessionStatusKind.Writing =>
                RecordingSinkSessionLifecycleKind.Active,

            RecordingFileSinkSessionStatusKind.Completed =>
                RecordingSinkSessionLifecycleKind.Completed,

            RecordingFileSinkSessionStatusKind.NoDecodableVideoStart =>
                RecordingSinkSessionLifecycleKind.NoDecodableVideoStart,

            RecordingFileSinkSessionStatusKind.Faulted =>
                RecordingSinkSessionLifecycleKind.Faulted,

            _ => throw new InvalidOperationException(
                $"Unsupported recording file session status: {fileStatus.Kind}."),
        };

        status = new RecordingSinkSessionLifecycleStatus(
            session,
            kind,
            fileStatus.Fault);
        return true;
    }

    private void CleanupUnadmittedStart(ActiveRecording active)
    {
        if (active.Admission is null)
        {
            RemoveIfCurrent(active);
            active.Dispose();
        }
    }

    private void RemoveIfCurrent(ActiveRecording active)
    {
        lock (gate)
        {
            if (activeByChannel.TryGetValue(
                    active.Session.ChannelId,
                    out var current) &&
                ReferenceEquals(current, active))
            {
                activeByChannel.Remove(
                    active.Session.ChannelId);
            }
        }
    }

    private static async ValueTask<Exception?> TryDisposeSourceAsync(
        Stream source)
    {
        try
        {
            await source.DisposeAsync().ConfigureAwait(false);
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }
}
