using System.Diagnostics;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Core.Recording;
using PeerCast.Nova.Foundation.Threading;
using PeerCast.Nova.Network.Pcp;
using PeerCast.Nova.Playback;
using PeerCast.Nova.Windows;

namespace PeerCast.Nova.App;

internal interface INovaDailyPlaybackController : IAsyncDisposable
{
    event Action<NovaDailyPlaybackTermination>? PlaybackEnded;

    Task PlayAsync(GenesisChannelItem channel, CancellationToken cancellationToken);

    Task PlayAdditionalAsync(GenesisChannelItem channel, CancellationToken cancellationToken) =>
        PlayAsync(channel, cancellationToken);

    Task StopAsync();
}

internal sealed record NovaDailyPlaybackTermination(string Source, bool Failed);

internal sealed class NovaDailyHttpFlvPlaybackController :
    INovaDailyPlaybackController,
    IGenesisRecordingLibraryController,
    IGenesisRecordingHistoryController,
    IGenesisManualRecordingSessionController,
    IGenesisAutomaticRecordingCatalogObserver,
    IGenesisTimeshiftPlaybackController,
    IGenesisRecordedFileOperationsController
{
    private static readonly TimeSpan BootstrapTimeout = TimeSpan.FromSeconds(30);

    private readonly object _stateGate = new();
    private readonly SemaphoreSlim _commands = new(1, 1);
    private readonly SemaphoreSlim _timeshiftGate = new(1, 1);
    private readonly Func<IDailyPlaybackPlayerLauncher> _createPlayerLauncher;
    private readonly Func<IDailyPlaybackPlayerLauncher?> _createTimeshiftPlayerLauncher;
    private readonly GenesisSharedPcpPlaybackRuntime _sharedPlaybackRuntime;
    private readonly PcpRecordingRuntimeComposition _recordingComposition;
    private readonly GenesisManualRecordingSessionController _manualRecordingController;
    private readonly GenesisAutomaticRecordingEvaluationController
        _automaticRecordingController;
    private readonly Action<string> _setStatus;
    private readonly Action<string> _showError;
    private readonly List<ActivePlayback> _additionalPlaybacks = [];
    private readonly Dictionary<Guid, TimeshiftPlaybackSession> _timeshiftSessions = [];
    private readonly Dictionary<string, RecordedFilePlaybackSession> _recordedFileSessions =
        new(GenesisRecordingLibraryKnownRootRegistry.PathComparer);
    private readonly object _protectedPlaybackPathsGate = new();
    private RecordingTimeshiftHttpHost? _timeshiftHttpHost;
    private ActivePlayback? _active;
    private CancellationTokenSource? _startupCancellation;
    private bool _disposed;

    internal int ActivePlaybackCount
    {
        get
        {
            lock (_stateGate)
            {
                return (_active is not null ? 1 : 0) + _additionalPlaybacks.Count;
            }
        }
    }

    public event Action<NovaDailyPlaybackTermination>? PlaybackEnded;

    public NovaDailyHttpFlvPlaybackController(
        string? explicitPlayerPath,
        Action<string> setStatus,
        Action<string> showError,
        GenesisRecordingOutputDirectorySettings? recordingSettings = null,
        GenesisRecordingHistoryStore? historyStore = null)
        : this(
            () => new PcrPlayerExternalPlayerLauncher(explicitPlayerPath),
            setStatus,
            showError,
            CreateProductionRecordingComposition(recordingSettings, historyStore))
    {
    }

    private NovaDailyHttpFlvPlaybackController(
        Func<IDailyPlaybackPlayerLauncher> createPlayerLauncher,
        Action<string> setStatus,
        Action<string> showError,
        PcpRecordingRuntimeComposition recordingComposition,
        GenesisGuiNextPublicChannelComposition? publicChannels = null,
        Func<IDailyPlaybackPlayerLauncher?>? createTimeshiftPlayerLauncher = null)
        : this(
            createPlayerLauncher,
            setStatus,
            showError,
            recordingComposition,
            new GenesisSharedPcpPlaybackRuntime(recordingComposition, publicChannels),
            ruleSetProvider: null,
            createTimeshiftPlayerLauncher: createTimeshiftPlayerLauncher)
    {
    }

    internal NovaDailyHttpFlvPlaybackController(
        IDailyPlaybackPlayerLauncher playerLauncher,
        Action<string> setStatus,
        Action<string> showError,
        PcpRecordingRuntimeComposition recordingComposition,
        GenesisSharedPcpPlaybackRuntime sharedPlaybackRuntime,
        IGenesisRecordingRuleSetProvider? ruleSetProvider = null,
        Func<IDailyPlaybackPlayerLauncher?>? createTimeshiftPlayerLauncher = null)
        : this(() => playerLauncher, setStatus, showError, recordingComposition, sharedPlaybackRuntime, ruleSetProvider, createTimeshiftPlayerLauncher)
    {
        ArgumentNullException.ThrowIfNull(playerLauncher);
    }

    internal NovaDailyHttpFlvPlaybackController(
        Func<IDailyPlaybackPlayerLauncher> createPlayerLauncher,
        Action<string> setStatus,
        Action<string> showError,
        PcpRecordingRuntimeComposition recordingComposition,
        GenesisSharedPcpPlaybackRuntime sharedPlaybackRuntime,
        IGenesisRecordingRuleSetProvider? ruleSetProvider = null,
        Func<IDailyPlaybackPlayerLauncher?>? createTimeshiftPlayerLauncher = null)
    {
        ArgumentNullException.ThrowIfNull(createPlayerLauncher);
        ArgumentNullException.ThrowIfNull(setStatus);
        ArgumentNullException.ThrowIfNull(showError);
        ArgumentNullException.ThrowIfNull(recordingComposition);
        ArgumentNullException.ThrowIfNull(sharedPlaybackRuntime);
        _createPlayerLauncher = createPlayerLauncher;
        _createTimeshiftPlayerLauncher = createTimeshiftPlayerLauncher ?? ResolveDefaultTimeshiftLauncher;
        _recordingComposition = recordingComposition;
        _sharedPlaybackRuntime = sharedPlaybackRuntime;
        _manualRecordingController = new(
            sharedPlaybackRuntime,
            recordingComposition.Recording);
        _automaticRecordingController = new(
            recordingComposition.Recording,
            sharedPlaybackRuntime,
            ruleSetProvider ?? GenesisRecordingRuleFileProvider.CreateSystem());
        _setStatus = setStatus;
        _showError = showError;
        _recordingComposition.SetProtectedPlaybackPathsProvider(GetProtectedPlaybackPaths);
        _recordingComposition.TimeshiftManager.StartBackgroundMonitor();
        _recordingComposition.TimeshiftManager.ScheduleCleanup();
    }

    private LibMpvPlaybackPlayerLauncher? ResolveDefaultTimeshiftLauncher()
    {
        if (_createPlayerLauncher() is LibMpvPlaybackPlayerLauncher configured)
        {
            return configured;
        }

        var path = LibMpvRuntimeProvisioner.TryFindAvailableLibraryPath();
        return string.IsNullOrWhiteSpace(path) ? null : new LibMpvPlaybackPlayerLauncher(path);
    }

    public ValueTask<GenesisAutomaticRecordingEvaluationSummary> ObserveAsync(
        IReadOnlyList<GenesisChannelItem> channels,
        CancellationToken cancellationToken = default)
    {
        lock (_stateGate)
        {
            if (_active is { } active)
            {
                var updated = channels.FirstOrDefault(c => DailyPcpPlaybackSourceParser.TryParse(c.Source, out var s) && s?.ChannelId.Value == active.ChannelId);
                if (updated is not null)
                {
                    active.CatalogChannel = updated;
                    active.CatalogTimestamp = Stopwatch.GetTimestamp();
                }
            }

            foreach (var additional in _additionalPlaybacks)
            {
                var updated = channels.FirstOrDefault(c => DailyPcpPlaybackSourceParser.TryParse(c.Source, out var s) && s?.ChannelId.Value == additional.ChannelId);
                if (updated is not null)
                {
                    additional.CatalogChannel = updated;
                    additional.CatalogTimestamp = Stopwatch.GetTimestamp();
                }
            }
        }
        return _automaticRecordingController.ObserveAsync(channels, cancellationToken);
    }

    internal IGenesisAutomaticRecordingUserCommands AutomaticRecordingUserCommands => _automaticRecordingController;

    GenesisRecordingHistorySnapshot IGenesisRecordingHistoryController.GetRecordingHistorySnapshot() => GetRecordingHistorySnapshot();
    GenesisRecordingHistoryDurabilitySnapshot? IGenesisRecordingHistoryController.GetRecordingHistoryDurabilitySnapshot() => GetRecordingHistoryDurabilitySnapshot();
    GenesisRecordingLibrarySnapshot IGenesisRecordingHistoryController.GetRecordingLibrarySnapshot() => GetRecordingLibrarySnapshot();

    internal GenesisRecordingHistorySnapshot GetRecordingHistorySnapshot() =>
        _recordingComposition.RecordingHistory.GetSnapshot();

    internal GenesisRecordingHistoryDurabilitySnapshot? GetRecordingHistoryDurabilitySnapshot() =>
        _recordingComposition.GetHistoryDurabilitySnapshot();

    internal GenesisRecordingLibraryKnownRootSnapshot GetKnownRecordingRootsSnapshot() =>
        _recordingComposition.KnownRecordingRoots.GetSnapshot();

    internal GenesisRecordingRootRegistrationResult RegisterRecordingLibraryRoot(string? path) =>
        _recordingComposition.KnownRecordingRoots.RegisterExplicit(path);

    internal GenesisRecordingLibrarySnapshot GetRecordingLibrarySnapshot() =>
        _recordingComposition.RecordingLibrary.GetSnapshot();

    internal Task<GenesisRecordingLibraryRefreshResult> RefreshRecordingLibraryAsync(CancellationToken cancellationToken = default) =>
        _recordingComposition.RecordingLibrary.RefreshAsync(cancellationToken);

    GenesisRecordingLibrarySnapshot IGenesisRecordingLibraryController.GetSnapshot() =>
        GetRecordingLibrarySnapshot();

    Task<GenesisRecordingLibraryRefreshResult> IGenesisRecordingLibraryController.RefreshAsync(CancellationToken cancellationToken) =>
        RefreshRecordingLibraryAsync(cancellationToken);

    internal static NovaDailyHttpFlvPlaybackController CreateWithPlayerLauncherFactory(
        Func<IDailyPlaybackPlayerLauncher> createPlayerLauncher,
        Action<string> setStatus,
        Action<string> showError,
        GenesisRecordingOutputDirectorySettings? recordingSettings = null,
        GenesisRecordingHistoryStore? historyStore = null,
        GenesisGuiNextPublicChannelComposition? publicChannels = null,
        Func<IDailyPlaybackPlayerLauncher?>? createTimeshiftPlayerLauncher = null,
        int? maximumActiveRecordingSessions = null) =>
        new(
            createPlayerLauncher,
            setStatus,
            showError,
            CreateProductionRecordingComposition(recordingSettings, historyStore, maximumActiveRecordingSessions),
            publicChannels,
            createTimeshiftPlayerLauncher);

    internal static PcpRecordingRuntimeComposition CreateProductionRecordingComposition(
        GenesisRecordingOutputDirectorySettings? settings = null,
        GenesisRecordingHistoryStore? historyStore = null,
        int? maximumActiveRecordingSessions = null)
    {
        settings ??= GenesisRecordingOutputDirectorySettings.CreateSystem();
        var diagnostics = RecordingTransformDiagnosticFile.FromEnvironment();
        var maximumSessions = maximumActiveRecordingSessions is >= 1 and <= 64
            ? maximumActiveRecordingSessions.Value
            : PeerCast.Nova.Core.Recording.RecordingFileSink.DefaultMaximumActiveSessionCount;
        try
        {
            return new(() => settings.CurrentRuntimeDirectory, historyStore ?? GenesisRecordingHistoryStore.CreateSystem(),
                maximumActiveSessionCount: maximumSessions,
                defaultRecordingDirectory: settings.DefaultDirectory, diagnostics: diagnostics,
                outputDirectorySettings: settings);
        }
        catch
        {
            if (diagnostics is not null)
                BackgroundTaskRunner.Observe(diagnostics.DisposeAsync(), "Playback.DisposeDiagnostics");
            throw;
        }
    }

    public GenesisRecordingCoreSnapshot GetSnapshot(GenesisChannelItem? channel) =>
        _manualRecordingController.GetSnapshot(channel);

    public GenesisRecordingCoreSnapshot GetSnapshot(ChannelId channelId) =>
        _manualRecordingController.GetSnapshot(channelId);

    public bool IsKnownManualSession(ChannelId channelId, RecordingSessionId sessionId) =>
        _manualRecordingController.IsKnownManualSession(channelId, sessionId);

    public ValueTask<GenesisActiveRecordingSessionSnapshot> GetActiveRecordingSessionsAsync(
        CancellationToken cancellationToken = default) =>
        _manualRecordingController.GetActiveRecordingSessionsAsync(cancellationToken);

    public ValueTask<GenesisManualRecordingSessionSnapshot>
        GetActiveManualRecordingsAsync(CancellationToken cancellationToken = default) =>
        _manualRecordingController.GetActiveManualRecordingsAsync(cancellationToken);

    public bool CanStartTimeshift(ChannelId channelId)
    {
        ArgumentNullException.ThrowIfNull(channelId);
        lock (_stateGate)
        {
            if (_disposed)
            {
                return false;
            }
        }

        return _recordingComposition.Recording.TryGetLiveFileHandle(channelId, out var handle) &&
            handle is not null &&
            !handle.GetSnapshot().IsClosed;
    }

    public async ValueTask<GenesisTimeshiftPlaybackCommandOutcome> StartTimeshiftAsync(
        ChannelId channelId,
        string? channelName,
        string? contactUrl,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channelId);
        cancellationToken.ThrowIfCancellationRequested();

        if (!_recordingComposition.Recording.TryGetLiveFileHandle(channelId, out var liveHandle) ||
            liveHandle is null ||
            liveHandle.GetSnapshot().IsClosed)
        {
            return new(
                GenesisTimeshiftPlaybackCommandKind.Unavailable,
                "このチャンネルは現在録画中ではありません。");
        }

        var launcher = _createTimeshiftPlayerLauncher();
        if (launcher is null)
        {
            return new(
                GenesisTimeshiftPlaybackCommandKind.LibMpvUnavailable,
                "追っかけ再生には内蔵プレイヤー（libmpv）が必要です。設定 ＞ 再生 から libmpv を導入してください。");
        }

        try
        {
            launcher.ValidateConfiguration();
        }
        catch (LibMpvPlaybackException exception)
        {
            return new(GenesisTimeshiftPlaybackCommandKind.LibMpvUnavailable, exception.Message);
        }

        await _timeshiftGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_stateGate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
            }

            if (_timeshiftSessions.Remove(channelId.Value, out var existing))
            {
                _timeshiftHttpHost?.UnregisterSession(existing.SessionId);
                try
                {
                    await existing.Player.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                }
            }

            if (_timeshiftHttpHost is null)
            {
                _timeshiftHttpHost = new RecordingTimeshiftHttpHost();
                _timeshiftHttpHost.Start();
            }

            var host = _timeshiftHttpHost;
            var streamUrl = host.RegisterSession(liveHandle);
            var source = new DailyPlaybackPlayerSource(
                streamUrl,
                string.Empty,
                string.IsNullOrWhiteSpace(channelName) ? null : channelName.Trim(),
                contactUrl,
                PlaybackMediaContainer.FlashVideo)
            {
                IsTimeshift = true,
                TimeshiftDurationSecondsProvider = () => liveHandle.GetSnapshot().LatestTimestampMilliseconds / 1000.0,
                TimeshiftRecordingActiveProvider = () => !liveHandle.GetSnapshot().IsClosed,
                TimeshiftSeekUrlBuilder = ms => host.BuildSeekUrl(liveHandle.SessionId, ms),
                TimeshiftLiveUrlBuilder = () => host.BuildLiveUrl(liveHandle.SessionId),
            };

            IDailyPlaybackPlayerLifetime player;
            try
            {
                player = await launcher.LaunchAsync(source, cancellationToken).ConfigureAwait(false);
            }
            catch (LibMpvPlaybackException exception)
            {
                host.UnregisterSession(liveHandle.SessionId);
                return new(GenesisTimeshiftPlaybackCommandKind.Failed, exception.Message);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                host.UnregisterSession(liveHandle.SessionId);
                throw;
            }
            catch (Exception exception)
            {
                host.UnregisterSession(liveHandle.SessionId);
                return new(
                    GenesisTimeshiftPlaybackCommandKind.Failed,
                    $"追っかけ再生の開始に失敗しました: {exception.Message}");
            }

            var session = new TimeshiftPlaybackSession(channelId.Value, liveHandle.SessionId, liveHandle, player);
            lock (_protectedPlaybackPathsGate)
            {
                _timeshiftSessions[channelId.Value] = session;
            }
            _ = ObserveTimeshiftEndAsync(session);
            return new(GenesisTimeshiftPlaybackCommandKind.Started);
        }
        finally
        {
            _timeshiftGate.Release();
        }
    }

    public bool CanPlayRecordedFileInInternalPlayer()
    {
        lock (_stateGate)
        {
            if (_disposed)
            {
                return false;
            }
        }

        var launcher = _createTimeshiftPlayerLauncher();
        if (launcher is null)
        {
            return false;
        }

        try
        {
            launcher.ValidateConfiguration();
            return true;
        }
        catch (LibMpvPlaybackException)
        {
            return false;
        }
    }

    public async ValueTask<GenesisTimeshiftPlaybackCommandOutcome> StartRecordedFilePlaybackAsync(
        string filePath,
        string? displayTitle,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!GenesisRecordingLibraryKnownRootRegistry.TryNormalize(filePath, out var normalizedPath) ||
            normalizedPath is null ||
            !LibMpvPlaybackPlayerLauncher.IsLocalRecordedFilePath(normalizedPath))
        {
            return new(
                GenesisTimeshiftPlaybackCommandKind.Unavailable,
                $"録画ファイルが見つからないか、再生に対応していない形式です:\n{filePath}");
        }

        var launcher = _createTimeshiftPlayerLauncher();
        if (launcher is null)
        {
            return new(
                GenesisTimeshiftPlaybackCommandKind.LibMpvUnavailable,
                "内蔵プレイヤーで再生するには libmpv が必要です。設定 ＞ 再生 から libmpv を導入してください。");
        }

        try
        {
            launcher.ValidateConfiguration();
        }
        catch (LibMpvPlaybackException exception)
        {
            return new(GenesisTimeshiftPlaybackCommandKind.LibMpvUnavailable, exception.Message);
        }

        await _timeshiftGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_stateGate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
            }

            RecordedFilePlaybackSession? existing;
            lock (_protectedPlaybackPathsGate)
            {
                _recordedFileSessions.Remove(normalizedPath, out existing);
            }

            if (existing is not null)
            {
                try
                {
                    await existing.Player.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                }
            }

            var container = string.Equals(Path.GetExtension(normalizedPath), ".mp4", StringComparison.OrdinalIgnoreCase)
                ? PlaybackMediaContainer.FragmentedMp4
                : PlaybackMediaContainer.FlashVideo;
            var title = string.IsNullOrWhiteSpace(displayTitle)
                ? Path.GetFileName(normalizedPath)
                : displayTitle.Trim();
            var source = new DailyPlaybackPlayerSource(
                normalizedPath,
                string.Empty,
                title,
                null,
                container)
            {
                IsLocalRecordedFile = true,
                TimeshiftRecordingActiveProvider = static () => false,
            };

            IDailyPlaybackPlayerLifetime player;
            try
            {
                player = await launcher.LaunchAsync(source, cancellationToken).ConfigureAwait(false);
            }
            catch (LibMpvPlaybackException exception)
            {
                return new(GenesisTimeshiftPlaybackCommandKind.Failed, exception.Message);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                return new(
                    GenesisTimeshiftPlaybackCommandKind.Failed,
                    $"録画ファイルの再生開始に失敗しました: {exception.Message}");
            }

            var session = new RecordedFilePlaybackSession(normalizedPath, player);
            lock (_protectedPlaybackPathsGate)
            {
                _recordedFileSessions[normalizedPath] = session;
            }

            _ = ObserveRecordedFilePlaybackEndAsync(session);
            return new(GenesisTimeshiftPlaybackCommandKind.Started);
        }
        finally
        {
            _timeshiftGate.Release();
        }
    }

    public async ValueTask<GenesisRecordingPromoteResult> PromoteTimeshiftToPermanentAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        lock (_stateGate)
        {
            if (_disposed)
            {
                return new GenesisRecordingPromoteResult(
                    GenesisRecordingPromoteStatus.Failed,
                    Message: "アプリ終了中のため永久保存へ昇格できません。");
            }
        }

        var result = await _recordingComposition.TimeshiftManager
            .PromoteToPermanentAsync(filePath, cancellationToken)
            .ConfigureAwait(false);
        if (result.Succeeded)
        {
            // 昇格後に履歴経由で「タイムシフト（消失）」行が残らないよう、元のタイムシフトパスを除外する。
            _ = _recordingComposition.ExcludedLibraryPaths.Exclude(filePath);
        }

        return result;
    }

    public ValueTask<GenesisRecordingLibraryExcludeResult> RemoveFromLibraryAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_stateGate)
        {
            if (_disposed)
            {
                return ValueTask.FromResult(new GenesisRecordingLibraryExcludeResult(
                    GenesisRecordingLibraryExcludeStatus.Failed,
                    "アプリ終了中のためライブラリから削除できません。"));
            }
        }

        return ValueTask.FromResult(_recordingComposition.ExcludedLibraryPaths.Exclude(filePath));
    }

    public ValueTask<GenesisRecordingRemuxResult> RemuxRecordedFileToMp4Async(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        lock (_stateGate)
        {
            if (_disposed)
            {
                return ValueTask.FromResult(new GenesisRecordingRemuxResult(
                    GenesisRecordingRemuxStatus.Failed,
                    Message: "アプリ終了中のため MP4 変換を開始できません。"));
            }
        }

        return _recordingComposition.RemuxService.RemuxToMp4Async(filePath, cancellationToken);
    }

    private IReadOnlyCollection<string> GetProtectedPlaybackPaths()
    {
        lock (_protectedPlaybackPathsGate)
        {
            if (_timeshiftSessions.Count == 0 && _recordedFileSessions.Count == 0)
            {
                return Array.Empty<string>();
            }

            var paths = new List<string>(_timeshiftSessions.Count * 2 + _recordedFileSessions.Count);
            foreach (var session in _timeshiftSessions.Values)
            {
                paths.Add(session.LiveHandle.FinalPath);
                var readable = session.LiveHandle.GetSnapshot().CurrentPath;
                if (!string.IsNullOrWhiteSpace(readable))
                {
                    paths.Add(readable);
                }
            }

            foreach (var filePath in _recordedFileSessions.Keys)
            {
                paths.Add(filePath);
            }

            return paths;
        }
    }

    private async Task ObserveRecordedFilePlaybackEndAsync(RecordedFilePlaybackSession session)
    {
        try
        {
            await session.Player.Completion.ConfigureAwait(false);
        }
        catch
        {
        }

        await _timeshiftGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_protectedPlaybackPathsGate)
            {
                if (_recordedFileSessions.TryGetValue(session.FilePath, out var current) &&
                    ReferenceEquals(current, session))
                {
                    _ = _recordedFileSessions.Remove(session.FilePath);
                }
            }

            await session.Player.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
        }
        finally
        {
            _timeshiftGate.Release();
        }
    }

    private async Task ObserveTimeshiftEndAsync(TimeshiftPlaybackSession session)
    {
        try
        {
            await session.Player.Completion.ConfigureAwait(false);
        }
        catch
        {
        }

        await _timeshiftGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_protectedPlaybackPathsGate)
            {
                if (_timeshiftSessions.TryGetValue(session.ChannelKey, out var current) &&
                    ReferenceEquals(current, session))
                {
                    _ = _timeshiftSessions.Remove(session.ChannelKey);
                }
            }

            _timeshiftHttpHost?.UnregisterSession(session.SessionId);
            await session.Player.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
        }
        finally
        {
            _timeshiftGate.Release();
        }
    }

    private async Task DisposeTimeshiftSessionsAsync()
    {
        await _timeshiftGate.WaitAsync().ConfigureAwait(false);
        try
        {
            TimeshiftPlaybackSession[] sessions;
            RecordedFilePlaybackSession[] recordedSessions;
            lock (_protectedPlaybackPathsGate)
            {
                sessions = _timeshiftSessions.Values.ToArray();
                _timeshiftSessions.Clear();
                recordedSessions = _recordedFileSessions.Values.ToArray();
                _recordedFileSessions.Clear();
            }

            foreach (var session in sessions)
            {
                _timeshiftHttpHost?.UnregisterSession(session.SessionId);
                try
                {
                    await session.Player.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                }
            }

            foreach (var recorded in recordedSessions)
            {
                try
                {
                    await recorded.Player.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                }
            }

            if (_timeshiftHttpHost is not null)
            {
                await _timeshiftHttpHost.DisposeAsync().ConfigureAwait(false);
                _timeshiftHttpHost = null;
            }
        }
        finally
        {
            _timeshiftGate.Release();
            _timeshiftGate.Dispose();
        }
    }

    public ValueTask<GenesisManualRecordingCommandOutcome> StartAsync(
        GenesisChannelItem channel,
        CancellationToken cancellationToken = default) =>
        _manualRecordingController.StartAsync(channel, cancellationToken);

    public ValueTask<GenesisManualRecordingCommandOutcome> StopAsync(
        GenesisChannelItem channel,
        CancellationToken cancellationToken = default) =>
        _manualRecordingController.StopAsync(channel, cancellationToken);

    public ValueTask<GenesisManualRecordingCommandOutcome> StopAsync(
        ChannelId channelId,
        RecordingSessionId expectedSessionId,
        CancellationToken cancellationToken = default) =>
        _manualRecordingController.StopAsync(
            channelId,
            expectedSessionId,
            cancellationToken);

    public async Task PlayAsync(
        GenesisChannelItem channel,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(channel);
        await _commands.WaitAsync(cancellationToken).ConfigureAwait(false);
        using var startupCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        ActivePlayback? startingPlayback = null;

        try
        {
            lock (_stateGate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _startupCancellation = startupCancellation;
            }

            if (!DailyPcpPlaybackSourceParser.TryParse(channel.Source, out var source) ||
                source is null)
            {
                throw new InvalidOperationException(
                    "The selected channel does not provide a valid pcp://.../channel/<id> source.");
            }

            var playerLauncher = _createPlayerLauncher();
            playerLauncher.ValidateConfiguration();
            await StopActiveCoreAsync().ConfigureAwait(false);
            startupCancellation.Token.ThrowIfCancellationRequested();

            var ready = new TaskCompletionSource<string>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            ActivePlayback? active = null;
            var host = new PcpHttpFlvPlaybackHost(
                streamUrlReady: streamUrl => ready.TrySetResult(streamUrl),
                playerChannelInfo: id => ReadPlayerInfo(active, id));
            active = new ActivePlayback(host) { ChannelId = source.ChannelId.Value, CatalogChannel = channel };
            startingPlayback = active;
            lock (_stateGate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _active = active;
            }

            _setStatus($"{channel.Name}: PCP接続中…");
            host.Start();
            var playbackAttachment = await _sharedPlaybackRuntime.AttachPlaybackAsync(
                source,
                (channelId, sessionId) => host.Create(channelId, sessionId),
                startupCancellation.Token).ConfigureAwait(false);
            active.Consumer = playbackAttachment.Consumer;
            active.Registration = playbackAttachment.Registration;
            active.OwnerTask = playbackAttachment.OwnerCompletion;
            active.Attachment = playbackAttachment;

            _setStatus($"{channel.Name}: ストリームを準備しています…");
            Task readyOrEnded;
            try
            {
                readyOrEnded = await Task.WhenAny(ready.Task, active.OwnerTask)
                    .WaitAsync(BootstrapTimeout, startupCancellation.Token)
                    .ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw NovaDailyPlaybackStartupException.HeaderTimeout();
            }
            if (ReferenceEquals(readyOrEnded, active.OwnerTask))
            {
                var result = await active.OwnerTask.ConfigureAwait(false);
                throw NovaDailyPlaybackStartupException.FromResult(result, playbackAttachment.ReadFault?.Invoke());
            }

            var streamUrl = await ready.Task.ConfigureAwait(false);
            startupCancellation.Token.ThrowIfCancellationRequested();
            _setStatus($"{channel.Name}: プレイヤー起動中…");
            var info = ReadPlayerInfo(active, source.ChannelId.Value);
            active.Player = await playerLauncher.LaunchAsync(
                new(streamUrl, host.PlaylistUrlFor(source.ChannelId),
                    info?.Metadata.Name ?? channel.Name, info is null ? channel.ContactUrl : info.Metadata.ContactUrl),
                startupCancellation.Token).ConfigureAwait(false);
            _setStatus($"{channel.Name}: 再生中");
            _ = ObservePlaybackEndAsync(active, channel.Name, channel.Source);
        }
        catch
        {
            if (startingPlayback is not null)
            {
                await StopActiveCoreAsync().ConfigureAwait(false);
            }

            throw;
        }
        finally
        {
            lock (_stateGate)
            {
                if (ReferenceEquals(_startupCancellation, startupCancellation))
                {
                    _startupCancellation = null;
                }
            }

            _commands.Release();
        }
    }

    public async Task PlayAdditionalAsync(
        GenesisChannelItem channel,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(channel);
        await _commands.WaitAsync(cancellationToken).ConfigureAwait(false);
        using var startupCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        ActivePlayback? startingPlayback = null;

        try
        {
            lock (_stateGate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _startupCancellation = startupCancellation;
            }

            if (!DailyPcpPlaybackSourceParser.TryParse(channel.Source, out var source) ||
                source is null)
            {
                throw new InvalidOperationException(
                    "The selected channel does not provide a valid pcp://.../channel/<id> source.");
            }

            var playerLauncher = _createPlayerLauncher();
            playerLauncher.ValidateConfiguration();
            startupCancellation.Token.ThrowIfCancellationRequested();

            var ready = new TaskCompletionSource<string>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            ActivePlayback? additional = null;
            var host = new PcpHttpFlvPlaybackHost(
                streamUrlReady: streamUrl => ready.TrySetResult(streamUrl),
                playerChannelInfo: id => ReadPlayerInfo(additional, id));
            additional = new ActivePlayback(host) { ChannelId = source.ChannelId.Value, CatalogChannel = channel };
            startingPlayback = additional;
            bool promotedToPrimary;
            lock (_stateGate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_active is null)
                {
                    _active = additional;
                    promotedToPrimary = true;
                }
                else
                {
                    _additionalPlaybacks.Add(additional);
                    promotedToPrimary = false;
                }
            }

            _setStatus($"{channel.Name}: PCP接続中…");
            host.Start();
            var playbackAttachment = await _sharedPlaybackRuntime.AttachPlaybackAsync(
                source,
                (channelId, sessionId) => host.Create(channelId, sessionId),
                startupCancellation.Token).ConfigureAwait(false);
            additional.Consumer = playbackAttachment.Consumer;
            additional.Registration = playbackAttachment.Registration;
            additional.OwnerTask = playbackAttachment.OwnerCompletion;
            additional.Attachment = playbackAttachment;

            _setStatus($"{channel.Name}: ストリームを準備しています…");
            Task readyOrEnded;
            try
            {
                readyOrEnded = await Task.WhenAny(ready.Task, additional.OwnerTask)
                    .WaitAsync(BootstrapTimeout, startupCancellation.Token)
                    .ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw NovaDailyPlaybackStartupException.HeaderTimeout();
            }

            if (ReferenceEquals(readyOrEnded, additional.OwnerTask))
            {
                var result = await additional.OwnerTask.ConfigureAwait(false);
                throw NovaDailyPlaybackStartupException.FromResult(result, playbackAttachment.ReadFault?.Invoke());
            }

            var streamUrl = await ready.Task.ConfigureAwait(false);
            startupCancellation.Token.ThrowIfCancellationRequested();
            _setStatus($"{channel.Name}: プレイヤー起動中…");
            var info = ReadPlayerInfo(additional, source.ChannelId.Value);
            additional.Player = await playerLauncher.LaunchAsync(
                new(streamUrl, host.PlaylistUrlFor(source.ChannelId),
                    info?.Metadata.Name ?? channel.Name, info is null ? channel.ContactUrl : info.Metadata.ContactUrl),
                startupCancellation.Token).ConfigureAwait(false);
            _setStatus(promotedToPrimary ? $"{channel.Name}: 再生中" : $"{channel.Name}: 別ウィンドウで再生中");
            _ = ObservePlaybackEndAsync(additional, channel.Name, channel.Source);
        }
        catch
        {
            if (startingPlayback is not null)
            {
                await DisposeSpecificInstanceAsync(startingPlayback).ConfigureAwait(false);
            }

            throw;
        }
        finally
        {
            lock (_stateGate)
            {
                if (ReferenceEquals(_startupCancellation, startupCancellation))
                {
                    _startupCancellation = null;
                }
            }

            _commands.Release();
        }
    }

    public async Task StopAsync()
    {
        lock (_stateGate)
        {
            try
            {
                _startupCancellation?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Startup completed while Stop was waiting for ownership.
            }
        }

        await _commands.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopAllPlaybacksCoreAsync().ConfigureAwait(false);
            _setStatus("Ready");
        }
        finally
        {
            _commands.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_stateGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                _startupCancellation?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Startup completed while shutdown was requested.
            }
        }

        Exception? cleanupFailure = null;
        try
        {
            await _automaticRecordingController.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            cleanupFailure = cleanupFailure is null
                ? exception
                : new AggregateException(
                    "External playback cleanup failed during shutdown.",
                    cleanupFailure,
                    exception);
        }

        await _commands.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopAllPlaybacksCoreAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            cleanupFailure = exception;
        }
        finally
        {
            _commands.Release();
            _commands.Dispose();
        }

        try
        {
            await DisposeTimeshiftSessionsAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            cleanupFailure ??= exception;
        }

        try
        {
            await _manualRecordingController.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            cleanupFailure = cleanupFailure is null
                ? exception
                : new AggregateException(
                    "Manual recording commands did not drain cleanly during shutdown.",
                    cleanupFailure,
                    exception);
        }

        try
        {
            // Recording sessions release their fan-out leases before the
            // relay runtime disposes the shared upstream owners.
            await _recordingComposition.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            cleanupFailure = cleanupFailure is null
                ? exception
                : new AggregateException(
                    "Playback and shared recording ownership did not shut down cleanly.",
                    cleanupFailure,
                    exception);
        }

        try
        {
            await _sharedPlaybackRuntime.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            cleanupFailure = cleanupFailure is null
                ? exception
                : new AggregateException(
                    "The shared PCP playback owner failed to release its application state.",
                    cleanupFailure,
                    exception);
        }

        if (cleanupFailure is not null)
        {
            throw cleanupFailure;
        }
    }

    private async Task StopAllPlaybacksCoreAsync()
    {
        List<Exception>? failures = null;
        try
        {
            await StopActiveCoreAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            (failures ??= []).Add(exception);
        }

        try
        {
            await StopAllAdditionalCoreAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            (failures ??= []).Add(exception);
        }

        if (failures is { Count: > 0 })
        {
            throw failures.Count == 1
                ? failures[0]
                : new AggregateException("The playback sessions did not clean up completely.", failures);
        }
    }

    private async Task StopAllAdditionalCoreAsync()
    {
        ActivePlayback[] additionals;
        lock (_stateGate)
        {
            if (_additionalPlaybacks.Count == 0)
            {
                return;
            }

            additionals = [.. _additionalPlaybacks];
            _additionalPlaybacks.Clear();
        }

        List<Exception>? failures = null;
        foreach (var additional in additionals)
        {
            try
            {
                await DisposePlaybackInstanceAsync(additional).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                (failures ??= []).Add(exception);
            }
        }

        if (failures is { Count: > 0 })
        {
            throw failures.Count == 1
                ? failures[0]
                : new AggregateException("Additional playback sessions did not clean up completely.", failures);
        }
    }

    private async Task DisposeSpecificInstanceAsync(ActivePlayback instance)
    {
        bool removed;
        lock (_stateGate)
        {
            if (ReferenceEquals(_active, instance))
            {
                if (_additionalPlaybacks.Count > 0)
                {
                    _active = _additionalPlaybacks[0];
                    _additionalPlaybacks.RemoveAt(0);
                }
                else
                {
                    _active = null;
                }

                removed = true;
            }
            else
            {
                removed = _additionalPlaybacks.Remove(instance);
            }
        }

        if (!removed)
        {
            return;
        }

        await DisposePlaybackInstanceAsync(instance).ConfigureAwait(false);
    }

    private async Task StopActiveCoreAsync()
    {
        ActivePlayback? active;
        lock (_stateGate)
        {
            active = _active;
            _active = null;
        }

        if (active is null)
        {
            return;
        }

        await DisposePlaybackInstanceAsync(active).ConfigureAwait(false);
    }

    private static async Task DisposePlaybackInstanceAsync(ActivePlayback active)
    {
        List<Exception>? failures = null;
        await CleanupStepAsync(
            () => active.Player?.DisposeAsync().AsTask() ?? Task.CompletedTask,
            failures ??= []).ConfigureAwait(false);

        if (active.Registration is not null)
        {
            await CleanupStepAsync(
                () => active.Registration.DisposeAsync().AsTask(),
                failures ??= []).ConfigureAwait(false);
        }

        if (active.Consumer is not null)
        {
            await CleanupStepAsync(
                () => active.Consumer.DisposeAsync().AsTask(),
                failures ??= []).ConfigureAwait(false);
        }

        await CleanupStepAsync(
            () => active.Host.DisposeAsync().AsTask(),
            failures ??= []).ConfigureAwait(false);

        if (failures is { Count: > 0 })
        {
            throw new AggregateException("The playback session did not clean up completely.", failures);
        }
    }

    private async Task ObservePlaybackEndAsync(
        ActivePlayback instance,
        string channelName,
        string source)
    {
        try
        {
            var ownerTask = instance.OwnerTask;
            var playerCompletion = instance.Player!.Completion;
            var endedTask = ownerTask is null
                ? playerCompletion
                : await Task.WhenAny(ownerTask, playerCompletion)
                    .ConfigureAwait(false);
            bool failed;
            if (ownerTask is not null && ReferenceEquals(endedTask, ownerTask))
            {
                failed = await IsSharedOwnerTerminalFailureAsync(ownerTask)
                    .ConfigureAwait(false);
            }
            else
            {
                await endedTask.ConfigureAwait(false);
                failed = false;
            }

            await CompleteEndedPlaybackAsync(
                instance,
                source,
                failed,
                failed
                    ? $"{channelName}: 再生セッションが予期せず終了しました"
                    : $"{channelName}: 再生が終了しました").ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            if (!TryDetachPlaybackInstance(instance, out var remainingCount, consumeOnly: false))
            {
                return;
            }

            try
            {
                _showError($"再生セッションが終了しました: {exception.Message}");
            }
            catch
            {
                // Error presentation must not prevent ownership cleanup.
            }

            if (remainingCount == 0)
            {
                PublishPlaybackEnded(source, failed: true);
            }

            try
            {
                await _commands.WaitAsync().ConfigureAwait(false);
                try
                {
                    await DisposePlaybackInstanceAsync(instance).ConfigureAwait(false);
                    _setStatus(ActivePlaybackCount > 0 ? "再生中" : "Ready");
                }
                finally
                {
                    _commands.Release();
                }
            }
            catch
            {
                // The original session failure has already been reported.
            }
        }
    }

    private async Task CompleteEndedPlaybackAsync(
        ActivePlayback instance,
        string source,
        bool failed,
        string finalStatusText)
    {
        await _commands.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!TryDetachPlaybackInstance(instance, out var remainingCount, consumeOnly: true))
            {
                return;
            }

            await DisposePlaybackInstanceAsync(instance).ConfigureAwait(false);
            if (remainingCount == 0)
            {
                PublishPlaybackEnded(source, failed);
                _setStatus(finalStatusText);
            }
            else
            {
                _setStatus("再生中");
            }
        }
        finally
        {
            _commands.Release();
        }
    }

    private bool TryDetachPlaybackInstance(ActivePlayback instance, out int remainingCount, bool consumeOnly)
    {
        _ = consumeOnly;
        lock (_stateGate)
        {
            bool detached;
            if (ReferenceEquals(_active, instance))
            {
                if (_additionalPlaybacks.Count > 0)
                {
                    _active = _additionalPlaybacks[0];
                    _additionalPlaybacks.RemoveAt(0);
                }
                else
                {
                    _active = null;
                }

                detached = true;
            }
            else
            {
                detached = _additionalPlaybacks.Remove(instance);
            }

            remainingCount = (_active is null ? 0 : 1) + _additionalPlaybacks.Count;
            return detached;
        }
    }

    internal static async Task<bool> IsSessionTerminalFailureAsync(
        Task<PcpChannelSessionResult> sessionTask)
    {
        ArgumentNullException.ThrowIfNull(sessionTask);
        try
        {
            var result = await sessionTask.ConfigureAwait(false);
            return result.EndReason != PcpChannelSessionEndReason.Stopped;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch
        {
            return true;
        }
    }

    internal static async Task<bool> IsSharedOwnerTerminalFailureAsync(
        Task<PcpRelayCoordinatorResult> ownerTask)
    {
        ArgumentNullException.ThrowIfNull(ownerTask);
        try
        {
            var result = await ownerTask.ConfigureAwait(false);
            return result.EndReason != PcpRelayCoordinatorEndReason.Stopped;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch
        {
            return true;
        }
    }

    private void PublishPlaybackEnded(string source, bool failed)
    {
        try
        {
            PlaybackEnded?.Invoke(new(source, failed));
        }
        catch
        {
            // Playback cleanup must not depend on GUI state observers.
        }
    }

    private static async Task CleanupStepAsync(
        Func<Task> cleanup,
        List<Exception> failures)
    {
        try
        {
            await cleanup().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
    }

    private PcpPlayerChannelInfo? ReadPlayerInfo(ActivePlayback? active, Guid id)
    {
        lock (_stateGate)
        {
            if (active is null ||
                (!ReferenceEquals(active, _active) && !_additionalPlaybacks.Contains(active)) ||
                active.ChannelId != id ||
                active.CatalogChannel is null)
            {
                return null;
            }

            return GenesisPlayerChannelInfo.Create(active.CatalogChannel, active.Attachment?.ReadStatus?.Invoke(),
                active.Attachment?.ReadPeerCounts?.Invoke(), Stopwatch.GetElapsedTime(active.StartTimestamp),
                Stopwatch.GetElapsedTime(active.CatalogTimestamp));
        }
    }

    private sealed class ActivePlayback(PcpHttpFlvPlaybackHost host)
    {
        public Guid ChannelId { get; init; }
        public GenesisChannelItem? CatalogChannel { get; set; }
        public long StartTimestamp { get; } = Stopwatch.GetTimestamp();
        public long CatalogTimestamp { get; set; } = Stopwatch.GetTimestamp();
        public GenesisSharedPcpPlaybackAttachment? Attachment { get; set; }
        public PcpHttpFlvPlaybackHost Host { get; } = host;

        public IOwnedPcpChannelPacketConsumer? Consumer { get; set; }

        public PcpRelayConsumerRegistration? Registration { get; set; }

        public Task<PcpRelayCoordinatorResult>? OwnerTask { get; set; }

        public IDailyPlaybackPlayerLifetime? Player { get; set; }
    }

    private sealed record TimeshiftPlaybackSession(
        Guid ChannelKey,
        RecordingSessionId SessionId,
        RecordingLiveFileHandle LiveHandle,
        IDailyPlaybackPlayerLifetime Player);

    private sealed record RecordedFilePlaybackSession(
        string FilePath,
        IDailyPlaybackPlayerLifetime Player);
}
