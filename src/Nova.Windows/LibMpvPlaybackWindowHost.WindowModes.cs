using System.Runtime.InteropServices;
using static PeerCast.Nova.Windows.Win32WindowNativeMethods;

namespace PeerCast.Nova.Windows;

internal sealed partial class LibMpvPlaybackWindowHost
{
    private void TogglePause()
    {
        _paused = !_paused;
        PauseChanged?.Invoke(_paused);
    }

    private void ApplyPlaybackSpeed(double speed, bool forceNotify = false)
    {
        var clamped = LibMpvPlaybackClient.ClampSpeed(speed);
        if (!forceNotify && Math.Abs(_playbackSpeed - clamped) < 0.0001)
        {
            return;
        }

        _playbackSpeed = clamped;
        SpeedChanged?.Invoke(clamped);
    }

    private void RequestReload()
    {
        _paused = false;
        _playbackSpeed = 1.0;
        ReloadRequested?.Invoke();
    }

    private void ToggleAlwaysOnTop(nint window)
    {
        if (window == 0)
        {
            return;
        }

        _alwaysOnTop = !_alwaysOnTop;
        ApplyAlwaysOnTop(window, _alwaysOnTop);
        if (!_miniPlayer)
        {
            UpdateSavedWindowState(s => s with { AlwaysOnTop = _alwaysOnTop });
        }
    }

    private static void ApplyAlwaysOnTop(nint window, bool alwaysOnTop) =>
        _ = SetWindowPos(
            window,
            alwaysOnTop ? HwndTopMost : HwndNoTopMost,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoActivate);

    private void ToggleMiniPlayer(nint window)
    {
        if (window == 0)
        {
            return;
        }

        if (_fullscreen)
        {
            ToggleFullscreen(window);
        }

        HideBbsPopup();
        HideCaptionOverlay();

        if (!_miniPlayer)
        {
            var monitor = MonitorFromWindow(window, MonitorDefaultToNearest);
            var monitorInfo = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (monitor == 0 || !GetMonitorInfoW(monitor, ref monitorInfo))
            {
                return;
            }

            var wasMaximized = !_borderless && IsZoomed(window);
            if (wasMaximized)
            {
                // 最大化解除後の通常矩形を取得してからミニプレイヤーへ移行する。
                _ = ShowWindow(window, ShowWindowRestore);
            }

            CaptureNormalWindowBounds(window);
            if (GetWindowRect(window, out var currentRect))
            {
                _preMiniPlayerRect = currentRect;
            }

            _preMiniPlayerAlwaysOnTop = _alwaysOnTop;
            _preMiniPlayerBorderless = _borderless;
            _preMiniPlayerBorderlessMaximized = _borderlessMaximized;
            _preMiniPlayerMaximized = wasMaximized;

            var saved = WindowState;
            var savedVisibleOnAnyMonitor = false;
            if (saved.MiniPlayerLeft is { } savedLeft && saved.MiniPlayerTop is { } savedTop)
            {
                var probePoint = new WindowPoint { X = savedLeft + 40, Y = savedTop + 40 };
                savedVisibleOnAnyMonitor = MonitorFromPoint(probePoint, MonitorDefaultToNull) != 0;
            }

            var (left, top, width, height) = LibMpvPlaybackWindowState.ComputeMiniPlayerBounds(
                saved.MiniPlayerLeft,
                saved.MiniPlayerTop,
                saved.MiniPlayerWidth,
                saved.MiniPlayerHeight,
                monitorInfo.Work.Left,
                monitorInfo.Work.Top,
                monitorInfo.Work.Right,
                monitorInfo.Work.Bottom,
                savedVisibleOnAnyMonitor);

            _miniPlayer = true;
            _alwaysOnTop = true;
            _borderlessMaximized = false;
            SetBottomControlsVisible(visible: false);
            SetVisibleWindowStyle(window, WindowStyleBorderlessClipChildren);
            _ = SetWindowPos(
                window,
                HwndTopMost,
                left,
                top,
                width,
                height,
                SwpFrameChanged | SwpShowWindow);
            if (GetClientRect(window, out var miniClient))
            {
                LayoutControls(miniClient.Right - miniClient.Left, miniClient.Bottom - miniClient.Top);
            }

            _ = UpdateWindow(window);
            UpdateCaptionOverlayForCursor(window);
            OsdMessageRequested?.Invoke("ミニプレイヤー: ON (P で通常表示)", 1500);
        }
        else
        {
            CaptureMiniPlayerBounds(window);
            _miniPlayer = false;
            _alwaysOnTop = _preMiniPlayerAlwaysOnTop;
            _borderless = _preMiniPlayerBorderless;
            _borderlessMaximized = _preMiniPlayerBorderlessMaximized;
            var restoreMaximized = _preMiniPlayerMaximized && !_borderless;
            _preMiniPlayerMaximized = false;

            var style = _borderless ? WindowStyleBorderlessClipChildren : WindowStyleOverlappedClipChildren;
            SetVisibleWindowStyle(window, style);
            SetBottomControlsVisible(visible: true);

            var width = Math.Max(
                LibMpvPlaybackWindowState.MinVideoWidth + EffectiveSidePanelTotalWidth,
                _preMiniPlayerRect.Right - _preMiniPlayerRect.Left);
            var height = Math.Max(
                LibMpvPlaybackWindowState.MinVideoHeight + BottomBarsHeight,
                _preMiniPlayerRect.Bottom - _preMiniPlayerRect.Top);
            _ = SetWindowPos(
                window,
                _alwaysOnTop ? HwndTopMost : HwndNoTopMost,
                _preMiniPlayerRect.Left,
                _preMiniPlayerRect.Top,
                width,
                height,
                SwpFrameChanged | SwpShowWindow);
            if (!_borderless)
            {
                ApplyDarkTitleBar(window);
            }

            if (restoreMaximized)
            {
                _ = ShowWindow(window, ShowWindowMaximize);
            }

            if (GetClientRect(window, out var restoredClient))
            {
                LayoutControls(restoredClient.Right - restoredClient.Left, restoredClient.Bottom - restoredClient.Top);
            }

            _ = UpdateWindow(window);
            UpdateCaptionOverlayForCursor(window);
            OsdMessageRequested?.Invoke("ミニプレイヤー: OFF", 1200);
        }
    }

    internal enum BorderlessTransitionMode
    {
        ToBorderlessNormal = 0,
        ToBorderlessMaximized = 1,
        ToOverlappedNormal = 2,
        ToOverlappedMaximized = 3,
    }

    internal static BorderlessTransitionMode ResolveBorderlessTransition(
        bool currentlyBorderless,
        bool currentlyBorderlessMaximized,
        bool currentlyZoomed)
    {
        if (!currentlyBorderless)
        {
            return currentlyZoomed
                ? BorderlessTransitionMode.ToBorderlessMaximized
                : BorderlessTransitionMode.ToBorderlessNormal;
        }

        return currentlyBorderlessMaximized
            ? BorderlessTransitionMode.ToOverlappedMaximized
            : BorderlessTransitionMode.ToOverlappedNormal;
    }

    private void ToggleBorderless(nint window)
    {
        if (window == 0)
        {
            return;
        }

        if (_miniPlayer)
        {
            ToggleMiniPlayer(window);
            return;
        }

        if (_fullscreen)
        {
            ToggleFullscreen(window);
        }

        HideBbsPopup();
        HideCaptionOverlay();

        var transition = ResolveBorderlessTransition(
            _borderless,
            _borderlessMaximized,
            !_borderless && IsZoomed(window));

        if (transition == BorderlessTransitionMode.ToBorderlessMaximized)
        {
            // 最大化解除後の通常矩形を保存してからワークエリアいっぱいの枠なし最大化へ移行する。
            _ = ShowWindow(window, ShowWindowRestore);
            CaptureNormalWindowBounds(window);
            if (GetWindowRect(window, out var restoredRect))
            {
                _preMaximizeRect = restoredRect;
            }

            var monitor = MonitorFromWindow(window, MonitorDefaultToNearest);
            var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (monitor != 0 && GetMonitorInfoW(monitor, ref info))
            {
                _borderless = true;
                _borderlessMaximized = true;
                SetVisibleWindowStyle(window, WindowStyleBorderlessClipChildren);
                var work = info.Work;
                _ = SetWindowPos(
                    window,
                    _alwaysOnTop ? HwndTopMost : HwndNoTopMost,
                    work.Left,
                    work.Top,
                    work.Right - work.Left,
                    work.Bottom - work.Top,
                    SwpFrameChanged | SwpShowWindow);
                if (GetClientRect(window, out var maximizedClient))
                {
                    LayoutControls(maximizedClient.Right - maximizedClient.Left, maximizedClient.Bottom - maximizedClient.Top);
                }

                _ = UpdateWindow(window);
                UpdateCaptionOverlayForCursor(window);
                UpdateSavedWindowState(s => s with { Borderless = _borderless });
                return;
            }

            transition = BorderlessTransitionMode.ToBorderlessNormal;
        }

        if (!GetClientRect(window, out var client) || !GetWindowRect(window, out var outer))
        {
            return;
        }

        _borderless = transition is BorderlessTransitionMode.ToBorderlessNormal or BorderlessTransitionMode.ToBorderlessMaximized;
        _borderlessMaximized = false;
        var style = _borderless ? WindowStyleBorderlessClipChildren : WindowStyleOverlappedClipChildren;
        SetVisibleWindowStyle(window, style);

        if (transition == BorderlessTransitionMode.ToOverlappedMaximized)
        {
            if (_preMaximizeRect.Right > _preMaximizeRect.Left && _preMaximizeRect.Bottom > _preMaximizeRect.Top)
            {
                var restoreWidth = Math.Max(LibMpvPlaybackWindowState.MinVideoWidth + EffectiveSidePanelTotalWidth, _preMaximizeRect.Right - _preMaximizeRect.Left);
                var restoreHeight = Math.Max(LibMpvPlaybackWindowState.MinVideoHeight + BottomBarsHeight, _preMaximizeRect.Bottom - _preMaximizeRect.Top);
                _ = SetWindowPos(
                    window,
                    _alwaysOnTop ? HwndTopMost : HwndNoTopMost,
                    _preMaximizeRect.Left,
                    _preMaximizeRect.Top,
                    restoreWidth,
                    restoreHeight,
                    SwpFrameChanged | SwpShowWindow);
            }

            ApplyDarkTitleBar(window);
            _ = ShowWindow(window, ShowWindowMaximize);
        }
        else
        {
            var adjusted = new WindowRectangle
            {
                Left = 0,
                Top = 0,
                Right = Math.Max(LibMpvPlaybackWindowState.MinVideoWidth + EffectiveSidePanelTotalWidth, client.Right - client.Left),
                Bottom = Math.Max(LibMpvPlaybackWindowState.MinVideoHeight + BottomBarsHeight, client.Bottom - client.Top),
            };
            _ = AdjustWindowRectEx(ref adjusted, style, false, 0);
            _ = SetWindowPos(
                window,
                _alwaysOnTop ? HwndTopMost : HwndNoTopMost,
                outer.Left,
                outer.Top,
                adjusted.Right - adjusted.Left,
                adjusted.Bottom - adjusted.Top,
                SwpFrameChanged | SwpShowWindow);
            if (!_borderless)
            {
                ApplyDarkTitleBar(window);
            }
        }

        if (GetClientRect(window, out var newClient))
        {
            LayoutControls(newClient.Right - newClient.Left, newClient.Bottom - newClient.Top);
        }

        _ = UpdateWindow(window);
        UpdateCaptionOverlayForCursor(window);
        UpdateSavedWindowState(s => s with { Borderless = _borderless });
    }

    private void ToggleFullscreen(nint window)
    {
        if (window == 0)
        {
            return;
        }

        if (!_fullscreen && _miniPlayer)
        {
            ToggleMiniPlayer(window);
        }

        HideBbsPopup();
        HideCaptionOverlay();
        if (!_fullscreen)
        {
            if (GetWindowRect(window, out var currentRect))
            {
                _preFullscreenRect = currentRect;
            }

            var monitor = MonitorFromWindow(window, MonitorDefaultToNearest);
            var monitorInfo = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (monitor == 0 || !GetMonitorInfoW(monitor, ref monitorInfo))
            {
                return;
            }

            _fullscreen = true;
            SetBottomControlsVisible(visible: false);
            SetVisibleWindowStyle(window, WindowStyleBorderlessClipChildren);
            var bounds = monitorInfo.Monitor;
            _ = SetWindowPos(
                window,
                HwndTopMost,
                bounds.Left,
                bounds.Top,
                bounds.Right - bounds.Left,
                bounds.Bottom - bounds.Top,
                SwpFrameChanged | SwpShowWindow);
            LayoutControls(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
            _ = UpdateWindow(window);
        }
        else
        {
            _fullscreen = false;
            var style = _borderless ? WindowStyleBorderlessClipChildren : WindowStyleOverlappedClipChildren;
            SetVisibleWindowStyle(window, style);
            SetBottomControlsVisible(visible: true);
            _ = SetWindowPos(
                window,
                _alwaysOnTop ? HwndTopMost : HwndNoTopMost,
                _preFullscreenRect.Left,
                _preFullscreenRect.Top,
                Math.Max(LibMpvPlaybackWindowState.MinVideoWidth + EffectiveSidePanelTotalWidth, _preFullscreenRect.Right - _preFullscreenRect.Left),
                Math.Max(LibMpvPlaybackWindowState.MinVideoHeight + BottomBarsHeight, _preFullscreenRect.Bottom - _preFullscreenRect.Top),
                SwpFrameChanged | SwpShowWindow);
            if (!_borderless)
            {
                ApplyDarkTitleBar(window);
            }

            if (GetClientRect(window, out var client))
            {
                LayoutControls(client.Right - client.Left, client.Bottom - client.Top);
            }

            _ = UpdateWindow(window);
            UpdateCaptionOverlayForCursor(window);
        }
    }

    private void UpdateCaptionOverlayForCursor(nint window)
    {
        if ((!_borderless && !_miniPlayer) || _fullscreen || _captionOverlay is null ||
            window == 0 || IsIconic(window) ||
            !GetWindowRect(window, out var outer) || !GetCursorPos(out var point))
        {
            HideCaptionOverlay();
            return;
        }

        var inHotZone = LibMpvPlaybackCaptionOverlay.IsScreenPointInHotZone(outer, point.X, point.Y);
        var overOverlay = _captionOverlay.ContainsScreenPoint(point.X, point.Y);
        if (inHotZone || overOverlay)
        {
            ShowCaptionOverlay(window);
        }
        else
        {
            HideCaptionOverlay();
        }
    }

    private void ShowCaptionOverlay(nint window)
    {
        if ((!_borderless && !_miniPlayer) || _fullscreen || _captionOverlay is null || window == 0 || IsIconic(window))
        {
            return;
        }

        if (!GetWindowRect(window, out var outer))
        {
            return;
        }

        _captionOverlay.ShowAtTopRight(outer.Right, outer.Top, _borderlessMaximized || _miniPlayer);
        if (!_captionOverlayTimerActive)
        {
            _ = SetTimer(window, CaptionOverlayTimerId, 120, 0);
            _captionOverlayTimerActive = true;
        }
    }

    private void SyncCaptionOverlayPosition(nint window)
    {
        if (_captionOverlay is not { IsVisible: true } || window == 0)
        {
            return;
        }

        if ((!_borderless && !_miniPlayer) || _fullscreen || IsIconic(window) || !GetWindowRect(window, out var outer))
        {
            HideCaptionOverlay();
            return;
        }

        _captionOverlay.ShowAtTopRight(outer.Right, outer.Top, _borderlessMaximized || _miniPlayer);
    }

    private void HideCaptionOverlay()
    {
        if (_captionOverlayTimerActive && _window != 0 && IsWindow(_window))
        {
            _ = KillTimer(_window, CaptionOverlayTimerId);
            _captionOverlayTimerActive = false;
        }

        _captionOverlay?.Hide();
    }

    private void CheckCaptionOverlayHover(nint window)
    {
        if ((!_borderless && !_miniPlayer) || _fullscreen || window == 0 || IsIconic(window) ||
            !GetWindowRect(window, out var outer) || !GetCursorPos(out var point))
        {
            HideCaptionOverlay();
            return;
        }

        var inHotZone = LibMpvPlaybackCaptionOverlay.IsScreenPointInHotZone(outer, point.X, point.Y);
        var overOverlay = _captionOverlay is not null && _captionOverlay.ContainsScreenPoint(point.X, point.Y);
        if (!inHotZone && !overOverlay)
        {
            HideCaptionOverlay();
        }
    }

    private void HandleCaptionOverlayButton(nint window, LibMpvCaptionOverlayButton button)
    {
        if (window == 0 || !IsWindow(window))
        {
            return;
        }

        switch (button)
        {
            case LibMpvCaptionOverlayButton.Minimize:
                HideCaptionOverlay();
                HideBbsPopup();
                _ = ShowWindow(window, ShowWindowMinimize);
                break;

            case LibMpvCaptionOverlayButton.Maximize:
                if (_miniPlayer)
                {
                    ToggleMiniPlayer(window);
                }
                else
                {
                    ToggleBorderlessMaximize(window);
                }
                break;

            case LibMpvCaptionOverlayButton.Close:
                HideCaptionOverlay();
                _ = PostMessageW(window, WindowMessageClose, 0, 0);
                break;
        }
    }

    private void ToggleBorderlessMaximize(nint window)
    {
        if (!_borderless || _fullscreen || window == 0)
        {
            return;
        }

        HideBbsPopup();
        if (!_borderlessMaximized)
        {
            if (GetWindowRect(window, out var current))
            {
                _preMaximizeRect = current;
            }

            var monitor = MonitorFromWindow(window, MonitorDefaultToNearest);
            var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (monitor == 0 || !GetMonitorInfoW(monitor, ref info))
            {
                return;
            }

            _borderlessMaximized = true;
            var work = info.Work;
            _ = SetWindowPos(
                window,
                _alwaysOnTop ? HwndTopMost : HwndNoTopMost,
                work.Left,
                work.Top,
                work.Right - work.Left,
                work.Bottom - work.Top,
                SwpFrameChanged | SwpShowWindow);
            if (GetClientRect(window, out var client))
            {
                LayoutControls(client.Right - client.Left, client.Bottom - client.Top);
            }

            _ = UpdateWindow(window);
            UpdateCaptionOverlayForCursor(window);
        }
        else
        {
            _borderlessMaximized = false;
            var width = Math.Max(LibMpvPlaybackWindowState.MinVideoWidth + EffectiveSidePanelTotalWidth, _preMaximizeRect.Right - _preMaximizeRect.Left);
            var height = Math.Max(LibMpvPlaybackWindowState.MinVideoHeight + BottomBarsHeight, _preMaximizeRect.Bottom - _preMaximizeRect.Top);
            _ = SetWindowPos(
                window,
                _alwaysOnTop ? HwndTopMost : HwndNoTopMost,
                _preMaximizeRect.Left,
                _preMaximizeRect.Top,
                width,
                height,
                SwpFrameChanged | SwpShowWindow);
            if (GetClientRect(window, out var client))
            {
                LayoutControls(client.Right - client.Left, client.Bottom - client.Top);
            }

            _ = UpdateWindow(window);
            UpdateCaptionOverlayForCursor(window);
        }
    }

    private static void SetVisibleWindowStyle(nint window, uint style) =>
        _ = SetWindowLongPtrW(window, GwlStyle, unchecked((nint)(nuint)(style | WindowStyleVisible)));

    private void SetBottomControlsVisible(bool visible)
    {
        var cmd = visible ? ShowWindowNormal : ShowWindowHide;
        if (_volumeButton != 0)
        {
            _ = ShowWindow(_volumeButton, cmd);
        }

        if (_bbsThreadBar != 0)
        {
            _ = ShowWindow(_bbsThreadBar, cmd);
        }

        if (_bbsInputEdit != 0)
        {
            _ = ShowWindow(_bbsInputEdit, cmd);
        }

        if (_bbsSendButton != 0)
        {
            _ = ShowWindow(_bbsSendButton, cmd);
        }

        if (!visible)
        {
            _bbsSidePanel?.Hide();
        }
    }

    private void ResizeVideoArea(nint window, int videoWidth, int videoHeight)
    {
        if (window == 0)
        {
            return;
        }

        if (_fullscreen)
        {
            ToggleFullscreen(window);
        }

        _borderlessMaximized = false;
        var style = _borderless || _miniPlayer ? WindowStyleBorderlessClipChildren : WindowStyleOverlappedClipChildren;
        var rect = new WindowRectangle
        {
            Left = 0,
            Top = 0,
            Right = videoWidth + EffectiveSidePanelTotalWidth,
            Bottom = videoHeight + BottomBarsHeight,
        };
        _ = AdjustWindowRectEx(ref rect, style, false, 0);
        _ = SetWindowPos(
            window,
            0,
            0,
            0,
            rect.Right - rect.Left,
            rect.Bottom - rect.Top,
            SwpNoMove | SwpNoZOrder | SwpNoActivate);
        CaptureNormalWindowBounds(window);
    }

    private static nint HitTestBorderlessEdge(nint window, nint lParam)
    {
        if (!GetWindowRect(window, out var rect))
        {
            return 0;
        }

        var screenX = unchecked((short)(lParam.ToInt64() & 0xFFFF));
        var screenY = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
        var onLeft = screenX >= rect.Left && screenX < rect.Left + BorderlessResizeEdge;
        var onRight = screenX <= rect.Right && screenX > rect.Right - BorderlessResizeEdge;
        var onTop = screenY >= rect.Top && screenY < rect.Top + BorderlessResizeEdge;
        var onBottom = screenY <= rect.Bottom && screenY > rect.Bottom - BorderlessResizeEdge;

        if (onTop && onLeft) return HitTopLeft;
        if (onTop && onRight) return HitTopRight;
        if (onBottom && onLeft) return HitBottomLeft;
        if (onBottom && onRight) return HitBottomRight;
        if (onLeft) return HitLeft;
        if (onRight) return HitRight;
        if (onTop) return HitTop;
        if (onBottom) return HitBottom;
        return 0;
    }

    private static void SnapMovingRect(nint window, nint rectPtr)
    {
        var rect = Marshal.PtrToStructure<WindowRectangle>(rectPtr);
        var monitor = MonitorFromWindow(window, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfoW(monitor, ref info))
        {
            return;
        }

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        var (snappedLeft, snappedTop) = LibMpvPlaybackWindowState.SnapToWorkArea(
            rect.Left,
            rect.Top,
            width,
            height,
            info.Work.Left,
            info.Work.Top,
            info.Work.Right,
            info.Work.Bottom);
        rect.Left = snappedLeft;
        rect.Top = snappedTop;
        rect.Right = snappedLeft + width;
        rect.Bottom = snappedTop + height;
        Marshal.StructureToPtr(rect, rectPtr, false);
    }

    private bool IsClientPointInVideoArea(nint window, nint lParam)
    {
        if (!GetClientRect(window, out var client))
        {
            return false;
        }

        var x = unchecked((short)(lParam.ToInt64() & 0xFFFF));
        var y = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
        var layout = GetCurrentLayout(client.Right - client.Left, client.Bottom - client.Top);
        return IsClientPointInVideoAreaRect(layout, x, y);
    }

    internal static bool ShouldCaptureNormalWindowBounds(
        bool isFullscreen,
        bool isMiniPlayer,
        bool isBorderlessMaximized,
        bool isZoomed,
        bool isIconic) =>
        !isFullscreen && !isMiniPlayer && !isBorderlessMaximized && !isZoomed && !isIconic;

    private void CaptureNormalWindowBounds(nint window)
    {
        if (_miniPlayer)
        {
            CaptureMiniPlayerBounds(window);
            return;
        }

        if (window == 0 ||
            !ShouldCaptureNormalWindowBounds(_fullscreen, _miniPlayer, _borderlessMaximized, IsZoomed(window), IsIconic(window)) ||
            !GetWindowRect(window, out var outer) ||
            !GetClientRect(window, out var client))
        {
            return;
        }

        var videoWidth = (client.Right - client.Left) - EffectiveSidePanelTotalWidth;
        var videoHeight = (client.Bottom - client.Top) - BottomBarsHeight;
        if (videoWidth < LibMpvPlaybackWindowState.MinVideoWidth || videoHeight < LibMpvPlaybackWindowState.MinVideoHeight)
        {
            return;
        }

        UpdateSavedWindowState(s => s with
        {
            Left = outer.Left,
            Top = outer.Top,
            VideoWidth = videoWidth,
            VideoHeight = videoHeight,
        });
    }

    private void CaptureMiniPlayerBounds(nint window)
    {
        if (!_miniPlayer || _fullscreen || window == 0 || !GetWindowRect(window, out var outer))
        {
            return;
        }

        var width = outer.Right - outer.Left;
        var height = outer.Bottom - outer.Top;
        if (width < LibMpvPlaybackWindowState.MinMiniPlayerWidth || height < LibMpvPlaybackWindowState.MinMiniPlayerHeight)
        {
            return;
        }

        UpdateSavedWindowState(s => s with
        {
            MiniPlayerLeft = outer.Left,
            MiniPlayerTop = outer.Top,
            MiniPlayerWidth = width,
            MiniPlayerHeight = height,
        });
    }

    internal static string? FormatLoudnessNormalizationBadge(LibMpvLoudnessNormalizationMode mode) => mode switch
    {
        LibMpvLoudnessNormalizationMode.Standard => "[自動音量]",
        LibMpvLoudnessNormalizationMode.Strong => "[自動音量:強]",
        _ => null,
    };

    private void CycleLoudnessNormalization(nint window)
    {
        var next = LoudnessNormalization switch
        {
            LibMpvLoudnessNormalizationMode.Off => LibMpvLoudnessNormalizationMode.Standard,
            LibMpvLoudnessNormalizationMode.Standard => LibMpvLoudnessNormalizationMode.Strong,
            _ => LibMpvLoudnessNormalizationMode.Off,
        };
        ApplyLoudnessNormalization(window, next);
    }

    private void ApplyLoudnessNormalization(nint window, LibMpvLoudnessNormalizationMode mode)
    {
        Volatile.Write(ref _loudnessNormalizationValue, (int)mode);
        UpdateSavedWindowState(s => s with { LoudnessNormalization = mode });
        LoudnessNormalizationChanged?.Invoke(mode);
        if (window != 0 && IsWindow(window))
        {
            _ = InvalidateRect(window, 0, false);
        }
    }
}
