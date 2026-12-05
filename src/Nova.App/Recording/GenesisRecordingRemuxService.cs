using System.Globalization;
using System.Security;
using PeerCast.Nova.Core.Media;
using PeerCast.Nova.Core.Recording;
using PeerCast.Nova.Foundation.Logging;

namespace PeerCast.Nova.App;

internal enum GenesisRecordingRemuxStatus
{
    Succeeded = 0,
    InvalidTarget = 1,
    NotFound = 2,
    AlreadyMp4 = 3,
    InUse = 4,
    UnsupportedCodec = 5,
    InvalidFlv = 6,
    Cancelled = 7,
    Failed = 8,
}

internal sealed record GenesisRecordingRemuxResult(
    GenesisRecordingRemuxStatus Status,
    string? DestinationPath = null,
    TimeSpan Duration = default,
    long OutputBytes = 0,
    string? Message = null)
{
    public bool Succeeded => Status == GenesisRecordingRemuxStatus.Succeeded;
}

/// <summary>
/// 録画済み FLV ファイルの無劣化 MP4 変換（リマックス）を安全に管理するサービス。
/// 録画中のファイル保護、同一ファイルへの多重変換防止、一意な出力ファイル名の解決を行う。
/// </summary>
internal sealed class GenesisRecordingRemuxService : IAsyncDisposable
{
    private static readonly StringComparer PathComparer = GenesisRecordingLibraryKnownRootRegistry.PathComparer;

    private readonly Func<IReadOnlyList<RecordingLiveFileHandle>> _getActiveLiveHandles;
    private readonly Func<string, string, IProgress<FlvToMp4RemuxProgress>?, CancellationToken, Task<FlvToMp4RemuxResult>> _remuxFileAsync;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly object _gate = new();
    private readonly HashSet<string> _inProgressPaths = new(PathComparer);
    private readonly List<Task> _activeTasks = [];
    private Task? _disposeTask;

    internal GenesisRecordingRemuxService(
        Func<IReadOnlyList<RecordingLiveFileHandle>> getActiveLiveHandles,
        Func<string, string, IProgress<FlvToMp4RemuxProgress>?, CancellationToken, Task<FlvToMp4RemuxResult>>? remuxFileAsync = null)
    {
        ArgumentNullException.ThrowIfNull(getActiveLiveHandles);
        _getActiveLiveHandles = getActiveLiveHandles;
        _remuxFileAsync = remuxFileAsync ?? FlvToMp4Remuxer.RemuxFileAsync;
    }

    internal async ValueTask<GenesisRecordingRemuxResult> RemuxToMp4Async(
        string? filePath,
        CancellationToken cancellationToken = default)
    {
        if (!GenesisRecordingLibraryKnownRootRegistry.TryNormalize(filePath, out var normalizedPath) ||
            normalizedPath is null)
        {
            return new(
                GenesisRecordingRemuxStatus.InvalidTarget,
                Message: "指定されたファイルパスは有効な録画ファイルではありません。");
        }

        var ext = Path.GetExtension(normalizedPath);
        if (string.Equals(ext, ".mp4", StringComparison.OrdinalIgnoreCase))
        {
            return new(
                GenesisRecordingRemuxStatus.AlreadyMp4,
                Message: "このファイルは既に MP4 形式です。");
        }

        if (!string.Equals(ext, ".flv", StringComparison.OrdinalIgnoreCase))
        {
            return new(
                GenesisRecordingRemuxStatus.InvalidTarget,
                Message: "無劣化 MP4 変換は .flv ファイルのみ対応しています。");
        }

        if (!File.Exists(normalizedPath))
        {
            return new(
                GenesisRecordingRemuxStatus.NotFound,
                Message: $"録画ファイルが見つかりません:\n{normalizedPath}");
        }

        try
        {
            var attrs = File.GetAttributes(normalizedPath);
            if ((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            {
                return new(
                    GenesisRecordingRemuxStatus.InvalidTarget,
                    Message: "フォルダーまたはシンボリックリンクは変換できません。");
            }
        }
        catch (Exception exception) when (IsSafeIoFailure(exception))
        {
            return new(
                GenesisRecordingRemuxStatus.Failed,
                Message: $"ファイル状態を確認できませんでした:\n{exception.Message}");
        }

        if (IsActiveRecordingPath(normalizedPath))
        {
            return new(
                GenesisRecordingRemuxStatus.InUse,
                Message: "録画中のファイルは MP4 変換できません。録画を停止してから実行してください。");
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        var token = linked.Token;

        lock (_gate)
        {
            if (_disposeTask is not null || _shutdown.IsCancellationRequested)
            {
                return new(
                    GenesisRecordingRemuxStatus.Failed,
                    Message: "アプリ終了中のため MP4 変換を開始できません。");
            }

            if (!_inProgressPaths.Add(normalizedPath))
            {
                return new(
                    GenesisRecordingRemuxStatus.InUse,
                    Message: "このファイルは現在 MP4 変換中です。");
            }
        }

        Task<FlvToMp4RemuxResult>? runningTask = null;
        try
        {
            var directory = Path.GetDirectoryName(normalizedPath);
            if (string.IsNullOrEmpty(directory))
            {
                return new(
                    GenesisRecordingRemuxStatus.InvalidTarget,
                    Message: "出力先フォルダーを特定できませんでした。");
            }

            var destinationPath = ResolveUniqueMp4Path(directory, Path.GetFileName(normalizedPath));

            runningTask = Task.Run(
                () => _remuxFileAsync(normalizedPath, destinationPath, null, token),
                CancellationToken.None);

            lock (_gate)
            {
                _activeTasks.Add(runningTask);
            }

            var remuxResult = await runningTask.ConfigureAwait(false);
            if (remuxResult.Succeeded)
            {
                var finalOutput = remuxResult.OutputPath ?? destinationPath;
                FileNovaLogger.Default.Log(
                    LogLevel.Information,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"録画ファイルを無劣化 MP4 へ変換しました: {normalizedPath} -> {finalOutput} ({remuxResult.OutputBytes:N0} B)"));
                return new(
                    GenesisRecordingRemuxStatus.Succeeded,
                    DestinationPath: finalOutput,
                    Duration: remuxResult.Duration,
                    OutputBytes: remuxResult.OutputBytes,
                    Message: string.Create(
                        CultureInfo.InvariantCulture,
                        $"無劣化 MP4 変換が完了しました。\n\n出力先: {finalOutput}\nサイズ: {remuxResult.OutputBytes:N0} B\n再生時間: {remuxResult.Duration:hh\\:mm\\:ss}"));
            }

            var mappedStatus = remuxResult.Status switch
            {
                FlvToMp4RemuxStatus.SourceNotFound => GenesisRecordingRemuxStatus.NotFound,
                FlvToMp4RemuxStatus.UnsupportedCodec => GenesisRecordingRemuxStatus.UnsupportedCodec,
                FlvToMp4RemuxStatus.InvalidFlv or FlvToMp4RemuxStatus.NoMediaSamples => GenesisRecordingRemuxStatus.InvalidFlv,
                FlvToMp4RemuxStatus.Cancelled => GenesisRecordingRemuxStatus.Cancelled,
                _ => GenesisRecordingRemuxStatus.Failed,
            };

            FileNovaLogger.Default.Log(
                LogLevel.Warning,
                $"録画ファイルの無劣化 MP4 変換に失敗しました ({mappedStatus}): {normalizedPath} - {remuxResult.ErrorMessage}");
            return new(
                mappedStatus,
                Message: remuxResult.ErrorMessage ?? "MP4 への変換に失敗しました。");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return new(
                GenesisRecordingRemuxStatus.Cancelled,
                Message: "MP4 変換がキャンセルされました。");
        }
        catch (Exception exception) when (IsSafeIoFailure(exception))
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, $"MP4 変換で入出力エラーが発生しました: {normalizedPath}", exception);
            return new(
                GenesisRecordingRemuxStatus.Failed,
                Message: $"MP4 への変換に失敗しました:\n{exception.Message}");
        }
        finally
        {
            lock (_gate)
            {
                _inProgressPaths.Remove(normalizedPath);
                if (runningTask is not null)
                {
                    _activeTasks.Remove(runningTask);
                }
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            _disposeTask ??= DisposeCoreAsync();
            return new ValueTask(_disposeTask);
        }
    }

    private async Task DisposeCoreAsync()
    {
        _shutdown.Cancel();

        Task[] tasks;
        lock (_gate)
        {
            tasks = [.. _activeTasks];
        }

        if (tasks.Length > 0)
        {
            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch
            {
                // シャットダウン時の例外は握りつぶす。
            }
        }

        _shutdown.Dispose();
    }

    private bool IsActiveRecordingPath(string normalizedPath)
    {
        foreach (var handle in _getActiveLiveHandles())
        {
            var snapshot = handle.GetSnapshot();
            if (snapshot.IsClosed)
            {
                continue;
            }

            if (GenesisRecordingLibraryKnownRootRegistry.TryNormalize(handle.FinalPath, out var finalPath) &&
                finalPath is not null &&
                PathComparer.Equals(finalPath, normalizedPath))
            {
                return true;
            }

            if (GenesisRecordingLibraryKnownRootRegistry.TryNormalize(snapshot.CurrentPath, out var currentPath) &&
                currentPath is not null &&
                PathComparer.Equals(currentPath, normalizedPath))
            {
                return true;
            }
        }

        return false;
    }

    internal static string ResolveUniqueMp4Path(string directory, string sourceFileName)
    {
        var stem = Path.GetFileNameWithoutExtension(sourceFileName);
        var candidate = Path.Combine(directory, stem + ".mp4");
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        for (var i = 1; i <= 9999; i++)
        {
            var alt = Path.Combine(directory, string.Create(CultureInfo.InvariantCulture, $"{stem}_{i}.mp4"));
            if (!File.Exists(alt))
            {
                return alt;
            }
        }

        return Path.Combine(directory, $"{stem}_{Guid.NewGuid():N}.mp4");
    }

    private static bool IsSafeIoFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or SecurityException or
            ArgumentException or NotSupportedException;
}
