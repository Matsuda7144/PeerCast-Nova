using System.Collections.Concurrent;
using PeerCast.Nova.Foundation.Logging;
using PeerCast.Nova.Foundation.Threading;

namespace PeerCast.Nova.Foundation.Tests;

public sealed class BackgroundTaskRunnerTests
{
    [Fact]
    public async Task RunAsync_CompletesSuccessfullyWithoutLoggingErrors()
    {
        var logger = new RecordingLogger();
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        BackgroundTaskRunner.Run(
            async () =>
            {
                await Task.Yield();
                completed.TrySetResult();
            },
            "Test.AsyncSuccess",
            logger);

        await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task RunSync_CompletesSuccessfullyWithoutLoggingErrors()
    {
        var logger = new RecordingLogger();
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        BackgroundTaskRunner.Run(
            () => completed.TrySetResult(),
            "Test.SyncSuccess",
            logger);

        await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task RunAsync_WhenExceptionThrown_LogsWarningAndInvokesOnError()
    {
        var logger = new RecordingLogger();
        var errorObserved = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);

        BackgroundTaskRunner.Run(
            async () =>
            {
                await Task.Yield();
                throw new InvalidOperationException("boom");
            },
            "Test.AsyncFailure",
            logger,
            onError: exception => errorObserved.TrySetResult(exception));

        var observed = await errorObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsType<InvalidOperationException>(observed);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("Test.AsyncFailure", entry.Message, StringComparison.Ordinal);
        Assert.Same(observed, entry.Exception);
    }

    [Fact]
    public async Task RunAsync_WhenCanceled_RespectsLogCancellationFlag()
    {
        var silentLogger = new RecordingLogger();
        var canceledSilent = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);

        BackgroundTaskRunner.Run(
            () => Task.FromCanceled(new CancellationToken(canceled: true)),
            "Test.CanceledSilent",
            silentLogger,
            onError: exception => canceledSilent.TrySetResult(exception));

        var silentException = await canceledSilent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsAssignableFrom<OperationCanceledException>(silentException);
        Assert.Empty(silentLogger.Entries);

        var debugLogger = new RecordingLogger();
        var canceledLogged = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);

        BackgroundTaskRunner.Run(
            () => Task.FromCanceled(new CancellationToken(canceled: true)),
            "Test.CanceledLogged",
            debugLogger,
            onError: exception => canceledLogged.TrySetResult(exception),
            logCancellation: true);

        _ = await canceledLogged.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var entry = Assert.Single(debugLogger.Entries);
        Assert.Equal(LogLevel.Debug, entry.Level);
        Assert.Contains("Test.CanceledLogged", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunSync_WhenOnErrorThrows_LogsCallbackFailureWithoutCrashing()
    {
        var logger = new RecordingLogger();
        var callbackInvoked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        BackgroundTaskRunner.Run(
            () => throw new InvalidOperationException("primary"),
            "Test.CallbackFailure",
            logger,
            onError: _ =>
            {
                callbackInvoked.TrySetResult();
                throw new ArgumentException("callback-boom");
            });

        await callbackInvoked.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (logger.Entries.Count < 2 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.Equal(2, logger.Entries.Count);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Exception is InvalidOperationException);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Exception is ArgumentException);
    }

    [Fact]
    public async Task ObserveTask_WhenCompletedSuccessfully_DoesNotLog()
    {
        var logger = new RecordingLogger();
        BackgroundTaskRunner.Observe(Task.CompletedTask, "Test.ObserveCompleted", logger);

        var tcs = new TaskCompletionSource();
        BackgroundTaskRunner.Observe(tcs.Task, "Test.ObserveAsyncCompleted", logger);
        tcs.SetResult();
        await tcs.Task;
        await Task.Delay(20);

        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task ObserveTask_WhenFaulted_LogsWarningAndInvokesOnError()
    {
        var logger = new RecordingLogger();
        var syncError = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        BackgroundTaskRunner.Observe(
            Task.FromException(new InvalidOperationException("sync-fault")),
            "Test.ObserveSyncFault",
            logger,
            onError: ex => syncError.TrySetResult(ex));

        var observedSync = await syncError.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsType<InvalidOperationException>(observedSync);

        var asyncTcs = new TaskCompletionSource();
        var asyncError = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        BackgroundTaskRunner.Observe(
            asyncTcs.Task,
            "Test.ObserveAsyncFault",
            logger,
            onError: ex => asyncError.TrySetResult(ex));
        asyncTcs.SetException(new ArgumentException("async-fault"));

        var observedAsync = await asyncError.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsType<ArgumentException>(observedAsync);
        Assert.Equal(2, logger.Entries.Count);
        Assert.All(logger.Entries, e => Assert.Equal(LogLevel.Warning, e.Level));
    }

    [Fact]
    public async Task ObserveTask_WhenCanceled_RespectsLogCancellationFlag()
    {
        var silentLogger = new RecordingLogger();
        var silentObserved = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        BackgroundTaskRunner.Observe(
            Task.FromCanceled(new CancellationToken(canceled: true)),
            "Test.ObserveCanceledSilent",
            silentLogger,
            onError: ex => silentObserved.TrySetResult(ex));

        _ = await silentObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(silentLogger.Entries);

        var debugLogger = new RecordingLogger();
        var asyncTcs = new TaskCompletionSource();
        var debugObserved = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        BackgroundTaskRunner.Observe(
            asyncTcs.Task,
            "Test.ObserveCanceledLogged",
            debugLogger,
            onError: ex => debugObserved.TrySetResult(ex),
            logCancellation: true);
        asyncTcs.SetCanceled();

        _ = await debugObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var entry = Assert.Single(debugLogger.Entries);
        Assert.Equal(LogLevel.Debug, entry.Level);
        Assert.Contains("Test.ObserveCanceledLogged", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ObserveValueTask_WhenCompletedSuccessfully_DoesNotLog()
    {
        var logger = new RecordingLogger();
        BackgroundTaskRunner.Observe(ValueTask.CompletedTask, "Test.ObserveValueCompleted", logger);

        var tcs = new TaskCompletionSource();
        BackgroundTaskRunner.Observe(new ValueTask(tcs.Task), "Test.ObserveValueAsyncCompleted", logger);
        tcs.SetResult();
        await tcs.Task;
        await Task.Delay(20);

        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task ObserveValueTask_WhenFaulted_LogsWarningAndInvokesOnError()
    {
        var logger = new RecordingLogger();
        var errorObserved = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        BackgroundTaskRunner.Observe(
            ValueTask.FromException(new InvalidOperationException("value-fault")),
            "Test.ObserveValueFault",
            logger,
            onError: ex => errorObserved.TrySetResult(ex));

        var observed = await errorObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsType<InvalidOperationException>(observed);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("Test.ObserveValueFault", entry.Message, StringComparison.Ordinal);
    }

    private sealed class RecordingLogger : INovaLogger
    {
        public ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = new();

        public void Log(LogLevel level, string message, Exception? exception = null) =>
            Entries.Enqueue((level, message, exception));
    }
}
