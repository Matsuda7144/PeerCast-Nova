using PeerCast.Nova.Foundation.Logging;
using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

internal sealed partial class GenesisGuiNextAppShellBridge
{
    private sealed partial class AppShellState
    {
        private async Task ObserveRecordingPageModeAsync(
            GenesisGuiNextRecordingPageMode mode)
        {
            try
            {
                await _tabs.SelectRecordingPageModeAsync(mode).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to switch recording page mode.", exception);
            }
        }

        private GenesisManualRecordingPresentation GetCurrentRecordingPresentation()
        {
            var selectedRow = SendMessageW(
                _listView,
                ListViewMessageGetNextItem,
                nuint.MaxValue,
                (nint)ListViewNextItemSelected).ToInt32();
            var row = GenesisChannelListRenderedChannels.FindRow(_listView, selectedRow);
            return row?.ActiveRecording is { } activeRecording
                ? _viewModel.GetActiveRecordingPresentation(activeRecording)
                : _viewModel.GetManualRecordingPresentation(row?.InteractiveChannel);
        }

        private GenesisChannelDetailsPresentation GetCurrentDetailsPresentation()
        {
            var selectedRow = SendMessageW(
                _listView,
                ListViewMessageGetNextItem,
                nuint.MaxValue,
                (nint)ListViewNextItemSelected).ToInt32();
            var row = GenesisChannelListRenderedChannels.FindRow(_listView, selectedRow);
            return GenesisGuiNextChannelDetailsProjection.FromRow(row);
        }

        private void SynchronizePlaybackButtonPresentation()
        {
            if (Volatile.Read(ref _detached) != 0)
            {
                return;
            }

            var selectedRowIndex = SendMessageW(
                _listView,
                ListViewMessageGetNextItem,
                nuint.MaxValue,
                (nint)ListViewNextItemSelected).ToInt32();
            var selectedRow = GenesisChannelListRenderedChannels.FindRow(
                _listView,
                selectedRowIndex);
            var presentation = GenesisGuiNextPlaybackCommandPresentation.Resolve(
                _viewModel,
                _tabs.SelectedTab,
                selectedRow,
                _tabs.RecordingPageMode,
                _tabs.PlayingPageMode);
            _ = EnableWindow(
                _playButton,
                presentation.IsPlayEnabled && Volatile.Read(ref _playCommandInFlight) == 0);
            _ = EnableWindow(
                _stopButton,
                presentation.IsStopEnabled && Volatile.Read(ref _stopCommandInFlight) == 0);
        }

        private void StartSelectedChannelPlayback()
        {
            if (Interlocked.CompareExchange(ref _playCommandInFlight, 1, 0) != 0)
            {
                return;
            }

            var selectedRowIndex = SendMessageW(
                _listView,
                ListViewMessageGetNextItem,
                nuint.MaxValue,
                (nint)ListViewNextItemSelected).ToInt32();
            var selectedRow = GenesisChannelListRenderedChannels.FindRow(
                _listView,
                selectedRowIndex);
            var presentation = GenesisGuiNextPlaybackCommandPresentation.Resolve(
                _viewModel,
                _tabs.SelectedTab,
                selectedRow,
                _tabs.RecordingPageMode,
                _tabs.PlayingPageMode);
            if (!presentation.IsPlayEnabled || selectedRow is null)
            {
                Interlocked.Exchange(ref _playCommandInFlight, 0);
                SynchronizePlaybackButtonPresentation();
                return;
            }

            SynchronizePlaybackButtonPresentation();
            _ = ObserveSelectedChannelPlaybackAsync(selectedRow);
        }

        private async Task ObserveSelectedChannelPlaybackAsync(
            GenesisGuiNextNativeTabRow selectedRow)
        {
            try
            {
                _ = await GenesisGuiNextPlaybackCommandDispatch
                    .ActivateSelectedChannelAsync(
                        _viewModel,
                        _interaction,
                        _tabs.SelectedTab,
                        selectedRow,
                        _tabs.PlayingPageMode)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to activate selected channel playback.", exception);
            }
            finally
            {
                Interlocked.Exchange(ref _playCommandInFlight, 0);
                _ = PostMessageW(
                    _sidebar,
                    WindowMessageSynchronizeSelection,
                    0,
                    0);
            }
        }

        private void StartSelectedChannelTimeshiftPlayback()
        {
            if (Interlocked.CompareExchange(ref _timeshiftCommandInFlight, 1, 0) != 0)
            {
                return;
            }

            var selectedRowIndex = SendMessageW(
                _listView,
                ListViewMessageGetNextItem,
                nuint.MaxValue,
                (nint)ListViewNextItemSelected).ToInt32();
            var selectedRow = GenesisChannelListRenderedChannels.FindRow(
                _listView,
                selectedRowIndex);

            if (selectedRow is null ||
                (selectedRow.ActiveRecording is null && selectedRow.InteractiveChannel is null))
            {
                Interlocked.Exchange(ref _timeshiftCommandInFlight, 0);
                SynchronizeDetailsPresentation(selectedRow);
                return;
            }

            _ = ObserveSelectedChannelTimeshiftPlaybackAsync(selectedRow);
        }

        private async Task ObserveSelectedChannelTimeshiftPlaybackAsync(
            GenesisGuiNextNativeTabRow selectedRow)
        {
            try
            {
                var outcome = selectedRow.ActiveRecording is { } activeRecording
                    ? await _viewModel.StartTimeshiftPlaybackAsync(activeRecording).ConfigureAwait(false)
                    : await _viewModel.StartTimeshiftPlaybackAsync(selectedRow.InteractiveChannel!).ConfigureAwait(false);

                if (outcome.Kind != GenesisTimeshiftPlaybackCommandKind.Started &&
                    !string.IsNullOrWhiteSpace(outcome.ErrorMessage) &&
                    Volatile.Read(ref _detached) == 0)
                {
                    _ = MessageBoxW(_owner, outcome.ErrorMessage, "追っかけ再生", 0x00000030);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to start timeshift playback.", exception);
                if (Volatile.Read(ref _detached) == 0)
                {
                    _ = MessageBoxW(
                        _owner,
                        $"追っかけ再生の開始に失敗しました: {exception.Message}",
                        "追っかけ再生",
                        0x00000030);
                }
            }
            finally
            {
                Interlocked.Exchange(ref _timeshiftCommandInFlight, 0);
                if (Volatile.Read(ref _detached) == 0)
                {
                    _ = PostMessageW(
                        _detailsPane,
                        WindowMessageSynchronizeSelection,
                        0,
                        0);
                }
            }
        }

        private void StartSelectedChannelRecording()
        {
            var selectedRowIndex = SendMessageW(
                _listView,
                ListViewMessageGetNextItem,
                nuint.MaxValue,
                (nint)ListViewNextItemSelected).ToInt32();
            var selectedRow = GenesisChannelListRenderedChannels.FindRow(
                _listView,
                selectedRowIndex);
            if (selectedRow?.Suppression is not null)
            {
                if (_allowAutomaticOperation is null || _allowAutomaticOperation.IsCompleted)
                {
                    _allowAutomaticOperation = ObserveAllowAutomaticAsync(selectedRow);
                    SynchronizeDetailsPresentation(selectedRow);
                }
                return;
            }
            var presentation = GenesisGuiNextRecordingCommandPresentation.Resolve(
                _viewModel,
                _tabs.SelectedTab,
                selectedRow);
            if (!presentation.IsRecordEnabled)
            {
                SynchronizeDetailsPresentation(selectedRow);
                return;
            }

            _ = ObserveSelectedChannelRecordingAsync(selectedRow!, stop: false);
        }

        private void StopSelectedChannelRecording()
        {
            var selectedRowIndex = SendMessageW(
                _listView,
                ListViewMessageGetNextItem,
                nuint.MaxValue,
                (nint)ListViewNextItemSelected).ToInt32();
            var selectedRow = GenesisChannelListRenderedChannels.FindRow(
                _listView,
                selectedRowIndex);
            if (selectedRow?.ActiveRecording is { } activeRecording)
            {
                if (_viewModel.GetActiveRecordingPresentation(activeRecording).CanStop)
                {
                    if (activeRecording.Origin == PeerCast.Nova.Core.Recording.RecordingSessionOrigin.AutomaticRule)
                    {
                        _automaticRowStopOperations.RemoveAll(t => t.IsCompleted);
                        if (_automaticRowStopOperations.Count < GenesisAutomaticRecordingSuppression.Capacity)
                            _automaticRowStopOperations.Add(ObserveRecordingRowStopAsync(selectedRow));
                    }
                    else
                    {
                        _ = ObserveRecordingRowStopAsync(selectedRow);
                    }
                }

                return;
            }

            var presentation = GenesisGuiNextRecordingCommandPresentation.Resolve(
                _viewModel,
                _tabs.SelectedTab,
                selectedRow);
            if (!presentation.IsStopRecordingEnabled)
            {
                SynchronizeDetailsPresentation(selectedRow);
                return;
            }

            _ = ObserveSelectedChannelRecordingAsync(selectedRow!, stop: true);
        }

        private async Task ObserveSelectedChannelRecordingAsync(
            GenesisGuiNextNativeTabRow selectedRow,
            bool stop)
        {
            try
            {
                if (stop && selectedRow.ActiveRecording is { } activeRecording)
                {
                    if (activeRecording.Origin ==
                        PeerCast.Nova.Core.Recording.RecordingSessionOrigin.Manual)
                    {
                        await _viewModel.StopManualRecordingAsync(
                                activeRecording.ChannelId,
                                activeRecording.SessionId)
                            .ConfigureAwait(false);
                    }
                }
                else if (stop)
                {
                    _ = await GenesisGuiNextRecordingCommandDispatch
                        .StopSelectedAsync(
                            _viewModel,
                            _tabs.SelectedTab,
                            selectedRow)
                        .ConfigureAwait(false);
                }
                else
                {
                    _ = await GenesisGuiNextRecordingCommandDispatch
                        .StartSelectedAsync(
                            _viewModel,
                            _tabs.SelectedTab,
                            selectedRow)
                        .ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to execute manual recording command.", exception);
            }
            finally
            {
                _ = PostMessageW(
                    _detailsPane,
                    WindowMessageSynchronizeSelection,
                    0,
                    0);
            }
        }

        private async Task ObserveRecordingRowStopAsync(
            GenesisGuiNextNativeTabRow selectedRow)
        {
            try
            {
                _ = await GenesisGuiNextRecordingCommandDispatch
                    .StopRecordingRowAsync(_viewModel, selectedRow)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to stop active recording row.", exception);
            }
            finally
            {
                if (Volatile.Read(ref _detached) == 0) _ = PostMessageW(
                    _detailsPane,
                    WindowMessageSynchronizeSelection,
                    0,
                    0);
            }
        }

        private bool _allowAutomaticShown;
        private Task? _allowAutomaticOperation;
        private readonly List<Task> _automaticRowStopOperations = [];

        public Task DrainAutomaticCommandsAsync() => Task.WhenAll(_automaticRowStopOperations.Concat(
            _allowAutomaticOperation is { } allow ? [allow] : Array.Empty<Task>()));

        private async Task ObserveAllowAutomaticAsync(GenesisGuiNextNativeTabRow row)
        {
            try { await GenesisGuiNextRecordingCommandDispatch.AllowRecordingRowAsync(_viewModel, row).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to re-allow automatic recording.", exception);
            }
            finally
            {
                if (Volatile.Read(ref _detached) == 0)
                    _ = PostMessageW(_detailsPane, WindowMessageSynchronizeSelection, 0, 0);
            }
        }

        private async Task RefreshActiveRecordingsAsync()
        {
            try
            {
                await _viewModel.RefreshActiveRecordingsAsync()
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to refresh active recordings.", exception);
            }
        }

        private void StartStopPlayback()
        {
            if (_tabs.IsRecordingHistoryPage || !_viewModel.CanStop ||
                Interlocked.CompareExchange(ref _stopCommandInFlight, 1, 0) != 0)
            {
                SynchronizePlaybackButtonPresentation();
                return;
            }

            SynchronizePlaybackButtonPresentation();
            _ = ObserveStopPlaybackAsync();
        }

        private async Task ObserveStopPlaybackAsync()
        {
            try
            {
                await GenesisGuiNextPlaybackCommandDispatch
                    .StopAsync(_viewModel, _interaction)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to stop playback.", exception);
            }
            finally
            {
                Interlocked.Exchange(ref _stopCommandInFlight, 0);
                _ = PostMessageW(
                    _sidebar,
                    WindowMessageSynchronizeSelection,
                    0,
                    0);
            }
        }
    }
}
