using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

internal sealed partial class GenesisGuiNextAppShellBridge
{
    private sealed partial class AppShellState
    {
        private const uint ListViewMessageGetColumnWidth = 0x101D;
        private const uint ListViewMessageGetSubItemRect = 0x1038;
        private const uint ListViewMessageSubItemHitTest = 0x1039;
        private const uint HitTestOnItemMask = 0x000E; // LVHT_ONITEM
        private const uint DrawTextCalcRect = 0x0400;
        private const uint DrawTextWordBreak = 0x0010;

        private GenesisTextHoverTooltip? _hoverTooltip;

        private void InitializeHoverTooltip() =>
            _hoverTooltip = new GenesisTextHoverTooltip(
                _owner,
                IsModern,
                () => IsModern ? _visualFont?.Handle ?? 0 : 0);

        private void DisposeHoverTooltip()
        {
            _hoverTooltip?.Close();
            _hoverTooltip = null;
        }

        internal void HideHoverTooltip() => _hoverTooltip?.Hide();

        internal void TrackListCellTooltip(uint message, nint lParam)
        {
            if (Volatile.Read(ref _detached) != 0 || _hoverTooltip is null)
            {
                return;
            }

            if (message == 0x02A3) // WM_MOUSELEAVE
            {
                _hoverTooltip.Hide();
                return;
            }

            if (_paintColumns is not { } columns)
            {
                _hoverTooltip.Hide();
                return;
            }

            var clientPoint = new Win32Point(
                (short)((long)lParam & 0xffff),
                (short)(((long)lParam >> 16) & 0xffff));
            var hit = new Win32ListViewHitTest { Point = clientPoint };
            var hitRow = SendMessageW(_listView, ListViewMessageSubItemHitTest, 0, ref hit).ToInt32();
            if (hitRow < 0 ||
                hit.Item < 0 ||
                (hit.Flags & HitTestOnItemMask) == 0 ||
                !GenesisTextHoverTooltipPolicy.IsChannelListHoverColumn(columns, hit.SubItem) ||
                hit.Item >= _paintValues.Count)
            {
                _hoverTooltip.Hide();
                return;
            }

            var rowValues = _paintValues[hit.Item];
            if (hit.SubItem < 0 || hit.SubItem >= rowValues.Length)
            {
                _hoverTooltip.Hide();
                return;
            }

            var text = rowValues[hit.SubItem];
            if (string.IsNullOrWhiteSpace(text))
            {
                _hoverTooltip.Hide();
                return;
            }

            var box = new Win32Rect { Top = hit.SubItem, Left = 0 };
            if (SendMessageW(_listView, ListViewMessageGetSubItemRect, (nuint)hit.Item, ref box) == 0 ||
                !GetClientRect(_listView, out var client))
            {
                _hoverTooltip.Hide();
                return;
            }

            if (hit.SubItem == 0)
            {
                box.Right = box.Left + (int)SendMessageW(_listView, ListViewMessageGetColumnWidth, 0, 0);
            }

            var padding = UsesChannelListStyle ? Scale(10) : Scale(6);
            var textLeft = box.Left + padding;
            var textRight = box.Right - padding;
            var clippedAtStart = textLeft < client.Left;
            var availableWidth = Math.Max(0, Math.Min(textRight, client.Right) - Math.Max(textLeft, client.Left));

            var fontHandle = IsModern
                ? (hit.SubItem == 0 ? _channelNameFont?.Handle ?? 0 : _visualFont?.Handle ?? 0)
                : 0;
            var measuredWidth = MeasureSingleLineWidth(_listView, fontHandle, text);
            if (!GenesisTextHoverTooltipPolicy.IsSingleLineTruncated(measuredWidth, availableWidth, clippedAtStart))
            {
                _hoverTooltip.Hide();
                return;
            }

            var anchorClient = new Win32Rect
            {
                Left = Math.Max(box.Left, client.Left),
                Top = Math.Max(box.Top, client.Top),
                Right = Math.Min(box.Right, client.Right),
                Bottom = Math.Min(box.Bottom, client.Bottom),
            };
            if (anchorClient.Width <= 0 || anchorClient.Height <= 0)
            {
                _hoverTooltip.Hide();
                return;
            }

            var topLeft = new Win32Point(anchorClient.Left, anchorClient.Top);
            var bottomRight = new Win32Point(anchorClient.Right, anchorClient.Bottom);
            var cursorScreen = clientPoint;
            if (!ClientToScreen(_listView, ref topLeft) ||
                !ClientToScreen(_listView, ref bottomRight) ||
                !ClientToScreen(_listView, ref cursorScreen))
            {
                _hoverTooltip.Hide();
                return;
            }

            var anchorScreen = new Win32Rect
            {
                Left = topLeft.X,
                Top = topLeft.Y,
                Right = bottomRight.X,
                Bottom = bottomRight.Y,
            };
            _hoverTooltip.UpdateHover(
                new(GenesisTextHoverTargetKind.ListCell, hit.Item, hit.SubItem),
                text,
                cursorScreen,
                anchorScreen,
                _layoutDpi);
            RequestMouseLeave(_listView);
        }

        internal void TrackDetailsPaneTooltip(uint message, nint lParam)
        {
            if (Volatile.Read(ref _detached) != 0 || _hoverTooltip is null)
            {
                return;
            }

            if (message == 0x02A3) // WM_MOUSELEAVE
            {
                _hoverTooltip.Hide();
                return;
            }

            var clientPoint = new Win32Point(
                (short)((long)lParam & 0xffff),
                (short)(((long)lParam >> 16) & 0xffff));
            var screenPoint = clientPoint;
            if (!ClientToScreen(_detailsPane, ref screenPoint))
            {
                _hoverTooltip.Hide();
                return;
            }

            RequestMouseLeave(_detailsPane);

            if (TryUpdateDetailsControlHover(_detailsTitle, GenesisTextHoverTargetKind.DetailsTitle, screenPoint) ||
                TryUpdateDetailsControlHover(_detailsDescription, GenesisTextHoverTargetKind.DetailsDescription, screenPoint))
            {
                return;
            }

            _hoverTooltip.Hide();
        }

        private bool TryUpdateDetailsControlHover(
            nint control,
            GenesisTextHoverTargetKind kind,
            Win32Point screenPoint)
        {
            if (control == 0 ||
                !IsWindowVisible(control) ||
                !GetWindowRect(control, out var screenRect) ||
                screenPoint.X < screenRect.Left ||
                screenPoint.X >= screenRect.Right ||
                screenPoint.Y < screenRect.Top ||
                screenPoint.Y >= screenRect.Bottom)
            {
                return false;
            }

            var text = ReadCardControlText(control);
            if (string.IsNullOrWhiteSpace(text) || !GetClientRect(control, out var client))
            {
                _hoverTooltip?.Hide();
                return true;
            }

            var availableWidth = client.Width;
            var availableHeight = client.Height;
            var isModernTitle = kind == GenesisTextHoverTargetKind.DetailsTitle &&
                                (UsesChannelCard || UsesRecordingPanel);

            bool truncated;
            if (isModernTitle)
            {
                var fontHandle = _cardTitleFont?.Handle ?? 0;
                var measuredWidth = MeasureSingleLineWidth(control, fontHandle, text);
                truncated = GenesisTextHoverTooltipPolicy.IsSingleLineTruncated(measuredWidth, availableWidth);
            }
            else
            {
                var fontHandle = (UsesChannelCard || UsesRecordingPanel) ? (_visualFont?.Handle ?? 0) : 0;
                var (measuredWidth, measuredHeight) = MeasureWrappedSize(control, fontHandle, text, availableWidth);
                truncated = GenesisTextHoverTooltipPolicy.IsWrappedTextTruncated(
                    measuredWidth,
                    measuredHeight,
                    availableWidth,
                    availableHeight);
            }

            if (!truncated)
            {
                _hoverTooltip?.Hide();
                return true;
            }

            _hoverTooltip?.UpdateHover(new(kind), text, screenPoint, screenRect, _layoutDpi);
            return true;
        }

        private void ReconcileDetailsHoverTooltip()
        {
            if (_hoverTooltip is null)
            {
                return;
            }

            _hoverTooltip.ReconcileDetailsText(
                GenesisTextHoverTargetKind.DetailsTitle,
                _detailsTitle != 0 && IsWindowVisible(_detailsTitle) ? ReadCardControlText(_detailsTitle) : null);
            _hoverTooltip.ReconcileDetailsText(
                GenesisTextHoverTargetKind.DetailsDescription,
                _detailsDescription != 0 && IsWindowVisible(_detailsDescription) ? ReadCardControlText(_detailsDescription) : null);
        }

        private static int MeasureSingleLineWidth(nint control, nint fontHandle, string text)
        {
            var dc = GetDC(control);
            if (dc == 0)
            {
                return 0;
            }

            try
            {
                using var inherited = GenesisWindowUiFont.SelectForDrawing(dc, control);
                var previous = fontHandle == 0 ? 0 : SelectObject(dc, fontHandle);
                try
                {
                    var rect = new Win32Rect();
                    _ = DrawTextW(
                        dc,
                        text,
                        -1,
                        ref rect,
                        DrawTextCalcRect | DrawTextSingleLine | DrawTextNoPrefix);
                    return rect.Width;
                }
                finally
                {
                    if (previous != 0)
                    {
                        _ = SelectObject(dc, previous);
                    }
                }
            }
            finally
            {
                _ = ReleaseDC(control, dc);
            }
        }

        private static (int Width, int Height) MeasureWrappedSize(
            nint control,
            nint fontHandle,
            string text,
            int availableWidth)
        {
            var dc = GetDC(control);
            if (dc == 0)
            {
                return (0, 0);
            }

            try
            {
                using var inherited = GenesisWindowUiFont.SelectForDrawing(dc, control);
                var previous = fontHandle == 0 ? 0 : SelectObject(dc, fontHandle);
                try
                {
                    var rect = new Win32Rect { Left = 0, Top = 0, Right = Math.Max(1, availableWidth), Bottom = 0 };
                    var height = DrawTextW(
                        dc,
                        text,
                        -1,
                        ref rect,
                        DrawTextCalcRect | DrawTextWordBreak | DrawTextNoPrefix);
                    return (rect.Width, Math.Max(height, rect.Height));
                }
                finally
                {
                    if (previous != 0)
                    {
                        _ = SelectObject(dc, previous);
                    }
                }
            }
            finally
            {
                _ = ReleaseDC(control, dc);
            }
        }
    }
}
