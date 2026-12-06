using System.Text;
using PeerCast.Nova.Foundation.Logging;

namespace PeerCast.Nova.Foundation.Storage;

/// <summary>
/// 同一ディレクトリの一時ファイルへ書き込んでフラッシュしたうえで <see cref="File.Move(string, string, bool)"/> により原子的に置換するヘルパー。
/// </summary>
public static class AtomicFileWriter
{
    private const int DefaultBufferSize = 4096;
    private static readonly Encoding DefaultUtf8Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// ストリーム書き込みデリゲートを用いてファイルを原子的に書き込む。
    /// </summary>
    public static async ValueTask WriteAsync(
        string path,
        Func<Stream, CancellationToken, ValueTask> writeContent,
        bool flushToDisk = true,
        Action? beforeCreateTemporary = null,
        Action? beforeReplace = null,
        Action? beforeCleanup = null,
        INovaLogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(writeContent);
        cancellationToken.ThrowIfCancellationRequested();

        var (fullPath, temporaryPath) = PreparePaths(path);
        try
        {
            beforeCreateTemporary?.Invoke();
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                DefaultBufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await writeContent(stream, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                if (flushToDisk)
                {
                    stream.Flush(flushToDisk: true);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            beforeReplace?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            TryDeleteTemporaryFile(temporaryPath, beforeCleanup, logger);
        }
    }

    /// <summary>
    /// バイト列を非同期で原子的に書き込む。
    /// </summary>
    public static ValueTask WriteBytesAsync(
        string path,
        ReadOnlyMemory<byte> bytes,
        bool flushToDisk = true,
        Action? beforeCreateTemporary = null,
        Action? beforeReplace = null,
        Action? beforeCleanup = null,
        INovaLogger? logger = null,
        CancellationToken cancellationToken = default) =>
        WriteAsync(
            path,
            (stream, token) => stream.WriteAsync(bytes, token),
            flushToDisk,
            beforeCreateTemporary,
            beforeReplace,
            beforeCleanup,
            logger,
            cancellationToken);

    /// <summary>
    /// 文字列を非同期で原子的に書き込む。
    /// </summary>
    public static ValueTask WriteTextAsync(
        string path,
        string content,
        Encoding? encoding = null,
        bool flushToDisk = true,
        Action? beforeCreateTemporary = null,
        Action? beforeReplace = null,
        Action? beforeCleanup = null,
        INovaLogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var bytes = (encoding ?? DefaultUtf8Encoding).GetBytes(content);
        return WriteBytesAsync(
            path,
            bytes,
            flushToDisk,
            beforeCreateTemporary,
            beforeReplace,
            beforeCleanup,
            logger,
            cancellationToken);
    }

    /// <summary>
    /// バイト列を同期的に原子的に書き込む。
    /// </summary>
    public static void WriteBytes(
        string path,
        ReadOnlySpan<byte> bytes,
        bool flushToDisk = true,
        Action? beforeCreateTemporary = null,
        Action? beforeReplace = null,
        Action? beforeCleanup = null,
        INovaLogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var (fullPath, temporaryPath) = PreparePaths(path);
        try
        {
            beforeCreateTemporary?.Invoke();
            using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                DefaultBufferSize,
                FileOptions.SequentialScan))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk);
            }

            beforeReplace?.Invoke();
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            TryDeleteTemporaryFile(temporaryPath, beforeCleanup, logger);
        }
    }

    /// <summary>
    /// 文字列を同期的に原子的に書き込む。
    /// </summary>
    public static void WriteText(
        string path,
        string content,
        Encoding? encoding = null,
        bool flushToDisk = true,
        Action? beforeCreateTemporary = null,
        Action? beforeReplace = null,
        Action? beforeCleanup = null,
        INovaLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        var bytes = (encoding ?? DefaultUtf8Encoding).GetBytes(content);
        WriteBytes(
            path,
            bytes,
            flushToDisk,
            beforeCreateTemporary,
            beforeReplace,
            beforeCleanup,
            logger);
    }

    private static (string FullPath, string TemporaryPath) PreparePaths(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = Path.Combine(
            directory ?? string.Empty,
            $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        return (fullPath, temporaryPath);
    }

    private static void TryDeleteTemporaryFile(
        string temporaryPath,
        Action? beforeCleanup,
        INovaLogger? logger)
    {
        try
        {
            beforeCleanup?.Invoke();
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            (logger ?? FileNovaLogger.Default).Log(
                LogLevel.Debug,
                $"Failed to delete temporary file '{temporaryPath}'.",
                exception);
        }
    }
}
