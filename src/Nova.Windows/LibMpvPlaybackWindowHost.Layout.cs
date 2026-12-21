using System.Runtime.InteropServices;
using static PeerCast.Nova.Windows.Win32WindowNativeMethods;

namespace PeerCast.Nova.Windows;

internal sealed partial class LibMpvPlaybackWindowHost
{
    private bool HasBbs => _options.BbsSession is not null;

    private bool IsTimeshift => _options.IsTimeshift;

    private bool IsBbsSidePanelActive => HasBbs && !_fullscreen && !_miniPlayer && Volatile.Read(ref _bbsSidePanelEnabled);

    private int EffectiveSidePanelTotalWidth => IsBbsSidePanelActive ? _bbsSidePanelWidth + BbsSidePanelSplitterWidth : 0;

    private int BottomBarsHeight => _fullscreen || _miniPlayer
        ? 0
        : (HasBbs && !IsBbsSidePanelActive ? ThreadBarHeight + BbsInputBarHeight : 0) +
          (IsTimeshift ? TimeshiftBarHeight : 0) +
          StatusBarHeight;

    internal readonly record struct PlaybackClientLayout(
        WindowRectangle VideoRect,
        WindowRectangle SplitterRect,
        WindowRectangle BbsThreadBarRect,
        WindowRectangle BbsSidePanelRect,
        WindowRectangle BbsInputAreaRect,
        WindowRectangle TimeshiftBarRect,
        int StatusBarTop);

    internal static PlaybackClientLayout ComputeClientLayout(
        int clientWidth,
        int clientHeight,
        bool hasBbs,
        bool bbsSidePanelActive,
        int preferredSidePanelWidth,
        bool isTimeshift,
        bool fullscreen,
        bool miniPlayer = false)
    {
        var safeWidth = Math.Max(0, clientWidth);
        var safeHeight = Math.Max(0, clientHeight);
        if (fullscreen || miniPlayer)
        {
            return new PlaybackClientLayout(
                new WindowRectangle { Left = 0, Top = 0, Right = safeWidth, Bottom = safeHeight },
                default,
                default,
                default,
                default,
                default,
                safeHeight);
        }

        var statusTop = Math.Max(0, safeHeight - StatusBarHeight);
        if (hasBbs && bbsSidePanelActive)
        {
            var clampedPref = Math.Clamp(
                preferredSidePanelWidth,
                LibMpvPlaybackWindowState.MinBbsSidePanelWidth,
                LibMpvPlaybackWindowState.MaxBbsSidePanelWidth);
            var maxAllowedPanel = Math.Max(0, safeWidth - LibMpvPlaybackWindowState.MinVideoWidth - BbsSidePanelSplitterWidth);
            var panelWidth = Math.Min(clampedPref, maxAllowedPanel);
            var splitterWidth = panelWidth > 0 ? BbsSidePanelSplitterWidth : 0;
            var videoWidth = Math.Max(0, safeWidth - panelWidth - splitterWidth);
            var videoHeight = Math.Max(0, statusTop - (isTimeshift ? TimeshiftBarHeight : 0));

            var videoRect = new WindowRectangle { Left = 0, Top = 0, Right = videoWidth, Bottom = videoHeight };
            var splitterRect = new WindowRectangle { Left = videoWidth, Top = 0, Right = videoWidth + splitterWidth, Bottom = statusTop };
            var panelLeft = videoWidth + splitterWidth;
            var threadRect = panelWidth > 0
                ? new WindowRectangle { Left = panelLeft, Top = 0, Right = panelLeft + panelWidth, Bottom = Math.Min(ThreadBarHeight, statusTop) }
                : default;
            var inputTop = Math.Max(threadRect.Bottom, statusTop - BbsInputBarHeight);
            var sidePanelRect = panelWidth > 0
                ? new WindowRectangle { Left = panelLeft, Top = threadRect.Bottom, Right = panelLeft + panelWidth, Bottom = inputTop }
                : default;
            var inputAreaRect = panelWidth > 0
                ? new WindowRectangle { Left = panelLeft, Top = inputTop, Right = panelLeft + panelWidth, Bottom = statusTop }
                : default;
            var timeshiftRect = isTimeshift
                ? new WindowRectangle { Left = 0, Top = videoHeight, Right = videoWidth, Bottom = statusTop }
                : default;

            return new PlaybackClientLayout(
                videoRect,
                splitterRect,
                threadRect,
                sidePanelRect,
                inputAreaRect,
                timeshiftRect,
                statusTop);
        }

        var bottomBarsHeight = (hasBbs ? ThreadBarHeight + BbsInputBarHeight : 0) +
                               (isTimeshift ? TimeshiftBarHeight : 0) +
                               StatusBarHeight;
        var legacyVideoHeight = Math.Max(0, safeHeight - bottomBarsHeight);
        var nextY = legacyVideoHeight;
        WindowRectangle legacyThreadRect = default;
        WindowRectangle legacyInputRect = default;
        if (hasBbs)
        {
            legacyThreadRect = new WindowRectangle { Left = 0, Top = nextY, Right = safeWidth, Bottom = nextY + ThreadBarHeight };
            nextY += ThreadBarHeight;
            legacyInputRect = new WindowRectangle { Left = 0, Top = nextY, Right = safeWidth, Bottom = nextY + BbsInputBarHeight };
            nextY += BbsInputBarHeight;
        }

        var legacyTimeshiftRect = isTimeshift
            ? new WindowRectangle { Left = 0, Top = nextY, Right = safeWidth, Bottom = nextY + TimeshiftBarHeight }
            : default;

        return new PlaybackClientLayout(
            new WindowRectangle { Left = 0, Top = 0, Right = safeWidth, Bottom = legacyVideoHeight },
            default,
            legacyThreadRect,
            default,
            legacyInputRect,
            legacyTimeshiftRect,
            statusTop);
    }

    internal static int ClampSidePanelWidthFromSplitterX(int clientWidth, int splitterX)
    {
        var maxAllowed = Math.Min(
            LibMpvPlaybackWindowState.MaxBbsSidePanelWidth,
            Math.Max(LibMpvPlaybackWindowState.MinBbsSidePanelWidth, clientWidth - LibMpvPlaybackWindowState.MinVideoWidth - BbsSidePanelSplitterWidth));
        var rawWidth = clientWidth - splitterX - (BbsSidePanelSplitterWidth / 2);
        return Math.Clamp(rawWidth, LibMpvPlaybackWindowState.MinBbsSidePanelWidth, maxAllowed);
    }

    internal static WindowRectangle ComputeToggledSidePanelOuterRect(
        WindowRectangle currentOuter,
        int currentClientWidth,
        int currentClientHeight,
        int targetClientWidth,
        int targetClientHeight,
        WindowRectangle workArea)
    {
        var frameWidth = Math.Max(0, (currentOuter.Right - currentOuter.Left) - currentClientWidth);
        var frameHeight = Math.Max(0, (currentOuter.Bottom - currentOuter.Top) - currentClientHeight);
        var workWidth = Math.Max(1, workArea.Right - workArea.Left);
        var workHeight = Math.Max(1, workArea.Bottom - workArea.Top);

        var nextOuterWidth = Math.Min(workWidth, targetClientWidth + frameWidth);
        var nextOuterHeight = Math.Min(workHeight, targetClientHeight + frameHeight);

        var nextLeft = currentOuter.Left;
        var nextTop = currentOuter.Top;
        if (nextLeft + nextOuterWidth > workArea.Right)
        {
            nextLeft = Math.Max(workArea.Left, workArea.Right - nextOuterWidth);
        }

        if (nextLeft < workArea.Left)
        {
            nextLeft = workArea.Left;
        }

        if (nextTop + nextOuterHeight > workArea.Bottom)
        {
            nextTop = Math.Max(workArea.Top, workArea.Bottom - nextOuterHeight);
        }

        if (nextTop < workArea.Top)
        {
            nextTop = workArea.Top;
        }

        return new WindowRectangle
        {
            Left = nextLeft,
            Top = nextTop,
            Right = nextLeft + nextOuterWidth,
            Bottom = nextTop + nextOuterHeight,
        };
    }

    internal static bool IsClientPointInVideoAreaRect(PlaybackClientLayout layout, int x, int y) =>
        x >= layout.VideoRect.Left &&
        x < layout.VideoRect.Right &&
        y >= layout.VideoRect.Top &&
        y < layout.VideoRect.Bottom;

    internal static WindowRectangle ComputeStatusBarLabelRect(int clientWidth, int clientHeight, int statusTop)
    {
        var safeWidth = Math.Max(0, clientWidth);
        var safeHeight = Math.Max(0, clientHeight);
        var rightAreaWidth = VolumeButtonWidth + ClockWidth + 8;
        var right = Math.Max(0, safeWidth - rightAreaWidth);
        if (right <= 16 || statusTop >= safeHeight)
        {
            return default;
        }

        return new WindowRectangle
        {
            Left = 6,
            Top = statusTop + 1,
            Right = right,
            Bottom = safeHeight,
        };
    }

    internal static WindowRectangle ComputeStatusBarClockRect(int clientWidth, int clientHeight, int statusTop)
    {
        var safeWidth = Math.Max(0, clientWidth);
        var safeHeight = Math.Max(0, clientHeight);
        if (statusTop >= safeHeight)
        {
            return default;
        }

        var left = Math.Max(0, safeWidth - VolumeButtonWidth - ClockWidth - 4);
        var right = Math.Max(left, safeWidth - VolumeButtonWidth - 4);
        return new WindowRectangle
        {
            Left = left,
            Top = statusTop + 1,
            Right = right,
            Bottom = safeHeight,
        };
    }

    internal static WindowRectangle ComputeStatusBarTooltipRect(int clientWidth, int clientHeight, int statusTop, bool hidden)
    {
        var safeWidth = Math.Max(0, clientWidth);
        var safeHeight = Math.Max(0, clientHeight);
        if (hidden || statusTop >= safeHeight)
        {
            return default;
        }

        var right = Math.Max(0, safeWidth - VolumeButtonWidth);
        if (right <= 0)
        {
            return default;
        }

        return new WindowRectangle
        {
            Left = 0,
            Top = statusTop,
            Right = right,
            Bottom = safeHeight,
        };
    }

    private PlaybackClientLayout GetCurrentLayout(int clientWidth, int clientHeight) =>
        ComputeClientLayout(
            clientWidth,
            clientHeight,
            HasBbs,
            IsBbsSidePanelActive,
            _bbsSidePanelWidth,
            IsTimeshift,
            _fullscreen,
            _miniPlayer);

    private void PaintControlBar(nint window)
    {
        var hdc = BeginPaint(window, out var paint);
        try
        {
            if (hdc != 0 && !_fullscreen && !_miniPlayer && GetClientRect(window, out var client))
            {
                var layout = GetCurrentLayout(client.Right - client.Left, client.Bottom - client.Top);
                var barTop = IsBbsSidePanelActive
                    ? layout.StatusBarTop
                    : Math.Max(0, client.Bottom - BottomBarsHeight);
                var barRect = new WindowRectangle
                {
                    Left = 0,
                    Top = barTop,
                    Right = client.Right,
                    Bottom = client.Bottom,
                };
                if (_panelBrush != 0)
                {
                    _ = FillRect(hdc, ref barRect, _panelBrush);
                }

                if (IsBbsSidePanelActive && layout.SplitterRect.Right > layout.SplitterRect.Left)
                {
                    var splitterBg = layout.SplitterRect;
                    if (_panelBrush != 0)
                    {
                        _ = FillRect(hdc, ref splitterBg, _panelBrush);
                    }

                    var lineX = splitterBg.Left + ((splitterBg.Right - splitterBg.Left) / 2);
                    var lineRect = new WindowRectangle
                    {
                        Left = lineX,
                        Top = splitterBg.Top,
                        Right = lineX + 1,
                        Bottom = splitterBg.Bottom,
                    };
                    var lineBrush = _bbsSplitterDragging ? _accentBrush : _borderBrush;
                    if (lineBrush != 0)
                    {
                        _ = FillRect(hdc, ref lineRect, lineBrush);
                    }
                }

                var statusTop = layout.StatusBarTop;
                if (IsTimeshift && !_fullscreen)
                {
                    var timeshiftWidth = IsBbsSidePanelActive ? layout.VideoRect.Right : client.Right;
                    var timeshiftTop = Math.Max(0, statusTop - TimeshiftBarHeight);
                    if (_panelBrush != 0)
                    {
                        var tsBg = new WindowRectangle
                        {
                            Left = 0,
                            Top = timeshiftTop,
                            Right = timeshiftWidth,
                            Bottom = statusTop,
                        };
                        _ = FillRect(hdc, ref tsBg, _panelBrush);
                    }

                    PaintTimeshiftBar(hdc, timeshiftWidth, timeshiftTop);
                }

                if (IsBbsSidePanelActive && _panelBrush != 0 && layout.BbsInputAreaRect.Bottom > layout.BbsInputAreaRect.Top)
                {
                    var inputBg = layout.BbsInputAreaRect;
                    _ = FillRect(hdc, ref inputBg, _panelBrush);
                }

                if (_separatorBrush != 0 && statusTop < client.Bottom)
                {
                    var separatorRect = new WindowRectangle
                    {
                        Left = 0,
                        Top = statusTop,
                        Right = client.Right,
                        Bottom = statusTop + 1,
                    };
                    _ = FillRect(hdc, ref separatorRect, _separatorBrush);
                }

                var font = GetStockObject(StockDefaultGuiFont);
                var previousFont = font != 0 ? SelectObject(hdc, font) : 0;
                try
                {
                    _ = SetBkMode(hdc, BkModeTransparent);
                    var fallbackLabel = string.IsNullOrWhiteSpace(_options.StatusLabel)
                        ? _options.Title
                        : _options.StatusLabel;
                    var channelStatus = Volatile.Read(ref _channelStatus);
                    var videoStats = Volatile.Read(ref _lastVideoStats);
                    var stats = Volatile.Read(ref _statusStatsText);
                    var statusText = LibMpvPlaybackStatusBarFormatter.FormatLeftText(
                        fallbackLabel,
                        _options.StatusModePrefix,
                        channelStatus,
                        videoStats,
                        stats,
                        LoudnessNormalization);
                    var labelRect = ComputeStatusBarLabelRect(client.Right, client.Bottom, statusTop);
                    if (labelRect.Right > labelRect.Left)
                    {
                        _ = SetTextColor(hdc, ColorSecondaryText);
                        _ = DrawTextW(hdc, statusText, statusText.Length, ref labelRect, DrawTextSingleLineLeftEllipsis);
                    }

                    var clockText = LibMpvPlaybackStatusBarFormatter.FormatRightTimeText(
                        channelStatus,
                        Volatile.Read(ref _statusBarShowClock),
                        DateTime.Now);
                    var clockRect = ComputeStatusBarClockRect(client.Right, client.Bottom, statusTop);
                    if (clockRect.Right > clockRect.Left)
                    {
                        _ = SetTextColor(hdc, ColorSecondaryText);
                        _ = DrawTextW(hdc, clockText, clockText.Length, ref clockRect, DrawTextSingleLineRight);
                    }
                }
                finally
                {
                    if (previousFont != 0)
                    {
                        _ = SelectObject(hdc, previousFont);
                    }
                }
            }
        }
        finally
        {
            _ = EndPaint(window, ref paint);
        }
    }

    private void DrawVolumeButton(nint drawItemPointer)
    {
        var item = Marshal.PtrToStructure<DrawItemStruct>(drawItemPointer);
        var state = _audio.Current;
        var pressed = (item.ItemState & OdsSelected) != 0;
        var fillBrush = pressed ? _hoverBrush : _panelBrush;
        var rect = item.ItemRect;
        if (fillBrush != 0)
        {
            _ = FillRect(item.DeviceContext, ref rect, fillBrush);
        }

        var font = GetStockObject(StockDefaultGuiFont);
        var previousFont = font != 0 ? SelectObject(item.DeviceContext, font) : 0;
        try
        {
            _ = SetBkMode(item.DeviceContext, BkModeTransparent);
            var effectiveMuted = EffectiveMuted;
            _ = SetTextColor(item.DeviceContext, effectiveMuted ? ColorDisabledText : ColorText);
            var text = effectiveMuted ? "MUTE" : $"{state.Volume}%";
            var textRect = new WindowRectangle
            {
                Left = rect.Left,
                Top = rect.Top,
                Right = rect.Right - 6,
                Bottom = rect.Bottom,
            };
            _ = DrawTextW(item.DeviceContext, text, text.Length, ref textRect, DrawTextSingleLineRight);
        }
        finally
        {
            if (previousFont != 0)
            {
                _ = SelectObject(item.DeviceContext, previousFont);
            }
        }
    }

    private void LayoutControls(int clientWidth, int clientHeight)
    {
        if (_videoWindow == 0)
        {
            return;
        }

        var layout = GetCurrentLayout(clientWidth, clientHeight);
        var videoWidth = Math.Max(0, layout.VideoRect.Right - layout.VideoRect.Left);
        var videoHeight = Math.Max(0, layout.VideoRect.Bottom - layout.VideoRect.Top);
        _ = MoveWindow(_videoWindow, layout.VideoRect.Left, layout.VideoRect.Top, videoWidth, videoHeight, true);

        if (HasBbs)
        {
            var threadWidth = Math.Max(0, layout.BbsThreadBarRect.Right - layout.BbsThreadBarRect.Left);
            var threadHeight = Math.Max(0, layout.BbsThreadBarRect.Bottom - layout.BbsThreadBarRect.Top);
            if (_bbsThreadBar != 0)
            {
                _ = MoveWindow(_bbsThreadBar, layout.BbsThreadBarRect.Left, layout.BbsThreadBarRect.Top, threadWidth, threadHeight, true);
            }

            if (IsBbsSidePanelActive)
            {
                _bbsSidePanel?.SetEmbeddedBounds(
                    layout.BbsSidePanelRect.Left,
                    layout.BbsSidePanelRect.Top,
                    Math.Max(0, layout.BbsSidePanelRect.Right - layout.BbsSidePanelRect.Left),
                    Math.Max(0, layout.BbsSidePanelRect.Bottom - layout.BbsSidePanelRect.Top),
                    visible: true);
            }
            else
            {
                _bbsSidePanel?.Hide();
            }

            var inputAreaWidth = Math.Max(0, layout.BbsInputAreaRect.Right - layout.BbsInputAreaRect.Left);
            var editTop = layout.BbsInputAreaRect.Top + 1;
            var editHeight = Math.Max(1, (layout.BbsInputAreaRect.Bottom - layout.BbsInputAreaRect.Top) - 2);
            var sendWidth = BbsSendButtonWidth;
            var editWidth = Math.Max(40, inputAreaWidth - sendWidth - 2);
            if (_bbsInputEdit != 0)
            {
                _ = MoveWindow(_bbsInputEdit, layout.BbsInputAreaRect.Left + 1, editTop, editWidth, editHeight, true);
            }

            if (_bbsSendButton != 0)
            {
                _ = MoveWindow(_bbsSendButton, layout.BbsInputAreaRect.Left + editWidth + 1, editTop, sendWidth, editHeight, true);
            }
        }

        if (_volumeButton != 0)
        {
            var safeWidth = Math.Max(0, clientWidth);
            var volumeX = Math.Max(0, safeWidth - VolumeButtonWidth);
            _ = MoveWindow(_volumeButton, volumeX, layout.StatusBarTop + 1, VolumeButtonWidth, StatusBarHeight - 1, true);
        }

        UpdateStatusTooltipRect(clientWidth, clientHeight, layout.StatusBarTop);

        if (_window != 0)
        {
            _ = InvalidateRect(_window, 0, true);
        }
    }

    internal static nint CreateConfiguredStatusTooltip(
        nint instance,
        nint window,
        string initialText,
        out bool registered)
    {
        registered = false;
        if (window == 0)
        {
            return 0;
        }

        var tooltip = CreateWindowExW(
            WindowExStyleTopMost,
            TooltipClassName,
            string.Empty,
            TooltipStyleAlwaysTipNoPrefix,
            0,
            0,
            0,
            0,
            window,
            0,
            instance,
            0);
        if (tooltip == 0)
        {
            return 0;
        }

        _ = SendMessageW(tooltip, TtmSetMaxTipWidth, 0, 560);
        _ = SendMessageW(tooltip, TtmSetDelayTime, TtdtAutoPop, 20_000);
        var toolInfo = new ToolInfo
        {
            Size = (uint)Marshal.SizeOf<ToolInfo>(),
            Flags = TtfSubclass,
            Window = window,
            Id = StatusTooltipToolId,
            Rect = default,
            Instance = instance,
            Text = initialText,
        };
        if (SendMessageW(tooltip, TtmAddToolW, 0, ref toolInfo) == 0)
        {
            _ = DestroyWindow(tooltip);
            return 0;
        }

        registered = true;
        return tooltip;
    }

    internal static bool UpdateStatusTooltipToolRect(
        nint tooltip,
        nint ownerWindow,
        WindowRectangle rect)
    {
        if (tooltip == 0 || ownerWindow == 0 || !IsWindow(tooltip))
        {
            return false;
        }

        var toolInfo = new ToolInfo
        {
            Size = (uint)Marshal.SizeOf<ToolInfo>(),
            Window = ownerWindow,
            Id = StatusTooltipToolId,
            Rect = rect,
        };
        _ = SendMessageW(tooltip, TtmNewToolRectW, 0, ref toolInfo);
        return true;
    }

    internal static bool UpdateStatusTooltipTipText(
        nint tooltip,
        nint ownerWindow,
        string text)
    {
        if (tooltip == 0 || ownerWindow == 0 || !IsWindow(tooltip))
        {
            return false;
        }

        var toolInfo = new ToolInfo
        {
            Size = (uint)Marshal.SizeOf<ToolInfo>(),
            Window = ownerWindow,
            Id = StatusTooltipToolId,
            Text = text,
        };
        _ = SendMessageW(tooltip, TtmUpdateTipTextW, 0, ref toolInfo);
        return true;
    }

    private void CreateStatusTooltip(nint instance, nint window)
    {
        var initialText = LibMpvPlaybackStatusBarFormatter.FormatTooltipText(
            string.IsNullOrWhiteSpace(_options.StatusLabel) ? _options.Title : _options.StatusLabel,
            Volatile.Read(ref _channelStatus),
            Volatile.Read(ref _lastVideoStats));
        var tooltip = CreateConfiguredStatusTooltip(instance, window, initialText, out var registered);
        if (!registered || tooltip == 0)
        {
            _statusTooltip = 0;
            _lastStatusTooltipText = null;
            return;
        }

        _statusTooltip = tooltip;
        _lastStatusTooltipText = initialText;
    }

    private void DestroyStatusTooltip()
    {
        if (_statusTooltip != 0 && IsWindow(_statusTooltip))
        {
            _ = DestroyWindow(_statusTooltip);
        }

        _statusTooltip = 0;
        _lastStatusTooltipText = null;
    }

    private void UpdateStatusTooltipRect(int clientWidth, int clientHeight, int statusTop)
    {
        _ = UpdateStatusTooltipToolRect(
            _statusTooltip,
            _window,
            ComputeStatusBarTooltipRect(clientWidth, clientHeight, statusTop, _fullscreen || _miniPlayer));
    }

    private void SyncStatusTooltip(nint window)
    {
        if (_statusTooltip == 0 || window == 0 || !IsWindow(_statusTooltip))
        {
            return;
        }

        var text = LibMpvPlaybackStatusBarFormatter.FormatTooltipText(
            string.IsNullOrWhiteSpace(_options.StatusLabel) ? _options.Title : _options.StatusLabel,
            Volatile.Read(ref _channelStatus),
            Volatile.Read(ref _lastVideoStats));
        if (string.Equals(text, _lastStatusTooltipText, StringComparison.Ordinal))
        {
            return;
        }

        if (UpdateStatusTooltipTipText(_statusTooltip, window, text))
        {
            _lastStatusTooltipText = text;
        }
    }

    private bool TryHandleStatusBarClockClick(nint window, nint lParam)
    {
        if (_fullscreen || _miniPlayer || !GetClientRect(window, out var client))
        {
            return false;
        }

        var channelStatus = Volatile.Read(ref _channelStatus);
        if (channelStatus?.Uptime is null)
        {
            return false;
        }

        var layout = GetCurrentLayout(client.Right - client.Left, client.Bottom - client.Top);
        var clockRect = ComputeStatusBarClockRect(client.Right - client.Left, client.Bottom - client.Top, layout.StatusBarTop);
        var x = unchecked((short)(lParam.ToInt64() & 0xFFFF));
        var y = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
        if (x < clockRect.Left || x >= clockRect.Right || y < clockRect.Top || y >= clockRect.Bottom)
        {
            return false;
        }

        var nextShowClock = !Volatile.Read(ref _statusBarShowClock);
        Volatile.Write(ref _statusBarShowClock, nextShowClock);
        UpdateSavedWindowState(s => s with { StatusBarShowClock = nextShowClock });
        OsdMessageRequested?.Invoke(nextShowClock ? "時間表示: 現在時刻" : "時間表示: 配信経過時間", 1500);
        _ = InvalidateRect(window, 0, false);
        return true;
    }
}
