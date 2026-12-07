using System.Collections.Concurrent;
using System.Runtime.InteropServices;

using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

internal enum GenesisTextHoverTargetKind
{
    None,
    ListCell,
    DetailsTitle,
    DetailsDescription,
}

internal readonly record struct GenesisTextHoverTargetKey(
    GenesisTextHoverTargetKind Kind,
    int Row = -1,
    int SubItem = -1)
{
    internal static GenesisTextHoverTargetKey None => new(GenesisTextHoverTargetKind.None);
}

internal enum GenesisTextHoverActionKind
{
    None,
    Schedule,
    Hide,
}

internal readonly record struct GenesisTextHoverTransition(
    GenesisTextHoverActionKind Kind,
    uint DelayMilliseconds = 0);

internal static class GenesisTextHoverTooltipPolicy
{
    internal const uint InitialDelayMilliseconds = 350;
    internal const uint QuickSwitchDelayMilliseconds = 80;
    internal const int DefaultMaxLogicalWidth = 480;
    internal const int DefaultMaxLogicalHeight = 320;
    internal const int DefaultLogicalPaddingX = 10;
    internal const int DefaultLogicalPaddingY = 7;
    internal const int DefaultLogicalCursorOffsetY = 20;
    internal const int DefaultLogicalGapAboveCursor = 8;

    internal static bool IsChannelListHoverColumn(
        IReadOnlyList<GenesisNativeListColumnPresentation>? columns,
        int subItem) =>
        GenesisGuiNextRecordingListPresentation.UsesChannelColumns(columns) &&
        subItem is (int)GenesisChannelColumn.ChannelName or (int)GenesisChannelColumn.Details;

    internal static bool IsSingleLineTruncated(
        int measuredWidth,
        int availableWidth,
        bool clippedAtStart = false) =>
        availableWidth <= 0 || clippedAtStart || measuredWidth > availableWidth;

    internal static bool IsWrappedTextTruncated(
        int measuredWidth,
        int measuredHeight,
        int availableWidth,
        int availableHeight) =>
        availableWidth <= 0 ||
        availableHeight <= 0 ||
        measuredWidth > availableWidth ||
        measuredHeight > availableHeight;

    internal static uint ResolveHoverDelayMilliseconds(bool isCurrentlyVisible) =>
        isCurrentlyVisible ? QuickSwitchDelayMilliseconds : InitialDelayMilliseconds;

    internal static Win32Rect CalculatePlacement(
        int cursorX,
        int cursorY,
        int contentWidth,
        int contentHeight,
        int paddingX,
        int paddingY,
        int offsetY,
        int gapAbove,
        int maxWidth,
        int maxHeight,
        Win32Rect workArea)
    {
        var workWidth = Math.Max(1, workArea.Width);
        var workHeight = Math.Max(1, workArea.Height);
        var effectiveMaxWidth = Math.Clamp(maxWidth, 1, workWidth);
        var effectiveMaxHeight = Math.Clamp(maxHeight, 1, workHeight);

        var boxWidth = Math.Clamp(Math.Max(1, contentWidth) + Math.Max(0, paddingX) * 2, 1, effectiveMaxWidth);
        var boxHeight = Math.Clamp(Math.Max(1, contentHeight) + Math.Max(0, paddingY) * 2, 1, effectiveMaxHeight);

        var minLeft = workArea.Left;
        var maxLeft = Math.Max(workArea.Left, workArea.Right - boxWidth);
        var left = Math.Clamp(cursorX, minLeft, maxLeft);

        var belowTop = cursorY + Math.Max(0, offsetY);
        int top;
        if (belowTop + boxHeight <= workArea.Bottom)
        {
            top = belowTop;
        }
        else
        {
            var aboveTop = cursorY - Math.Max(0, gapAbove) - boxHeight;
            var minTop = workArea.Top;
            var maxTop = Math.Max(workArea.Top, workArea.Bottom - boxHeight);
            top = aboveTop >= workArea.Top
                ? aboveTop
                : Math.Clamp(aboveTop, minTop, maxTop);
        }

        return new Win32Rect
        {
            Left = left,
            Top = top,
            Right = left + boxWidth,
            Bottom = top + boxHeight,
        };
    }
}

internal sealed class GenesisTextHoverStateMachine
{
    private GenesisTextHoverTargetKey _currentKey = GenesisTextHoverTargetKey.None;
    private string _currentText = string.Empty;
    private bool _isVisible;

    private GenesisTextHoverTargetKey _pendingKey = GenesisTextHoverTargetKey.None;
    private string _pendingText = string.Empty;
    private int _pendingCursorX;
    private int _pendingCursorY;
    private bool _hasPending;

    internal GenesisTextHoverTargetKey CurrentKey => _currentKey;
    internal GenesisTextHoverTargetKey ActiveKey => _hasPending ? _pendingKey : _currentKey;
    internal string CurrentText => _currentText;
    internal bool IsVisible => _isVisible;
    internal bool HasPending => _hasPending;

    internal GenesisTextHoverTransition UpdateHover(
        GenesisTextHoverTargetKey key,
        string? text,
        int cursorX,
        int cursorY)
    {
        if (key.Kind == GenesisTextHoverTargetKind.None || string.IsNullOrWhiteSpace(text))
        {
            return Clear()
                ? new(GenesisTextHoverActionKind.Hide)
                : new(GenesisTextHoverActionKind.None);
        }

        if (_isVisible && _currentKey == key && string.Equals(_currentText, text, StringComparison.Ordinal))
        {
            _hasPending = false;
            _pendingKey = GenesisTextHoverTargetKey.None;
            _pendingText = string.Empty;
            return new(GenesisTextHoverActionKind.None);
        }

        if (_hasPending && _pendingKey == key && string.Equals(_pendingText, text, StringComparison.Ordinal))
        {
            _pendingCursorX = cursorX;
            _pendingCursorY = cursorY;
            return new(GenesisTextHoverActionKind.None);
        }

        _pendingKey = key;
        _pendingText = text;
        _pendingCursorX = cursorX;
        _pendingCursorY = cursorY;
        _hasPending = true;
        return new(
            GenesisTextHoverActionKind.Schedule,
            GenesisTextHoverTooltipPolicy.ResolveHoverDelayMilliseconds(_isVisible));
    }

    internal bool TryConsumePending(
        out GenesisTextHoverTargetKey key,
        out string text,
        out int cursorX,
        out int cursorY)
    {
        if (!_hasPending)
        {
            key = GenesisTextHoverTargetKey.None;
            text = string.Empty;
            cursorX = 0;
            cursorY = 0;
            return false;
        }

        key = _pendingKey;
        text = _pendingText;
        cursorX = _pendingCursorX;
        cursorY = _pendingCursorY;

        _hasPending = false;
        _pendingKey = GenesisTextHoverTargetKey.None;
        _pendingText = string.Empty;

        _currentKey = key;
        _currentText = text;
        _isVisible = true;
        return true;
    }

    internal bool MatchesTargetAndText(GenesisTextHoverTargetKey key, string? text)
    {
        if (key.Kind == GenesisTextHoverTargetKind.None || text is null)
        {
            return false;
        }

        return (_isVisible && _currentKey == key && string.Equals(_currentText, text, StringComparison.Ordinal)) ||
               (_hasPending && _pendingKey == key && string.Equals(_pendingText, text, StringComparison.Ordinal));
    }

    internal bool Clear()
    {
        var hadState = _isVisible || _hasPending || _currentKey.Kind != GenesisTextHoverTargetKind.None;
        _currentKey = GenesisTextHoverTargetKey.None;
        _currentText = string.Empty;
        _isVisible = false;
        _hasPending = false;
        _pendingKey = GenesisTextHoverTargetKey.None;
        _pendingText = string.Empty;
        _pendingCursorX = 0;
        _pendingCursorY = 0;
        return hadState;
    }
}

internal sealed class GenesisTextHoverTooltip
{
    private const uint ClassStyleDropShadow = 0x00020000;
    private const uint WindowStylePopup = 0x80000000;
    private const uint WindowExStyleTopmost = 0x00000008;
    private const uint WindowExStyleTransparent = 0x00000020;
    private const uint WindowExStyleToolWindow = 0x00000080;
    private const uint WindowExStyleNoActivate = 0x08000000;
    private const uint WindowMessageDestroy = 0x0002;
    private const uint WindowMessageMove = 0x0003;
    private const uint WindowMessageSize = 0x0005;
    private const uint WindowMessageActivate = 0x0006;
    private const uint WindowMessageEraseBackground = 0x0014;
    private const uint WindowMessageActivateApp = 0x001C;
    private const uint WindowMessageMouseActivate = 0x0021;
    private const uint WindowMessageNcHitTest = 0x0084;
    private const uint WindowMessageTimer = 0x0113;
    private const uint WindowMessageEnterMenuLoop = 0x0211;
    private const uint WindowMessageEnterSizeMove = 0x0231;
    private const uint DrawTextCalcRect = 0x0400;
    private const uint DrawTextWordBreak = 0x0010;
    private const uint DrawTextEditControl = 0x2000;
    private const uint DrawTextEndEllipsis = 0x8000;
    private const uint DrawTextFlags = DrawTextWordBreak | DrawTextEditControl | GenesisGuiNextAppShellBridge.DrawTextNoPrefix | DrawTextEndEllipsis;
    private const nuint HoverTimerId = 1;
    private const nuint WatchdogTimerId = 2;
    private const uint WatchdogIntervalMilliseconds = 250;
    private const nuint TooltipOwnerSubclassId = 0x4E545450;
    private const uint MonitorDefaultToNearest = 2;
    private const uint GetAncestorRoot = 2;
    private const int DwmWindowCornerPreferenceAttribute = 33;
    private const int DwmRoundSmallPreference = 3;

    private static readonly ConcurrentDictionary<nint, GenesisTextHoverTooltip> TooltipsByWindow = new();
    private static readonly ConcurrentDictionary<nint, GenesisTextHoverTooltip> TooltipsByOwner = new();
    private static readonly Win32WindowProcedure TooltipProcedureDelegate = ProcessTooltipMessage;
    private static readonly Win32SubclassProcedure OwnerSubclassDelegate = ProcessOwnerMessage;

    private readonly nint _owner;
    private readonly bool _isModern;
    private readonly Func<nint> _getFontHandle;
    private readonly string _className;
    private readonly nint _instance;
    private readonly GenesisTextHoverStateMachine _state = new();
    private nint _window;
    private Win32Rect _anchorScreenRect;
    private uint _currentDpi = 96;
    private string _displayedText = string.Empty;
    private bool _ownerSubclassed;
    private int _disposed;

    internal GenesisTextHoverTooltip(nint owner, bool isModern, Func<nint> getFontHandle)
    {
        ArgumentNullException.ThrowIfNull(getFontHandle);
        _owner = owner;
        _isModern = isModern;
        _getFontHandle = getFontHandle;
        _instance = GetModuleHandleW(null);
        _className = $"PeerCastNovaHoverTooltip-{Guid.NewGuid():N}";
    }

    internal void UpdateHover(
        GenesisTextHoverTargetKey key,
        string? text,
        Win32Point screenCursor,
        Win32Rect anchorScreenRect,
        uint dpi)
    {
        if (Volatile.Read(ref _disposed) != 0 || _owner == 0 || !IsWindow(_owner))
        {
            return;
        }

        _currentDpi = dpi == 0 ? 96u : dpi;
        var transition = _state.UpdateHover(key, text, screenCursor.X, screenCursor.Y);
        if (transition.Kind == GenesisTextHoverActionKind.Hide)
        {
            HideWindowAndTimers();
            return;
        }

        _anchorScreenRect = anchorScreenRect;
        if (transition.Kind == GenesisTextHoverActionKind.Schedule && EnsureWindowCreated())
        {
            _ = SetTimer(_window, HoverTimerId, transition.DelayMilliseconds, 0);
        }
    }

    internal void ReconcileListData(
        IReadOnlyList<GenesisNativeListColumnPresentation>? columns,
        IReadOnlyList<string[]> values)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var key = _state.ActiveKey;
        if (key.Kind != GenesisTextHoverTargetKind.ListCell)
        {
            return;
        }

        if (!GenesisTextHoverTooltipPolicy.IsChannelListHoverColumn(columns, key.SubItem) ||
            key.Row < 0 ||
            key.Row >= values.Count)
        {
            Hide();
            return;
        }

        var rowValues = values[key.Row];
        if (key.SubItem < 0 || key.SubItem >= rowValues.Length ||
            !_state.MatchesTargetAndText(key, rowValues[key.SubItem]))
        {
            Hide();
        }
    }

    internal void ReconcileDetailsText(GenesisTextHoverTargetKind kind, string? text)
    {
        if (Volatile.Read(ref _disposed) != 0 ||
            kind is not (GenesisTextHoverTargetKind.DetailsTitle or GenesisTextHoverTargetKind.DetailsDescription))
        {
            return;
        }

        var activeKey = _state.ActiveKey;
        if (activeKey.Kind != kind)
        {
            return;
        }

        if (!_state.MatchesTargetAndText(activeKey, text))
        {
            Hide();
        }
    }

    internal void Hide()
    {
        if (_state.Clear())
        {
            HideWindowAndTimers();
        }
    }

    internal void Close()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _ = _state.Clear();
        _displayedText = string.Empty;
        if (_ownerSubclassed && _owner != 0 && IsWindow(_owner))
        {
            _ = RemoveWindowSubclass(_owner, OwnerSubclassDelegate, TooltipOwnerSubclassId);
        }

        _ownerSubclassed = false;
        _ = TooltipsByOwner.TryRemove(_owner, out _);

        if (_window != 0)
        {
            _ = TooltipsByWindow.TryRemove(_window, out _);
            if (IsWindow(_window))
            {
                _ = KillTimer(_window, HoverTimerId);
                _ = KillTimer(_window, WatchdogTimerId);
                _ = DestroyWindow(_window);
            }

            _window = 0;
        }

        if (_instance != 0)
        {
            _ = UnregisterClassW(_className, _instance);
        }
    }

    private bool EnsureWindowCreated()
    {
        if (_window != 0 && IsWindow(_window))
        {
            return true;
        }

        if (_instance == 0 || _owner == 0 || !IsWindow(_owner))
        {
            return false;
        }

        var windowClass = new Win32WindowClassEx
        {
            Size = (uint)Marshal.SizeOf<Win32WindowClassEx>(),
            Style = ClassStyleDropShadow,
            WindowProcedure = Marshal.GetFunctionPointerForDelegate(TooltipProcedureDelegate),
            Instance = _instance,
            ClassName = _className,
        };
        if (RegisterClassExW(ref windowClass) == 0)
        {
            return false;
        }

        var window = CreateWindowExW(
            WindowExStyleTopmost | WindowExStyleTransparent | WindowExStyleToolWindow | WindowExStyleNoActivate,
            _className,
            string.Empty,
            WindowStylePopup,
            0,
            0,
            1,
            1,
            _owner,
            0,
            _instance,
            0);
        if (window == 0)
        {
            _ = UnregisterClassW(_className, _instance);
            return false;
        }

        _window = window;
        TooltipsByWindow[window] = this;
        ApplyWindowCornerPreference(window);

        if (!_ownerSubclassed)
        {
            TooltipsByOwner[_owner] = this;
            _ownerSubclassed = SetWindowSubclass(_owner, OwnerSubclassDelegate, TooltipOwnerSubclassId, 0);
            if (!_ownerSubclassed)
            {
                _ = TooltipsByOwner.TryRemove(_owner, out _);
            }
        }

        return true;
    }

    private static void ApplyWindowCornerPreference(nint window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            return;
        }

        try
        {
            var preference = DwmRoundSmallPreference;
            _ = DwmSetWindowAttribute(window, DwmWindowCornerPreferenceAttribute, ref preference, sizeof(int));
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }
    }

    private void HideWindowAndTimers()
    {
        _displayedText = string.Empty;
        if (_window != 0 && IsWindow(_window))
        {
            _ = KillTimer(_window, HoverTimerId);
            _ = KillTimer(_window, WatchdogTimerId);
            _ = ShowWindow(_window, GenesisGuiNextAppShellBridge.ShowWindowHide);
        }
    }

    private void OnTimer(nuint timerId)
    {
        if (Volatile.Read(ref _disposed) != 0 || _window == 0 || !IsWindow(_window))
        {
            return;
        }

        if (timerId == HoverTimerId)
        {
            _ = KillTimer(_window, HoverTimerId);
            if (!_state.TryConsumePending(out _, out var text, out var cursorX, out var cursorY))
            {
                return;
            }

            if (!IsHoverStillValid())
            {
                Hide();
                return;
            }

            ShowTooltipAt(text, cursorX, cursorY);
            _ = SetTimer(_window, WatchdogTimerId, WatchdogIntervalMilliseconds, 0);
            return;
        }

        if (timerId == WatchdogTimerId && !IsHoverStillValid())
        {
            Hide();
        }
    }

    private bool IsHoverStillValid()
    {
        if (_owner == 0 || !IsWindow(_owner) || !IsWindowVisible(_owner))
        {
            return false;
        }

        var root = GetAncestor(_owner, GetAncestorRoot);
        if (root == 0)
        {
            root = _owner;
        }

        if (GetForegroundWindow() != root)
        {
            return false;
        }

        if (!GetCursorPos(out var cursor))
        {
            return false;
        }

        return cursor.X >= _anchorScreenRect.Left &&
               cursor.X < _anchorScreenRect.Right &&
               cursor.Y >= _anchorScreenRect.Top &&
               cursor.Y < _anchorScreenRect.Bottom;
    }

    private void ShowTooltipAt(string text, int cursorX, int cursorY)
    {
        if (_window == 0 || !IsWindow(_window))
        {
            return;
        }

        var workArea = ResolveMonitorWorkArea(cursorX, cursorY);
        var paddingX = Scale(GenesisTextHoverTooltipPolicy.DefaultLogicalPaddingX);
        var paddingY = Scale(GenesisTextHoverTooltipPolicy.DefaultLogicalPaddingY);
        var maxWidth = Math.Min(
            Scale(GenesisTextHoverTooltipPolicy.DefaultMaxLogicalWidth),
            Math.Max(1, workArea.Width * 4 / 5));
        var maxHeight = Math.Min(
            Scale(GenesisTextHoverTooltipPolicy.DefaultMaxLogicalHeight),
            Math.Max(1, workArea.Height * 3 / 5));

        var maxTextWidth = Math.Max(1, maxWidth - paddingX * 2);
        var maxTextHeight = Math.Max(1, maxHeight - paddingY * 2);
        var (measuredWidth, measuredHeight) = MeasureTooltipText(text, maxTextWidth);
        var contentWidth = Math.Clamp(measuredWidth, 1, maxTextWidth);
        var contentHeight = Math.Clamp(measuredHeight, 1, maxTextHeight);

        var bounds = GenesisTextHoverTooltipPolicy.CalculatePlacement(
            cursorX,
            cursorY,
            contentWidth,
            contentHeight,
            paddingX,
            paddingY,
            Scale(GenesisTextHoverTooltipPolicy.DefaultLogicalCursorOffsetY),
            Scale(GenesisTextHoverTooltipPolicy.DefaultLogicalGapAboveCursor),
            maxWidth,
            maxHeight,
            workArea);

        _displayedText = text;
        _ = SetWindowPos(
            _window,
            -1,
            bounds.Left,
            bounds.Top,
            bounds.Width,
            bounds.Height,
            0x0010 | 0x0040);
        _ = InvalidateRect(_window, 0, false);
        _ = UpdateWindow(_window);
    }

    private (int Width, int Height) MeasureTooltipText(string text, int maxTextWidth)
    {
        var dc = GetDC(_window);
        if (dc == 0)
        {
            return (maxTextWidth, Scale(20));
        }

        try
        {
            var fontHandle = _getFontHandle();
            using var fallback = fontHandle == 0 ? GenesisWindowUiFont.SelectForDrawing(dc, _owner) : default;
            var previousFont = fontHandle == 0 ? 0 : SelectObject(dc, fontHandle);
            try
            {
                var rect = new Win32Rect { Left = 0, Top = 0, Right = maxTextWidth, Bottom = 0 };
                var height = DrawTextW(dc, text, -1, ref rect, DrawTextFlags | DrawTextCalcRect);
                return (Math.Max(1, rect.Width), Math.Max(1, Math.Max(height, rect.Height)));
            }
            finally
            {
                if (previousFont != 0)
                {
                    _ = SelectObject(dc, previousFont);
                }
            }
        }
        finally
        {
            _ = ReleaseDC(_window, dc);
        }
    }

    private static Win32Rect ResolveMonitorWorkArea(int x, int y)
    {
        var cursorRect = new Win32Rect { Left = x, Top = y, Right = x + 1, Bottom = y + 1 };
        var monitor = MonitorFromRect(ref cursorRect, MonitorDefaultToNearest);
        if (monitor != 0)
        {
            var info = new Win32MonitorInfo { Size = (uint)Marshal.SizeOf<Win32MonitorInfo>() };
            if (GetMonitorInfoW(monitor, ref info))
            {
                return info.Work;
            }
        }

        return new Win32Rect
        {
            Left = 0,
            Top = 0,
            Right = Math.Max(800, GetSystemMetrics(0)),
            Bottom = Math.Max(600, GetSystemMetrics(1)),
        };
    }

    private void Paint(nint window)
    {
        var dc = BeginPaint(window, out var paint);
        if (dc == 0)
        {
            return;
        }

        try
        {
            if (!GetClientRect(window, out var client))
            {
                return;
            }

            var bgColor = _isModern
                ? (uint)GenesisGuiNextDesign.Header
                : (uint)GenesisGuiNextAppShellBridge.BackgroundColor;
            var borderColor = _isModern
                ? GenesisGuiNextDesign.Border
                : GenesisGuiNextAppShellBridge.SelectedColor;
            var textColor = _isModern
                ? GenesisGuiNextDesign.Text
                : GenesisGuiNextAppShellBridge.TextColor;

            var bgBrush = CreateSolidBrush(bgColor);
            if (bgBrush != 0)
            {
                try
                {
                    _ = FillRect(dc, ref client, bgBrush);
                }
                finally
                {
                    _ = DeleteObject(bgBrush);
                }
            }

            using (var borderPen = new GenesisVisualPen(dc, 1, borderColor))
            {
                var hollowBrush = GetStockObject(5); // HOLLOW_BRUSH
                var prevBrush = hollowBrush == 0 ? 0 : SelectObject(dc, hollowBrush);
                try
                {
                    _ = GdiRectangle(dc, client.Left, client.Top, client.Right, client.Bottom);
                }
                finally
                {
                    if (prevBrush != 0)
                    {
                        _ = SelectObject(dc, prevBrush);
                    }
                }
            }

            if (string.IsNullOrEmpty(_displayedText))
            {
                return;
            }

            var paddingX = Scale(GenesisTextHoverTooltipPolicy.DefaultLogicalPaddingX);
            var paddingY = Scale(GenesisTextHoverTooltipPolicy.DefaultLogicalPaddingY);
            var textRect = new Win32Rect
            {
                Left = client.Left + paddingX,
                Top = client.Top + paddingY,
                Right = Math.Max(client.Left + paddingX + 1, client.Right - paddingX),
                Bottom = Math.Max(client.Top + paddingY + 1, client.Bottom - paddingY),
            };

            var fontHandle = _getFontHandle();
            using var fallback = fontHandle == 0 ? GenesisWindowUiFont.SelectForDrawing(dc, _owner) : default;
            var previousFont = fontHandle == 0 ? 0 : SelectObject(dc, fontHandle);
            try
            {
                _ = SetBkMode(dc, GenesisGuiNextAppShellBridge.TransparentBackgroundMode);
                _ = SetTextColor(dc, textColor);
                _ = DrawTextW(dc, _displayedText, -1, ref textRect, DrawTextFlags);
            }
            finally
            {
                if (previousFont != 0)
                {
                    _ = SelectObject(dc, previousFont);
                }
            }
        }
        finally
        {
            _ = EndPaint(window, ref paint);
        }
    }

    private int Scale(int logical) => GenesisMainWindowLayout.Scale(logical, _currentDpi);

    private static nint ProcessTooltipMessage(nint window, uint message, nuint wParam, nint lParam)
    {
        if (message == WindowMessageMouseActivate)
        {
            return 3; // MA_NOACTIVATE
        }

        if (message == WindowMessageNcHitTest)
        {
            return -1; // HTTRANSPARENT
        }

        if (message == WindowMessageEraseBackground)
        {
            return 1;
        }

        if (TooltipsByWindow.TryGetValue(window, out var tooltip))
        {
            switch (message)
            {
                case WindowMessageTimer:
                    tooltip.OnTimer(wParam);
                    return 0;
                case GenesisGuiNextAppShellBridge.WindowMessagePaint:
                    tooltip.Paint(window);
                    return 0;
                case WindowMessageDestroy:
                    _ = TooltipsByWindow.TryRemove(window, out _);
                    break;
            }
        }

        return DefWindowProcW(window, message, wParam, lParam);
    }

    private static nint ProcessOwnerMessage(
        nint window,
        uint message,
        nuint wParam,
        nint lParam,
        nuint id,
        nuint data)
    {
        _ = data;
        if (message == GenesisGuiNextAppShellBridge.WindowMessageNcDestroy)
        {
            _ = RemoveWindowSubclass(window, OwnerSubclassDelegate, id);
            _ = TooltipsByOwner.TryRemove(window, out _);
            return DefSubclassProc(window, message, wParam, lParam);
        }

        if (TooltipsByOwner.TryGetValue(window, out var tooltip))
        {
            var shouldHide = message switch
            {
                WindowMessageActivate => (wParam & 0xffff) == 0,
                WindowMessageActivateApp => wParam == 0,
                WindowMessageMove or WindowMessageSize or WindowMessageEnterMenuLoop or WindowMessageEnterSizeMove => true,
                _ => false,
            };
            if (shouldHide)
            {
                tooltip.Hide();
            }
        }

        return DefSubclassProc(window, message, wParam, lParam);
    }
}
