using PeerCast.Nova.Foundation.Logging;

namespace PeerCast.Nova.Foundation.Threading;

/// <summary>
/// 戻り値を待機しないバックグラウンド処理に例外ログ出力とエラー通知を付与して実行するヘルパー。
/// </summary>
public static class BackgroundTaskRunner
{
    /// <summary>
    /// 非同期処理をバックグラウンドで開始し、未処理例外をロガーへ記録する。
    /// </summary>
    public static void Run(
        Func<Task> work,
        string operationName,
        INovaLogger? logger = null,
        Action<Exception>? onError = null,
        bool logCancellation = false)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationName);

        _ = Task.Run(
            async () =>
            {
                try
                {
                    await work().ConfigureAwait(false);
                }
                catch (OperationCanceledException exception)
                {
                    if (logCancellation)
                    {
                        (logger ?? FileNovaLogger.Default).Log(
                            LogLevel.Debug,
                            $"Background operation '{operationName}' was canceled.",
                            exception);
                    }

                    if (onError is not null)
                    {
                        InvokeErrorCallback(onError, exception, operationName, logger);
                    }
                }
                catch (Exception exception)
                {
                    (logger ?? FileNovaLogger.Default).Log(
                        LogLevel.Warning,
                        $"Unhandled exception in background operation '{operationName}'.",
                        exception);

                    if (onError is not null)
                    {
                        InvokeErrorCallback(onError, exception, operationName, logger);
                    }
                }
            },
            CancellationToken.None);
    }

    /// <summary>
    /// 同期処理をバックグラウンドで開始し、未処理例外をロガーへ記録する。
    /// </summary>
    public static void Run(
        Action work,
        string operationName,
        INovaLogger? logger = null,
        Action<Exception>? onError = null,
        bool logCancellation = false)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationName);

        _ = Task.Run(
            () =>
            {
                try
                {
                    work();
                }
                catch (OperationCanceledException exception)
                {
                    if (logCancellation)
                    {
                        (logger ?? FileNovaLogger.Default).Log(
                            LogLevel.Debug,
                            $"Background operation '{operationName}' was canceled.",
                            exception);
                    }

                    if (onError is not null)
                    {
                        InvokeErrorCallback(onError, exception, operationName, logger);
                    }
                }
                catch (Exception exception)
                {
                    (logger ?? FileNovaLogger.Default).Log(
                        LogLevel.Warning,
                        $"Unhandled exception in background operation '{operationName}'.",
                        exception);

                    if (onError is not null)
                    {
                        InvokeErrorCallback(onError, exception, operationName, logger);
                    }
                }
            },
            CancellationToken.None);
    }

    private static void InvokeErrorCallback(
        Action<Exception> onError,
        Exception exception,
        string operationName,
        INovaLogger? logger)
    {
        try
        {
            onError(exception);
        }
        catch (Exception callbackException)
        {
            (logger ?? FileNovaLogger.Default).Log(
                LogLevel.Warning,
                $"Error callback failed for background operation '{operationName}'.",
                callbackException);
        }
    }
}
