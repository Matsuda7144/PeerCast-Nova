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
    string? Message = null,
    bool SourceDeleted = false)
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
    private readonly Func<string, string, FlvToMp4TrimRange?, IProgress<FlvToMp4RemuxProgress>?, CancellationToken, Task<FlvToMp4RemuxResult>> _remuxFileWithTrimAsync;
    private readonly Func<IReadOnlyCollection<string>>? _getProtectedPlaybackPaths;
    private readonly INovaLogger _logger;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly object _gate = new();
    private readonly HashSet<string> _inProgressPaths = new(PathComparer);
    private readonly List<Task> _activeTasks = [];
    private Task? _disposeTask;

    internal event Action<GenesisRecordingRemuxResult>? AutoRemuxCompleted;

    internal GenesisRecordingRemuxService(
        Func<IReadOnlyList<RecordingLiveFileHandle>> getActiveLiveHandles,
        Func<string, string, IProgress<FlvToMp4RemuxProgress>?, CancellationToken, Task<FlvToMp4RemuxResult>>? remuxFileAsync = null,
        Func<IReadOnlyCollection<string>>? getProtectedPlaybackPaths = null,
        INovaLogger? logger = null,
        Func<string, string, FlvToMp4TrimRange?, IProgress<FlvToMp4RemuxProgress>?, CancellationToken, Task<FlvToMp4RemuxResult>>? remuxFileWithTrimAsync = null)
    {
        ArgumentNullException.ThrowIfNull(getActiveLiveHandles);
        _getActiveLiveHandles = getActiveLiveHandles;
        _remuxFileAsync = remuxFileAsync ?? FlvToMp4Remuxer.RemuxFileAsync;
        _remuxFileWithTrimAsync = remuxFileWithTrimAsync ?? FlvToMp4Remuxer.RemuxFileAsync;
        _getProtectedPlaybackPaths = getProtectedPlaybackPaths;
        _logger = logger ?? FileNovaLogger.Default;
    }

    internal ValueTask<GenesisRecordingRemuxResult> RemuxToMp4Async(
        string? filePath,
        CancellationToken cancellationToken = default) =>
        RemuxToMp4Async(filePath, deleteSourceOnSuccess: false, cancellationToken);

    internal async ValueTask<GenesisRecordingRemuxResult> RemuxToMp4Async(
        string? filePath,
        bool deleteSourceOnSuccess,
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
                var sourceDeleted = deleteSourceOnSuccess && TryDeleteSourceFlvSafely(normalizedPath, finalOutput);
                _logger.Log(
                    LogLevel.Information,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"録画ファイルを無劣化 MP4 へ変換しました: {normalizedPath} -> {finalOutput} ({remuxResult.OutputBytes:N0} B){(sourceDeleted ? "（元 FLV 削除済み）" : string.Empty)}"));
                return new(
                    GenesisRecordingRemuxStatus.Succeeded,
                    DestinationPath: finalOutput,
                    Duration: remuxResult.Duration,
                    OutputBytes: remuxResult.OutputBytes,
                    Message: string.Create(
                        CultureInfo.InvariantCulture,
                        $"無劣化 MP4 変換が完了しました。\n\n出力先: {finalOutput}\nサイズ: {remuxResult.OutputBytes:N0} B\n再生時間: {remuxResult.Duration:hh\\:mm\\:ss}"),
                    SourceDeleted: sourceDeleted);
            }

            var mappedStatus = MapRemuxFailureStatus(remuxResult.Status);

            _logger.Log(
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
            _logger.Log(LogLevel.Warning, $"MP4 変換で入出力エラーが発生しました: {normalizedPath}", exception);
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

    internal async ValueTask<GenesisRecordingRemuxResult> ExportClipToMp4Async(
        Func<string?> resolveReadPath,
        string logicalSourcePath,
        FlvToMp4TrimRange trimRange,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resolveReadPath);

        if (!trimRange.IsValid)
        {
            return new(
                GenesisRecordingRemuxStatus.InvalidTarget,
                Message: "切り出し区間が不正です。開始時刻より後の終了時刻を指定してください。");
        }

        if (!GenesisRecordingLibraryKnownRootRegistry.TryNormalize(logicalSourcePath, out var normalizedLogicalPath) ||
            normalizedLogicalPath is null ||
            !string.Equals(Path.GetExtension(normalizedLogicalPath), ".flv", StringComparison.OrdinalIgnoreCase))
        {
            return new(
                GenesisRecordingRemuxStatus.InvalidTarget,
                Message: "無劣化 MP4 クリップ切り出しは .flv 録画のみ対応しています。");
        }

        var outputDirectory = ResolveClipOutputDirectory(normalizedLogicalPath);
        if (string.IsNullOrEmpty(outputDirectory))
        {
            return new(
                GenesisRecordingRemuxStatus.InvalidTarget,
                Message: "クリップの保存先フォルダーを特定できませんでした。");
        }

        var readPath = resolveReadPath();
        if (!GenesisRecordingLibraryKnownRootRegistry.TryNormalize(readPath, out var normalizedReadPath) ||
            normalizedReadPath is null ||
            !File.Exists(normalizedReadPath))
        {
            return new(
                GenesisRecordingRemuxStatus.NotFound,
                Message: $"読み取り元の録画ファイルが見つかりません:\n{readPath ?? logicalSourcePath}");
        }

        try
        {
            var attrs = File.GetAttributes(normalizedReadPath);
            if ((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            {
                return new(
                    GenesisRecordingRemuxStatus.InvalidTarget,
                    Message: "フォルダーまたはシンボリックリンクからはクリップを切り出せません。");
            }
        }
        catch (Exception exception) when (IsSafeIoFailure(exception))
        {
            return new(
                GenesisRecordingRemuxStatus.Failed,
                Message: $"ファイル状態を確認できませんでした:\n{exception.Message}");
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        var token = linked.Token;

        lock (_gate)
        {
            if (_disposeTask is not null || _shutdown.IsCancellationRequested)
            {
                return new(
                    GenesisRecordingRemuxStatus.Failed,
                    Message: "アプリ終了中のためクリップ書き出しを開始できません。");
            }
        }

        Task<FlvToMp4RemuxResult>? runningTask = null;
        try
        {
            Directory.CreateDirectory(outputDirectory);
            var destinationPath = ResolveUniqueClipMp4Path(
                outputDirectory,
                Path.GetFileName(normalizedLogicalPath),
                trimRange.Start,
                trimRange.End);

            runningTask = Task.Run(
                () => _remuxFileWithTrimAsync(normalizedReadPath, destinationPath, trimRange, null, token),
                CancellationToken.None);

            lock (_gate)
            {
                _activeTasks.Add(runningTask);
            }

            var remuxResult = await runningTask.ConfigureAwait(false);
            if (remuxResult.Succeeded)
            {
                var finalOutput = remuxResult.OutputPath ?? destinationPath;
                _logger.Log(
                    LogLevel.Information,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"録画区間を無劣化 MP4 クリップとして書き出しました: {normalizedReadPath} [{trimRange.Start:hh\\:mm\\:ss} - {trimRange.End:hh\\:mm\\:ss}] -> {finalOutput} ({remuxResult.OutputBytes:N0} B)"));
                return new(
                    GenesisRecordingRemuxStatus.Succeeded,
                    DestinationPath: finalOutput,
                    Duration: remuxResult.Duration,
                    OutputBytes: remuxResult.OutputBytes,
                    Message: $"無劣化 MP4 クリップを保存しました: {Path.GetFileName(finalOutput)}");
            }

            var mappedStatus = MapRemuxFailureStatus(remuxResult.Status);
            _logger.Log(
                LogLevel.Warning,
                $"無劣化 MP4 クリップ書き出しに失敗しました ({mappedStatus}): {normalizedReadPath} - {remuxResult.ErrorMessage}");
            return new(
                mappedStatus,
                Message: remuxResult.ErrorMessage ?? "クリップの書き出しに失敗しました。");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return new(
                GenesisRecordingRemuxStatus.Cancelled,
                Message: "クリップ書き出しがキャンセルされました。");
        }
        catch (Exception exception) when (IsSafeIoFailure(exception))
        {
            _logger.Log(LogLevel.Warning, $"クリップ書き出しで入出力エラーが発生しました: {normalizedReadPath}", exception);
            return new(
                GenesisRecordingRemuxStatus.Failed,
                Message: $"クリップ書き出しに失敗しました:\n{exception.Message}");
        }
        finally
        {
            if (runningTask is not null)
            {
                lock (_gate)
                {
                    _activeTasks.Remove(runningTask);
                }
            }
        }
    }

    private static GenesisRecordingRemuxStatus MapRemuxFailureStatus(FlvToMp4RemuxStatus status) => status switch
    {
        FlvToMp4RemuxStatus.SourceNotFound => GenesisRecordingRemuxStatus.NotFound,
        FlvToMp4RemuxStatus.UnsupportedCodec => GenesisRecordingRemuxStatus.UnsupportedCodec,
        FlvToMp4RemuxStatus.InvalidRange => GenesisRecordingRemuxStatus.InvalidTarget,
        FlvToMp4RemuxStatus.InvalidFlv or FlvToMp4RemuxStatus.NoMediaSamples => GenesisRecordingRemuxStatus.InvalidFlv,
        FlvToMp4RemuxStatus.Cancelled => GenesisRecordingRemuxStatus.Cancelled,
        _ => GenesisRecordingRemuxStatus.Failed,
    };

    /// <summary>
    /// 録画完了後の自動無劣化 MP4 変換をバックグラウンドで開始する。
    /// 録画終了コールバックをブロックしないよう非同期にキューイングし、アプリ終了時は安全に待機する。
    /// </summary>
    internal void ScheduleAutoRemux(string? filePath, bool deleteSourceOnSuccess)
    {
        if (string.IsNullOrWhiteSpace(filePath) ||
            !string.Equals(Path.GetExtension(filePath), ".flv", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        Task? scheduledTask = null;
        lock (_gate)
        {
            if (_disposeTask is not null || _shutdown.IsCancellationRequested)
            {
                return;
            }

            scheduledTask = Task.Run(async () =>
            {
                try
                {
                    var result = await RemuxToMp4Async(filePath, deleteSourceOnSuccess, _shutdown.Token)
                        .ConfigureAwait(false);
                    try
                    {
                        AutoRemuxCompleted?.Invoke(result);
                    }
                    catch (Exception callbackException)
                    {
                        _logger.Log(
                            LogLevel.Warning,
                            "自動 MP4 変換完了後の後処理でエラーが発生しました。",
                            callbackException);
                    }
                }
                catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
                {
                    // シャットダウン時のキャンセルは正常終了扱い。
                }
                catch (Exception exception)
                {
                    _logger.Log(
                        LogLevel.Warning,
                        $"録画完了後の自動 MP4 変換で予期しないエラーが発生しました: {filePath}",
                        exception);
                }
            }, CancellationToken.None);

            _activeTasks.Add(scheduledTask);
        }

        _ = scheduledTask.ContinueWith(
            static (completed, state) =>
            {
                var service = (GenesisRecordingRemuxService)state!;
                lock (service._gate)
                {
                    service._activeTasks.Remove(completed);
                }
            },
            this,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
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

    private bool IsProtectedPlaybackPath(string normalizedPath)
    {
        if (_getProtectedPlaybackPaths is null)
        {
            return false;
        }

        IReadOnlyCollection<string> protectedPaths;
        try
        {
            protectedPaths = _getProtectedPlaybackPaths();
        }
        catch (Exception exception)
        {
            _logger.Log(
                LogLevel.Warning,
                "再生中ファイル一覧の取得に失敗したため、元 FLV ファイルの削除を安全のためスキップします。",
                exception);
            return true;
        }

        foreach (var path in protectedPaths)
        {
            if (GenesisRecordingLibraryKnownRootRegistry.TryNormalize(path, out var normalizedProtected) &&
                normalizedProtected is not null &&
                PathComparer.Equals(normalizedProtected, normalizedPath))
            {
                return true;
            }
        }

        return false;
    }

    private bool TryDeleteSourceFlvSafely(string normalizedSourcePath, string destinationMp4Path)
    {
        try
        {
            if (!File.Exists(destinationMp4Path))
            {
                _logger.Log(
                    LogLevel.Warning,
                    $"変換先 MP4 が確認できないため、元 FLV の削除をスキップしました: {normalizedSourcePath}");
                return false;
            }

            var outputInfo = new FileInfo(destinationMp4Path);
            if (outputInfo.Length <= 0)
            {
                _logger.Log(
                    LogLevel.Warning,
                    $"変換先 MP4 のサイズが 0 のため、元 FLV の削除をスキップしました: {normalizedSourcePath}");
                return false;
            }

            if (!File.Exists(normalizedSourcePath))
            {
                return false;
            }

            var sourceAttrs = File.GetAttributes(normalizedSourcePath);
            if ((sourceAttrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            {
                _logger.Log(
                    LogLevel.Warning,
                    $"シンボリックリンク等のため、元 FLV の削除をスキップしました: {normalizedSourcePath}");
                return false;
            }

            if (IsActiveRecordingPath(normalizedSourcePath))
            {
                _logger.Log(
                    LogLevel.Information,
                    $"録画中のため元 FLV の削除をスキップしました: {normalizedSourcePath}");
                return false;
            }

            if (IsProtectedPlaybackPath(normalizedSourcePath))
            {
                _logger.Log(
                    LogLevel.Information,
                    $"再生中のため元 FLV の削除をスキップしました: {normalizedSourcePath}");
                return false;
            }

            File.Delete(normalizedSourcePath);
            return true;
        }
        catch (Exception exception) when (IsSafeIoFailure(exception))
        {
            _logger.Log(
                LogLevel.Warning,
                $"MP4 変換後の元 FLV 削除に失敗しました（MP4 は保持されています）: {normalizedSourcePath}",
                exception);
            return false;
        }
    }

    internal static string? ResolveClipOutputDirectory(string? logicalSourcePath)
    {
        if (string.IsNullOrWhiteSpace(logicalSourcePath))
        {
            return null;
        }

        var directory = Path.GetDirectoryName(logicalSourcePath);
        if (string.IsNullOrEmpty(directory))
        {
            return null;
        }

        var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(directory));
        if (string.Equals(folderName, DefaultRecordingFilePathProvider.TimeshiftSubdirectoryName, StringComparison.OrdinalIgnoreCase))
        {
            var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(directory));
            if (!string.IsNullOrEmpty(parent))
            {
                return parent;
            }
        }

        return directory;
    }

    internal static string FormatClipTimestampForFileName(TimeSpan time)
    {
        var clamped = time < TimeSpan.Zero ? TimeSpan.Zero : time;
        var totalSeconds = (long)Math.Floor(clamped.TotalSeconds);
        var hours = totalSeconds / 3600;
        var minutes = (totalSeconds % 3600) / 60;
        var seconds = totalSeconds % 60;
        return hours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}h{minutes:D2}m{seconds:D2}s")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes:D2}m{seconds:D2}s");
    }

    internal static string ResolveUniqueClipMp4Path(
        string directory,
        string logicalSourceFileName,
        TimeSpan start,
        TimeSpan end)
    {
        var baseName = Path.GetFileNameWithoutExtension(logicalSourceFileName);
        if (baseName.EndsWith(".flv", StringComparison.OrdinalIgnoreCase))
        {
            baseName = Path.GetFileNameWithoutExtension(baseName);
        }

        var stem = $"{baseName}_clip_{FormatClipTimestampForFileName(start)}-{FormatClipTimestampForFileName(end)}";
        return ResolveUniqueStemMp4Path(directory, stem);
    }

    internal static string ResolveUniqueMp4Path(string directory, string sourceFileName) =>
        ResolveUniqueStemMp4Path(directory, Path.GetFileNameWithoutExtension(sourceFileName));

    private static string ResolveUniqueStemMp4Path(string directory, string stem)
    {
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
