using PeerCast.Nova.Network.Pcp;

namespace PeerCast.Nova.App;

internal sealed partial class NovaDailyHttpFlvPlaybackController
{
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
                var (catalogTimestamp, uptimeAnchor) = InitializeCatalogTimingLocked(source.ChannelId.Value, channel);
                active.CatalogTimestamp = catalogTimestamp;
                active.UptimeAnchor = uptimeAnchor;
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
                    info?.Metadata.Name ?? channel.Name, info is null ? channel.ContactUrl : info.Metadata.ContactUrl)
                {
                    ChannelStatusProvider = () => ReadLibMpvChannelStatus(active, source.ChannelId.Value),
                },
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
                var (catalogTimestamp, uptimeAnchor) = InitializeCatalogTimingLocked(source.ChannelId.Value, channel);
                additional.CatalogTimestamp = catalogTimestamp;
                additional.UptimeAnchor = uptimeAnchor;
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
                    info?.Metadata.Name ?? channel.Name, info is null ? channel.ContactUrl : info.Metadata.ContactUrl)
                {
                    ChannelStatusProvider = () => ReadLibMpvChannelStatus(additional, source.ChannelId.Value),
                },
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
}
