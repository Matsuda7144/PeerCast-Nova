using System.Globalization;
using System.Security;
using PeerCast.Nova.Core.Recording;
using PeerCast.Nova.Foundation.Logging;
using PeerCast.Nova.Foundation.Threading;

namespace PeerCast.Nova.App;

internal enum GenesisRecordingPromoteStatus
{
    Promoted,
    InvalidTarget,
    NotFound,
    NotTimeshiftFile,
    InUse,
    Failed,
}

internal sealed record GenesisRecordingPromoteResult(
    GenesisRecordingPromoteStatus Status,
    string? DestinationPath = null,
    string? Message = null)
{
    public bool Succeeded => Status == GenesisRecordingPromoteStatus.Promoted;
}

internal sealed record GenesisRecordingTimeshiftCleanupResult(
    int ScannedFileCount,
    int DeletedFileCount,
    long ReclaimedBytes,
    int FailedDeleteCount);

/// <summary>
/// タイムシフト保管フォルダー（&lt;root&gt;\Timeshift）配下の自動削除と永久保存への昇格を管理する。
/// 録画中・再生中・通常保存（親ルート直下）のファイルは絶対に削除しない。
/// </summary>
internal sealed class GenesisRecordingTimeshiftManager : IAsyncDisposable
{
    private static readonly StringComparer PathComparer = GenesisRecordingLibraryKnownRootRegistry.PathComparer;
    private static readonly TimeSpan PeriodicCleanupInterval = TimeSpan.FromHours(1);

    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Func<RecordingTimeshiftPolicy> _getPolicy;
    private readonly Func<GenesisRecordingLibraryKnownRootSnapshot> _getKnownRoots;
    private readonly Func<string?> _getCurrentDirectory;
    private readonly Func<IReadOnlyList<RecordingLiveFileHandle>> _getActiveLiveHandles;
    private readonly Func<IReadOnlyCollection<string>>? _getProtectedPlaybackPaths;
    private readonly TimeProvider _timeProvider;
    private readonly object _lifecycleGate = new();
    private Task? _periodicTask;
    private Task? _disposeTask;
    private int _scheduledPending;

    internal event Action<GenesisRecordingTimeshiftCleanupResult>? CleanupCompleted;

    internal GenesisRecordingTimeshiftManager(
        Func<RecordingTimeshiftPolicy> getPolicy,
        Func<GenesisRecordingLibraryKnownRootSnapshot> getKnownRoots,
        Func<string?> getCurrentDirectory,
        Func<IReadOnlyList<RecordingLiveFileHandle>> getActiveLiveHandles,
        Func<IReadOnlyCollection<string>>? getProtectedPlaybackPaths = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(getPolicy);
        ArgumentNullException.ThrowIfNull(getKnownRoots);
        ArgumentNullException.ThrowIfNull(getCurrentDirectory);
        ArgumentNullException.ThrowIfNull(getActiveLiveHandles);

        _getPolicy = getPolicy;
        _getKnownRoots = getKnownRoots;
        _getCurrentDirectory = getCurrentDirectory;
        _getActiveLiveHandles = getActiveLiveHandles;
        _getProtectedPlaybackPaths = getProtectedPlaybackPaths;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    internal void StartBackgroundMonitor()
    {
        lock (_lifecycleGate)
        {
            if (_disposeTask is not null || _periodicTask is not null)
            {
                return;
            }

            _periodicTask = Task.Run(PeriodicLoopAsync, CancellationToken.None);
        }
    }

    internal void ScheduleCleanup()
    {
        if (_shutdown.IsCancellationRequested)
        {
            return;
        }

        if (Interlocked.Exchange(ref _scheduledPending, 1) != 0)
        {
            return;
        }

        BackgroundTaskRunner.Run(async () =>
        {
            try
            {
                Interlocked.Exchange(ref _scheduledPending, 0);
                if (!_shutdown.IsCancellationRequested)
                {
                    await RunCleanupAsync(_shutdown.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "タイムシフト自動削除の実行に失敗しました。", exception);
            }
        }, "RecordingTimeshift.Cleanup");
    }

    internal async Task<GenesisRecordingTimeshiftCleanupResult> RunCleanupAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        var token = linked.Token;
        token.ThrowIfCancellationRequested();

        await _operationGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            var policy = _getPolicy();
            if (policy.RetentionPeriod is null && policy.MaxTotalBytes is null)
            {
                return new(0, 0, 0, 0);
            }

            var timeshiftDirs = ResolveTimeshiftDirectories();
            if (timeshiftDirs.Count == 0)
            {
                return new(0, 0, 0, 0);
            }

            var protectedPaths = BuildProtectedPathSet();
            var candidates = new List<RecordingTimeshiftFileCandidate>();

            foreach (var dir in timeshiftDirs)
            {
                token.ThrowIfCancellationRequested();
                if (!TryEnumerateTimeshiftCandidates(dir, protectedPaths, candidates, token))
                {
                    continue;
                }
            }

            if (candidates.Count == 0)
            {
                return new(0, 0, 0, 0);
            }

            var plan = RecordingTimeshiftRetentionPlanner.Plan(
                candidates,
                policy,
                _timeProvider.GetUtcNow());

            if (plan.Deletions.Count == 0)
            {
                return new(candidates.Count, 0, 0, 0);
            }

            // 削除直前に最新のアクティブハンドル・再生パスを再取得して二重防御する。
            var latestProtected = BuildProtectedPathSet();
            var deletedCount = 0;
            long reclaimedBytes = 0;
            var failedCount = 0;

            foreach (var item in plan.Deletions)
            {
                token.ThrowIfCancellationRequested();
                if (latestProtected.Contains(item.Path))
                {
                    continue;
                }

                try
                {
                    if (!File.Exists(item.Path))
                    {
                        continue;
                    }

                    var attrs = File.GetAttributes(item.Path);
                    if ((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    {
                        continue;
                    }

                    File.Delete(item.Path);
                    deletedCount++;
                    reclaimedBytes += item.LengthBytes;
                }
                catch (Exception exception) when (IsSafeIoFailure(exception))
                {
                    failedCount++;
                }
            }

            var result = new GenesisRecordingTimeshiftCleanupResult(
                candidates.Count,
                deletedCount,
                reclaimedBytes,
                failedCount);

            if (deletedCount > 0)
            {
                FileNovaLogger.Default.Log(
                    LogLevel.Information,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"タイムシフト自動削除を実行しました: 削除={deletedCount}件 ({reclaimedBytes:N0} B), 対象={candidates.Count}件"));
                CleanupCompleted?.Invoke(result);
            }

            return result;
        }
        finally
        {
            _operationGate.Release();
        }
    }

    internal async ValueTask<GenesisRecordingPromoteResult> PromoteToPermanentAsync(
        string? filePath,
        CancellationToken cancellationToken = default)
    {
        if (!GenesisRecordingLibraryKnownRootRegistry.TryNormalize(filePath, out var normalizedPath) ||
            normalizedPath is null ||
            !IsAllowedMediaExtension(normalizedPath))
        {
            return new(
                GenesisRecordingPromoteStatus.InvalidTarget,
                Message: "指定されたファイルパスは有効な録画ファイルではありません。");
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        var token = linked.Token;
        token.ThrowIfCancellationRequested();

        await _operationGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();

            if (!File.Exists(normalizedPath))
            {
                return new(
                    GenesisRecordingPromoteStatus.NotFound,
                    Message: $"録画ファイルが見つかりません:\n{normalizedPath}");
            }

            FileAttributes attrs;
            try
            {
                attrs = File.GetAttributes(normalizedPath);
            }
            catch (Exception exception) when (IsSafeIoFailure(exception))
            {
                return new(
                    GenesisRecordingPromoteStatus.Failed,
                    Message: $"ファイル状態を確認できませんでした:\n{exception.Message}");
            }

            if ((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            {
                return new(
                    GenesisRecordingPromoteStatus.InvalidTarget,
                    Message: "フォルダーまたはシンボリックリンクは昇格できません。");
            }

            var parentDir = Path.GetDirectoryName(normalizedPath);
            var timeshiftDirs = ResolveTimeshiftDirectories();
            if (string.IsNullOrEmpty(parentDir) || !timeshiftDirs.Contains(parentDir))
            {
                return new(
                    GenesisRecordingPromoteStatus.NotTimeshiftFile,
                    Message: "このファイルはタイムシフトフォルダー内の対象ファイルではありません。");
            }

            var protectedPaths = BuildProtectedPathSet();
            if (protectedPaths.Contains(normalizedPath))
            {
                return new(
                    GenesisRecordingPromoteStatus.InUse,
                    Message: "録画中または再生中のファイルは永久保存へ移動できません。停止してから実行してください。");
            }

            var rootDir = Path.GetDirectoryName(parentDir);
            if (string.IsNullOrEmpty(rootDir))
            {
                return new(
                    GenesisRecordingPromoteStatus.InvalidTarget,
                    Message: "移動先の録画フォルダーを特定できませんでした。");
            }

            var destinationPath = ResolveUniqueDestinationPath(rootDir, Path.GetFileName(normalizedPath));
            try
            {
                File.Move(normalizedPath, destinationPath, overwrite: false);
                return new(
                    GenesisRecordingPromoteStatus.Promoted,
                    destinationPath,
                    $"永久保存へ昇格しました:\n{destinationPath}");
            }
            catch (IOException exception)
            {
                return new(
                    GenesisRecordingPromoteStatus.InUse,
                    Message: $"ファイルが使用中または移動できませんでした:\n{exception.Message}");
            }
            catch (Exception exception) when (IsSafeIoFailure(exception))
            {
                return new(
                    GenesisRecordingPromoteStatus.Failed,
                    Message: $"永久保存への移動に失敗しました:\n{exception.Message}");
            }
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_lifecycleGate)
        {
            _disposeTask ??= DisposeCoreAsync();
            return new ValueTask(_disposeTask);
        }
    }

    private async Task DisposeCoreAsync()
    {
        _shutdown.Cancel();
        if (_periodicTask is { } periodic)
        {
            try
            {
                await periodic.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        await _operationGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        _operationGate.Release();
        _operationGate.Dispose();
        _shutdown.Dispose();
    }

    private async Task PeriodicLoopAsync()
    {
        using var timer = new PeriodicTimer(PeriodicCleanupInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(_shutdown.Token).ConfigureAwait(false))
            {
                try
                {
                    await RunCleanupAsync(_shutdown.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception exception)
                {
                    FileNovaLogger.Default.Log(LogLevel.Warning, "定期タイムシフト自動削除でエラーが発生しました。", exception);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private HashSet<string> ResolveTimeshiftDirectories()
    {
        var dirs = new HashSet<string>(PathComparer);
        var roots = _getKnownRoots();
        foreach (var root in roots.Roots)
        {
            if (GenesisRecordingLibraryKnownRootRegistry.TryNormalize(root.Path, out var normalizedRoot) &&
                normalizedRoot is not null)
            {
                dirs.Add(DefaultRecordingFilePathProvider.GetTimeshiftDirectory(normalizedRoot));
            }
        }

        var currentDir = _getCurrentDirectory();
        if (GenesisRecordingLibraryKnownRootRegistry.TryNormalize(currentDir, out var normalizedCurrent) &&
            normalizedCurrent is not null)
        {
            dirs.Add(DefaultRecordingFilePathProvider.GetTimeshiftDirectory(normalizedCurrent));
        }

        return dirs;
    }

    private HashSet<string> BuildProtectedPathSet()
    {
        var protectedSet = new HashSet<string>(PathComparer);
        foreach (var handle in _getActiveLiveHandles())
        {
            var snapshot = handle.GetSnapshot();
            if (!snapshot.IsClosed)
            {
                if (GenesisRecordingLibraryKnownRootRegistry.TryNormalize(handle.FinalPath, out var finalPath) &&
                    finalPath is not null)
                {
                    protectedSet.Add(finalPath);
                }

                if (GenesisRecordingLibraryKnownRootRegistry.TryNormalize(snapshot.CurrentPath, out var readablePath) &&
                    readablePath is not null)
                {
                    protectedSet.Add(readablePath);
                }
            }
        }

        if (_getProtectedPlaybackPaths is not null)
        {
            foreach (var playbackPath in _getProtectedPlaybackPaths())
            {
                if (GenesisRecordingLibraryKnownRootRegistry.TryNormalize(playbackPath, out var normalized) &&
                    normalized is not null)
                {
                    protectedSet.Add(normalized);
                }
            }
        }

        return protectedSet;
    }

    private static bool TryEnumerateTimeshiftCandidates(
        string timeshiftDir,
        HashSet<string> protectedPaths,
        List<RecordingTimeshiftFileCandidate> candidates,
        CancellationToken token)
    {
        try
        {
            if (!Directory.Exists(timeshiftDir))
            {
                return false;
            }

            var dirInfo = new DirectoryInfo(timeshiftDir);
            if ((dirInfo.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            foreach (var file in dirInfo.EnumerateFiles("*", SearchOption.TopDirectoryOnly))
            {
                token.ThrowIfCancellationRequested();
                if ((file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                {
                    continue;
                }

                if (!GenesisRecordingLibraryKnownRootRegistry.TryNormalize(file.FullName, out var normalizedPath) ||
                    normalizedPath is null ||
                    !PathComparer.Equals(Path.GetDirectoryName(normalizedPath), timeshiftDir) ||
                    !IsAllowedMediaExtension(normalizedPath))
                {
                    continue;
                }

                var isProtected = protectedPaths.Contains(normalizedPath);
                candidates.Add(new RecordingTimeshiftFileCandidate(
                    normalizedPath,
                    file.Length,
                    file.LastWriteTimeUtc,
                    isProtected));
            }

            return true;
        }
        catch (Exception exception) when (IsSafeIoFailure(exception))
        {
            return false;
        }
    }

    private static string ResolveUniqueDestinationPath(string rootDir, string fileName)
    {
        var candidate = Path.Combine(rootDir, fileName);
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (var i = 1; i <= 9999; i++)
        {
            var alt = Path.Combine(rootDir, string.Create(CultureInfo.InvariantCulture, $"{stem}_saved_{i}{ext}"));
            if (!File.Exists(alt))
            {
                return alt;
            }
        }

        return Path.Combine(rootDir, $"{stem}_saved_{Guid.NewGuid():N}{ext}");
    }

    private static bool IsAllowedMediaExtension(string path)
    {
        var ext = Path.GetExtension(path);
        return string.Equals(ext, ".flv", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(ext, ".mp4", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(ext, ".bin", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSafeIoFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or SecurityException or
            ArgumentException or NotSupportedException;
}
