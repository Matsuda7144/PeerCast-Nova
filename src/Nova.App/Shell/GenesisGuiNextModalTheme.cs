using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

/// <summary>
/// モーダルダイアログ共通のテーマ対応描画ヘルパー（ライト／ダーク両テーマ対応）。
/// </summary>
internal static class GenesisGuiNextModalTheme
{
    internal const uint ComboBoxOwnerDrawStyle = 0x00200213u; // WS_VSCROLL | CBS_DROPDOWNLIST | CBS_OWNERDRAWFIXED | CBS_HASSTRINGS
    internal const uint OwnerDrawButtonStyle = 0x0000000Bu;   // BS_OWNERDRAW
    internal const uint DefaultDefIdMessage = 0x0400u;        // DM_GETDEFID

    internal static nint DefaultDefIdResult(int controlId) => (0x534B << 16) | (controlId & 0xFFFF); // DC_HASDEFID

    internal static void FillSolid(nint dc, Win32Rect rect, int color)
    {
        var brush = CreateSolidBrush((uint)color);
        if (brush == 0)
        {
            return;
        }

        try
        {
            _ = FillRect(dc, ref rect, brush);
        }
        finally
        {
            _ = DeleteObject(brush);
        }
    }

    internal static void ConfigureCheckBox(nint control)
    {
        if (control != 0)
        {
            _ = SetWindowTheme(control, " ", " ");
        }
    }

    internal static void ConfigureComboBox(nint combo, uint dpi)
    {
        if (combo == 0)
        {
            return;
        }

        _ = SetWindowTheme(combo, " ", " ");
        GenesisWin32ScrollBarTheme.ApplyComboBoxDropDownScrollBarTheme(combo);
        var selectionHeight = Math.Max(1, GenesisMainWindowLayout.Scale(GenesisGuiNextSettingsLayout.InputHeight - 6, dpi));
        var itemHeight = Math.Max(1, GenesisMainWindowLayout.Scale(26, dpi));
        _ = SendMessageW(combo, 0x0153, nuint.MaxValue, selectionHeight); // CB_SETITEMHEIGHT (selection field)
        _ = SendMessageW(combo, 0x0153, 0, itemHeight); // CB_SETITEMHEIGHT (dropdown items)
    }

    internal static void PaintEditFrames(nint parentWindow, nint dc, IEnumerable<nint> editControls, uint dpi)
    {
        var focus = GetFocus();
        var borderWidth = GenesisMainWindowLayout.Scale(1, dpi);
        foreach (var edit in editControls)
        {
            if (edit == 0 || !IsWindowVisible(edit) || !GetWindowRect(edit, out var rect))
            {
                continue;
            }

            var point = new Win32Point { X = rect.Left, Y = rect.Top };
            _ = ScreenToClient(parentWindow, ref point);
            var enabled = IsWindowEnabled(edit);
            var borderColor = !enabled
                ? GenesisGuiNextDesign.Separator
                : focus == edit
                    ? GenesisGuiNextDesign.Accent
                    : GenesisGuiNextDesign.Border;
            using var pen = new GenesisVisualPen(dc, borderWidth, borderColor);
            _ = GdiRectangle(
                dc,
                point.X - 1,
                point.Y - 1,
                point.X + (rect.Right - rect.Left) + 1,
                point.Y + (rect.Bottom - rect.Top) + 1);
        }
    }

    internal static void PaintComboBoxFrame(nint control, uint dpi)
    {
        if (control == 0 || !GetWindowRect(control, out var windowBounds))
        {
            return;
        }

        var dc = GetWindowDC(control);
        if (dc == 0)
        {
            return;
        }

        try
        {
            var bounds = new Win32Rect
            {
                Right = windowBounds.Right - windowBounds.Left,
                Bottom = windowBounds.Bottom - windowBounds.Top,
            };
            if (bounds.Right <= 0 || bounds.Bottom <= 0)
            {
                return;
            }

            var focus = GetFocus();
            var focused = focus == control || (focus != 0 && GetParent(focus) == control);
            var enabled = IsWindowEnabled(control);
            var borderColor = !enabled
                ? GenesisGuiNextDesign.Separator
                : focused
                    ? GenesisGuiNextDesign.Accent
                    : GenesisGuiNextDesign.Border;
            var edgeThickness = GenesisMainWindowLayout.Scale(3, dpi);
            var borderWidth = GenesisMainWindowLayout.Scale(1, dpi);
            FillSolid(dc, new Win32Rect { Left = 0, Top = 0, Right = bounds.Right, Bottom = edgeThickness }, GenesisGuiNextDesign.Input);
            FillSolid(dc, new Win32Rect { Left = 0, Top = Math.Max(0, bounds.Bottom - edgeThickness), Right = bounds.Right, Bottom = bounds.Bottom }, GenesisGuiNextDesign.Input);
            FillSolid(dc, new Win32Rect { Left = 0, Top = 0, Right = edgeThickness, Bottom = bounds.Bottom }, GenesisGuiNextDesign.Input);
            var arrow = new Win32Rect
            {
                Left = Math.Max(1, bounds.Right - GenesisMainWindowLayout.Scale(23, dpi)),
                Top = borderWidth,
                Right = Math.Max(1, bounds.Right - borderWidth),
                Bottom = Math.Max(1, bounds.Bottom - borderWidth),
            };
            FillSolid(dc, arrow, GenesisGuiNextDesign.Input);
            var x = (arrow.Left + arrow.Right) / 2;
            var y = (arrow.Top + arrow.Bottom) / 2;
            using (var arrowPen = new GenesisVisualPen(dc, borderWidth, enabled ? GenesisGuiNextDesign.SecondaryText : GenesisGuiNextDesign.DisabledText))
            {
                _ = MoveToEx(dc, x - GenesisMainWindowLayout.Scale(4, dpi), y - GenesisMainWindowLayout.Scale(2, dpi), 0);
                _ = LineTo(dc, x, y + GenesisMainWindowLayout.Scale(2, dpi));
                _ = LineTo(dc, x + GenesisMainWindowLayout.Scale(4, dpi), y - GenesisMainWindowLayout.Scale(2, dpi));
            }

            using var borderPen = new GenesisVisualPen(dc, borderWidth, borderColor);
            _ = GdiRectangle(dc, 0, 0, bounds.Right, bounds.Bottom);
        }
        finally
        {
            _ = ReleaseDC(control, dc);
        }
    }

    internal static void DrawComboBoxItem(Win32DrawItem draw, uint dpi)
    {
        var disabled = (draw.ItemState & 4) != 0; // ODS_DISABLED
        var selected = (draw.ItemState & 1) != 0 && !disabled; // ODS_SELECTED
        var focused = (draw.ItemState & 0x10) != 0 && !disabled; // ODS_FOCUS
        FillSolid(draw.DeviceContext, draw.ItemRectangle, selected ? GenesisGuiNextDesign.Selected : GenesisGuiNextDesign.Input);
        if (draw.ItemId == uint.MaxValue)
        {
            return;
        }

        var length = SendMessageW(draw.ControlWindow, 0x0149, draw.ItemId, 0).ToInt32(); // CB_GETLBTEXTLEN
        if (length is < 0 or > 4096)
        {
            return;
        }

        var text = new char[length + 1];
        _ = SendMessageW(draw.ControlWindow, 0x0148, draw.ItemId, text); // CB_GETLBTEXT
        var font = SendMessageW(draw.ControlWindow, 0x0031, 0, 0);
        var previousFont = font != 0 ? SelectObject(draw.DeviceContext, font) : 0;
        try
        {
            _ = SetBkMode(draw.DeviceContext, 1);
            _ = SetTextColor(draw.DeviceContext, disabled ? GenesisGuiNextDesign.DisabledText : GenesisGuiNextDesign.Text);
            var bounds = draw.ItemRectangle;
            bounds.Left += GenesisMainWindowLayout.Scale(6, dpi);
            bounds.Right -= GenesisMainWindowLayout.Scale(4, dpi);
            _ = DrawTextW(draw.DeviceContext, new string(text, 0, length), -1, ref bounds, 0x0020 | 0x0004 | 0x0800 | 0x8000);
            if (focused)
            {
                _ = DrawFocusRect(draw.DeviceContext, ref bounds);
            }
        }
        finally
        {
            if (previousFont != 0 && previousFont != -1)
            {
                _ = SelectObject(draw.DeviceContext, previousFont);
            }
        }
    }

    internal static void DrawOwnerDrawButton(
        Win32DrawItem draw,
        uint dpi,
        string text,
        bool primary,
        bool selected = false,
        bool hot = false)
    {
        var disabled = (draw.ItemState & 4) != 0; // ODS_DISABLED
        var pressed = (draw.ItemState & 1) != 0;  // ODS_SELECTED
        var focused = (draw.ItemState & 0x10) != 0; // ODS_FOCUS
        var colors = selected
            ? GenesisGuiNextDesign.RecordingButtonColors(true, disabled, hot, pressed, focused)
            : GenesisGuiNextDesign.TopButtonColors(primary, disabled, hot, pressed, focused);
        FillSolid(draw.DeviceContext, draw.ItemRectangle, colors.Background);
        using (var borderPen = new GenesisVisualPen(draw.DeviceContext, GenesisMainWindowLayout.Scale(1, dpi), colors.Border))
        {
            _ = GdiRectangle(
                draw.DeviceContext,
                draw.ItemRectangle.Left,
                draw.ItemRectangle.Top,
                draw.ItemRectangle.Right,
                draw.ItemRectangle.Bottom);
        }

        if (selected)
        {
            var underline = draw.ItemRectangle;
            underline.Top = Math.Max(underline.Top, underline.Bottom - GenesisMainWindowLayout.Scale(2, dpi));
            FillSolid(draw.DeviceContext, underline, GenesisGuiNextDesign.Accent);
        }

        var font = SendMessageW(draw.ControlWindow, 0x0031, 0, 0);
        var previousFont = font != 0 ? SelectObject(draw.DeviceContext, font) : 0;
        try
        {
            _ = SetBkMode(draw.DeviceContext, 1);
            _ = SetTextColor(draw.DeviceContext, colors.Text);
            var bounds = draw.ItemRectangle;
            var pad = GenesisMainWindowLayout.Scale(5, dpi);
            bounds.Left += pad;
            bounds.Right -= pad;
            _ = DrawTextW(draw.DeviceContext, text, -1, ref bounds, 0x0020 | 0x0004 | 0x0800 | 0x0001 | 0x8000);
            if (focused)
            {
                var focusPad = GenesisMainWindowLayout.Scale(3, dpi);
                bounds.Top += focusPad;
                bounds.Bottom -= focusPad;
                _ = DrawFocusRect(draw.DeviceContext, ref bounds);
            }
        }
        finally
        {
            if (previousFont != 0 && previousFont != -1)
            {
                _ = SelectObject(draw.DeviceContext, previousFont);
            }
        }
    }

    internal static string ReadControlText(nint control)
    {
        if (control == 0)
        {
            return string.Empty;
        }

        var length = GetWindowTextLengthW(control);
        if (length <= 0)
        {
            return string.Empty;
        }

        var buffer = new char[length + 1];
        var copied = GetWindowTextW(control, buffer, buffer.Length);
        return copied > 0 ? new string(buffer, 0, copied) : string.Empty;
    }
}
