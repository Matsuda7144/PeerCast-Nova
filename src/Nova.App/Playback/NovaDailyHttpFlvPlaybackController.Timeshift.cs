using System.Diagnostics;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Core.Media;
using PeerCast.Nova.Playback;
using PeerCast.Nova.Windows;

namespace PeerCast.Nova.App;

internal sealed partial class NovaDailyHttpFlvPlaybackController
{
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
                RemoveTimeshiftStatusIfCurrent(existing.ChannelKey, existing.StatusState);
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
            var logicalFinalPath = liveHandle.GetSnapshot().FinalPath;
            TimeshiftChannelStatusState statusState;
            lock (_stateGate)
            {
                var now = Stopwatch.GetTimestamp();
                if (_observedCatalog.TryGetValue(channelId.Value, out var observed))
                {
                    var uptimeAnchor = observed.Channel.Uptime is { } uptime && uptime >= TimeSpan.Zero
                        ? new GenesisPlayerChannelInfo.BroadcastUptimeAnchor(uptime, observed.FetchedTimestamp)
                        : (GenesisPlayerChannelInfo.BroadcastUptimeAnchor?)null;
                    statusState = new TimeshiftChannelStatusState
                    {
                        ChannelId = channelId,
                        CatalogChannel = observed.Channel,
                        CatalogTimestamp = observed.FetchedTimestamp,
                        UptimeAnchor = uptimeAnchor,
                    };
                }
                else
                {
                    var fallbackName = string.IsNullOrWhiteSpace(channelName)
                        ? channelId.Value.ToString("N").ToUpperInvariant()
                        : channelName.Trim();
                    statusState = new TimeshiftChannelStatusState
                    {
                        ChannelId = channelId,
                        CatalogChannel = new GenesisChannelItem(
                            fallbackName,
                            string.Empty,
                            ChannelId: channelId.Value.ToString("N").ToUpperInvariant())
                        {
                            ContactUrl = contactUrl,
                        },
                        CatalogTimestamp = now,
                    };
                }

                _timeshiftStatuses[channelId.Value] = statusState;
            }

            var source = new DailyPlaybackPlayerSource(
                streamUrl,
                string.Empty,
                string.IsNullOrWhiteSpace(channelName) ? null : channelName.Trim(),
                contactUrl,
                PlaybackMediaContainer.FlashVideo)
            {
                IsTimeshift = true,
                ChannelStatusProvider = () => ReadTimeshiftLibMpvChannelStatus(statusState),
                TimeshiftDurationSecondsProvider = () => liveHandle.GetSnapshot().LatestTimestampMilliseconds / 1000.0,
                TimeshiftRecordingActiveProvider = () => !liveHandle.GetSnapshot().IsClosed,
                TimeshiftSeekUrlBuilder = ms => host.BuildSeekUrl(liveHandle.SessionId, ms),
                TimeshiftLiveUrlBuilder = () => host.BuildLiveUrl(liveHandle.SessionId),
                ClipOutputDirectory = GenesisRecordingRemuxService.ResolveClipOutputDirectory(logicalFinalPath),
                ClipExportHandler = (start, end, ct) => ExportClipAsync(
                    () =>
                    {
                        var snap = liveHandle.GetSnapshot();
                        return snap.CurrentPath ?? snap.FinalPath;
                    },
                    logicalFinalPath,
                    start,
                    end,
                    ct),
            };

            IDailyPlaybackPlayerLifetime player;
            try
            {
                player = await launcher.LaunchAsync(source, cancellationToken).ConfigureAwait(false);
            }
            catch (LibMpvPlaybackException exception)
            {
                RemoveTimeshiftStatusIfCurrent(channelId.Value, statusState);
                host.UnregisterSession(liveHandle.SessionId);
                return new(GenesisTimeshiftPlaybackCommandKind.Failed, exception.Message);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                RemoveTimeshiftStatusIfCurrent(channelId.Value, statusState);
                host.UnregisterSession(liveHandle.SessionId);
                throw;
            }
            catch (Exception exception)
            {
                RemoveTimeshiftStatusIfCurrent(channelId.Value, statusState);
                host.UnregisterSession(liveHandle.SessionId);
                return new(
                    GenesisTimeshiftPlaybackCommandKind.Failed,
                    $"追っかけ再生の開始に失敗しました: {exception.Message}");
            }

            var session = new TimeshiftPlaybackSession(channelId.Value, liveHandle.SessionId, liveHandle, player, statusState);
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

            var isFlv = !string.Equals(Path.GetExtension(normalizedPath), ".mp4", StringComparison.OrdinalIgnoreCase);
            var container = isFlv
                ? PlaybackMediaContainer.FlashVideo
                : PlaybackMediaContainer.FragmentedMp4;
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
                ClipOutputDirectory = isFlv ? GenesisRecordingRemuxService.ResolveClipOutputDirectory(normalizedPath) : null,
                ClipExportHandler = isFlv
                    ? (start, end, ct) => ExportClipAsync(() => normalizedPath, normalizedPath, start, end, ct)
                    : null,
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

            RemoveTimeshiftStatusIfCurrent(session.ChannelKey, session.StatusState);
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

            lock (_stateGate)
            {
                _timeshiftStatuses.Clear();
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

    private async ValueTask<LibMpvClipExportResult> ExportClipAsync(
        Func<string?> resolveReadPath,
        string logicalSourcePath,
        TimeSpan start,
        TimeSpan end,
        CancellationToken cancellationToken)
    {
        lock (_stateGate)
        {
            if (_disposed)
            {
                return new(false, Message: "アプリ終了中のためクリップを書き出せません。");
            }
        }

        var result = await _recordingComposition.RemuxService.ExportClipToMp4Async(
            resolveReadPath,
            logicalSourcePath,
            new FlvToMp4TrimRange(start, end),
            cancellationToken).ConfigureAwait(false);

        return new LibMpvClipExportResult(
            result.Succeeded,
            result.DestinationPath,
            result.Duration,
            result.OutputBytes,
            result.Message);
    }

    private void RemoveTimeshiftStatusIfCurrent(Guid channelKey, TimeshiftChannelStatusState statusState)
    {
        lock (_stateGate)
        {
            if (_timeshiftStatuses.TryGetValue(channelKey, out var current) &&
                ReferenceEquals(current, statusState))
            {
                _ = _timeshiftStatuses.Remove(channelKey);
            }
        }
    }
}
