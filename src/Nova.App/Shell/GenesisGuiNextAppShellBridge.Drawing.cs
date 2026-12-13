using System.Runtime.InteropServices;
using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

internal sealed partial class GenesisGuiNextAppShellBridge
{
    private sealed partial class AppShellState
    {
        public bool DrawNavigationItem(nint drawItemPointer)
        {
            if (drawItemPointer == 0)
            {
                return false;
            }

            var drawItem = Marshal.PtrToStructure<Win32DrawItem>(drawItemPointer);
            using var fontSelection = GenesisWindowUiFont.SelectForDrawing(
                drawItem.DeviceContext,
                drawItem.ControlWindow);
            if (_settings.DrawYpList(drawItem)) return true;
            if (_settings.DrawButton(drawItem)) return true;
            if (_publishing.DrawPanelItem(drawItem)) return true;
            if (DrawRecordingPanelItem(drawItem)) return true;
            if (DrawChannelCardItem(drawItem)) return true;
            if (drawItem.ControlType == 3 && _searchBox.IsYellowPageFilter(drawItem.ControlWindow))
                return DrawYellowPageItem(drawItem);
            if (IsOwnerDrawButton(drawItem.ControlType) &&
                drawItem.ControlId is CreateRuleControlId or EditRuleControlId)
            {
                return DrawRecordingModeButton(drawItem,
                    drawItem.ControlId == CreateRuleControlId ? "新規" : "編集", false);
            }
            if (IsOwnerDrawButton(drawItem.ControlType) &&
                (drawItem.ControlId == RefreshControlId || drawItem.ControlId == FavoriteControlId))
            {
                return DrawTopButton(drawItem);
            }

            if (IsOwnerDrawButton(drawItem.ControlType) &&
                drawItem.ControlId == DetailsCopyControlId)
            {
                return DrawDetailsCopyButton(drawItem);
            }

            if (IsOwnerDrawButton(drawItem.ControlType) &&
                drawItem.ControlId == ActiveRecordingsModeControlId)
            {
                return DrawRecordingModeButton(
                    drawItem,
                    GenesisGuiNextRecordingPageModePresentation.ActiveRecordingsLabel,
                    _tabs.RecordingPageMode ==
                        GenesisGuiNextRecordingPageMode.ActiveRecordings);
            }

            if (IsOwnerDrawButton(drawItem.ControlType) &&
                drawItem.ControlId == PlayingActiveModeControlId)
            {
                return DrawRecordingModeButton(
                    drawItem,
                    "視聴中",
                    _tabs.PlayingPageMode == GenesisGuiNextPlayingPageMode.Playing);
            }

            if (IsOwnerDrawButton(drawItem.ControlType) &&
                drawItem.ControlId == PlayingHistoryModeControlId)
            {
                return DrawRecordingModeButton(
                    drawItem,
                    "視聴履歴",
                    _tabs.PlayingPageMode == GenesisGuiNextPlayingPageMode.WatchHistory);
            }

            if (IsOwnerDrawButton(drawItem.ControlType) &&
                drawItem.ControlId == ClearWatchHistoryControlId)
            {
                return DrawRecordingModeButton(drawItem, "履歴クリア", false);
            }

            if (IsOwnerDrawButton(drawItem.ControlType) &&
                drawItem.ControlId == FavoriteGroupFilterControlId)
            {
                return DrawRecordingModeButton(
                    drawItem,
                    _favoriteGroupFilterLabel,
                    !string.IsNullOrWhiteSpace(_tabs.SelectedFavoriteGroup));
            }

            if (IsOwnerDrawButton(drawItem.ControlType) &&
                drawItem.ControlId == RecordingRulesModeControlId)
            {
                return DrawRecordingModeButton(
                    drawItem,
                    GenesisGuiNextRecordingPageModePresentation.RulesLabel,
                    _tabs.RecordingPageMode == GenesisGuiNextRecordingPageMode.Rules);
            }

            if (IsOwnerDrawButton(drawItem.ControlType) &&
                drawItem.ControlId == RecordingHistoryModeControlId)
                return DrawRecordingModeButton(drawItem,
                    GenesisGuiNextRecordingPageModePresentation.HistoryLabel,
                    _tabs.RecordingPageMode == GenesisGuiNextRecordingPageMode.History);
            if (IsOwnerDrawButton(drawItem.ControlType) &&
                drawItem.ControlId == RecordingLibraryModeControlId)
                return DrawRecordingModeButton(drawItem,
                    GenesisGuiNextRecordingPageModePresentation.LibraryLabel,
                    _tabs.RecordingPageMode == GenesisGuiNextRecordingPageMode.Library);
            if (IsOwnerDrawButton(drawItem.ControlType) &&
                drawItem.ControlId is RecordingLibraryRefreshControlId or RecordingHistoryRefreshControlId)
                return DrawRecordingModeButton(drawItem, "更新", false);

            if (IsOwnerDrawButton(drawItem.ControlType) &&
                drawItem.ControlId is CreateRuleControlId or EditRuleControlId or ToggleRuleControlId or DeleteRuleControlId or MoveRuleUpControlId or MoveRuleDownControlId)
            {
                var label = drawItem.ControlId switch
                {
                    CreateRuleControlId => "新規",
                    EditRuleControlId => "編集",
                    ToggleRuleControlId => _toggleRuleLabel,
                    MoveRuleUpControlId => "上へ",
                    MoveRuleDownControlId => "下へ",
                    _ => "削除",
                };
                return DrawRecordingModeButton(drawItem, label, false);
            }

            if (IsOwnerDrawButton(drawItem.ControlType) &&
                drawItem.ControlId is CreateFilterControlId or EditFilterControlId or ToggleFilterControlId or DeleteFilterControlId or MoveFilterUpControlId or MoveFilterDownControlId)
            {
                var label = drawItem.ControlId switch
                {
                    CreateFilterControlId => "新規",
                    EditFilterControlId => "編集",
                    ToggleFilterControlId => _toggleFilterLabel,
                    MoveFilterUpControlId => "上へ",
                    MoveFilterDownControlId => "下へ",
                    _ => "削除",
                };
                return DrawRecordingModeButton(drawItem, label, false);
            }

            if (IsOwnerDrawButton(drawItem.ControlType) &&
                drawItem.ControlId is DetailsRecordControlId or DetailsStopRecordingControlId)
            {
                return DrawManualRecordingButton(drawItem);
            }

            if (IsOwnerDrawButton(drawItem.ControlType) &&
                drawItem.ControlId == DetailsTimeshiftControlId)
            {
                return DrawDetailsTimeshiftButton(drawItem);
            }

            if (IsOwnerDrawButton(drawItem.ControlType) &&
                drawItem.ControlId is PublishingStartControlId or PublishingInterruptControlId or PublishingFinishControlId)
                return DrawRecordingModeButton(drawItem,
                    drawItem.ControlId == PublishingStartControlId
                        ? GenesisGuiNextPublishingPresentation.StartLabel : drawItem.ControlId == PublishingFinishControlId
                        ? GenesisGuiNextPublishingPresentation.FinishLabel : GenesisGuiNextPublishingPresentation.InterruptLabel,
                    false, drawItem.ControlId == PublishingInterruptControlId);

            if (_publishing.DrawGuide(drawItem)) return true;
            if (IsOwnerDrawButton(drawItem.ControlType) && drawItem.ControlId is RelayStartControlId or RelayStopControlId)
                return DrawRecordingModeButton(drawItem, drawItem.ControlId == RelayStartControlId ? "Relay開始" : "Relay停止", false);
            if (IsOwnerDrawStatic(drawItem.ControlType) && drawItem.ControlId == RelayStatusControlId)
            {
                FillRectangle(drawItem.DeviceContext, drawItem.ItemRectangle, BackgroundColor);
                _ = SetBkMode(drawItem.DeviceContext, TransparentBackgroundMode);
                var snapshot = _viewModel.RelaySnapshot;
                _ = SetTextColor(drawItem.DeviceContext, snapshot.Error == GenesisRelayActivationError.None ? TextColor : WarningTextColor);
                var rectangle = drawItem.ItemRectangle;
                var text = _viewModel.RelayActivation is null ? "ローカルRelay: 利用できません" : snapshot.Text;
                _ = DrawTextW(drawItem.DeviceContext, text, -1, ref rectangle, DrawTextNoPrefix | 0x0010);
                return true;
            }
            if (IsRecordingStatusDraw(drawItem.ControlType, drawItem.ControlId))
            {
                return DrawManualRecordingStatus(drawItem);
            }

            if (IsOwnerDrawButton(drawItem.ControlType) &&
                drawItem.ControlId is PlayControlId or StopControlId)
            {
                return DrawPlaybackButton(drawItem);
            }

            var itemIndex = NavigationIndexFor((int)drawItem.ControlId);
            if (!IsOwnerDrawButton(drawItem.ControlType) ||
                itemIndex < 0 ||
                itemIndex >= _navigationButtons.Length)
            {
                return false;
            }

            var selected = _utilityNavigationSelection.IsSelected(itemIndex, _tabs.SelectedTab);
            var disabled = (drawItem.ItemState & DrawItemDisabled) != 0;
            FillRectangle(
                drawItem.DeviceContext,
                drawItem.ItemRectangle,
                GenesisGuiNextDesign.NavigationBackground(selected, _hoverControl == drawItem.ControlWindow));
            if (selected)
            {
                var accent = drawItem.ItemRectangle;
                accent.Right = Math.Min(accent.Right, accent.Left + Scale(4));
                FillRectangle(drawItem.DeviceContext, accent, GenesisGuiNextDesign.Accent);
            }

            _ = SetBkMode(drawItem.DeviceContext, TransparentBackgroundMode);
            _ = SetTextColor(
                drawItem.DeviceContext,
                disabled ? DisabledTextColor : TextColor);
            var labelRectangle = drawItem.ItemRectangle;
            DrawNavigationIcon(drawItem.DeviceContext, itemIndex, drawItem.ItemRectangle, disabled);
            labelRectangle.Left += Scale(38);
            labelRectangle.Right -= Scale(6);
            var navLabel = GenesisGuiNextNavigationPresentation.Entries
                .FirstOrDefault(e => e.TabIndex == itemIndex).Label ?? string.Empty;
            _ = DrawTextW(
                drawItem.DeviceContext,
                navLabel,
                -1,
                ref labelRectangle,
                DrawTextSingleLine |
                    DrawTextVerticalCenter |
                    DrawTextNoPrefix | 0x8000);
            if ((drawItem.ItemState & DrawItemFocused) != 0)
            {
                _ = DrawFocusRect(drawItem.DeviceContext, ref drawItem.ItemRectangle);
            }

            return true;
        }

        private static bool DrawRecordingModeButton(
            Win32DrawItem drawItem,
            string label,
            bool selected,
            bool dangerous = false)
        {
            var pressed = (drawItem.ItemState & 0x0001) != 0;
            var disabled = (drawItem.ItemState & DrawItemDisabled) != 0;
            FillRectangle(
                drawItem.DeviceContext,
                drawItem.ItemRectangle,
                selected || pressed ? SelectedColor : UnselectedColor);
            _ = SetBkMode(drawItem.DeviceContext, TransparentBackgroundMode);
            _ = SetTextColor(
                drawItem.DeviceContext,
                disabled ? DisabledTextColor : dangerous ? StopAccentColor : TextColor);
            var labelRectangle = drawItem.ItemRectangle;
            labelRectangle.Left += 3;
            labelRectangle.Right -= 3;
            _ = DrawTextW(
                drawItem.DeviceContext,
                label,
                -1,
                ref labelRectangle,
                DrawTextSingleLine |
                    DrawTextVerticalCenter |
                    DrawTextNoPrefix);
            if ((drawItem.ItemState & DrawItemFocused) != 0)
            {
                _ = DrawFocusRect(drawItem.DeviceContext, ref drawItem.ItemRectangle);
            }

            return true;
        }

        private static bool DrawDetailsCopyButton(Win32DrawItem drawItem)
        {
            var pressed = (drawItem.ItemState & 0x0001) != 0;
            var disabled = (drawItem.ItemState & DrawItemDisabled) != 0;
            FillRectangle(
                drawItem.DeviceContext,
                drawItem.ItemRectangle,
                disabled
                    ? BackgroundColor
                    : pressed
                        ? SelectedColor
                        : UnselectedColor);
            _ = SetBkMode(drawItem.DeviceContext, TransparentBackgroundMode);
            _ = SetTextColor(
                drawItem.DeviceContext,
                disabled ? DisabledTextColor : TextColor);
            var labelRectangle = drawItem.ItemRectangle;
            labelRectangle.Left += 4;
            labelRectangle.Right -= 4;
            _ = DrawTextW(
                drawItem.DeviceContext,
                "情報をコピー",
                -1,
                ref labelRectangle,
                DrawTextSingleLine |
                    DrawTextVerticalCenter |
                    DrawTextNoPrefix);
            if ((drawItem.ItemState & DrawItemFocused) != 0)
            {
                _ = DrawFocusRect(drawItem.DeviceContext, ref drawItem.ItemRectangle);
            }

            return true;
        }

        private static bool DrawDetailsTimeshiftButton(Win32DrawItem drawItem)
        {
            var pressed = (drawItem.ItemState & 0x0001) != 0;
            var disabled = (drawItem.ItemState & DrawItemDisabled) != 0;
            FillRectangle(
                drawItem.DeviceContext,
                drawItem.ItemRectangle,
                disabled
                    ? BackgroundColor
                    : pressed
                        ? SelectedColor
                        : PlaybackAccentColor);
            _ = SetBkMode(drawItem.DeviceContext, TransparentBackgroundMode);
            _ = SetTextColor(
                drawItem.DeviceContext,
                disabled ? DisabledTextColor : TextColor);
            var labelRectangle = drawItem.ItemRectangle;
            labelRectangle.Left += 4;
            labelRectangle.Right -= 4;
            _ = DrawTextW(
                drawItem.DeviceContext,
                "追っかけ再生",
                -1,
                ref labelRectangle,
                DrawTextSingleLine |
                    DrawTextVerticalCenter |
                    DrawTextNoPrefix);
            if ((drawItem.ItemState & DrawItemFocused) != 0)
            {
                _ = DrawFocusRect(drawItem.DeviceContext, ref drawItem.ItemRectangle);
            }

            return true;
        }

        private bool DrawManualRecordingButton(Win32DrawItem drawItem)
        {
            var isRecord = drawItem.ControlId == DetailsRecordControlId;
            var pressed = (drawItem.ItemState & 0x0001) != 0;
            var disabled = (drawItem.ItemState & DrawItemDisabled) != 0;
            FillRectangle(
                drawItem.DeviceContext,
                drawItem.ItemRectangle,
                disabled
                    ? BackgroundColor
                    : pressed
                        ? SelectedColor
                        : RecordingAccentColor);
            _ = SetBkMode(drawItem.DeviceContext, TransparentBackgroundMode);
            _ = SetTextColor(
                drawItem.DeviceContext,
                disabled ? DisabledTextColor : TextColor);
            var labelRectangle = drawItem.ItemRectangle;
            labelRectangle.Left += 3;
            labelRectangle.Right -= 3;
            _ = DrawTextW(
                drawItem.DeviceContext,
                isRecord && _allowAutomaticShown ? GenesisGuiNextRecordingCommandDispatch.AllowAutomaticLabel : isRecord ? "録画" : "録画停止",
                -1,
                ref labelRectangle,
                DrawTextSingleLine |
                    DrawTextVerticalCenter |
                    DrawTextNoPrefix);
            if ((drawItem.ItemState & DrawItemFocused) != 0)
            {
                _ = DrawFocusRect(drawItem.DeviceContext, ref drawItem.ItemRectangle);
            }

            return true;
        }

        private bool DrawManualRecordingStatus(Win32DrawItem drawItem)
        {
            if (_tabs.IsRecordingHistoryPage)
            {
                FillRectangle(drawItem.DeviceContext, drawItem.ItemRectangle, BackgroundColor);
                _ = SetBkMode(drawItem.DeviceContext, TransparentBackgroundMode);
                _ = SetTextColor(drawItem.DeviceContext, _historyStatusPresentation.IsWarning ? WarningTextColor : TextColor);
                var rectangle = drawItem.ItemRectangle;
                _ = DrawTextW(drawItem.DeviceContext, _historyStatusPresentation.Text, -1, ref rectangle, DrawTextNoPrefix | 0x0010); // DT_WORDBREAK
                return true;
            }
            if (_tabs.IsRecordingLibraryPage)
            {
                FillRectangle(drawItem.DeviceContext, drawItem.ItemRectangle, BackgroundColor);
                _ = SetBkMode(drawItem.DeviceContext, TransparentBackgroundMode);
                _ = SetTextColor(drawItem.DeviceContext, TextColor);
                var rectangle = drawItem.ItemRectangle;
                _ = DrawTextW(drawItem.DeviceContext,
                    RecordingStatusText(true, _tabs.RecordingLibraryStatusText, string.Empty), -1,
                    ref rectangle, DrawTextNoPrefix);
                return true;
            }
            var presentation = GetCurrentRecordingPresentation();
            var text = RecordingStatusText(false, _tabs.RecordingLibraryStatusText, presentation.DisplayText);
            if (string.IsNullOrWhiteSpace(text))
            {
                return true;
            }

            _ = SetBkMode(drawItem.DeviceContext, TransparentBackgroundMode);
            _ = SetTextColor(
                drawItem.DeviceContext,
                presentation.IsFailure
                    ? WarningTextColor
                    : presentation.IsRecording || presentation.IsTransitioning
                        ? RecordingAccentColor
                        : TextColor);
            var labelRectangle = drawItem.ItemRectangle;
            labelRectangle.Left += 2;
            labelRectangle.Right -= 2;
            _ = DrawTextW(
                drawItem.DeviceContext,
                text,
                -1,
                ref labelRectangle,
                DrawTextSingleLine |
                    DrawTextVerticalCenter |
                    DrawTextNoPrefix);
            return true;
        }

        private static bool DrawPlaybackButton(Win32DrawItem drawItem)
        {
            var isPlay = drawItem.ControlId == PlayControlId;
            var pressed = (drawItem.ItemState & 0x0001) != 0;
            var disabled = (drawItem.ItemState & DrawItemDisabled) != 0;
            FillRectangle(
                drawItem.DeviceContext,
                drawItem.ItemRectangle,
                disabled
                    ? BackgroundColor
                    : pressed
                        ? SelectedColor
                        : isPlay
                            ? PlaybackAccentColor
                            : StopAccentColor);
            _ = SetBkMode(drawItem.DeviceContext, TransparentBackgroundMode);
            _ = SetTextColor(
                drawItem.DeviceContext,
                disabled ? DisabledTextColor : TextColor);
            var labelRectangle = drawItem.ItemRectangle;
            labelRectangle.Left += 4;
            labelRectangle.Right -= 4;
            _ = DrawTextW(
                drawItem.DeviceContext,
                isPlay ? "再生" : "停止",
                -1,
                ref labelRectangle,
                DrawTextSingleLine |
                    DrawTextVerticalCenter |
                    DrawTextNoPrefix);
            if ((drawItem.ItemState & DrawItemFocused) != 0)
            {
                _ = DrawFocusRect(drawItem.DeviceContext, ref drawItem.ItemRectangle);
            }

            return true;
        }

        public bool HandleListViewCustomDraw(
            nint notificationPointer,
            out nint result)
        {
            result = 0;
            if (notificationPointer == 0 ||
                Volatile.Read(ref _detached) != 0)
            {
                return false;
            }

            var header = Marshal.PtrToStructure<Win32NotifyHeader>(notificationPointer);
            if (header.WindowFrom != _listView || header.Code != NotifyCustomDraw)
            {
                return false;
            }

            if (DrawChannelListCell(notificationPointer, out result)) return true;
            var draw = Marshal.PtrToStructure<Win32CustomDraw>(notificationPointer);
            if (draw.DrawStage == CustomDrawStagePrePaint)
            {
                _paintSelectedRow = SendMessageW(_listView, ListViewMessageGetNextItem, nuint.MaxValue,
                    (nint)ListViewNextItemSelected).ToInt32();
                result = (nint)CustomDrawNotifyItemDraw;
                return true;
            }

            if (draw.DrawStage == CustomDrawStageItemPrePaint)
            {
                var selected = draw.ItemSpec == (nuint)_paintSelectedRow;
                Marshal.WriteInt32(notificationPointer,
                    Marshal.OffsetOf<Win32ListViewCustomDraw>(nameof(Win32ListViewCustomDraw.TextColor)).ToInt32(),
                    GenesisGuiNextDesign.Text);
                Marshal.WriteInt32(notificationPointer,
                    Marshal.OffsetOf<Win32ListViewCustomDraw>(nameof(Win32ListViewCustomDraw.TextBackgroundColor)).ToInt32(),
                    GenesisGuiNextDesign.RowBackground(selected, draw.ItemSpec == (nuint)_hoverRow));
                // Suppress only native selection/hot painting, never the actual list selection.
                draw.ItemState &= ~(CustomDrawStateSelected | 0x0010u | 0x0040u);
                Marshal.StructureToPtr(draw, notificationPointer, false);
                result = (nint)(0x00000002 | CustomDrawNotifyPostPaint | (UsesChannelListStyle ? 0x00000020u : 0u));
                return true;
            }

            if (draw.DrawStage == CustomDrawStageItemPostPaint)
            {
                var bounds = new Win32Rect();
                if (SendMessageW(_listView, ListViewMessageGetItemRectangle, draw.ItemSpec, ref bounds) != 0)
                    draw.ItemRectangle = bounds;
                if (GetClientRect(_listView, out var client))
                {
                    if (draw.ItemRectangle.Right < client.Right)
                    {
                        var tail = draw.ItemRectangle;
                        tail.Left = tail.Right; tail.Right = client.Right;
                        FillRectangle(draw.DeviceContext, tail, GenesisGuiNextDesign.RowBackground(
                            draw.ItemSpec == (nuint)_paintSelectedRow, draw.ItemSpec == (nuint)_hoverRow));
                    }
                    draw.ItemRectangle.Right = client.Right;
                }
                PaintRowSeparator(draw);
                if (draw.ItemSpec == (nuint)_paintSelectedRow)
                {
                    var accent = draw.ItemRectangle;
                    if (UsesChannelListStyle) accent.Left = 0;
                    accent.Right = Math.Min(accent.Right, accent.Left + (UsesChannelListStyle ? Scale(3) : AccentWidth));
                    FillRectangle(draw.DeviceContext, accent, GenesisGuiNextDesign.Accent);
                    if (GetFocus() == _listView)
                    {
                        var focus = draw.ItemRectangle;
                        focus.Left += Scale(4);
                        _ = DrawFocusRect(draw.DeviceContext, ref focus);
                    }
                }

                return true;
            }

            return false;
        }

        internal bool IsReadOnlyDetailsEdit(nint pane, nint control) =>
            control != 0 &&
            ((pane == _detailsPane &&
              ((UsesRecordingPanel && control == _recordingHistoryDetails) ||
               _publishing.IsDarkReadOnlyControl(control))) ||
             (_settings.IsPane(pane) && _settings.IsDarkReadOnlyControl(control)));

        public nint PrepareButtonControl(nuint deviceContext, nint pane)
        {
            if (_settings.IsPane(pane))
            {
                return PrepareStaticControl(deviceContext, pane);
            }

            _ = SetBkMode((nint)deviceContext, TransparentBackgroundMode);
            if (pane == _sidebar) return _sidebarBrush != 0 ? _sidebarBrush : _backgroundBrush;
            if (pane == _statusBar) return _topBrush != 0 ? _topBrush : _backgroundBrush;
            if (pane == _detailsPane) return _mainBrush != 0 ? _mainBrush : _backgroundBrush;
            return _mainBrush != 0 ? _mainBrush : _backgroundBrush;
        }

        public nint PrepareStaticControl(nuint deviceContext, nint pane)
        {
            _ = SetBkMode((nint)deviceContext, TransparentBackgroundMode);
            if (_settings.IsPane(pane))
            {
                _ = SetBkColor((nint)deviceContext, GenesisGuiNextDesign.Panel);
                _ = SetTextColor((nint)deviceContext, GenesisGuiNextDesign.Text);
                return _topBrush != 0 ? _topBrush : _backgroundBrush;
            }
            _ = SetTextColor((nint)deviceContext, pane == _statusBar ? GenesisGuiNextDesign.SecondaryText : TextColor);
            if (pane == _detailsPane && UsesModernDetailsStaticPanelBrush(true, UsesChannelCard, UsesRecordingPanel, _publishing.UsesPanel))
            {
                _ = SetBkColor((nint)deviceContext, GenesisGuiNextDesign.Panel);
                return _topBrush != 0 ? _topBrush : _backgroundBrush;
            }
            return pane == _statusBar ? (_topBrush != 0 ? _topBrush : _backgroundBrush) : (_mainBrush != 0 ? _mainBrush : _backgroundBrush);
        }

        public nint PrepareDarkControl(nuint deviceContext, nint pane)
        {
            _ = SetBkMode((nint)deviceContext, 2);
            if (_settings.IsPane(pane) || _publishing.IsEditorPane(pane))
            {
                _ = SetBkColor((nint)deviceContext, GenesisGuiNextDesign.Input);
                _ = SetTextColor((nint)deviceContext, GenesisGuiNextDesign.Text);
                return _inputBrush != 0 ? _inputBrush : _backgroundBrush;
            }
            if ((UsesRecordingPanel || _publishing.UsesPanel) && pane == _detailsPane)
            {
                _ = SetBkColor((nint)deviceContext, GenesisGuiNextDesign.Input);
                _ = SetTextColor((nint)deviceContext, GenesisGuiNextDesign.Text);
                return _inputBrush != 0 ? _inputBrush : _backgroundBrush;
            }
            _ = SetBkColor((nint)deviceContext, pane == _statusBar ? GenesisGuiNextDesign.Input : GenesisGuiNextDesign.Background);
            _ = SetTextColor((nint)deviceContext, TextColor);
            return pane == _statusBar ? (_inputBrush != 0 ? _inputBrush : _backgroundBrush) : (_mainBrush != 0 ? _mainBrush : _backgroundBrush);
        }

        public void PaintSelectedRowAccent()
        {
            if (Volatile.Read(ref _detached) != 0)
            {
                return;
            }

            var selectedRow = SendMessageW(
                _listView,
                ListViewMessageGetNextItem,
                nuint.MaxValue,
                (nint)ListViewNextItemSelected);
            if (selectedRow < 0)
            {
                return;
            }

            var rectanglePointer = Marshal.AllocHGlobal(Marshal.SizeOf<Win32Rect>());
            try
            {
                Marshal.StructureToPtr(new Win32Rect(), rectanglePointer, fDeleteOld: false);
                var rectangleRead = SendMessageW(
                    _listView,
                    ListViewMessageGetItemRectangle,
                    (nuint)selectedRow,
                    rectanglePointer);
                if (rectangleRead == 0)
                {
                    return;
                }

                var itemRectangle = Marshal.PtrToStructure<Win32Rect>(rectanglePointer);
                if (!TryResolveSelectedRowAccent(
                    selected: true,
                    itemRectangle.Left,
                    itemRectangle.Top,
                    itemRectangle.Right,
                    itemRectangle.Bottom,
                    out var accent))
                {
                    return;
                }

                var deviceContext = GetDC(_listView);
                if (deviceContext != 0)
                {
                    try
                    {
                        FillRectangle(
                            deviceContext,
                            new Win32Rect
                            {
                                Left = accent.Left,
                                Top = accent.Top,
                                Right = accent.Right,
                                Bottom = accent.Bottom,
                            },
                            GenesisGuiNextDesign.Accent);
                    }
                    finally
                    {
                        _ = ReleaseDC(_listView, deviceContext);
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(rectanglePointer);
            }
        }
    }
}
