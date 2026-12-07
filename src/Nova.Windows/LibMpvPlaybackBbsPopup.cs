using System.Runtime.InteropServices;
using PeerCast.Nova.Playback.Bbs;
using static PeerCast.Nova.Windows.Win32WindowNativeMethods;

namespace PeerCast.Nova.Windows;

internal sealed class LibMpvPlaybackBbsPopup : IDisposable
{
    private const int ColorBackground = 0x002B1D0B;
    private const int ColorBorder = 0x006D4920;
    private const int ColorSeparator = 0x00463016;
    private const int ColorHeaderName = 0x00FFBF00;
    private const int ColorHeaderMeta = 0x00CBB69A;
    private const int ColorBody = 0x00FFF7EC;
    internal const int ColorScrollbarTrack = 0x00382613;
    internal const int ColorScrollbarThumb = 0x00664D2E;

    private const int ScrollbarWidth = 4;
    private const int ScrollbarRightInset = 2;
    internal const int MinimumScrollbarThumbHeight = 24;

    private const uint CopyRasterOp = 0x00CC0020; // SRCCOPY
    private const int DefaultPostsPerNotch = 2;

    private const uint WindowStylePopup = 0x80000000; // WS_POPUP
    private const uint WindowStyleChild = 0x44000000; // WS_CHILD | WS_CLIPSIBLINGS
    private const uint ExStylePopupLayered = 0x08080080; // WS_EX_NOACTIVATE | WS_EX_LAYERED | WS_EX_TOOLWINDOW
    private const uint LayeredAlphaFlag = 0x00000002; // LWA_ALPHA
    private const byte PopupOpacity = 236;

    private const int ShowNoActivate = 4; // SW_SHOWNOACTIVATE
    private const int HideWindow = 0; // SW_HIDE
    private const int BkModeTransparent = 1;
    private const int StockDefaultGuiFont = 17;
    private const int CursorArrow = 32512;

    private const uint WindowMessagePaint = 0x000F;
    private const uint WindowMessageEraseBkgnd = 0x0014;
    private const uint WindowMessageRightButtonUp = 0x0205;
    private const uint WindowMessageMouseWheel = 0x020A;

    private const uint DrawTextCalcWrap = 0x00000C10; // DT_CALCRECT | DT_WORDBREAK | DT_NOPREFIX
    private const uint DrawTextWrap = 0x00000810; // DT_WORDBREAK | DT_NOPREFIX
    private const uint DrawTextSingleLineEllipsis = 0x00008820; // DT_SINGLELINE | DT_NOPREFIX | DT_END_ELLIPSIS

    private const int PaddingX = 10;
    private const int PaddingY = 6;
    private const int PostGap = 4;
    private const int HeaderGap = 2;

    private readonly nint _instance;
    private readonly nint _ownerWindow;
    private readonly bool _embedded;
    private readonly string _className;
    private readonly WindowProcedure _windowProcedure;
    private ushort _classAtom;
    private nint _window;
    private nint _backgroundBrush;
    private nint _borderBrush;
    private nint _separatorBrush;
    private nint _scrollbarTrackBrush;
    private nint _scrollbarThumbBrush;
    private IReadOnlyList<BbsPost> _posts = [];
    private string? _emptyMessage;
    private int _scrollOffsetFromBottom;
    private bool _hasBounds;
    private int _lastX;
    private int _lastY;
    private int _lastWidth;
    private int _lastHeight;
    private bool _visible;
    private bool _disposed;

    public LibMpvPlaybackBbsPopup(nint instance, nint ownerWindow, bool embedded = false)
    {
        _instance = instance;
        _ownerWindow = ownerWindow;
        _embedded = embedded;
        _className = embedded
            ? $"PeerCastNovaBbsSidePanel-{Guid.NewGuid():N}"
            : $"PeerCastNovaBbsPopup-{Guid.NewGuid():N}";
        _windowProcedure = ProcessWindowMessage;

        _backgroundBrush = CreateSolidBrush(ColorBackground);
        _borderBrush = CreateSolidBrush(ColorBorder);
        _separatorBrush = CreateSolidBrush(ColorSeparator);
        _scrollbarTrackBrush = CreateSolidBrush(ColorScrollbarTrack);
        _scrollbarThumbBrush = CreateSolidBrush(ColorScrollbarThumb);

        var windowClass = new WindowClassEx
        {
            Size = (uint)Marshal.SizeOf<WindowClassEx>(),
            WindowProcedure = Marshal.GetFunctionPointerForDelegate(_windowProcedure),
            Instance = instance,
            Cursor = LoadCursorW(0, (nint)CursorArrow),
            BackgroundBrush = _backgroundBrush,
            ClassName = _className,
        };
        _classAtom = RegisterClassExW(ref windowClass);
        if (_classAtom == 0)
        {
            return;
        }

        _window = CreateWindowExW(
            embedded ? 0u : ExStylePopupLayered,
            _className,
            string.Empty,
            embedded ? WindowStyleChild : WindowStylePopup,
            0,
            0,
            420,
            320,
            ownerWindow,
            0,
            instance,
            0);
        if (_window != 0 && !embedded)
        {
            _ = SetLayeredWindowAttributes(_window, 0, PopupOpacity, LayeredAlphaFlag);
        }
    }

    public event Action? RightClicked;

    public bool IsVisible => _visible && _window != 0;

    public nint Handle => _window;

    internal bool HasScrollbarTrackBrush => _scrollbarTrackBrush != 0;

    internal bool HasScrollbarThumbBrush => _scrollbarThumbBrush != 0;

    internal bool HasLiveGdiBrushes =>
        _backgroundBrush != 0 ||
        _borderBrush != 0 ||
        _separatorBrush != 0 ||
        _scrollbarTrackBrush != 0 ||
        _scrollbarThumbBrush != 0;

    public void UpdatePosts(IReadOnlyList<BbsPost> posts, string? emptyMessage)
    {
        if (!HasPostsChanged(_posts, _emptyMessage, posts, emptyMessage))
        {
            return;
        }

        var previousPosts = _posts;
        var appendedToSameThread = previousPosts.Count > 0 &&
            posts.Count > previousPosts.Count &&
            previousPosts[0].Number == posts[0].Number &&
            string.Equals(previousPosts[0].Body, posts[0].Body, StringComparison.Ordinal);

        _posts = posts;
        _emptyMessage = emptyMessage;

        if (appendedToSameThread)
        {
            _scrollOffsetFromBottom = AdjustScrollOffsetForPostUpdate(
                _scrollOffsetFromBottom,
                previousPosts.Count,
                posts.Count);
        }
        else if (posts.Count < previousPosts.Count ||
                 (previousPosts.Count > 0 && posts.Count > 0 &&
                  (previousPosts[0].Number != posts[0].Number ||
                   !string.Equals(previousPosts[0].Body, posts[0].Body, StringComparison.Ordinal))))
        {
            // スレッド切替時は最新位置に戻す。
            _scrollOffsetFromBottom = 0;
        }
        else
        {
            var maxOffset = Math.Max(0, _posts.Count - 1);
            if (_scrollOffsetFromBottom > maxOffset)
            {
                _scrollOffsetFromBottom = maxOffset;
            }
        }

        if (_visible && _window != 0)
        {
            _ = InvalidateRect(_window, 0, false);
        }
    }

    public void ShowAbove(int anchorScreenLeft, int anchorScreenTop, int anchorWidth, int videoHeight)
    {
        if (_disposed || _window == 0 || _embedded)
        {
            return;
        }

        var popupWidth = Math.Clamp((int)(anchorWidth * 0.58), 340, Math.Max(340, Math.Min(680, anchorWidth - 16)));
        var popupHeight = Math.Clamp((int)(videoHeight * 0.78), 180, Math.Max(180, Math.Min(560, videoHeight - 8)));
        var x = anchorScreenLeft + ((anchorWidth - popupWidth) / 2);
        var y = anchorScreenTop - popupHeight;

        var boundsChanged = HasBoundsChanged(
            _hasBounds,
            _lastX,
            _lastY,
            _lastWidth,
            _lastHeight,
            x,
            y,
            popupWidth,
            popupHeight);
        var wasVisible = _visible;

        if (boundsChanged)
        {
            _lastX = x;
            _lastY = y;
            _lastWidth = popupWidth;
            _lastHeight = popupHeight;
            _hasBounds = true;
            _ = MoveWindow(_window, x, y, popupWidth, popupHeight, false);
        }

        if (!wasVisible)
        {
            _scrollOffsetFromBottom = 0;
            _visible = true;
            _ = ShowWindow(_window, ShowNoActivate);
        }

        // 既に同位置・同サイズで表示中なら再描画せず、ホバー移動時のチラつきを防ぐ。
        if (!wasVisible || boundsChanged)
        {
            _ = InvalidateRect(_window, 0, false);
        }
    }

    public void SetEmbeddedBounds(int x, int y, int width, int height, bool visible)
    {
        if (_disposed || _window == 0 || !_embedded)
        {
            return;
        }

        if (!visible || width <= 0 || height <= 0)
        {
            Hide();
            return;
        }

        var boundsChanged = HasBoundsChanged(
            _hasBounds,
            _lastX,
            _lastY,
            _lastWidth,
            _lastHeight,
            x,
            y,
            width,
            height);
        var wasVisible = _visible;

        if (boundsChanged)
        {
            _lastX = x;
            _lastY = y;
            _lastWidth = width;
            _lastHeight = height;
            _hasBounds = true;
            _ = MoveWindow(_window, x, y, width, height, true);
        }

        if (!wasVisible)
        {
            _scrollOffsetFromBottom = 0;
            _visible = true;
            _ = ShowWindow(_window, ShowNoActivate);
        }

        if (!wasVisible || boundsChanged)
        {
            _ = InvalidateRect(_window, 0, false);
        }
    }

    public void Hide()
    {
        if (!_visible || _window == 0)
        {
            return;
        }

        _visible = false;
        _ = ShowWindow(_window, HideWindow);
    }

    public void ScrollByNotches(int notches)
    {
        if (notches == 0)
        {
            return;
        }

        var delta = unchecked((short)Math.Clamp(notches * 120, short.MinValue, short.MaxValue));
        ScrollByWheelDelta(delta);
    }

    public void ScrollByWheelDelta(short wheelDelta)
    {
        var next = ComputeNextScrollOffset(_scrollOffsetFromBottom, _posts.Count, wheelDelta);
        if (next != _scrollOffsetFromBottom)
        {
            _scrollOffsetFromBottom = next;
            if (_visible && _window != 0)
            {
                _ = InvalidateRect(_window, 0, false);
            }
        }
    }

    public bool ContainsScreenPoint(int screenX, int screenY)
    {
        if (!_visible || _window == 0 || !GetWindowRect(_window, out var rect))
        {
            return false;
        }

        return screenX >= rect.Left && screenX <= rect.Right &&
               screenY >= rect.Top && screenY <= rect.Bottom;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _visible = false;

        if (_window != 0 && IsWindow(_window))
        {
            _ = DestroyWindow(_window);
        }

        _window = 0;

        if (_classAtom != 0)
        {
            _ = UnregisterClassW(_className, _instance);
            _classAtom = 0;
        }

        DeleteBrush(ref _backgroundBrush);
        DeleteBrush(ref _borderBrush);
        DeleteBrush(ref _separatorBrush);
        DeleteBrush(ref _scrollbarTrackBrush);
        DeleteBrush(ref _scrollbarThumbBrush);
    }

    private nint ProcessWindowMessage(nint window, uint message, nuint wParam, nint lParam)
    {
        switch (message)
        {
            case WindowMessageEraseBkgnd:
                return 1;

            case WindowMessagePaint:
                Paint(window);
                return 0;

            case WindowMessageMouseWheel:
                var delta = unchecked((short)((wParam >> 16) & 0xFFFF));
                ScrollByWheelDelta(delta);
                return 0;

            case WindowMessageRightButtonUp when _embedded:
                RightClicked?.Invoke();
                return 0;

            default:
                return DefWindowProcW(window, message, wParam, lParam);
        }
    }

    private void Paint(nint window)
    {
        var hdc = BeginPaint(window, out var paint);
        try
        {
            if (hdc == 0 || !GetClientRect(window, out var client))
            {
                return;
            }

            var width = client.Right - client.Left;
            var height = client.Bottom - client.Top;
            if (width <= 0 || height <= 0)
            {
                return;
            }

            var memoryDc = CreateCompatibleDC(hdc);
            if (memoryDc != 0)
            {
                var bitmap = CreateCompatibleBitmap(hdc, width, height);
                if (bitmap != 0)
                {
                    var previousBitmap = SelectObject(memoryDc, bitmap);
                    try
                    {
                        PaintContent(memoryDc, client);
                        _ = BitBlt(hdc, 0, 0, width, height, memoryDc, 0, 0, CopyRasterOp);
                        return;
                    }
                    finally
                    {
                        if (previousBitmap != 0)
                        {
                            _ = SelectObject(memoryDc, previousBitmap);
                        }

                        _ = DeleteObject(bitmap);
                        _ = DeleteDC(memoryDc);
                    }
                }

                _ = DeleteDC(memoryDc);
            }

            PaintContent(hdc, client);
        }
        finally
        {
            _ = EndPaint(window, ref paint);
        }
    }

    private void PaintContent(nint hdc, WindowRectangle client)
    {
        if (_backgroundBrush != 0)
        {
            _ = FillRect(hdc, ref client, _backgroundBrush);
        }

        if (_borderBrush != 0)
        {
            _ = FrameRect(hdc, ref client, _borderBrush);
        }

        var font = GetStockObject(StockDefaultGuiFont);
        var previousFont = font != 0 ? SelectObject(hdc, font) : 0;
        try
        {
            _ = SetBkMode(hdc, BkModeTransparent);
            var contentWidth = Math.Max(40, (client.Right - client.Left) - (PaddingX * 2));
            if (_posts.Count == 0)
            {
                var text = string.IsNullOrWhiteSpace(_emptyMessage) ? "レスはまだありません。" : _emptyMessage;
                var emptyRect = new WindowRectangle
                {
                    Left = PaddingX,
                    Top = PaddingY,
                    Right = client.Right - PaddingX,
                    Bottom = client.Bottom - PaddingY,
                };
                _ = SetTextColor(hdc, ColorHeaderMeta);
                _ = DrawTextW(hdc, text, text.Length, ref emptyRect, DrawTextWrap);
                return;
            }

            // Draw posts from bottom to top so the newest post sits directly above the thread bar.
            var bottomY = client.Bottom - PaddingY;
            var startIndex = Math.Clamp(_posts.Count - 1 - _scrollOffsetFromBottom, 0, _posts.Count - 1);

            for (var index = startIndex; index >= 0 && bottomY > PaddingY; index--)
            {
                var post = _posts[index];
                var header = post.FormatHeader();
                var body = string.IsNullOrWhiteSpace(post.Body) ? " " : post.Body;

                var headerMeasure = new WindowRectangle { Left = 0, Top = 0, Right = contentWidth, Bottom = 0 };
                var headerHeight = Math.Max(14, DrawTextW(hdc, header, header.Length, ref headerMeasure, DrawTextCalcWrap));

                var bodyMeasure = new WindowRectangle { Left = 0, Top = 0, Right = contentWidth, Bottom = 0 };
                var bodyHeight = Math.Max(14, DrawTextW(hdc, body, body.Length, ref bodyMeasure, DrawTextCalcWrap));

                var blockHeight = headerHeight + HeaderGap + bodyHeight + PostGap;
                var blockTop = bottomY - blockHeight;
                if (blockTop < PaddingY && index < startIndex)
                {
                    break;
                }

                var clampedTop = Math.Max(PaddingY, blockTop);
                var headerRect = new WindowRectangle
                {
                    Left = PaddingX,
                    Top = clampedTop,
                    Right = client.Right - PaddingX,
                    Bottom = Math.Min(bottomY, clampedTop + headerHeight),
                };
                _ = SetTextColor(hdc, ColorHeaderName);
                _ = DrawTextW(hdc, header, header.Length, ref headerRect, DrawTextSingleLineEllipsis);

                var bodyTop = clampedTop + headerHeight + HeaderGap;
                if (bodyTop < bottomY)
                {
                    var bodyRect = new WindowRectangle
                    {
                        Left = PaddingX + 6,
                        Top = bodyTop,
                        Right = client.Right - PaddingX,
                        Bottom = bottomY - PostGap,
                    };
                    _ = SetTextColor(hdc, ColorBody);
                    _ = DrawTextW(hdc, body, body.Length, ref bodyRect, DrawTextWrap);
                }

                if (_separatorBrush != 0 && clampedTop > PaddingY + 2)
                {
                    var sepRect = new WindowRectangle
                    {
                        Left = PaddingX,
                        Top = clampedTop - 2,
                        Right = client.Right - PaddingX,
                        Bottom = clampedTop - 1,
                    };
                    _ = FillRect(hdc, ref sepRect, _separatorBrush);
                }

                bottomY = clampedTop - 4;
            }

            DrawScrollbar(hdc, client);
        }
        finally
        {
            if (previousFont != 0)
            {
                _ = SelectObject(hdc, previousFont);
            }
        }
    }

    private void DrawScrollbar(nint hdc, WindowRectangle client)
    {
        if (!TryComputeScrollbarGeometry(
                client.Right,
                client.Bottom,
                _posts.Count,
                _scrollOffsetFromBottom,
                out var scrollbar))
        {
            return;
        }

        var trackRect = new WindowRectangle
        {
            Left = scrollbar.Left,
            Top = scrollbar.TrackTop,
            Right = scrollbar.Right,
            Bottom = scrollbar.TrackBottom,
        };
        if (_scrollbarTrackBrush != 0)
        {
            _ = FillRect(hdc, ref trackRect, _scrollbarTrackBrush);
        }

        var thumbRect = new WindowRectangle
        {
            Left = scrollbar.Left,
            Top = scrollbar.ThumbTop,
            Right = scrollbar.Right,
            Bottom = scrollbar.ThumbBottom,
        };
        if (_scrollbarThumbBrush != 0)
        {
            _ = FillRect(hdc, ref thumbRect, _scrollbarThumbBrush);
        }
    }

    internal readonly record struct ScrollbarGeometry(
        int Left,
        int TrackTop,
        int Right,
        int TrackBottom,
        int ThumbTop,
        int ThumbBottom);

    internal static bool TryComputeScrollbarGeometry(
        int clientRight,
        int clientBottom,
        int postCount,
        int scrollOffsetFromBottom,
        out ScrollbarGeometry geometry)
    {
        var trackTop = PaddingY;
        var trackBottom = clientBottom - PaddingY;
        var trackHeight = trackBottom - trackTop;
        if (postCount <= 1 ||
            trackHeight < MinimumScrollbarThumbHeight ||
            clientRight < ScrollbarRightInset + ScrollbarWidth)
        {
            geometry = default;
            return false;
        }

        var thumbHeight = Math.Clamp(trackHeight / Math.Max(2, postCount / 6), MinimumScrollbarThumbHeight, trackHeight);
        var maxOffset = Math.Max(1, postCount - 1);
        var ratio = (double)Math.Clamp(scrollOffsetFromBottom, 0, maxOffset) / maxOffset;
        var maxThumbTravel = Math.Max(0, trackHeight - thumbHeight);
        var thumbTop = trackBottom - thumbHeight - (int)Math.Round(ratio * maxThumbTravel);
        var right = clientRight - ScrollbarRightInset;
        var left = right - ScrollbarWidth;

        geometry = new(left, trackTop, right, trackBottom, thumbTop, thumbTop + thumbHeight);
        return true;
    }

    internal static bool HasBoundsChanged(
        bool hasBounds,
        int prevX,
        int prevY,
        int prevWidth,
        int prevHeight,
        int nextX,
        int nextY,
        int nextWidth,
        int nextHeight) =>
        !hasBounds ||
        prevX != nextX ||
        prevY != nextY ||
        prevWidth != nextWidth ||
        prevHeight != nextHeight;

    internal static int ComputeNextScrollOffset(
        int currentOffset,
        int postCount,
        int wheelDelta,
        int postsPerNotch = DefaultPostsPerNotch)
    {
        var maxOffset = Math.Max(0, postCount - 1);
        var clampedCurrent = Math.Clamp(currentOffset, 0, maxOffset);
        if (postCount <= 1 || wheelDelta == 0)
        {
            return clampedCurrent;
        }

        var notches = wheelDelta / 120;
        if (notches == 0)
        {
            notches = wheelDelta > 0 ? 1 : -1;
        }

        // 上方向（正）は過去レスへ、下方向（負）は最新レスへ移動する。
        return Math.Clamp(clampedCurrent + (notches * postsPerNotch), 0, maxOffset);
    }

    internal static int AdjustScrollOffsetForPostUpdate(int currentOffset, int previousCount, int nextCount)
    {
        if (nextCount <= 1 || currentOffset <= 0)
        {
            return 0;
        }

        var added = nextCount > previousCount ? nextCount - previousCount : 0;
        return Math.Clamp(currentOffset + added, 0, nextCount - 1);
    }

    internal static bool HasPostsChanged(
        IReadOnlyList<BbsPost> previous,
        string? previousEmptyMessage,
        IReadOnlyList<BbsPost> next,
        string? nextEmptyMessage)
    {
        if (!string.Equals(previousEmptyMessage, nextEmptyMessage, StringComparison.Ordinal))
        {
            return true;
        }

        if (previous.Count != next.Count)
        {
            return true;
        }

        if (previous.Count == 0)
        {
            return false;
        }

        return !PostEquals(previous[0], next[0]) ||
               !PostEquals(previous[^1], next[^1]);
    }

    private static bool PostEquals(BbsPost left, BbsPost right) =>
        left.Number == right.Number &&
        string.Equals(left.Name, right.Name, StringComparison.Ordinal) &&
        string.Equals(left.Timestamp, right.Timestamp, StringComparison.Ordinal) &&
        string.Equals(left.Body, right.Body, StringComparison.Ordinal);

    private static void DeleteBrush(ref nint brush)
    {
        if (brush != 0)
        {
            _ = DeleteObject(brush);
            brush = 0;
        }
    }
}
