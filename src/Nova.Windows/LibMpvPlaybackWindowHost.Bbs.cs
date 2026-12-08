using System.Diagnostics;
using System.Runtime.InteropServices;
using PeerCast.Nova.Foundation.Logging;
using PeerCast.Nova.Foundation.Threading;
using PeerCast.Nova.Playback.Bbs;
using static PeerCast.Nova.Windows.Win32WindowNativeMethods;

namespace PeerCast.Nova.Windows;

internal sealed partial class LibMpvPlaybackWindowHost
{
    private void OnBbsStateChanged(BbsSessionSnapshot snapshot)
    {
        nint window;
        lock (_sync)
        {
            window = _window;
        }

        if (window != 0 && IsWindow(window))
        {
            _ = PostMessageW(window, WindowMessageBbsStateChanged, 0, 0);
        }
    }

    private void SyncBbsControls()
    {
        if (!HasBbs)
        {
            return;
        }

        var snapshot = _options.BbsSession!.Snapshot;
        _bbsPopup?.UpdatePosts(snapshot.Posts, snapshot.StatusMessage);
        _bbsSidePanel?.UpdatePosts(snapshot.Posts, snapshot.StatusMessage);
        if (_bbsThreadBar != 0)
        {
            var displayText = FormatThreadBarDisplayText(snapshot);
            if (!string.Equals(_lastBbsThreadBarText, displayText, StringComparison.Ordinal))
            {
                _lastBbsThreadBarText = displayText;
                _ = SetWindowTextW(_bbsThreadBar, displayText);
                _ = InvalidateRect(_bbsThreadBar, 0, false);
            }
        }
    }

    private string FormatThreadBarDisplayText(BbsSessionSnapshot snapshot)
    {
        var postError = Volatile.Read(ref _bbsPostError);
        return !string.IsNullOrWhiteSpace(postError)
            ? $"[ {postError} ]  {snapshot.FormatThreadBarText()}"
            : snapshot.FormatThreadBarText();
    }

    private void DrawBbsThreadBar(nint drawItemPointer)
    {
        var item = Marshal.PtrToStructure<DrawItemStruct>(drawItemPointer);
        var pressed = (item.ItemState & OdsSelected) != 0;
        var hovered = _bbsPopup is { IsVisible: true };
        var fillBrush = pressed || hovered ? _hoverBrush : _panelBrush;
        var rect = item.ItemRect;
        if (fillBrush != 0)
        {
            _ = FillRect(item.DeviceContext, ref rect, fillBrush);
        }

        if (_separatorBrush != 0 && rect.Bottom > rect.Top)
        {
            var topLine = new WindowRectangle { Left = rect.Left, Top = rect.Top, Right = rect.Right, Bottom = rect.Top + 1 };
            var bottomLine = new WindowRectangle { Left = rect.Left, Top = rect.Bottom - 1, Right = rect.Right, Bottom = rect.Bottom };
            _ = FillRect(item.DeviceContext, ref topLine, _separatorBrush);
            _ = FillRect(item.DeviceContext, ref bottomLine, _separatorBrush);
        }

        var font = GetStockObject(StockDefaultGuiFont);
        var previousFont = font != 0 ? SelectObject(item.DeviceContext, font) : 0;
        try
        {
            _ = SetBkMode(item.DeviceContext, BkModeTransparent);
            _ = SetTextColor(item.DeviceContext, hovered ? ColorAccent : ColorText);
            var text = HasBbs ? FormatThreadBarDisplayText(_options.BbsSession!.Snapshot) : string.Empty;
            var textRect = new WindowRectangle
            {
                Left = rect.Left + 8,
                Top = rect.Top,
                Right = rect.Right - 8,
                Bottom = rect.Bottom,
            };
            _ = DrawTextW(item.DeviceContext, text, text.Length, ref textRect, DrawTextSingleLineCenterEllipsis);
        }
        finally
        {
            if (previousFont != 0)
            {
                _ = SelectObject(item.DeviceContext, previousFont);
            }
        }
    }

    private void DrawBbsSendButton(nint drawItemPointer)
    {
        var item = Marshal.PtrToStructure<DrawItemStruct>(drawItemPointer);
        var pressed = (item.ItemState & OdsSelected) != 0;
        var focused = (item.ItemState & OdsFocus) != 0;
        var fillBrush = pressed ? _hoverBrush : _bbsPosting ? _selectedBrush : _inputBrush;
        var borderBrush = pressed || focused || _bbsPosting ? _accentBrush : _borderBrush;

        var rect = item.ItemRect;
        if (fillBrush != 0)
        {
            _ = FillRect(item.DeviceContext, ref rect, fillBrush);
        }

        if (borderBrush != 0)
        {
            _ = FrameRect(item.DeviceContext, ref rect, borderBrush);
        }

        var font = GetStockObject(StockDefaultGuiFont);
        var previousFont = font != 0 ? SelectObject(item.DeviceContext, font) : 0;
        try
        {
            _ = SetBkMode(item.DeviceContext, BkModeTransparent);
            _ = SetTextColor(item.DeviceContext, _bbsPosting ? ColorSecondaryText : ColorText);
            var text = _bbsPosting ? "…" : "▶";
            _ = DrawTextW(item.DeviceContext, text, text.Length, ref rect, DrawTextSingleLineCenter);
        }
        finally
        {
            if (previousFont != 0)
            {
                _ = SelectObject(item.DeviceContext, previousFont);
            }
        }
    }

    private void ShowBbsPopup()
    {
        if (!HasBbs || IsBbsSidePanelActive || _bbsPopup is null || _bbsThreadBar == 0 || _videoWindow == 0)
        {
            return;
        }

        if (!GetWindowRect(_bbsThreadBar, out var barRect) || !GetWindowRect(_videoWindow, out var videoRect))
        {
            return;
        }

        var wasVisible = _bbsPopup.IsVisible;
        var videoHeight = Math.Max(180, videoRect.Bottom - videoRect.Top);
        _bbsPopup.ShowAbove(barRect.Left, barRect.Top, Math.Max(320, barRect.Right - barRect.Left), videoHeight);
        if (!_bbsHoverTimerActive && _window != 0)
        {
            _ = SetTimer(_window, BbsHoverTimerId, 120, 0);
            _bbsHoverTimerActive = true;
        }

        if (!wasVisible)
        {
            _ = InvalidateRect(_bbsThreadBar, 0, false);
        }
    }

    private void HideBbsPopup()
    {
        if (_bbsHoverTimerActive && _window != 0 && IsWindow(_window))
        {
            _ = KillTimer(_window, BbsHoverTimerId);
            _bbsHoverTimerActive = false;
        }

        if (_bbsPopup is { IsVisible: true })
        {
            _bbsPopup.Hide();
            if (_bbsThreadBar != 0 && IsWindow(_bbsThreadBar))
            {
                _ = InvalidateRect(_bbsThreadBar, 0, false);
            }
        }
    }

    private void CheckBbsPopupHover()
    {
        if (!GetCursorPos(out var point))
        {
            HideBbsPopup();
            return;
        }

        var overThreadBar = _bbsThreadBar != 0 && IsScreenPointInWindow(_bbsThreadBar, point.X, point.Y);
        var overPopup = _bbsPopup is not null && _bbsPopup.ContainsScreenPoint(point.X, point.Y);
        if (!overThreadBar && !overPopup)
        {
            HideBbsPopup();
        }
    }

    private bool TryHandleBbsMouseWheel(short wheelDelta, out bool passToControl)
    {
        passToControl = false;
        if (!HasBbs || !GetCursorPos(out var point))
        {
            return false;
        }

        if (_bbsInputEdit != 0 && IsScreenPointInWindow(_bbsInputEdit, point.X, point.Y))
        {
            passToControl = true;
            return true;
        }

        if (IsBbsSidePanelActive && _bbsSidePanel is { IsVisible: true })
        {
            var overSidePanel = _bbsSidePanel.ContainsScreenPoint(point.X, point.Y);
            var overThreadBarInSide = _bbsThreadBar != 0 && IsScreenPointInWindow(_bbsThreadBar, point.X, point.Y);
            if (overSidePanel || overThreadBarInSide)
            {
                _bbsSidePanel.ScrollByWheelDelta(wheelDelta);
                return true;
            }

            return false;
        }

        var overPopup = _bbsPopup is { IsVisible: true } && _bbsPopup.ContainsScreenPoint(point.X, point.Y);
        var overThreadBar = _bbsThreadBar != 0 && IsScreenPointInWindow(_bbsThreadBar, point.X, point.Y);
        if (overPopup || overThreadBar)
        {
            if (_bbsPopup is not { IsVisible: true })
            {
                ShowBbsPopup();
            }

            _bbsPopup?.ScrollByWheelDelta(wheelDelta);
            return true;
        }

        return false;
    }

    private void HandleBbsActionButtonClick()
    {
        var text = ReadBbsInputText();
        if (!string.IsNullOrWhiteSpace(text))
        {
            SubmitBbsPost();
            return;
        }

        if (_options.BbsSession is { } bbs)
        {
            BackgroundTaskRunner.Run(() => bbs.RefreshAsync(), "LibMpvPlaybackWindowHost.RefreshBbs");
        }
    }

    private void SubmitBbsPost()
    {
        if (!HasBbs || _bbsPosting)
        {
            return;
        }

        var text = ReadBbsInputText();
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        _bbsPosting = true;
        Volatile.Write(ref _bbsPostError, null);
        _lastBbsThreadBarText = null;
        if (_bbsSendButton != 0)
        {
            _ = EnableWindow(_bbsSendButton, false);
            _ = InvalidateRect(_bbsSendButton, 0, true);
        }

        if (_bbsThreadBar != 0)
        {
            _ = InvalidateRect(_bbsThreadBar, 0, false);
        }

        var bbs = _options.BbsSession!;
        var mail = _bbsUseSage ? "sage" : string.Empty;
        BackgroundTaskRunner.Run(async () =>
        {
            var succeeded = false;
            try
            {
                var result = await bbs.PostAsync(string.Empty, mail, text).ConfigureAwait(false);
                succeeded = result.Succeeded;
                if (!succeeded)
                {
                    Volatile.Write(ref _bbsPostError, result.ErrorMessage ?? "書き込みに失敗しました");
                }
            }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "BBS post failed with an unexpected exception.", exception);
                Volatile.Write(ref _bbsPostError, "書き込みに失敗しました");
            }
            finally
            {
                nint window;
                lock (_sync)
                {
                    window = _window;
                }

                if (window != 0 && IsWindow(window))
                {
                    _ = PostMessageW(window, WindowMessageBbsPostCompleted, succeeded ? (nuint)1 : 0, 0);
                }
            }
        }, "LibMpvPlaybackWindowHost.SubmitBbsPost");
    }

    private void CompleteBbsPostOnUiThread(bool succeeded)
    {
        _bbsPosting = false;
        _lastBbsThreadBarText = null;
        if (succeeded)
        {
            Volatile.Write(ref _bbsPostError, null);
            if (_bbsInputEdit != 0)
            {
                _ = SetWindowTextW(_bbsInputEdit, string.Empty);
            }
        }

        if (_bbsSendButton != 0)
        {
            _ = EnableWindow(_bbsSendButton, true);
            _ = InvalidateRect(_bbsSendButton, 0, true);
        }

        if (_bbsThreadBar != 0)
        {
            _ = InvalidateRect(_bbsThreadBar, 0, false);
        }
    }

    private void ShowBbsThreadMenu(nint window)
    {
        if (!HasBbs || _bbsThreadBar == 0)
        {
            return;
        }

        var sidePanelActive = IsBbsSidePanelActive;
        var anchor = GetWindowRect(_bbsThreadBar, out var barRect)
            ? new WindowPoint { X = barRect.Left + 8, Y = sidePanelActive ? barRect.Bottom : barRect.Top }
            : new WindowPoint { X = 0, Y = 0 };
        ShowBbsThreadMenuAt(window, anchor, alignBottom: !sidePanelActive);
    }

    private void ShowBbsThreadMenuAtCursor(nint window)
    {
        if (!HasBbs || !GetCursorPos(out var cursor))
        {
            return;
        }

        ShowBbsThreadMenuAt(window, cursor, alignBottom: false);
    }

    private void ShowBbsThreadMenuAt(nint window, WindowPoint anchor, bool alignBottom)
    {
        if (!HasBbs)
        {
            return;
        }

        HideBbsPopup();
        var bbs = _options.BbsSession!;
        var snapshot = bbs.Snapshot;
        var menu = CreatePopupMenu();
        if (menu == 0)
        {
            return;
        }

        try
        {
            var threads = snapshot.Threads.Take(20).ToArray();
            for (var i = 0; i < threads.Length; i++)
            {
                var thread = threads[i];
                var flags = MenuFlagString;
                if (string.Equals(thread.Key, snapshot.ThreadKey, StringComparison.Ordinal))
                {
                    flags |= MenuFlagChecked;
                }

                var label = $"{thread.Title} ({thread.PostCount})".Replace("&", "&&", StringComparison.Ordinal);
                _ = AppendMenuW(menu, flags, MenuCmdThreadBase + (uint)i, label);
            }

            if (threads.Length > 0)
            {
                _ = AppendMenuW(menu, MenuFlagSeparator, 0, string.Empty);
            }

            _ = AppendMenuW(menu, MenuFlagString, MenuCmdRefresh, "掲示板を更新");
            _ = AppendMenuW(menu, MenuFlagString | (_bbsUseSage ? MenuFlagChecked : 0), MenuCmdToggleSage, "sage で書き込む");
            _ = AppendMenuW(menu, MenuFlagString | (BbsCommentOverlayEnabled ? MenuFlagChecked : 0), MenuCmdToggleBbsCommentOverlay, "新着コメントを映像上に表示");
            _ = AppendMenuW(menu, MenuFlagString | (BbsSidePanelEnabled ? MenuFlagChecked : 0), MenuCmdToggleBbsSidePanel, "掲示板を横に常に表示 (C)");
            _ = AppendMenuW(menu, MenuFlagString, MenuCmdOpenBrowser, "ブラウザで開く");

            var trackFlags = TrackPopupReturnCmd | (alignBottom ? TrackPopupBottomAlign : 0u);
            var selected = TrackPopupMenuEx(menu, trackFlags, anchor.X, anchor.Y, window, 0);
            if (selected == MenuCmdRefresh)
            {
                BackgroundTaskRunner.Run(() => bbs.RefreshAsync(), "LibMpvPlaybackWindowHost.RefreshBbsMenu");
            }
            else if (selected == MenuCmdToggleSage)
            {
                _bbsUseSage = !_bbsUseSage;
                UpdateSavedWindowState(s => s with { BbsUseSage = _bbsUseSage });
            }
            else if (selected == MenuCmdToggleBbsCommentOverlay)
            {
                ToggleBbsCommentOverlay();
            }
            else if (selected == MenuCmdToggleBbsSidePanel)
            {
                ToggleBbsSidePanel(window);
            }
            else if (selected == MenuCmdOpenBrowser)
            {
                var safeUrl = NormalizeExternalWebUrl(snapshot.Target.ThreadUrl ?? snapshot.Target.BoardUrl);
                if (safeUrl is not null)
                {
                    try
                    {
                        _ = Process.Start(new ProcessStartInfo(safeUrl) { UseShellExecute = true });
                    }
                    catch
                    {
                    }
                }
            }
            else if (selected >= MenuCmdThreadBase)
            {
                var threadIndex = (int)(selected - MenuCmdThreadBase);
                if (threadIndex >= 0 && threadIndex < threads.Length)
                {
                    var key = threads[threadIndex].Key;
                    BackgroundTaskRunner.Run(() => bbs.SelectThreadAsync(key), "LibMpvPlaybackWindowHost.SelectBbsThread");
                }
            }
        }
        finally
        {
            _ = DestroyMenu(menu);
        }
    }

    private string ReadBbsInputText()
    {
        if (_bbsInputEdit == 0)
        {
            return string.Empty;
        }

        var length = GetWindowTextLengthW(_bbsInputEdit);
        if (length <= 0)
        {
            return string.Empty;
        }

        var buffer = new char[length + 1];
        var copied = GetWindowTextW(_bbsInputEdit, buffer, buffer.Length);
        return copied > 0 ? new string(buffer, 0, copied) : string.Empty;
    }

    private static bool IsScreenPointInWindow(nint hwnd, int screenX, int screenY) =>
        GetWindowRect(hwnd, out var rect) &&
        screenX >= rect.Left && screenX <= rect.Right &&
        screenY >= rect.Top && screenY <= rect.Bottom;

    private bool IsCursorOnBbsSplitter(nint window)
    {
        if (!IsBbsSidePanelActive || _videoWindow == 0 || !GetCursorPos(out var point) ||
            !GetWindowRect(_videoWindow, out var videoRect) || !GetClientRect(window, out var client))
        {
            return false;
        }

        var layout = GetCurrentLayout(client.Right - client.Left, client.Bottom - client.Top);
        var splitterScreenLeft = videoRect.Right;
        var splitterScreenRight = splitterScreenLeft + BbsSidePanelSplitterWidth;
        var splitterScreenTop = videoRect.Top;
        var splitterScreenBottom = videoRect.Top + layout.StatusBarTop;

        return point.X >= splitterScreenLeft - 2 &&
               point.X <= splitterScreenRight + 2 &&
               point.Y >= splitterScreenTop &&
               point.Y < splitterScreenBottom;
    }

    private bool TryHandleBbsSplitterLeftButtonDown(nint window, nint lParam)
    {
        if (!IsBbsSidePanelActive || !GetClientRect(window, out var client))
        {
            return false;
        }

        var x = unchecked((short)(lParam.ToInt64() & 0xFFFF));
        var y = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
        var layout = GetCurrentLayout(client.Right - client.Left, client.Bottom - client.Top);
        if (layout.SplitterRect.Right <= layout.SplitterRect.Left)
        {
            return false;
        }

        if (x < layout.SplitterRect.Left - 2 ||
            x > layout.SplitterRect.Right + 2 ||
            y < layout.SplitterRect.Top ||
            y >= layout.SplitterRect.Bottom)
        {
            return false;
        }

        _bbsSplitterDragging = true;
        _ = SetCapture(window);
        _ = InvalidateRect(window, 0, false);
        return true;
    }

    private void ToggleBbsCommentOverlay()
    {
        var next = !Volatile.Read(ref _bbsCommentOverlayEnabled);
        Volatile.Write(ref _bbsCommentOverlayEnabled, next);
        UpdateSavedWindowState(s => s with { BbsCommentOverlayEnabled = next });
        OsdMessageRequested?.Invoke(next ? "コメント表示: ON" : "コメント表示: OFF", 1500);
    }

    private void ToggleBbsSidePanel(nint window)
    {
        if (!HasBbs)
        {
            return;
        }

        HideBbsPopup();

        var currentVideoWidth = WindowState.VideoWidth;
        var currentVideoHeight = WindowState.VideoHeight;
        var currentClientWidth = 0;
        var currentClientHeight = 0;
        if (window != 0 && IsWindow(window) && GetClientRect(window, out var currentClient))
        {
            currentClientWidth = currentClient.Right - currentClient.Left;
            currentClientHeight = currentClient.Bottom - currentClient.Top;
            var currentLayout = GetCurrentLayout(currentClientWidth, currentClientHeight);
            var layoutVideoW = currentLayout.VideoRect.Right - currentLayout.VideoRect.Left;
            var layoutVideoH = currentLayout.VideoRect.Bottom - currentLayout.VideoRect.Top;
            if (layoutVideoW >= LibMpvPlaybackWindowState.MinVideoWidth)
            {
                currentVideoWidth = layoutVideoW;
            }

            if (layoutVideoH >= LibMpvPlaybackWindowState.MinVideoHeight)
            {
                currentVideoHeight = layoutVideoH;
            }
        }

        var next = !Volatile.Read(ref _bbsSidePanelEnabled);
        Volatile.Write(ref _bbsSidePanelEnabled, next);
        UpdateSavedWindowState(s => s with { BbsSidePanelEnabled = next });

        if (window != 0 && IsWindow(window))
        {
            if (!_fullscreen && !_miniPlayer && !_borderlessMaximized && !IsZoomed(window) && GetWindowRect(window, out var currentOuter))
            {
                var targetClientWidth = Math.Max(LibMpvPlaybackWindowState.MinVideoWidth, currentVideoWidth) + EffectiveSidePanelTotalWidth;
                var targetClientHeight = Math.Max(LibMpvPlaybackWindowState.MinVideoHeight, currentVideoHeight) + BottomBarsHeight;
                var monitor = MonitorFromWindow(window, MonitorDefaultToNearest);
                var monitorInfo = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
                if (monitor != 0 && GetMonitorInfoW(monitor, ref monitorInfo))
                {
                    var nextOuter = ComputeToggledSidePanelOuterRect(
                        currentOuter,
                        currentClientWidth,
                        currentClientHeight,
                        targetClientWidth,
                        targetClientHeight,
                        monitorInfo.Work);
                    _ = SetWindowPos(
                        window,
                        0,
                        nextOuter.Left,
                        nextOuter.Top,
                        nextOuter.Right - nextOuter.Left,
                        nextOuter.Bottom - nextOuter.Top,
                        SwpNoZOrder | SwpNoActivate);
                }
            }

            if (GetClientRect(window, out var newClient))
            {
                LayoutControls(newClient.Right - newClient.Left, newClient.Bottom - newClient.Top);
            }

            _ = UpdateWindow(window);
        }

        OsdMessageRequested?.Invoke(next ? "掲示板を横に常に表示: ON" : "掲示板を横に常に表示: OFF", 1500);
    }
}
