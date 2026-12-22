using System.Runtime.InteropServices;
using static PeerCast.Nova.Windows.Win32WindowNativeMethods;

namespace PeerCast.Nova.Windows;

internal sealed partial class LibMpvPlaybackWindowHost
{
    private static readonly WindowProcedure DefaultVideoWindowProcedure = DefWindowProcW;

    private void RunWindowThread()
    {
        var instance = GetModuleHandleW(null);
        if (instance == 0)
        {
            FailStart("The embedded playback window could not resolve the application module.");
            return;
        }

        var commonControls = new InitCommonControlsExData
        {
            Size = (uint)Marshal.SizeOf<InitCommonControlsExData>(),
            Icc = CommonControlsBarClasses,
        };
        _ = InitCommonControlsEx(ref commonControls);

        CreateThemeBrushes();
        var mainClassName = $"PeerCastNovaLibMpvWindow-{Guid.NewGuid():N}";
        var videoClassName = $"PeerCastNovaLibMpvVideo-{Guid.NewGuid():N}";
        var mainClass = new WindowClassEx
        {
            Size = (uint)Marshal.SizeOf<WindowClassEx>(),
            Style = ClassStyleOwnDeviceContextDoubleClicks,
            WindowProcedure = Marshal.GetFunctionPointerForDelegate(_windowProcedure),
            Instance = instance,
            Cursor = LoadCursorW(0, (nint)CursorArrow),
            BackgroundBrush = _panelBrush != 0 ? _panelBrush : (nint)16,
            ClassName = mainClassName,
        };
        var videoClass = new WindowClassEx
        {
            Size = (uint)Marshal.SizeOf<WindowClassEx>(),
            Style = ClassStyleOwnDeviceContextDoubleClicks,
            WindowProcedure = Marshal.GetFunctionPointerForDelegate(DefaultVideoWindowProcedure),
            Instance = instance,
            Cursor = LoadCursorW(0, (nint)CursorArrow),
            BackgroundBrush = GetStockObject(StockBlackBrush),
            ClassName = videoClassName,
        };

        ushort mainAtom = 0;
        ushort videoAtom = 0;
        nint window = 0;
        try
        {
            if (_options.ApplicationIconPath is { } iconPath)
            {
                _ = ExtractIconExW(iconPath, 0, out mainClass.Icon, out mainClass.SmallIcon, 1);
            }

            mainAtom = RegisterClassExW(ref mainClass);
            videoAtom = RegisterClassExW(ref videoClass);
            if (mainAtom == 0 || videoAtom == 0)
            {
                FailStart("The embedded playback window class could not be registered.");
                return;
            }

            var initial = WindowState;
            var clientWidth = Math.Max(LibMpvPlaybackWindowState.MinVideoWidth, initial.VideoWidth) + EffectiveSidePanelTotalWidth;
            var clientHeight = Math.Max(LibMpvPlaybackWindowState.MinVideoHeight, initial.VideoHeight) + BottomBarsHeight;
            var windowStyle = _borderless ? WindowStyleBorderlessClipChildren : WindowStyleOverlappedClipChildren;
            var rectangle = new WindowRectangle
            {
                Left = 0,
                Top = 0,
                Right = clientWidth,
                Bottom = clientHeight,
            };
            if (!AdjustWindowRectEx(ref rectangle, windowStyle, false, 0))
            {
                FailStart("The embedded playback window bounds could not be calculated.");
                return;
            }

            var initialX = int.MinValue;
            var initialY = int.MinValue;
            if (initial.Left is { } savedLeft && initial.Top is { } savedTop)
            {
                var probePoint = new WindowPoint { X = savedLeft + 40, Y = savedTop + 40 };
                if (MonitorFromPoint(probePoint, MonitorDefaultToNull) != 0)
                {
                    initialX = savedLeft;
                    initialY = savedTop;
                }
            }

            window = CreateWindowExW(
                0,
                mainClassName,
                _options.Title,
                windowStyle,
                initialX,
                initialY,
                rectangle.Right - rectangle.Left,
                rectangle.Bottom - rectangle.Top,
                0,
                0,
                instance,
                0);
            if (window == 0)
            {
                FailStart("The embedded playback window could not be created.");
                return;
            }

            ApplyDarkTitleBar(window);
            if (_alwaysOnTop)
            {
                ApplyAlwaysOnTop(window, alwaysOnTop: true);
            }

            _captionOverlay = new LibMpvPlaybackCaptionOverlay(instance, window);
            _captionOverlay.ButtonClicked += button => HandleCaptionOverlayButton(window, button);

            _videoWindow = CreateWindowExW(
                0,
                videoClassName,
                string.Empty,
                ChildVideoDisabled,
                0,
                0,
                clientWidth,
                clientHeight - BottomBarsHeight,
                window,
                0,
                instance,
                0);
            if (HasBbs)
            {
                _bbsThreadBar = CreateWindowExW(
                    0,
                    "BUTTON",
                    _options.BbsSession!.Snapshot.FormatThreadBarText(),
                    ChildOwnerDrawButton,
                    0,
                    0,
                    clientWidth,
                    ThreadBarHeight,
                    window,
                    (nint)BbsThreadBarId,
                    instance,
                    0);
                _bbsInputEdit = CreateWindowExW(
                    0,
                    "EDIT",
                    string.Empty,
                    ChildBbsInputEdit,
                    0,
                    0,
                    Math.Max(120, clientWidth - BbsSendButtonWidth - 2),
                    BbsInputBarHeight - 2,
                    window,
                    (nint)BbsInputEditId,
                    instance,
                    0);
                _bbsSendButton = CreateWindowExW(
                    0,
                    "BUTTON",
                    "▶",
                    ChildOwnerDrawButton,
                    0,
                    0,
                    BbsSendButtonWidth,
                    BbsInputBarHeight - 2,
                    window,
                    (nint)BbsSendButtonId,
                    instance,
                    0);
                var initialNgFilter = WindowState.CreateBbsNgFilter();
                _bbsPopup = new LibMpvPlaybackBbsPopup(instance, window, embedded: false, isLightTheme: _bbsIsLightTheme);
                _bbsPopup.UpdatePosts(_options.BbsSession.Snapshot.Posts, initialNgFilter, _options.BbsSession.Snapshot.StatusMessage);
                _bbsPopup.PostQuoteRequested += post => InsertBbsQuote(post.Number);
                _bbsPopup.UrlOpenRequested += OpenExternalBbsUrl;
                _bbsPopup.ContextMenuRequested += post => ShowBbsThreadMenuAtCursor(window, post);
                _bbsSidePanel = new LibMpvPlaybackBbsPopup(instance, window, embedded: true, isLightTheme: _bbsIsLightTheme);
                _bbsSidePanel.UpdatePosts(_options.BbsSession.Snapshot.Posts, initialNgFilter, _options.BbsSession.Snapshot.StatusMessage);
                _bbsSidePanel.PostQuoteRequested += post => InsertBbsQuote(post.Number);
                _bbsSidePanel.UrlOpenRequested += OpenExternalBbsUrl;
                _bbsSidePanel.ContextMenuRequested += post => ShowBbsThreadMenuAtCursor(window, post);
            }
            _volumeButton = CreateWindowExW(
                0,
                "BUTTON",
                _audio.Current.FormatVolumeLabel(),
                ChildOwnerDrawButton,
                0,
                0,
                VolumeButtonWidth,
                StatusBarHeight,
                window,
                (nint)VolumeButtonId,
                instance,
                0);

            if (_videoWindow == 0 || _volumeButton == 0 ||
                (HasBbs && (_bbsThreadBar == 0 || _bbsInputEdit == 0 || _bbsSendButton == 0)))
            {
                FailStart("The embedded playback window controls could not be created.");
                return;
            }

            var font = GetStockObject(StockDefaultGuiFont);
            if (font != 0)
            {
                _ = SendMessageW(_volumeButton, WindowMessageSetFont, (nuint)font, 1);
                if (HasBbs)
                {
                    _ = SendMessageW(_bbsThreadBar, WindowMessageSetFont, (nuint)font, 1);
                    _ = SendMessageW(_bbsInputEdit, WindowMessageSetFont, (nuint)font, 1);
                    _ = SendMessageW(_bbsSendButton, WindowMessageSetFont, (nuint)font, 1);
                }
            }

            SyncControls();
            _ = Win32AccessibilityAnnotation.SetName(_videoWindow, "再生映像");
            _ = Win32AccessibilityAnnotation.SetNameAndDescription(
                _volumeButton,
                "音量とミュート",
                help: "クリックでミュート切替、ホイールまたは上下キーで音量調整");
            if (HasBbs)
            {
                _ = Win32AccessibilityAnnotation.SetNameAndDescription(
                    _bbsThreadBar,
                    "BBS スレッド",
                    help: "クリックでスレッド一覧を開きます");
                _ = Win32AccessibilityAnnotation.SetNameAndDescription(
                    _bbsInputEdit,
                    "BBS 書き込み欄",
                    help: "Enter で送信、Shift+Enter で改行");
                _ = Win32AccessibilityAnnotation.SetName(_bbsSendButton, "BBS へ送信");
                if (_bbsSidePanel is { Handle: not 0 } sidePanel)
                {
                    _ = Win32AccessibilityAnnotation.SetNameAndDescription(
                        sidePanel.Handle,
                        "BBS レス一覧",
                        help: "ホイールでスクロール、右クリックでメニューを表示");
                }
            }
            LayoutControls(clientWidth, clientHeight);
            CreateStatusTooltip(instance, window);
            if (GetClientRect(window, out var initialClient))
            {
                var initialLayout = GetCurrentLayout(initialClient.Right - initialClient.Left, initialClient.Bottom - initialClient.Top);
                UpdateStatusTooltipRect(initialClient.Right - initialClient.Left, initialClient.Bottom - initialClient.Top, initialLayout.StatusBarTop);
            }
            _ = SetTimer(window, ClockTimerId, 1000, 0);

            bool requestStop;
            lock (_sync)
            {
                if (_disposed)
                {
                    FailStart("The embedded playback window was closed before startup completed.");
                    return;
                }

                _window = window;
                requestStop = _stopRequested;
            }

            _ = ShowWindow(window, ShowWindowNormal);
            _ = UpdateWindow(window);
            var videoWindowId = unchecked((uint)_videoWindow.ToInt64());
            if (videoWindowId == 0)
            {
                FailStart("The embedded playback video surface handle was invalid.");
                return;
            }

            if (_options.BbsSession is { } bbsSession)
            {
                bbsSession.StateChanged += OnBbsStateChanged;
            }

            _started.TrySetResult(videoWindowId);
            if (requestStop)
            {
                _ = PostMessageW(window, WindowMessageClose, 0, 0);
            }

            while (true)
            {
                var messageResult = GetMessageW(out var message, 0, 0, 0);
                if (messageResult == -1)
                {
                    _closed.TrySetException(
                        new LibMpvPlaybackException("The embedded playback window message loop failed."));
                    return;
                }

                if (messageResult == 0)
                {
                    _closed.TrySetResult();
                    return;
                }

                if (message.Message == WindowMessageMouseMove)
                {
                    if ((_borderless || _miniPlayer) && !_fullscreen)
                    {
                        UpdateCaptionOverlayForCursor(window);
                    }

                    // 意図的な仕様（バグではない）: スレッドバー行全体ではなく、中央のスレッドタイトル文字上へのホバー時のみコメントポップアップを表示する。
                    if (HasBbs && message.Window == _bbsThreadBar)
                    {
                        HandleBbsThreadBarMouseMove();
                    }
                }

                if (message.Message == WindowMessageMouseWheel)
                {
                    var wheelDelta = unchecked((short)((message.WParam >> 16) & 0xFFFF));
                    if (_gestureTracker.IsActive && _rightWheelAction != LibMpvRightWheelAction.None)
                    {
                        _gestureTracker.MarkWheelUsed();
                        HandleRightWheel(window, wheelDelta);
                        continue;
                    }

                    if (TryHandleBbsMouseWheel(wheelDelta, out var passToControl))
                    {
                        if (!passToControl)
                        {
                            continue;
                        }
                    }
                    else
                    {
                        if (_audio.ApplyWheelDelta(wheelDelta))
                        {
                            SyncControls();
                        }

                        continue;
                    }
                }

                if (message.Message == WindowMessageSysKeyDown && message.WParam == VirtualKeyReturn)
                {
                    ToggleFullscreen(window);
                    continue;
                }

                if (message.Message == WindowMessageKeyDown)
                {
                    if (HasBbs && message.Window == _bbsInputEdit)
                    {
                        // 1 行入力欄のため素の Enter で送信、Shift+Enter で改行とする。
                        if (message.WParam == VirtualKeyReturn && (GetKeyState(VirtualKeyShift) & 0x8000) == 0)
                        {
                            SubmitBbsPost();
                            continue;
                        }
                    }
                    else if (message.WParam == VirtualKeyEscape && _gestureTracker.IsActive)
                    {
                        var cancelled = _gestureTracker.Cancel();
                        _ = ReleaseCapture();
                        if (cancelled)
                        {
                            OsdMessageRequested?.Invoke("ジェスチャーをキャンセル", 1000);
                        }

                        continue;
                    }
                    else if (TryHandleKeyDown(window, message.WParam))
                    {
                        continue;
                    }
                }

                _ = TranslateMessage(ref message);
                _ = DispatchMessageW(ref message);
            }
        }
        finally
        {
            if (_options.BbsSession is { } bbsSession)
            {
                bbsSession.StateChanged -= OnBbsStateChanged;
            }

            if (_bbsHoverTimerActive && window != 0 && IsWindow(window))
            {
                _ = KillTimer(window, BbsHoverTimerId);
                _bbsHoverTimerActive = false;
            }

            if (_captionOverlayTimerActive && window != 0 && IsWindow(window))
            {
                _ = KillTimer(window, CaptionOverlayTimerId);
                _captionOverlayTimerActive = false;
            }

            if (window != 0 && IsWindow(window))
            {
                _ = KillTimer(window, ClockTimerId);
            }

            DestroyStatusTooltip();
            _captionOverlay?.Dispose();
            _captionOverlay = null;
            _bbsSidePanel?.Dispose();
            _bbsSidePanel = null;
            _bbsPopup?.Dispose();
            _bbsPopup = null;

            lock (_sync)
            {
                _window = 0;
            }

            if (window != 0 && IsWindow(window))
            {
                _ = DestroyWindow(window);
            }

            if (videoAtom != 0)
            {
                _ = UnregisterClassW(videoClassName, instance);
            }

            if (mainAtom != 0)
            {
                _ = UnregisterClassW(mainClassName, instance);
            }

            if (mainClass.Icon != 0)
            {
                _ = DestroyIcon(mainClass.Icon);
            }

            if (mainClass.SmallIcon != 0)
            {
                _ = DestroyIcon(mainClass.SmallIcon);
            }

            DestroyThemeBrushes();
            _closed.TrySetResult();
        }
    }

    public void SetLightTheme(bool isLightTheme)
    {
        nint window;
        lock (_sync)
        {
            window = _window;
        }

        if (window != 0 && IsWindow(window))
        {
            _ = PostMessageW(window, WindowMessageThemeChanged, isLightTheme ? (nuint)1 : 0, 0);
        }
    }

    private void CreateThemeBrushes()
    {
        _panelBrush = CreateSolidBrush(ColorPanel);
        _inputBrush = CreateSolidBrush(ColorInput);
        _borderBrush = CreateSolidBrush(ColorBorder);
        _separatorBrush = CreateSolidBrush(ColorSeparator);
        _selectedBrush = CreateSolidBrush(ColorSelected);
        _hoverBrush = CreateSolidBrush(ColorHover);
        _accentBrush = CreateSolidBrush(ColorAccent);

        _bbsPanelBrush = CreateSolidBrush(_bbsPalette.BarPanel);
        _bbsInputBrush = CreateSolidBrush(_bbsPalette.BarInput);
        _bbsBorderBrush = CreateSolidBrush(_bbsPalette.BarBorder);
        _bbsSeparatorBrush = CreateSolidBrush(_bbsPalette.BarSeparator);
        _bbsSelectedBrush = CreateSolidBrush(_bbsPalette.BarSelected);
        _bbsHoverBrush = CreateSolidBrush(_bbsPalette.BarHover);
        _bbsAccentBrush = CreateSolidBrush(_bbsPalette.BarAccent);
    }

    private void DestroyThemeBrushes()
    {
        DeleteBrush(ref _panelBrush);
        DeleteBrush(ref _inputBrush);
        DeleteBrush(ref _borderBrush);
        DeleteBrush(ref _separatorBrush);
        DeleteBrush(ref _selectedBrush);
        DeleteBrush(ref _hoverBrush);
        DeleteBrush(ref _accentBrush);

        DeleteBrush(ref _bbsPanelBrush);
        DeleteBrush(ref _bbsInputBrush);
        DeleteBrush(ref _bbsBorderBrush);
        DeleteBrush(ref _bbsSeparatorBrush);
        DeleteBrush(ref _bbsSelectedBrush);
        DeleteBrush(ref _bbsHoverBrush);
        DeleteBrush(ref _bbsAccentBrush);
    }

    private static void DeleteBrush(ref nint brush)
    {
        if (brush != 0)
        {
            _ = DeleteObject(brush);
            brush = 0;
        }
    }

    private static void ApplyDarkTitleBar(nint window)
    {
        if (window == 0 || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22_000) || IsHighContrastEnabled() != false)
        {
            return;
        }

        try
        {
            var darkMode = 1;
            var captionColor = ColorPanel;
            var textColor = ColorText;
            _ = DwmSetWindowAttribute(window, DwmUseImmersiveDarkMode, ref darkMode, sizeof(int));
            _ = DwmSetWindowAttribute(window, DwmCaptionColor, ref captionColor, sizeof(int));
            _ = DwmSetWindowAttribute(window, DwmTextColor, ref textColor, sizeof(int));
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }
    }

    private static bool? IsHighContrastEnabled()
    {
        var state = new HighContrast { Size = (uint)Marshal.SizeOf<HighContrast>() };
        return SystemParametersInfoW(SpiGetHighContrast, state.Size, ref state, 0)
            ? (state.Flags & HcfHighContrastOn) != 0
            : null;
    }
}
