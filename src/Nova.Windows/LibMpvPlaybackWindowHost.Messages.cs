using static PeerCast.Nova.Windows.Win32WindowNativeMethods;

namespace PeerCast.Nova.Windows;

internal sealed partial class LibMpvPlaybackWindowHost
{
    private bool TryHandleKeyDown(nint window, nuint virtualKey)
    {
        if ((GetKeyState(0x11) & 0x8000) != 0) // VK_CONTROL 押下時は単体ショートカットを誤発火させない。
        {
            return false;
        }

        if (virtualKey == VirtualKeyEscape && _fullscreen)
        {
            ToggleFullscreen(window);
            return true;
        }

        if (virtualKey == VirtualKeyEscape && _miniPlayer)
        {
            ToggleMiniPlayer(window);
            return true;
        }

        if (virtualKey == VirtualKeyF)
        {
            ToggleFullscreen(window);
            return true;
        }

        if (virtualKey == VirtualKeyP)
        {
            ToggleMiniPlayer(window);
            return true;
        }

        if (virtualKey == VirtualKeyB)
        {
            ToggleBorderless(window);
            return true;
        }

        if (HasBbs && virtualKey == VirtualKeyC)
        {
            ToggleBbsSidePanel(window);
            return true;
        }

        if (virtualKey == VirtualKeyT)
        {
            ToggleAlwaysOnTop(window);
            return true;
        }

        if (virtualKey == VirtualKeyS)
        {
            if ((GetKeyState(VirtualKeyShift) & 0x8000) != 0)
            {
                ScreenshotClipboardRequested?.Invoke();
            }
            else
            {
                ScreenshotRequested?.Invoke();
            }

            return true;
        }

        if (virtualKey == VirtualKeyA)
        {
            var delta = (GetKeyState(VirtualKeyShift) & 0x8000) != 0
                ? -LibMpvAudioDelay.StepSeconds
                : LibMpvAudioDelay.StepSeconds;
            AdjustAudioDelay(delta);
            return true;
        }

        if (virtualKey == VirtualKeyG)
        {
            CycleAspectRatio();
            return true;
        }

        if (virtualKey == VirtualKeyK)
        {
            ToggleCropBlackBars();
            return true;
        }

        if (virtualKey == VirtualKeyZ)
        {
            var delta = (GetKeyState(VirtualKeyShift) & 0x8000) != 0
                ? -LibMpvVideoTransform.ZoomStep
                : LibMpvVideoTransform.ZoomStep;
            AdjustVideoZoom(delta);
            return true;
        }

        if (virtualKey == VirtualKey0)
        {
            ResetVideoTransform();
            return true;
        }

        if (virtualKey == VirtualKeySpace)
        {
            TogglePause();
            return true;
        }

        if (virtualKey == VirtualKeyR)
        {
            RequestReload();
            return true;
        }

        if (virtualKey == VirtualKeyN)
        {
            CycleLoudnessNormalization(window);
            return true;
        }

        if (virtualKey is VirtualKeyLeft or VirtualKeyRight)
        {
            var step = (GetKeyState(VirtualKeyShift) & 0x8000) != 0 ? 30.0 : 5.0;
            SeekRequested?.Invoke(virtualKey == VirtualKeyLeft ? -step : step);
            return true;
        }

        if (virtualKey == VirtualKeyOemOpenBrackets)
        {
            ApplyPlaybackSpeed(LibMpvPlaybackClient.StepSpeed(_playbackSpeed, -1));
            return true;
        }

        if (virtualKey == VirtualKeyOemCloseBrackets)
        {
            ApplyPlaybackSpeed(LibMpvPlaybackClient.StepSpeed(_playbackSpeed, +1));
            return true;
        }

        if (virtualKey == VirtualKeyBack)
        {
            ApplyPlaybackSpeed(1.0, forceNotify: true);
            return true;
        }

        if (IsTimeshift && virtualKey == VirtualKeyHome)
        {
            SeekToStartRequested?.Invoke();
            return true;
        }

        if (IsTimeshift && virtualKey == VirtualKeyEnd)
        {
            JumpToLiveRequested?.Invoke();
            return true;
        }

        if (SupportsClipExport)
        {
            if (virtualKey == VirtualKeyI)
            {
                SetClipStartAtCurrentPosition(window);
                return true;
            }

            if (virtualKey == VirtualKeyO)
            {
                SetClipEndAtCurrentPosition(window);
                return true;
            }

            if (virtualKey == VirtualKeyE)
            {
                RequestClipExport(window);
                return true;
            }

            if (virtualKey == VirtualKeyX)
            {
                ClearClipSelection(window);
                return true;
            }
        }

        var changed = virtualKey switch
        {
            VirtualKeyUp => _audio.AdjustVolume(LibMpvPlaybackAudioState.VolumeStep),
            VirtualKeyDown => _audio.AdjustVolume(-LibMpvPlaybackAudioState.VolumeStep),
            VirtualKeyM => _audio.ToggleMute(),
            _ => false,
        };

        if (changed)
        {
            SyncControls();
        }

        return virtualKey is VirtualKeyUp or VirtualKeyDown or VirtualKeyM;
    }

    private nint ProcessWindowMessage(nint window, uint message, nuint wParam, nint lParam)
    {
        switch (message)
        {
            case WindowMessageNcHitTest:
                if ((_borderless || _miniPlayer) && !_fullscreen)
                {
                    var hit = HitTestBorderlessEdge(window, lParam);
                    if (hit != 0)
                    {
                        return hit;
                    }
                }

                return DefWindowProcW(window, message, wParam, lParam);

            case WindowMessageMoving:
                if (!_fullscreen && lParam != 0)
                {
                    SnapMovingRect(window, lParam);
                }

                return 1;

            case WindowMessageSetCursor:
                if (!_fullscreen && IsBbsSidePanelActive && (_bbsSplitterDragging || IsCursorOnBbsSplitter(window)))
                {
                    var resizeCursor = LoadCursorW(0, (nint)CursorSizeWe);
                    if (resizeCursor != 0)
                    {
                        _ = SetCursor(resizeCursor);
                        return 1;
                    }
                }

                return DefWindowProcW(window, message, wParam, lParam);

            case WindowMessageLeftButtonDown:
                if (TryHandleStatusBarClockClick(window, lParam))
                {
                    return 0;
                }

                if (IsBbsSidePanelActive && TryHandleBbsSplitterLeftButtonDown(window, lParam))
                {
                    return 0;
                }

                if (IsTimeshift && !_fullscreen && TryHandleTimeshiftLeftButtonDown(window, lParam))
                {
                    return 0;
                }

                if (!_fullscreen && IsClientPointInVideoArea(window, lParam))
                {
                    _ = ReleaseCapture();
                    _ = SendMessageW(window, WindowMessageNcLeftButtonDown, HitCaption, 0);
                    return 0;
                }

                return DefWindowProcW(window, message, wParam, lParam);

            case WindowMessageLeftButtonUp:
                if (_bbsSplitterDragging)
                {
                    _bbsSplitterDragging = false;
                    _ = ReleaseCapture();
                    UpdateSavedWindowState(s => s with { BbsSidePanelWidth = _bbsSidePanelWidth });
                    _ = InvalidateRect(window, 0, false);
                    return 0;
                }

                if (_timeshiftDragging)
                {
                    _timeshiftDragging = false;
                    _ = ReleaseCapture();
                    SeekAbsoluteRequested?.Invoke(_timeshiftDragSeconds);
                    _ = InvalidateRect(window, 0, false);
                    return 0;
                }

                return DefWindowProcW(window, message, wParam, lParam);

            case WindowMessageLeftButtonDblClk:
                if (TryHandleStatusBarClockClick(window, lParam))
                {
                    return 0;
                }

                if (IsClientPointInVideoArea(window, lParam))
                {
                    if (_miniPlayer)
                    {
                        ToggleMiniPlayer(window);
                    }
                    else
                    {
                        ToggleFullscreen(window);
                    }

                    return 0;
                }

                return DefWindowProcW(window, message, wParam, lParam);

            case WindowMessageRightButtonDown:
                if (IsClientPointInVideoArea(window, lParam) &&
                    (_mouseGesturesEnabled || _rightWheelAction != LibMpvRightWheelAction.None))
                {
                    HideBbsPopup();
                    _ = SetCapture(window);
                    _gestureTracker.Begin(
                        unchecked((short)(lParam.ToInt64() & 0xFFFF)),
                        unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF)));
                    return 0;
                }

                return DefWindowProcW(window, message, wParam, lParam);

            case WindowMessageMouseMove:
                if (_bbsSplitterDragging && IsBbsSidePanelActive && GetClientRect(window, out var dragClient))
                {
                    var splitterX = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                    var nextPanelWidth = ClampSidePanelWidthFromSplitterX(dragClient.Right - dragClient.Left, splitterX);
                    if (nextPanelWidth != _bbsSidePanelWidth)
                    {
                        _bbsSidePanelWidth = nextPanelWidth;
                        LayoutControls(dragClient.Right - dragClient.Left, dragClient.Bottom - dragClient.Top);
                    }

                    return 0;
                }

                if (_timeshiftDragging)
                {
                    var dragX = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                    UpdateTimeshiftDragFromX(window, dragX);
                    return 0;
                }

                if (_gestureTracker.IsActive && _mouseGesturesEnabled && !_gestureTracker.WheelUsed)
                {
                    var moveX = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                    var moveY = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
                    if (_gestureTracker.Update(moveX, moveY))
                    {
                        var action = LibMpvMouseGestureCatalog.ResolveAction(_gestureTracker.Sequence, _mouseGestureBindings);
                        var preview = LibMpvMouseGestureCatalog.FormatOsdPreview(_gestureTracker.Sequence, action);
                        if (!string.IsNullOrEmpty(preview))
                        {
                            OsdMessageRequested?.Invoke(preview, 1200);
                        }
                    }

                    return 0;
                }

                return DefWindowProcW(window, message, wParam, lParam);

            case WindowMessageRightButtonUp:
                if (_gestureTracker.IsActive)
                {
                    var completion = _gestureTracker.End();
                    _ = ReleaseCapture();
                    if (completion.SuppressContextMenu)
                    {
                        if (!string.IsNullOrEmpty(completion.Sequence))
                        {
                            ExecuteGestureSequence(window, completion.Sequence);
                        }

                        return 0;
                    }
                }

                if (IsClientPointInVideoArea(window, lParam))
                {
                    ShowVideoContextMenu(window);
                    return 0;
                }

                return DefWindowProcW(window, message, wParam, lParam);

            case WindowMessageMiddleButtonUp:
                if (IsClientPointInVideoArea(window, lParam) &&
                    _middleClickAction != LibMpvMouseGestureAction.None)
                {
                    ExecuteMouseGestureAction(window, _middleClickAction);
                    return 0;
                }

                return DefWindowProcW(window, message, wParam, lParam);

            case WindowMessageCancelMode:
            case WindowMessageCaptureChanged:
                _bbsSplitterDragging = false;
                _timeshiftDragging = false;
                if (_gestureTracker.IsActive)
                {
                    _ = _gestureTracker.Cancel();
                }

                return DefWindowProcW(window, message, wParam, lParam);

            case WindowMessageMove:
                HideBbsPopup();
                SyncCaptionOverlayPosition(window);
                return 0;

            case WindowMessageSize:
                HideBbsPopup();
                var width = unchecked((int)(lParam.ToInt64() & 0xFFFF));
                var height = unchecked((int)((lParam.ToInt64() >> 16) & 0xFFFF));
                LayoutControls(width, height);
                SyncCaptionOverlayPosition(window);
                return 0;

            case WindowMessageExitSizeMove:
                _borderlessMaximized = false;
                _userResized = true;
                CaptureNormalWindowBounds(window);
                return 0;

            case WindowMessageActivate:
                if ((wParam & 0xFFFF) == 0)
                {
                    HideBbsPopup();
                }
                else if (((wParam >> 16) & 0xFFFF) == 0) // fMinimized == 0 の場合のみアクティブ化通知する。
                {
                    LibMpvExclusiveAudioFocusCoordinator.Shared.NotifyActivated(_exclusiveFocusWindowId);
                }

                return DefWindowProcW(window, message, wParam, lParam);

            case WindowMessagePaint:
                PaintControlBar(window);
                return 0;

            case WindowMessageCtlColorEdit:
                if (wParam != 0 && lParam == _bbsInputEdit && _bbsInputEdit != 0)
                {
                    var hdc = (nint)wParam;
                    _ = SetBkColor(hdc, _bbsPalette.BarInput);
                    _ = SetTextColor(hdc, _bbsPalette.BarText);
                    if (_bbsInputBrush != 0)
                    {
                        return _bbsInputBrush;
                    }
                }

                return DefWindowProcW(window, message, wParam, lParam);

            case WindowMessageDrawItem:
                if (lParam != 0)
                {
                    var controlId = unchecked((int)wParam);
                    if (controlId == VolumeButtonId)
                    {
                        DrawVolumeButton(lParam);
                        return 1;
                    }

                    if (controlId == BbsThreadBarId)
                    {
                        DrawBbsThreadBar(lParam);
                        return 1;
                    }

                    if (controlId == BbsSendButtonId)
                    {
                        DrawBbsSendButton(lParam);
                        return 1;
                    }
                }

                return DefWindowProcW(window, message, wParam, lParam);

            case WindowMessageCommand:
                var notification = (int)((wParam >> 16) & 0xFFFF);
                if (notification == ButtonClicked && lParam == _volumeButton && _volumeButton != 0)
                {
                    if (_audio.ToggleMute())
                    {
                        SyncControls();
                    }

                    return 0;
                }

                if (notification == ButtonClicked && lParam == _bbsThreadBar && _bbsThreadBar != 0)
                {
                    ShowBbsThreadMenu(window);
                    return 0;
                }

                if (notification == ButtonClicked && lParam == _bbsSendButton && _bbsSendButton != 0)
                {
                    HandleBbsActionButtonClick();
                    return 0;
                }

                return DefWindowProcW(window, message, wParam, lParam);

            case WindowMessageTimer:
                if (wParam == BbsHoverTimerId)
                {
                    CheckBbsPopupHover();
                    return 0;
                }

                if (wParam == CaptionOverlayTimerId)
                {
                    CheckCaptionOverlayHover(window);
                    return 0;
                }

                if (wParam == ClockTimerId)
                {
                    _ = InvalidateRect(window, 0, false);
                    return 0;
                }

                return DefWindowProcW(window, message, wParam, lParam);

            case WindowMessageBbsStateChanged:
                SyncBbsControls();
                return 0;

            case WindowMessageBbsPostCompleted:
                CompleteBbsPostOnUiThread(wParam != 0);
                return 0;

            case WindowMessageApplyAutoScale:
                TryApplyInitialAutoScale(window);
                return 0;

            case WindowMessageTimeshiftInvalidate:
                _ = InvalidateRect(window, 0, false);
                return 0;

            case WindowMessageThemeChanged:
                ApplyBbsThemeOnUiThread(wParam != 0);
                return 0;

            case WindowMessageExclusiveMuteChanged:
                SyncControls();
                return 0;

            case WindowMessageStatusUpdated:
                SyncStatusTooltip(window);
                _ = InvalidateRect(window, 0, false);
                return 0;

            case WindowMessageClose:
                CaptureNormalWindowBounds(window);
                DestroyStatusTooltip();
                _ = Win32AccessibilityAnnotation.Clear(_videoWindow);
                _ = Win32AccessibilityAnnotation.Clear(_volumeButton);
                if (HasBbs)
                {
                    _ = Win32AccessibilityAnnotation.Clear(_bbsThreadBar);
                    _ = Win32AccessibilityAnnotation.Clear(_bbsInputEdit);
                    _ = Win32AccessibilityAnnotation.Clear(_bbsSendButton);
                    if (_bbsSidePanel is { Handle: not 0 } sidePanelHandle)
                    {
                        _ = Win32AccessibilityAnnotation.Clear(sidePanelHandle.Handle);
                    }
                }
                _ = DestroyWindow(window);
                return 0;

            case WindowMessageDestroy:
                LibMpvExclusiveAudioFocusCoordinator.Shared.Unregister(_exclusiveFocusWindowId);
                PostQuitMessage(0);
                return 0;

            default:
                return DefWindowProcW(window, message, wParam, lParam);
        }
    }
}
