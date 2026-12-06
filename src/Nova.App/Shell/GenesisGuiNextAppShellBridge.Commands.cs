using PeerCast.Nova.Foundation.Threading;
using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

internal sealed partial class GenesisGuiNextAppShellBridge
{
    private sealed partial class AppShellState
    {
        private async Task ObserveQuickRuleMutationAsync(Guid? selectedId, GenesisRecordingRuleQuickAction action)
        {
            _ = await _tabs.QuickMutateRecordingRuleAsync(selectedId, action, (confirmation, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (Volatile.Read(ref _detached) != 0) return ValueTask.FromResult(false);
                SynchronizeNativeSelection();
                var accepted = MessageBoxW(_owner, confirmation.Message, "録画ルール", 0x24) == 6;
                token.ThrowIfCancellationRequested();
                return ValueTask.FromResult(accepted);
            }).ConfigureAwait(false);
        }

        public void ProcessCommand(nuint wParam, nint lParam)
        {
            _searchBox.ProcessCommand(wParam, lParam);
            var commandId = (int)(wParam & 0xffff);
            var notificationCode = (int)((wParam >> 16) & 0xffff);
            if (Volatile.Read(ref _detached) == 0 && _relayTree.ProcessCommand(commandId, lParam, notificationCode)) return;
            if (Volatile.Read(ref _detached) == 0 && _publishing.ProcessInput(commandId, notificationCode, lParam)) return;
            if (Volatile.Read(ref _detached) == 0 && _settings.ProcessInput(commandId, notificationCode, lParam)) return;
            if (notificationCode != ButtonNotificationClicked ||
                Volatile.Read(ref _detached) != 0)
            {
                return;
            }

            if (_settings.ProcessCommand(commandId, lParam)) return;
            if (_settings.IsOpen && commandId == FavoriteControlId) return;
            if (_tabs.SelectedTab == GenesisGuiNextTab.Publishing &&
                lParam == _publishingStartButton && commandId == PublishingStartControlId)
            {
                BackgroundTaskRunner.Observe(_tabs.RequestPublishingStartAsync(), "Shell.PublishingStart");
                return;
            }
            if (_tabs.SelectedTab == GenesisGuiNextTab.Publishing &&
                lParam == _publishingInterruptButton && commandId == PublishingInterruptControlId)
            {
                BackgroundTaskRunner.Observe(_tabs.RequestPublishingInterruptAsync(), "Shell.PublishingInterrupt");
                return;
            }
            if (_tabs.SelectedTab == GenesisGuiNextTab.Publishing &&
                lParam == _publishingFinishButton && commandId == PublishingFinishControlId)
            {
                BackgroundTaskRunner.Observe(_tabs.RequestPublishingFinishAsync(), "Shell.PublishingFinish");
                return;
            }
            if (_publishing.ProcessGuideCommand(commandId, lParam)) return;
            if (_tabs.SelectedTab == GenesisGuiNextTab.Publishing &&
                !IsPublishingNavigationCommand(commandId)) return;
            if (lParam == _relayStop && commandId == RelayStopControlId)
            {
                BackgroundTaskRunner.Observe(GenesisGuiNextRelayCommandDispatch.StopAsync(_viewModel), "Shell.RelayStop");
                return;
            }
            if (lParam == _relayStart && commandId == RelayStartControlId)
            {
                SynchronizeNativeSelection();
                var index = SendMessageW(_listView, ListViewMessageGetNextItem, nuint.MaxValue, (nint)ListViewNextItemSelected).ToInt32();
                BackgroundTaskRunner.Observe(
                    GenesisGuiNextRelayCommandDispatch.StartAsync(_viewModel, GenesisChannelListRenderedChannels.FindRow(_listView, index)),
                    "Shell.RelayStart");
                return;
            }
            if (_tabs.IsRecordingHistoryPage && !IsHistoryNavigationCommand(commandId)) return;

            if ((IsRulesPageActive() || _tabs.IsRecordingLibraryPage || _tabs.IsRecordingHistoryPage) &&
                (lParam == _detailsRecordButton ||
                 lParam == _detailsStopRecordingButton ||
                 lParam == _detailsTimeshiftButton ||
                 lParam == _detailsCopyButton))
            {
                return;
            }

            if (lParam == _playButton && commandId == PlayControlId)
            {
                StartSelectedChannelPlayback();
                return;
            }

            if (lParam == _stopButton && commandId == StopControlId)
            {
                StartStopPlayback();
                return;
            }

            if (lParam == _detailsRecordButton && commandId == DetailsRecordControlId)
            {
                StartSelectedChannelRecording();
                return;
            }

            if (lParam == _detailsStopRecordingButton &&
                commandId == DetailsStopRecordingControlId)
            {
                StopSelectedChannelRecording();
                return;
            }

            if (lParam == _detailsTimeshiftButton &&
                commandId == DetailsTimeshiftControlId)
            {
                StartSelectedChannelTimeshiftPlayback();
                return;
            }

            if (lParam == _detailsCopyButton && commandId == DetailsCopyControlId)
            {
                var details = GetCurrentDetailsPresentation();
                if (!details.IsEmpty)
                {
                    _ = GenesisChannelContextMenuNative.CopySourceToClipboard(
                        _owner,
                        details.CopyText);
                }

                return;
            }

            if (lParam == _activeRecordingsModeButton &&
                commandId == ActiveRecordingsModeControlId)
            {
                if (_tabs.SelectedTab != GenesisGuiNextTab.Recording) return;
                _ = ObserveRecordingPageModeAsync(
                    GenesisGuiNextRecordingPageMode.ActiveRecordings);
                return;
            }

            if (lParam == _recordingRulesModeButton &&
                commandId == RecordingRulesModeControlId)
            {
                if (_tabs.SelectedTab != GenesisGuiNextTab.Recording) return;
                _ = ObserveRecordingPageModeAsync(
                    GenesisGuiNextRecordingPageMode.Rules);
                return;
            }

            if (lParam == _recordingHistoryModeButton && commandId == RecordingHistoryModeControlId)
            {
                if (_tabs.SelectedTab == GenesisGuiNextTab.Recording)
                    _ = ObserveRecordingPageModeAsync(GenesisGuiNextRecordingPageMode.History);
                return;
            }
            if (lParam == _recordingHistoryRefreshButton && commandId == RecordingHistoryRefreshControlId)
            {
                if (_tabs.CanRefreshRecordingHistory)
                {
                    BackgroundTaskRunner.Observe(_tabs.RefreshRecordingHistoryAsync(), "Shell.RefreshRecordingHistory");
                }
                return;
            }
            if (lParam == _recordingLibraryModeButton && commandId == RecordingLibraryModeControlId)
            {
                if (_tabs.SelectedTab == GenesisGuiNextTab.Recording)
                    _ = ObserveRecordingPageModeAsync(GenesisGuiNextRecordingPageMode.Library);
                return;
            }
            if (lParam == _recordingLibraryRefreshButton && commandId == RecordingLibraryRefreshControlId)
            {
                if (_tabs.CanRefreshRecordingLibrary)
                {
                    BackgroundTaskRunner.Observe(_tabs.RefreshRecordingLibraryAsync(), "Shell.RefreshRecordingLibrary");
                }
                return;
            }

            if ((lParam == _createRuleButton && commandId == CreateRuleControlId) ||
                (lParam == _editRuleButton && commandId == EditRuleControlId))
            {
                var rowIndex = SendMessageW(_listView, ListViewMessageGetNextItem,
                    nuint.MaxValue, (nint)ListViewNextItemSelected).ToInt32();
                var selectedId = GenesisChannelListRenderedChannels.FindRow(_listView, rowIndex)?.RecordingRule?.RuleId;
                var draft = commandId == CreateRuleControlId
                    ? _tabs.CreateRecordingRule() : _tabs.EditRecordingRule(selectedId);
                if (draft is not null && !GenesisRecordingRuleEditorWindow.ShowModal(_owner, _tabs.RuleEditor, draft))
                {
                    _detailsUpdates.Reset();
                    _ = SetWindowTextW(_detailsDescription, "録画ルールの編集画面を開けませんでした。");
                }
                return;
            }

            if ((lParam == _toggleRuleButton && commandId == ToggleRuleControlId) ||
                (lParam == _deleteRuleButton && commandId == DeleteRuleControlId) ||
                (lParam == _moveRuleUpButton && commandId == MoveRuleUpControlId) ||
                (lParam == _moveRuleDownButton && commandId == MoveRuleDownControlId))
            {
                var rowIndex = SendMessageW(_listView, ListViewMessageGetNextItem,
                    nuint.MaxValue, (nint)ListViewNextItemSelected).ToInt32();
                var selectedId = GenesisChannelListRenderedChannels.FindRow(_listView, rowIndex)?.RecordingRule?.RuleId;
                var rule = _tabs.RecordingRulesSnapshot?.Rules?.Rules.FirstOrDefault(r => r.Id == selectedId);
                var action = commandId switch
                {
                    DeleteRuleControlId => GenesisRecordingRuleQuickAction.Delete,
                    MoveRuleUpControlId => GenesisRecordingRuleQuickAction.MoveUp,
                    MoveRuleDownControlId => GenesisRecordingRuleQuickAction.MoveDown,
                    _ => rule?.IsEnabled == true ? GenesisRecordingRuleQuickAction.Disable : GenesisRecordingRuleQuickAction.Enable,
                };
                BackgroundTaskRunner.Observe(ObserveQuickRuleMutationAsync(selectedId, action), "Shell.QuickRuleMutation");
                return;
            }

            if ((lParam == _createFilterButton && commandId == CreateFilterControlId) ||
                (lParam == _editFilterButton && commandId == EditFilterControlId))
            {
                if (commandId == CreateFilterControlId)
                {
                    _ = CreateNewChannelFilter();
                }
                else
                {
                    var rowIndex = SendMessageW(_listView, ListViewMessageGetNextItem,
                        nuint.MaxValue, (nint)ListViewNextItemSelected).ToInt32();
                    if (GenesisChannelListRenderedChannels.FindRow(_listView, rowIndex)?.ChannelFilter is { } filterRow)
                    {
                        _ = EditChannelFilter(filterRow.FilterId);
                    }
                }
                return;
            }

            if ((lParam == _toggleFilterButton && commandId == ToggleFilterControlId) ||
                (lParam == _deleteFilterButton && commandId == DeleteFilterControlId) ||
                (lParam == _moveFilterUpButton && commandId == MoveFilterUpControlId) ||
                (lParam == _moveFilterDownButton && commandId == MoveFilterDownControlId))
            {
                var rowIndex = SendMessageW(_listView, ListViewMessageGetNextItem,
                    nuint.MaxValue, (nint)ListViewNextItemSelected).ToInt32();
                if (GenesisChannelListRenderedChannels.FindRow(_listView, rowIndex)?.ChannelFilter is { } filterRow)
                {
                    _ = commandId switch
                    {
                        DeleteFilterControlId => _tabs.RemoveFilter(filterRow.FilterId),
                        MoveFilterUpControlId => _tabs.MoveFilterUp(filterRow.FilterId),
                        MoveFilterDownControlId => _tabs.MoveFilterDown(filterRow.FilterId),
                        _ => _tabs.ToggleFilterEnabled(filterRow.FilterId),
                    };
                    SynchronizeNativeSelection();
                }
                return;
            }

            if (lParam == _favoriteButton && commandId == FavoriteControlId)
            {
                var selectedRow = SendMessageW(
                    _listView,
                    ListViewMessageGetNextItem,
                    nuint.MaxValue,
                    (nint)ListViewNextItemSelected).ToInt32();
                _ = GenesisGuiNextFavoriteToggle.Apply(
                    _tabs,
                    GenesisChannelListRenderedChannels.FindRow(_listView, selectedRow));
                return;
            }

            if (lParam == _refreshButton && commandId == RefreshControlId)
            {
                _ = GenesisChannelRefreshButtonBridge.TryRefreshForOwner(_owner);
                return;
            }

            var itemIndex = NavigationIndexFor(commandId);
            if (itemIndex == (int)GenesisGuiNextTab.RelayTree && !IsModern) return;
            if (itemIndex >= 0 && itemIndex < _navigationButtons.Length &&
                !(GenesisGuiNextNavigationPresentation.TryResolveExistingView(itemIndex, out var targetTab) && targetTab == GenesisGuiNextTab.Publishing) &&
                !_publishing.CanLeaveEditor()) return;
            if (GenesisGuiNextNavigationPresentation.TryResolveExistingView(
                    itemIndex,
                    out var selectedTab))
            {
                _settings.Close(synchronizeVisibility: false);
                if (selectedTab == GenesisGuiNextTab.RelayTree) _relayTree.CaptureSelectedChannel();
                _utilityNavigationSelection.SelectView(_tabs, selectedTab);
                SynchronizeMainPaneVisibility();
                _ = InvalidateRect(_sidebar, 0, false);
                if (selectedTab == GenesisGuiNextTab.Recording)
                {
                    _ = RefreshActiveRecordingsAsync();
                    if (_tabs.RecordingPageMode ==
                        GenesisGuiNextRecordingPageMode.Rules)
                    {
                        BackgroundTaskRunner.Observe(_tabs.ReloadRecordingRulesAsync(), "Shell.ReloadRecordingRules");
                    }
                }

                return;
            }

            if (GenesisGuiNextNavigationPresentation.TryResolvePrimaryCommand(
                    itemIndex,
                    out var primaryCommand))
            {
                if (primaryCommand == GenesisGuiNextPrimaryCommand.Search)
                {
                    _settings.Close(synchronizeVisibility: false);
                    _ = _utilityNavigationSelection.ActivateSearch(
                        _tabs,
                        _searchBox.Focus);
                    SynchronizeMainPaneVisibility();
                    _ = InvalidateRect(_sidebar, 0, false);
                }
                else
                {
                    if (primaryCommand != GenesisGuiNextPrimaryCommand.Settings) _settings.Close();
                    _utilityNavigationSelection.SelectUtility(itemIndex);
                    _ = InvalidateRect(_sidebar, 0, false);
                    if (primaryCommand == GenesisGuiNextPrimaryCommand.Settings)
                    {
                        if (!_settings.Open())
                            _ = GenesisChannelNotificationSettingsButtonBridge.TryOpenForOwner(
                                _owner,
                                _navigationButtons[itemIndex]);
                    }
                    else if (primaryCommand == GenesisGuiNextPrimaryCommand.About)
                    {
                        _ = GenesisAboutButtonBridge.TryShowForOwner(_owner);
                    }
                }
            }
        }
    }
}
