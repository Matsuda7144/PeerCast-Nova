using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

internal sealed partial class GenesisGuiNextAppShellBridge
{
    private sealed partial class AppShellState
    {
        public void SynchronizeYellowPageFilter() =>
            _searchBox.SynchronizeYellowPageFilter();

        public bool IsActiveRecordingsPage() =>
            _tabs.SelectedTab == GenesisGuiNextTab.Recording &&
            _tabs.RecordingPageMode == GenesisGuiNextRecordingPageMode.ActiveRecordings;

        public void SynchronizeNativeSelection()
        {
            if (Volatile.Read(ref _detached) != 0)
            {
                return;
            }

            _ = EnableWindow(
                _refreshButton,
                GenesisChannelRefreshButtonBridge.CanRefreshForOwner(_owner));

            foreach (var button in _navigationButtons)
            {
                if (button != 0 && IsWindow(button))
                {
                    _ = InvalidateRect(button, 0, false);
                }
            }

            _publishing.SynchronizePageBounds();
            SynchronizeChannelListStyle();
            SynchronizeFavoriteButtonPresentation();
            SynchronizePlaybackButtonPresentation();
            _ = PeerCast.Nova.Windows.Win32AccessibilityAnnotation.SetName(
                _listView,
                AccessibleListTitle(_tabs.SelectedTab));
            if (_settings.IsOpen)
            {
                HideHoverTooltip();
            }
        }

        internal bool FocusSearch()
        {
            if (Volatile.Read(ref _detached) != 0)
            {
                return false;
            }

            _settings.Close(synchronizeVisibility: false);
            var focused = _utilityNavigationSelection.ActivateSearch(_tabs, _searchBox.Focus);
            SynchronizeMainPaneVisibility();
            _ = InvalidateRect(_sidebar, 0, true);
            return focused;
        }

        internal bool CreateNewChannelFilter()
        {
            var initial = new GenesisChannelFilterRule(
                Guid.NewGuid(),
                string.Empty,
                IsEnabled: true,
                AddToFavorites: true,
                BasicSearch: new GenesisChannelFilterTextCondition(string.Empty));
            return GenesisChannelFilterEditorWindow.ShowModal(_owner, initial, rule =>
            {
                var saved = _tabs.AddFilter(rule, out var error);
                return (saved, error);
            });
        }

        internal bool EditChannelFilter(Guid filterId)
        {
            var existing = _tabs.FilterRules.FirstOrDefault(r => r.Id == filterId);
            if (existing is null)
            {
                return false;
            }

            return GenesisChannelFilterEditorWindow.ShowModal(_owner, existing, rule =>
            {
                var saved = _tabs.UpdateFilter(rule, out var error);
                return (saved, error);
            });
        }

        internal bool CreateFilterFromChannel(GenesisChannelItem channel, bool asNg)
        {
            var draft = GenesisChannelFilterRule.CreateDraftFromChannel(channel, asNg);
            return GenesisChannelFilterEditorWindow.ShowModal(_owner, draft, rule =>
            {
                var saved = _tabs.AddFilter(rule, out var error);
                return (saved, error);
            });
        }

        public void SynchronizeFavoriteButtonPresentation()
        {
            if (Volatile.Read(ref _detached) != 0)
            {
                return;
            }

            var selectedRow = SendMessageW(
                _listView,
                ListViewMessageGetNextItem,
                nuint.MaxValue,
                (nint)ListViewNextItemSelected).ToInt32();
            GenesisChannelListRenderedChannels.CaptureSelectedRow(
                _listView,
                selectedRow);
            var renderedRow = GenesisChannelListRenderedChannels.FindRow(
                _listView,
                selectedRow);
            var presentation = GenesisGuiNextFavoriteButtonPresentationResolver.Resolve(
                _tabs,
                renderedRow);
            var favoriteEnabled = presentation.IsEnabled && !_settings.IsOpen;
            using (var update = _favoriteUpdates.Begin(0, _ => { }))
            {
                _favoriteUpdates.Set(_favoriteButton, "text", presentation.Label,
                    () => IsWindow(_favoriteButton) && SetWindowTextW(_favoriteButton, presentation.Label));
                _favoriteUpdates.Set(_favoriteButton, "enabled", favoriteEnabled, () =>
                {
                    if (!IsWindow(_favoriteButton)) return false;
                    _ = EnableWindow(_favoriteButton, favoriteEnabled);
                    return true;
                });
            }
            SynchronizeDetailsPresentation(renderedRow);
            SynchronizePlaybackButtonPresentation();
        }

        public void ResetDetailsPresentation() => _detailsUpdates.Reset();

        private void SynchronizeDetailsPresentation(GenesisGuiNextNativeTabRow? row)
        {
            if (Volatile.Read(ref _detached) != 0)
            {
                return;
            }
            try
            {
                SynchronizeDetailsPresentationCore(row);
            }
            finally
            {
                ReconcileDetailsHoverTooltip();
            }
        }

        private void SynchronizeDetailsPresentationCore(GenesisGuiNextNativeTabRow? row)
        {
            using var update = _detailsUpdates.Begin(
                (_tabs.SelectedTab, _tabs.RecordingPageMode, _tabs.PlayingPageMode, _tabs.SelectedFavoriteGroup, _viewModel.RelaySnapshot,
                    GetCurrentRecordingPresentation(), _tabs.RecordingHistoryStatus,
                    _tabs.PublishingConnection.StateText, _tabs.PublishingConnection.Tone, _tabs.PublishingKeyRevealed),
                control =>
                {
                    if (!IsWindow(control)) return;
                    if (control == _detailsPane)
                    {
                        _ = RedrawWindow(control, 0, 0, 0x0001 | 0x0004 | 0x0080);
                    }
                    else
                    {
                        _ = InvalidateRect(control, 0, true);
                    }
                });
            var relayControls = GenesisGuiNextRelayControlsPresentation.Resolve(_tabs.SelectedTab,
                _viewModel.RelaySnapshot, _viewModel.RelayActivation?.CanStop == true);
            _ = PresentVisible(_relayStart, relayControls.Start ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentVisible(_relayStop, relayControls.Stop ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentVisible(_relayStatus, relayControls.Status ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentEnabled(_relayStart, relayControls.Start && GenesisGuiNextRelayCommandDispatch.CanStart(_viewModel, row));
            _ = PresentEnabled(_relayStop, relayControls.Stop && _viewModel.RelayActivation?.CanStop == true);
            if (GetClientRect(_detailsPane, out var relayPane))
                _ = PresentBounds(_relayStatus, 12, RelayStatusTop, RelayStatusWidth(LogicalWidth(relayPane.Right - relayPane.Left)), 40, true);
            _ = PresentInvalidation(_relayStatus, 0, true);
            var treeShown = _relayTree.SynchronizeVisibility();
            if (treeShown) { _relayTree.Present(); return; }

            var isRecordingPage = _tabs.SelectedTab == GenesisGuiNextTab.Recording;
            var isRulesPage = IsRulesPageActive();
            var isFiltersPage = _tabs.SelectedTab == GenesisGuiNextTab.Filters;
            var isLibraryPage = _tabs.IsRecordingLibraryPage;
            var isHistoryPage = _tabs.IsRecordingHistoryPage;
            var isLogPage = _tabs.SelectedTab == GenesisGuiNextTab.Logs;
            var isPublishingPage = _tabs.SelectedTab == GenesisGuiNextTab.Publishing;
            var isPlayingPage = _tabs.SelectedTab == GenesisGuiNextTab.Playing;
            var isWatchHistoryPage = _tabs.IsWatchHistoryPage;
            var isFavoritesPage = _tabs.SelectedTab == GenesisGuiNextTab.Favorites;
            _ = PresentVisible(_playingActiveModeButton, isPlayingPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentVisible(_playingHistoryModeButton, isPlayingPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentVisible(_clearWatchHistoryButton, isWatchHistoryPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentEnabled(_clearWatchHistoryButton, isWatchHistoryPage && _tabs.WatchHistory.Count > 0);
            _ = PresentInvalidation(_playingActiveModeButton, 0, true);
            _ = PresentInvalidation(_playingHistoryModeButton, 0, true);
            _ = PresentInvalidation(_clearWatchHistoryButton, 0, true);

            _favoriteGroupFilterLabel = _tabs.SelectedFavoriteGroup switch
            {
                null => "グループ: すべて",
                GenesisGuiNextTabsViewModel.UngroupedFavoriteFilterToken => "グループ: 未分類",
                var groupName => $"グループ: {groupName}",
            };
            _ = PresentText(_favoriteGroupFilterButton, _favoriteGroupFilterLabel);
            _ = PresentVisible(_favoriteGroupFilterButton, isFavoritesPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentEnabled(_favoriteGroupFilterButton, isFavoritesPage);
            _ = PresentInvalidation(_favoriteGroupFilterButton, 0, true);

            _ = PresentVisible(_publishingFinishButton, isPublishingPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentEnabled(_publishingFinishButton, isPublishingPage && _tabs.PublishingCommands.CanFinish);
            _ = PresentInvalidation(_publishingFinishButton, 0, true);
            _ = PresentVisible(_publishingStartButton, isPublishingPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentVisible(_publishingInterruptButton, isPublishingPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentEnabled(_publishingStartButton, isPublishingPage && _tabs.PublishingCommands.CanStart);
            _ = PresentEnabled(_publishingInterruptButton, isPublishingPage && _tabs.PublishingCommands.CanInterrupt);
            _ = PresentInvalidation(_publishingStartButton, 0, true);
            _ = PresentInvalidation(_publishingInterruptButton, 0, true);
            var hideRecordingActions = isRulesPage || isFiltersPage || isLibraryPage || isHistoryPage || isLogPage || isPublishingPage;
            _allowAutomaticShown = row?.Suppression is not null;
            _ = PresentBounds(_detailsRecordButton, _detailsTextWidth + 20, 8,
                _allowAutomaticShown ? DetailsRecordButtonWidth + DetailsRecordingButtonGap + DetailsStopRecordingButtonWidth : DetailsRecordButtonWidth,
                DetailsCopyButtonHeight, true);
            _ = PresentText(_detailsRecordButton, _allowAutomaticShown ? GenesisGuiNextRecordingCommandDispatch.AllowAutomaticLabel : UsesChannelCard ? "録画開始" : "録画");
            _ = PresentVisible(_createRuleButton, isRulesPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentVisible(_editRuleButton, isRulesPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentVisible(_toggleRuleButton, isRulesPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentVisible(_deleteRuleButton, isRulesPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentVisible(_moveRuleUpButton, isRulesPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentVisible(_moveRuleDownButton, isRulesPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentEnabled(_createRuleButton, _tabs.CanCreateRecordingRule);
            _ = PresentEnabled(_editRuleButton, _tabs.CanEditRecordingRule(row?.RecordingRule?.RuleId));
            _toggleRuleLabel = _tabs.RecordingRuleToggleLabel(row?.RecordingRule?.RuleId);
            _ = PresentText(_toggleRuleButton, _toggleRuleLabel);
            _ = PresentEnabled(_toggleRuleButton, _tabs.CanQuickMutateRecordingRule(row?.RecordingRule?.RuleId));
            _ = PresentEnabled(_deleteRuleButton, _tabs.CanQuickMutateRecordingRule(row?.RecordingRule?.RuleId));
            _ = PresentEnabled(_moveRuleUpButton, _tabs.CanMoveRecordingRule(row?.RecordingRule?.RuleId, GenesisRecordingRuleQuickAction.MoveUp));
            _ = PresentEnabled(_moveRuleDownButton, _tabs.CanMoveRecordingRule(row?.RecordingRule?.RuleId, GenesisRecordingRuleQuickAction.MoveDown));
            _ = PresentInvalidation(_createRuleButton, 0, true);
            _ = PresentInvalidation(_editRuleButton, 0, true);
            _ = PresentInvalidation(_toggleRuleButton, 0, true);
            _ = PresentInvalidation(_deleteRuleButton, 0, true);
            _ = PresentInvalidation(_moveRuleUpButton, 0, true);
            _ = PresentInvalidation(_moveRuleDownButton, 0, true);
            var selectedFilterId = row?.ChannelFilter?.FilterId;
            _ = PresentVisible(_createFilterButton, isFiltersPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentVisible(_editFilterButton, isFiltersPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentVisible(_toggleFilterButton, isFiltersPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentVisible(_deleteFilterButton, isFiltersPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentVisible(_moveFilterUpButton, isFiltersPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentVisible(_moveFilterDownButton, isFiltersPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentEnabled(_createFilterButton, isFiltersPage);
            _ = PresentEnabled(_editFilterButton, isFiltersPage && selectedFilterId is not null);
            _toggleFilterLabel = _tabs.FilterToggleLabel(selectedFilterId);
            _ = PresentText(_toggleFilterButton, _toggleFilterLabel);
            _ = PresentEnabled(_toggleFilterButton, isFiltersPage && selectedFilterId is not null);
            _ = PresentEnabled(_deleteFilterButton, isFiltersPage && selectedFilterId is not null);
            _ = PresentEnabled(_moveFilterUpButton, isFiltersPage && _tabs.CanMoveFilterUp(selectedFilterId));
            _ = PresentEnabled(_moveFilterDownButton, isFiltersPage && _tabs.CanMoveFilterDown(selectedFilterId));
            _ = PresentInvalidation(_createFilterButton, 0, true);
            _ = PresentInvalidation(_editFilterButton, 0, true);
            _ = PresentInvalidation(_toggleFilterButton, 0, true);
            _ = PresentInvalidation(_deleteFilterButton, 0, true);
            _ = PresentInvalidation(_moveFilterUpButton, 0, true);
            _ = PresentInvalidation(_moveFilterDownButton, 0, true);
            _ = PresentVisible(
                _activeRecordingsModeButton,
                isRecordingPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentVisible(
                _recordingRulesModeButton,
                isRecordingPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentVisible(_recordingLibraryModeButton,
                isRecordingPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentVisible(_recordingLibraryRefreshButton,
                isLibraryPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentEnabled(_recordingLibraryRefreshButton, _tabs.CanRefreshRecordingLibrary);
            _ = PresentInvalidation(_recordingLibraryRefreshButton, 0, true);
            _ = PresentVisible(_recordingHistoryModeButton, isRecordingPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentVisible(_recordingHistoryRefreshButton, isHistoryPage ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = PresentEnabled(_recordingHistoryRefreshButton, _tabs.CanRefreshRecordingHistory);
            _ = PresentInvalidation(_recordingHistoryModeButton, 0, true);
            _ = PresentInvalidation(_recordingHistoryRefreshButton, 0, true);
            _ = PresentVisible(_recordingHistoryDetails, isHistoryPage ? ShowWindowShowNoActivate : ShowWindowHide);
            foreach (var textControl in new[] { _detailsTitle, _detailsDescription, _detailsMetadata, _detailsIdentity })
                _ = PresentVisible(textControl, isHistoryPage || isLogPage && UsesChannelCard && textControl == _detailsIdentity
                    ? ShowWindowHide : ShowWindowShowNoActivate);
            MoveDetailsTextControls(isRecordingPage || isFiltersPage, isLibraryPage || isHistoryPage);
            _ = PresentVisible(
                _detailsRecordButton,
                hideRecordingActions ? ShowWindowHide : ShowWindowShowNoActivate);
            _ = PresentVisible(
                _detailsStopRecordingButton,
                hideRecordingActions || _allowAutomaticShown ? ShowWindowHide : ShowWindowShowNoActivate);
            _ = PresentVisible(
                _detailsTimeshiftButton,
                hideRecordingActions || _allowAutomaticShown ? ShowWindowHide : ShowWindowShowNoActivate);
            _ = PresentVisible(
                _detailsCopyButton,
                ShowWindowHide);
            _ = PresentVisible(
                _detailsRecordingStatus,
                !isLogPage && !isPublishingPage && !isFiltersPage && IsRecordingStatusVisible(isRulesPage) ? ShowWindowShowNoActivate : ShowWindowHide);

            _publishing.SynchronizeGuide(isPublishingPage);
            if (isPublishingPage)
            {
                var publishing = row?.Publishing ?? (_tabs.PublishingRows.Count > 0 ? _tabs.PublishingRows[0] : null);
                _ = PresentText(_detailsTitle, _publishing.UsesPanel ? "配信" : "OBS 接続設定");
                _ = PresentText(_detailsDescription, publishing is null ? "配信状態を確認できません。" :
                    publishing.StateText + (string.IsNullOrEmpty(publishing.DiagnosticText) ? string.Empty : " · " + publishing.DiagnosticText));
                _ = PresentText(_detailsMetadata, NovaObsPublishingConnectionPresentation.Instructions);
                _ = PresentText(_detailsIdentity, publishing is null ? string.Empty :
                    "エラー分類 / 終了理由 · " + GenesisGuiNextPublishingPresentation.ErrorText(publishing) +
                    (string.IsNullOrEmpty(_tabs.PublishingCommands.DiagnosticText) ? string.Empty :
                        " · " + _tabs.PublishingCommands.DiagnosticText) +
                    (string.IsNullOrEmpty(_tabs.PublishingConnectionFeedback) ? string.Empty : " · " + _tabs.PublishingConnectionFeedback));
                _ = PresentText(_detailsRecordingStatus, string.Empty);
                _ = PresentInvalidation(_detailsPane, 0, true);
                return;
            }
            if (isLogPage)
            {
                _ = PresentText(_detailsTitle, "ログ");
                _ = PresentText(_detailsDescription, _tabs.LogRows.Count == 0
                    ? GenesisGuiNextLogProjection.EmptyText : row?.Log?.Content ?? "ログを選択してください。");
                _ = PresentText(_detailsMetadata, GenesisGuiNextLogProjection.ScopeText);
                _ = PresentText(_detailsIdentity, string.Empty);
                _ = PresentText(_detailsRecordingStatus, string.Empty);
                _ = PresentInvalidation(_detailsPane, 0, true);
                return;
            }

            if (isRecordingPage)
            {
                _ = PresentInvalidation(_activeRecordingsModeButton, 0, true);
                _ = PresentInvalidation(_recordingRulesModeButton, 0, true);
                _ = PresentInvalidation(_recordingLibraryModeButton, 0, true);
            }

            if (isHistoryPage)
            {
                _historyStatusPresentation = _tabs.RecordingHistoryStatus;
                _ = PresentText(_detailsRecordingStatus, _historyStatusPresentation.Text);
                var detailsText = _tabs.RecordingHistoryDetails(row?.RecordingHistory);
                if (!string.Equals(detailsText, _historyDetailsText, StringComparison.Ordinal))
                {
                    // Identical observations must not reset the read-only edit's scroll/caret.
                    _historyDetailsText = detailsText;
                    _ = PresentText(_recordingHistoryDetails, detailsText);
                }
                _ = PresentEnabled(_detailsCopyButton, false);
                _ = PresentEnabled(_detailsRecordButton, false);
                _ = PresentEnabled(_detailsStopRecordingButton, false);
                _ = PresentEnabled(_detailsTimeshiftButton, false);
                _ = PresentInvalidation(_detailsRecordingStatus, 0, true);
                _ = PresentInvalidation(_detailsPane, 0, true);
                return;
            }
            if (isLibraryPage)
            {
                var libraryDetails = row?.RecordingLibrary?.Details;
                _ = PresentText(_detailsTitle, libraryDetails?.Title ?? "録画ライブラリ");
                _ = PresentText(_detailsDescription, libraryDetails?.Description ?? string.Empty);
                _ = PresentText(_detailsMetadata, libraryDetails?.Metadata ?? string.Empty);
                _ = PresentText(_detailsIdentity, libraryDetails?.Identity ?? string.Empty);
                _ = PresentText(_detailsRecordingStatus, _tabs.RecordingLibraryStatusText);
                _ = PresentEnabled(_detailsCopyButton, false);
                _ = PresentEnabled(_detailsRecordButton, false);
                _ = PresentEnabled(_detailsStopRecordingButton, false);
                _ = PresentEnabled(_detailsTimeshiftButton, false);
                _ = PresentInvalidation(_detailsRecordingStatus, 0, true);
                _ = PresentInvalidation(_detailsPane, 0, true);
                return;
            }

            if (isFiltersPage)
            {
                var filterRow = row?.ChannelFilter;
                _ = PresentText(_detailsTitle, filterRow is null ? "チャンネルフィルタ" : filterRow.Rule.Name);
                _ = PresentText(_detailsDescription, filterRow is null ? _tabs.FilterStatusText : $"{filterRow.ActionSummary} · {filterRow.CriteriaSummary}");
                _ = PresentText(_detailsMetadata, filterRow is null
                    ? "お気に入り追加・NG（無視）・色分け・通知抑止を上から優先して適用します。"
                    : $"状態: {(filterRow.Rule.IsEnabled ? "有効" : "無効")} / ソート対象: {(filterRow.Rule.IncludeInFilterSort ? "あり" : "なし")} / 通知抑止: {(filterRow.Rule.SuppressNotification ? "あり" : "なし")}");
                _ = PresentText(_detailsIdentity, filterRow is null
                    ? string.Empty
                    : $"文字色: {filterRow.Rule.TextColorHex ?? "標準"} / 背景色: {filterRow.Rule.BackgroundColorHex ?? "標準"}");
                _ = PresentText(_detailsRecordingStatus, string.Empty);
                _ = PresentEnabled(_detailsCopyButton, false);
                _ = PresentEnabled(_detailsRecordButton, false);
                _ = PresentEnabled(_detailsStopRecordingButton, false);
                _ = PresentEnabled(_detailsTimeshiftButton, false);
                _ = PresentInvalidation(_detailsPane, 0, true);
                return;
            }

            if (isRulesPage)
            {
                _ = PresentText(_detailsTitle, "録画ルール");
                _ = PresentText(_detailsDescription, _tabs.RecordingRulesStatusText);
                _ = PresentText(_detailsMetadata, string.Empty);
                if (row?.RecordingRule is { } ruleRow &&
                    _tabs.RecordingRulesSnapshot?.Rules?.Rules.FirstOrDefault(rule => rule.Id == ruleRow.RuleId) is { } storedRule &&
                    !GenesisRecordingRuleEditor.CanEdit(storedRule))
                    _ = PresentText(_detailsMetadata, GenesisRecordingRuleEditor.UnsupportedMessage);
                _ = PresentText(_detailsIdentity, GenesisRecordingRuleMutationController.PersistedOrderHelp);
                _ = PresentText(_detailsRecordingStatus, string.Empty);
                _ = PresentEnabled(_detailsCopyButton, false);
                _ = PresentEnabled(_detailsRecordButton, false);
                _ = PresentEnabled(_detailsStopRecordingButton, false);
                _ = PresentEnabled(_detailsTimeshiftButton, false);
                _ = PresentInvalidation(_detailsPane, 0, true);
                return;
            }

            if (ResolveRecordingCompletionMessage(
                    _tabs.SelectedTab,
                    _tabs.RecordingPageMode,
                    row,
                    _viewModel.AutomaticRecordingCommandMessage) is { } completionMessage)
            {
                _ = PresentText(
                    _detailsTitle,
                    GenesisGuiNextNativeTabProjection.GetRecordingEmptyStateText(
                        _tabs.ActiveRecordingsAvailable,
                        _tabs.ActiveRecordingCount));
                _ = PresentText(_detailsDescription, completionMessage);
                _ = PresentText(_detailsMetadata, string.Empty);
                _ = PresentText(_detailsIdentity, string.Empty);
                _ = PresentText(_detailsRecordingStatus, string.Empty);
                _ = PresentEnabled(_detailsCopyButton, false);
                _ = PresentEnabled(_detailsRecordButton, false);
                _ = PresentEnabled(_detailsStopRecordingButton, false);
                _ = PresentEnabled(_detailsTimeshiftButton, false);
                _ = PresentInvalidation(_detailsRecordingStatus, 0, true);
                _ = PresentInvalidation(_detailsPane, 0, true);
                return;
            }

            _ = PresentVisible(_detailsStopRecordingButton, _allowAutomaticShown ? ShowWindowHide : ShowWindowShowNoActivate);
            _ = PresentVisible(_detailsTimeshiftButton, _allowAutomaticShown ? ShowWindowHide : ShowWindowShowNoActivate);
            if (row?.Suppression is { } suppressed)
            {
                _ = PresentText(_detailsTitle, "自動録画を抑止中");
                _ = PresentText(_detailsDescription, suppressed.StatusText);
                _ = PresentText(_detailsMetadata, "同じルールによる自動録画を、この起動中だけ抑止します。手動録画や別ルールによる録画は対象外です。");
                _ = PresentText(_detailsIdentity, $"ChannelId: {suppressed.ChannelId.Value:N} / 停止時の対象ルール: {suppressed.RuleId:D}");
                _ = PresentText(_detailsRecordingStatus, "自動録画を抑止中");
                _ = PresentEnabled(_detailsCopyButton, false);
                _ = PresentEnabled(_detailsRecordButton, (_allowAutomaticOperation is null || _allowAutomaticOperation.IsCompleted) && _viewModel.CanAllowAutomatic(suppressed));
                _ = PresentEnabled(_detailsStopRecordingButton, false);
                _ = PresentEnabled(_detailsTimeshiftButton, false);
                _ = PresentInvalidation(_detailsPane, 0, true);
                return;
            }

            var details = GenesisGuiNextChannelDetailsProjection.FromRow(row);
            _ = PresentText(
                _detailsTitle,
                details.IsEmpty ? details.EmptyStateText : details.Name);
            _ = PresentText(
                _detailsDescription,
                string.IsNullOrWhiteSpace(details.Description)
                    ? string.Empty
                    : $"詳細: {details.Description}");
            _ = PresentText(_detailsMetadata, UsesChannelCard ? details.MetadataLines : details.MetadataText);
            _ = PresentText(_detailsIdentity, UsesChannelCard ? details.IdentityLines : details.IdentityText);
            _ = PresentEnabled(_detailsCopyButton, !details.IsEmpty);
            var recording = row?.ActiveRecording is { } activeRecording
                ? _viewModel.GetActiveRecordingPresentation(activeRecording)
                : _viewModel.GetManualRecordingPresentation(row?.InteractiveChannel);
            PeerCast.Nova.Core.Channels.ChannelId? timeshiftChannelId = null;
            if (row?.ActiveRecording is { } activeForTimeshift)
            {
                timeshiftChannelId = activeForTimeshift.ChannelId;
            }
            else if (row?.InteractiveChannel is { } interactiveForTimeshift &&
                GenesisRecordingCandidateAdapter.TryGetChannelId(interactiveForTimeshift, out var resolvedId))
            {
                timeshiftChannelId = resolvedId;
            }
            var canTimeshift = recording.IsRecording &&
                !recording.IsTransitioning &&
                _viewModel.CanStartTimeshiftPlayback(timeshiftChannelId);
            _ = PresentText(_detailsRecordingStatus, recording.DisplayText);
            _ = PresentEnabled(_detailsRecordButton, recording.CanRecord);
            _ = PresentEnabled(_detailsStopRecordingButton, recording.CanStop);
            _ = PresentEnabled(_detailsTimeshiftButton, canTimeshift);
            _ = PresentInvalidation(_detailsRecordingStatus, 0, true);
            _ = PresentInvalidation(_detailsPane, 0, true);
        }

        private void MoveDetailsTextControls(bool recordingPage, bool libraryPage)
        {
            if (_publishing.UsesPanel) return; // SynchronizePublishingGuide places these shared controls.
            if (UsesRecordingPanel)
            {
                PlaceRecordingPanel();
                return;
            }
            if (UsesChannelCard)
            {
                PlaceChannelCard();
                return;
            }
            if (GetClientRect(_detailsPane, out var resetClient))
            {
                var actions = ResolveDetailsActions(LogicalWidth(resetClient.Right));
                _ = PresentBounds(_detailsStopRecordingButton, actions.StopLeft, 8, DetailsStopRecordingButtonWidth, DetailsCopyButtonHeight, true);
                _ = PresentBounds(_detailsCopyButton, actions.CopyLeft, 8, DetailsCopyButtonWidth, DetailsCopyButtonHeight, true);
                _ = PresentBounds(_relayStart, 12, RelayControlsTop, 84, 26, true);
                _ = PresentBounds(_relayStop, 102, RelayControlsTop, 84, 26, true);
                _ = PresentBounds(_detailsTimeshiftButton, 192, RelayControlsTop, DetailsTimeshiftButtonWidth, 26, true);
            }
            var titleTop = recordingPage ? 40 : 8;
            var titleHeight = recordingPage ? 20 : 24;
            var descriptionTop = recordingPage ? 64 : 36;
            var descriptionHeight = recordingPage ? 28 : 32;
            var metadataTop = recordingPage ? 96 : 74;
            var metadataHeight = recordingPage ? 18 : 22;
            var identityTop = recordingPage ? 116 : 100;
            var identityHeight = recordingPage ? 16 : 18;
            var (statusTop, statusHeight) = RecordingStatusLayout(recordingPage, libraryPage);
            if (libraryPage)
            {
                // Reserve two wrapped lines for coverage even when a row is selected.
                titleHeight = 18;
                descriptionTop = 60;
                descriptionHeight = 18;
                metadataTop = 78;
                identityTop = 96;
            }
            var fullWidth = GetClientRect(_detailsPane, out var clientRectangle)
                ? Math.Max(1, LogicalWidth(clientRectangle.Right - clientRectangle.Left) - 24)
                : Math.Max(1, _detailsTextWidth);
            _ = PresentBounds(
                _detailsTitle,
                12,
                titleTop,
                libraryPage ? fullWidth : _detailsTextWidth,
                titleHeight,
                true);
            _ = PresentBounds(_detailsDescription, 12, descriptionTop, fullWidth, descriptionHeight, true);
            _ = PresentBounds(_detailsMetadata, 12, metadataTop, fullWidth, metadataHeight, true);
            _ = PresentBounds(_detailsIdentity, 12, identityTop, fullWidth, identityHeight, true);
            _ = PresentBounds(_detailsRecordingStatus, 12, statusTop, fullWidth, statusHeight, true);
            _ = PresentBounds(_recordingHistoryDetails, 12, HistoryDetailsLayout.Top, fullWidth, HistoryDetailsLayout.Height, true);
        }

        private bool IsRulesPageActive() =>
            _tabs.SelectedTab == GenesisGuiNextTab.Recording &&
            _tabs.RecordingPageMode == GenesisGuiNextRecordingPageMode.Rules;
    }
}
