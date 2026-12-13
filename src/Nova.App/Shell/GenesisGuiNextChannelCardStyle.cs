using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

internal sealed partial class GenesisGuiNextAppShellBridge
{
    private sealed partial class AppShellState
    {
        private GenesisUiFontLease? _cardTitleFont;
        private bool UsesChannelCard => Volatile.Read(ref _detached) == 0 &&
            GenesisGuiNextChannelCardLayout.Applies(_tabs.SelectedTab);
        private nint[] CardTexts => [_detailsTitle, _detailsDescription, _detailsMetadata, _detailsIdentity];
        private nint[] CardButtons => [_detailsRecordButton, _detailsStopRecordingButton, _detailsTimeshiftButton, _detailsCopyButton,
            _playButton, _stopButton, _relayStart, _relayStop,
            _playingActiveModeButton, _playingHistoryModeButton, _clearWatchHistoryButton, _favoriteGroupFilterButton];
        private nint[] VisualSubclassControls => [.. VisualButtons, .. CardTexts, .. CardButtons, .. _relayTree.VisualControls, .. TopVisualControls, .. RecordingVisualControls, .. _publishing.VisualControls, .. _settings.VisualControls, _listView, GetParent(_listView), _owner];

        private void PlaceChannelCard()
        {
            if (!GetClientRect(_detailsPane, out var client)) return;
            var layout = new GenesisGuiNextChannelCardLayout(LogicalWidth(client.Right), LogicalWidth(client.Bottom));
            void Place(nint control, GenesisGuiNextAppShellPlacement.WindowRectangle bounds) =>
                _ = PresentBounds(control, bounds.Left, bounds.Top, bounds.Width, bounds.Height, true);
            if (_tabs.SelectedTab == GenesisGuiNextTab.Logs)
            {
                Place(_detailsTitle, layout.LogTitle);
                Place(_detailsDescription, layout.LogDescription);
                Place(_detailsMetadata, layout.LogScope);
                Place(_relayStop, layout.RecordButton);
                Place(_relayStatus, layout.LogRelayStatus);
                return;
            }
            Place(_detailsTitle, layout.Title);
            Place(_detailsDescription, layout.Description);
            Place(_detailsMetadata, layout.Metadata);
            Place(_detailsIdentity, layout.Identity);
            Place(_detailsRecordingStatus, layout.RecordingStatus);
            Place(_detailsRecordButton, layout.RecordButton);
            Place(_detailsStopRecordingButton, layout.StopButton);
            Place(_detailsTimeshiftButton, layout.TimeshiftButton);
            Place(_relayStop, layout.RelayStopButton);
            Place(_relayStatus, layout.RelayStatus);

            var rightLeft = layout.DividerLeft + 12;
            var rightWidth = Math.Max(120, layout.Metadata.Right - rightLeft);
            var playingButtonWidth = Math.Max(60, (rightWidth - 8) / 3);
            var playingButtonTop = layout.RecordButton.Top;
            var playingButtonHeight = layout.RecordButton.Height;
            _ = PresentBounds(_playingActiveModeButton, rightLeft, playingButtonTop, playingButtonWidth, playingButtonHeight, true);
            _ = PresentBounds(_playingHistoryModeButton, rightLeft + playingButtonWidth + 4, playingButtonTop, playingButtonWidth, playingButtonHeight, true);
            _ = PresentBounds(_clearWatchHistoryButton, rightLeft + (playingButtonWidth + 4) * 2, playingButtonTop, Math.Max(60, rightWidth - (playingButtonWidth + 4) * 2), playingButtonHeight, true);
            _ = PresentBounds(_favoriteGroupFilterButton, rightLeft, playingButtonTop, Math.Min(200, rightWidth), playingButtonHeight, true);
        }

        private bool PaintChannelCard(nint pane, nint dc)
        {
            if (!UsesChannelCard || pane != _detailsPane || !GetClientRect(pane, out var client)) return false;
            _ = FillRect(dc, ref client, _mainBrush);
            var card = client;
            card.Left += Scale(6); card.Right -= Scale(6);
            card.Top += Scale(6); card.Bottom -= Scale(6);
            DrawModernSurface(dc, card, GenesisGuiNextDesign.Panel, GenesisGuiNextDesign.Border, Scale(12));
            if (_tabs.SelectedTab == GenesisGuiNextTab.Logs) return true;
            using var border = new GenesisVisualPen(dc, Scale(1), GenesisGuiNextDesign.Border);
            var layout = new GenesisGuiNextChannelCardLayout(LogicalWidth(client.Right), LogicalWidth(client.Bottom));
            Line(dc, Scale(layout.DividerLeft), Scale(layout.DividerTop), Scale(layout.DividerLeft), Scale(layout.DividerBottom));
            return true;
        }

        // Existing STATIC controls keep their text/accessibility and ordinary native
        // rendering on other tabs. Only this card's WM_PAINT is rendered here.
        internal bool PaintChannelCardText(nint control, uint message)
        {
            if (!UsesChannelCard || !CardTexts.Contains(control)) return false;
            if (message == 0x0014) return true;
            if (message != WindowMessagePaint) return false;
            var dc = BeginPaint(control, out var paint);
            try
            {
                if (dc == 0 || !GetClientRect(control, out var bounds)) return true;
                _ = FillRect(dc, ref bounds, _topBrush);
                var title = control == _detailsTitle;
                var wrap = control != _detailsTitle;
                // Six tree-summary lines must fit the existing 106px metadata
                // area. Use the compact native font already used by its body.
                var useInheritedFont = control == _detailsIdentity ||
                    control == _detailsMetadata && _tabs.SelectedTab == GenesisGuiNextTab.Logs;
                DrawCardLabel(dc, bounds, ReadCardControlText(control),
                    title ? GenesisGuiNextDesign.Text : GenesisGuiNextDesign.SecondaryText,
                    title ? _cardTitleFont?.Handle ?? 0 : useInheritedFont ? 0 : _visualFont?.Handle ?? 0,
                    control, wrap ? 0x0010u | 0x8000 : DrawTextSingleLine | 0x8000);
                return true;
            }
            finally { _ = EndPaint(control, ref paint); }
        }

        private bool DrawChannelCardItem(Win32DrawItem draw)
        {
            if (!UsesChannelCard) return false;
            if ((draw.ControlWindow == _playButton || draw.ControlWindow == _stopButton) &&
                !GenesisGuiNextChannelCardLayout.StylesSidebarPlayback(_tabs.SelectedTab))
                return false;
            if (IsOwnerDrawButton(draw.ControlType) && CardButtons.Contains(draw.ControlWindow))
            {
                var disabled = (draw.ItemState & DrawItemDisabled) != 0;
                var pressed = (draw.ItemState & 1) != 0;
                var recording = draw.ControlId is DetailsRecordControlId or DetailsStopRecordingControlId;
                var play = draw.ControlId is PlayControlId or DetailsTimeshiftControlId;
                var colors = GenesisGuiNextDesign.CardButtonColors(play, recording, disabled,
                    _hoverControl == draw.ControlWindow, pressed);
                FillRectangle(draw.DeviceContext, draw.ItemRectangle, GenesisGuiNextDesign.Panel);
                using var pen = new GenesisVisualPen(draw.DeviceContext, Scale(1), colors.Border);
                var box = draw.ItemRectangle;
                DrawModernSurface(draw.DeviceContext, box, colors.Background, colors.Border, Scale(8));
                var x = box.Left + Scale(12); var y = (box.Top + box.Bottom) / 2;
                if (draw.ControlId == DetailsRecordControlId)
                    _ = Ellipse(draw.DeviceContext, x - Scale(4), y - Scale(4), x + Scale(4), y + Scale(4));
                else if (draw.ControlId is DetailsStopRecordingControlId or StopControlId or RelayStopControlId)
                    _ = GdiRectangle(draw.DeviceContext, x - Scale(4), y - Scale(4), x + Scale(4), y + Scale(4));
                else if (draw.ControlId is PlayControlId or RelayStartControlId or DetailsTimeshiftControlId)
                {
                    Line(draw.DeviceContext, x - Scale(3), y - Scale(5), x + Scale(5), y);
                    Line(draw.DeviceContext, x + Scale(5), y, x - Scale(3), y + Scale(5));
                    Line(draw.DeviceContext, x - Scale(3), y + Scale(5), x - Scale(3), y - Scale(5));
                }
                else
                {
                    _ = GdiRectangle(draw.DeviceContext, x - Scale(4), y - Scale(5), x + Scale(3), y + Scale(3));
                    Line(draw.DeviceContext, x - Scale(1), y + Scale(6), x + Scale(6), y + Scale(6));
                }
                box.Left += Scale(25); box.Right -= Scale(5);
                DrawCardLabel(draw.DeviceContext, box, ReadCardControlText(draw.ControlWindow), colors.Text,
                    _visualFont?.Handle ?? 0, draw.ControlWindow, DrawTextSingleLine | DrawTextVerticalCenter | 0x8000 | 1);
                if ((draw.ItemState & DrawItemFocused) != 0)
                {
                    var focus = draw.ItemRectangle;
                    focus.Left += Scale(3); focus.Right -= Scale(3); focus.Top += Scale(3); focus.Bottom -= Scale(3);
                    _ = DrawFocusRect(draw.DeviceContext, ref focus);
                }
                return true;
            }
            if (IsRecordingStatusDraw(draw.ControlType, draw.ControlId) ||
                IsOwnerDrawStatic(draw.ControlType) && draw.ControlId == RelayStatusControlId)
            {
                _ = FillRect(draw.DeviceContext, ref draw.ItemRectangle, _topBrush);
                var recording = draw.ControlId == DetailsRecordingStatusControlId;
                var status = GetCurrentRecordingPresentation();
                var relay = _viewModel.RelaySnapshot;
                var color = recording ? status.IsFailure ? GenesisGuiNextDesign.Warning :
                    status.IsRecording || status.IsTransitioning ? GenesisGuiNextDesign.Recording : GenesisGuiNextDesign.SecondaryText :
                    relay.Error == GenesisRelayActivationError.None ? GenesisGuiNextDesign.SecondaryText : GenesisGuiNextDesign.Warning;
                var text = recording ? status.DisplayText :
                    _viewModel.RelayActivation is null ? "ローカルRelay: 利用できません" : relay.Text;
                DrawCardLabel(draw.DeviceContext, draw.ItemRectangle, text, color, recording ? _visualFont?.Handle ?? 0 : 0,
                    draw.ControlWindow, recording ? DrawTextSingleLine | 0x8000 : 0x0010u | 0x8000);
                return true;
            }
            return false;
        }

        private static string ReadCardControlText(nint control)
        {
            var buffer = new char[8193];
            var length = GetWindowTextW(control, buffer, buffer.Length);
            return new string(buffer, 0, Math.Max(0, length));
        }

        private static void DrawCardLabel(nint dc, Win32Rect bounds, string text, int color, nint font, nint control, uint flags)
        {
            using var inheritedFont = GenesisWindowUiFont.SelectForDrawing(dc, control);
            var previous = font == 0 ? 0 : SelectObject(dc, font);
            try
            {
                _ = SetBkMode(dc, TransparentBackgroundMode);
                _ = SetTextColor(dc, color);
                _ = DrawTextW(dc, text, -1, ref bounds, flags | DrawTextNoPrefix);
            }
            finally { if (previous != 0) _ = SelectObject(dc, previous); }
        }

        private void DrawModernSurface(nint dc, Win32Rect box, int background, int border, int radius)
        {
            using var pen = new GenesisVisualPen(dc, Scale(1), border);
            var brush = CreateSolidBrush((uint)background);
            if (brush == 0) return;
            var previous = SelectObject(dc, brush);
            try { _ = RoundRect(dc, box.Left, box.Top, box.Right, box.Bottom, radius, radius); }
            finally { _ = SelectObject(dc, previous); _ = DeleteObject(brush); }
        }
    }
}
