using System.Diagnostics;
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

internal sealed partial class NovaDailyHttpFlvPlaybackController :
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
    private readonly Dictionary<Guid, ObservedCatalogEntry> _observedCatalog = [];
    private readonly Dictionary<Guid, TimeshiftChannelStatusState> _timeshiftStatuses = [];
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

            var now = Stopwatch.GetTimestamp();
            var broadcastUptime = GenesisPlayerChannelInfo.ResolveElapsedUptime(active.UptimeAnchor, now);
            var elapsed = Stopwatch.GetElapsedTime(active.StartTimestamp, now);
            var catalogAge = Stopwatch.GetElapsedTime(active.CatalogTimestamp, now);
            return GenesisPlayerChannelInfo.Create(
                active.CatalogChannel,
                active.Attachment?.ReadStatus?.Invoke(),
                active.Attachment?.ReadPeerCounts?.Invoke(),
                elapsed > TimeSpan.Zero ? elapsed : TimeSpan.Zero,
                catalogAge > TimeSpan.Zero ? catalogAge : TimeSpan.Zero,
                broadcastUptime);
        }
    }

    private LibMpvPlaybackChannelStatus? ReadLibMpvChannelStatus(
        ActivePlayback? active,
        Guid id,
        PlaybackMediaContainer container = PlaybackMediaContainer.FlashVideo)
    {
        var info = ReadPlayerInfo(active, id);
        return info is null ? null : GenesisPlayerChannelInfo.ToLibMpvChannelStatus(info, container);
    }

    private LibMpvPlaybackChannelStatus? ReadTimeshiftLibMpvChannelStatus(TimeshiftChannelStatusState statusState)
    {
        GenesisChannelItem? catalog;
        long startTimestamp;
        long catalogTimestamp;
        GenesisPlayerChannelInfo.BroadcastUptimeAnchor? uptimeAnchor;
        lock (_stateGate)
        {
            catalog = statusState.CatalogChannel;
            startTimestamp = statusState.StartTimestamp;
            catalogTimestamp = statusState.CatalogTimestamp;
            uptimeAnchor = statusState.UptimeAnchor;
        }

        if (catalog is null)
        {
            return null;
        }

        _ = _sharedPlaybackRuntime.TryReadLiveChannelInfo(statusState.ChannelId, out var pcpStatus, out var peers);
        var now = Stopwatch.GetTimestamp();
        var broadcastUptime = GenesisPlayerChannelInfo.ResolveElapsedUptime(uptimeAnchor, now);
        var elapsed = Stopwatch.GetElapsedTime(startTimestamp, now);
        var catalogAge = Stopwatch.GetElapsedTime(catalogTimestamp, now);
        var info = GenesisPlayerChannelInfo.Create(
            catalog,
            pcpStatus,
            peers,
            elapsed > TimeSpan.Zero ? elapsed : TimeSpan.Zero,
            catalogAge > TimeSpan.Zero ? catalogAge : TimeSpan.Zero,
            broadcastUptime);
        return GenesisPlayerChannelInfo.ToLibMpvChannelStatus(info, PlaybackMediaContainer.FlashVideo);
    }

    private (long CatalogTimestamp, GenesisPlayerChannelInfo.BroadcastUptimeAnchor? UptimeAnchor) InitializeCatalogTimingLocked(
        Guid channelId,
        GenesisChannelItem channel)
    {
        var now = Stopwatch.GetTimestamp();
        var catalogTimestamp = now;
        if (_observedCatalog.TryGetValue(channelId, out var observed) &&
            observed.Channel.Uptime == channel.Uptime)
        {
            catalogTimestamp = observed.FetchedTimestamp;
        }

        var uptimeAnchor = channel.Uptime is { } uptime && uptime >= TimeSpan.Zero
            ? new GenesisPlayerChannelInfo.BroadcastUptimeAnchor(uptime, catalogTimestamp)
            : (GenesisPlayerChannelInfo.BroadcastUptimeAnchor?)null;
        return (catalogTimestamp, uptimeAnchor);
    }

    private sealed record ObservedCatalogEntry(GenesisChannelItem Channel, long FetchedTimestamp);

    private sealed class ActivePlayback(PcpHttpFlvPlaybackHost host)
    {
        public Guid ChannelId { get; init; }
        public GenesisChannelItem? CatalogChannel { get; set; }
        public long StartTimestamp { get; } = Stopwatch.GetTimestamp();
        public long CatalogTimestamp { get; set; } = Stopwatch.GetTimestamp();
        public GenesisPlayerChannelInfo.BroadcastUptimeAnchor? UptimeAnchor { get; set; }
        public GenesisSharedPcpPlaybackAttachment? Attachment { get; set; }
        public PcpHttpFlvPlaybackHost Host { get; } = host;

        public IOwnedPcpChannelPacketConsumer? Consumer { get; set; }

        public PcpRelayConsumerRegistration? Registration { get; set; }

        public Task<PcpRelayCoordinatorResult>? OwnerTask { get; set; }

        public IDailyPlaybackPlayerLifetime? Player { get; set; }
    }

    private sealed class TimeshiftChannelStatusState
    {
        public required PeerCast.Nova.Core.Channels.ChannelId ChannelId { get; init; }
        public GenesisChannelItem? CatalogChannel { get; set; }
        public long StartTimestamp { get; } = Stopwatch.GetTimestamp();
        public long CatalogTimestamp { get; set; } = Stopwatch.GetTimestamp();
        public GenesisPlayerChannelInfo.BroadcastUptimeAnchor? UptimeAnchor { get; set; }
    }

    private sealed record TimeshiftPlaybackSession(
        Guid ChannelKey,
        RecordingSessionId SessionId,
        RecordingLiveFileHandle LiveHandle,
        IDailyPlaybackPlayerLifetime Player,
        TimeshiftChannelStatusState StatusState);

    private sealed record RecordedFilePlaybackSession(
        string FilePath,
        IDailyPlaybackPlayerLifetime Player);
}
