using System.Diagnostics;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Core.Recording;

namespace PeerCast.Nova.App;

internal sealed partial class NovaDailyHttpFlvPlaybackController
{
    public ValueTask<GenesisAutomaticRecordingEvaluationSummary> ObserveAsync(
        IReadOnlyList<GenesisChannelItem> channels,
        CancellationToken cancellationToken = default)
    {
        var now = Stopwatch.GetTimestamp();
        lock (_stateGate)
        {
            foreach (var item in channels)
            {
                if (DailyPcpPlaybackSourceParser.TryParse(item.Source, out var parsed) && parsed is not null)
                {
                    _observedCatalog[parsed.ChannelId.Value] = new ObservedCatalogEntry(item, now);
                }
            }

            if (_active is { } active &&
                _observedCatalog.TryGetValue(active.ChannelId, out var activeEntry) &&
                activeEntry.FetchedTimestamp == now)
            {
                active.CatalogChannel = activeEntry.Channel;
                active.CatalogTimestamp = now;
                active.UptimeAnchor = GenesisPlayerChannelInfo.ReconcileUptimeAnchor(
                    active.UptimeAnchor,
                    activeEntry.Channel.Uptime,
                    now);
            }

            foreach (var additional in _additionalPlaybacks)
            {
                if (_observedCatalog.TryGetValue(additional.ChannelId, out var additionalEntry) &&
                    additionalEntry.FetchedTimestamp == now)
                {
                    additional.CatalogChannel = additionalEntry.Channel;
                    additional.CatalogTimestamp = now;
                    additional.UptimeAnchor = GenesisPlayerChannelInfo.ReconcileUptimeAnchor(
                        additional.UptimeAnchor,
                        additionalEntry.Channel.Uptime,
                        now);
                }
            }

            foreach (var (channelKey, statusState) in _timeshiftStatuses)
            {
                if (_observedCatalog.TryGetValue(channelKey, out var timeshiftEntry) &&
                    timeshiftEntry.FetchedTimestamp == now)
                {
                    statusState.CatalogChannel = timeshiftEntry.Channel;
                    statusState.CatalogTimestamp = now;
                    statusState.UptimeAnchor = GenesisPlayerChannelInfo.ReconcileUptimeAnchor(
                        statusState.UptimeAnchor,
                        timeshiftEntry.Channel.Uptime,
                        now);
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
}
