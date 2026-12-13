using System.Runtime.InteropServices;
using PeerCast.Nova.Playback.Bbs;
using static PeerCast.Nova.Windows.Win32WindowNativeMethods;

namespace PeerCast.Nova.Windows;

internal sealed class LibMpvPlaybackBbsPopup : IDisposable
{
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
    private const int CursorHand = 32649;
    private const uint TrackMouseEventLeaveFlag = 0x00000002;

    private const uint WindowMessagePaint = 0x000F;
    private const uint WindowMessageEraseBkgnd = 0x0014;
    private const uint WindowMessageMouseMove = 0x0200;
    private const uint WindowMessageLeftButtonUp = 0x0202;
    private const uint WindowMessageRightButtonUp = 0x0205;
    private const uint WindowMessageMouseWheel = 0x020A;
    private const uint WindowMessageMouseLeave = 0x02A3;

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
    private bool _isLightTheme;
    private LibMpvPlaybackBbsThemePalette _palette;
    private nint _backgroundBrush;
    private nint _borderBrush;
    private nint _separatorBrush;
    private nint _scrollbarTrackBrush;
    private nint _scrollbarThumbBrush;
    private nint _hoverHeaderBrush;
    private nint _previewBackgroundBrush;
    private nint _previewBorderBrush;
    private readonly nint _arrowCursor;
    private readonly nint _handCursor;
    private readonly List<RenderedPostHitRegion> _hitRegions = [];
    private IReadOnlyList<BbsPost> _allPosts = [];
    private Dictionary<int, BbsPost> _allPostsByNumber = [];
    private BbsNgFilter _ngFilter = BbsNgFilter.Empty;
    private IReadOnlyList<BbsPost> _posts = [];
    private string? _emptyMessage;
    private int? _hoveredPostNumber;
    private IReadOnlyList<BbsPost>? _previewPosts;
    private bool _previewPinned;
    private bool _trackingMouseLeave;
    private int _scrollOffsetFromBottom;
    private bool _hasBounds;
    private int _lastX;
    private int _lastY;
    private int _lastWidth;
    private int _lastHeight;
    private bool _visible;
    private bool _disposed;

    public LibMpvPlaybackBbsPopup(nint instance, nint ownerWindow, bool embedded = false, bool isLightTheme = false)
    {
        _instance = instance;
        _ownerWindow = ownerWindow;
        _embedded = embedded;
        _isLightTheme = isLightTheme;
        _palette = LibMpvPlaybackBbsThemePalette.For(isLightTheme);
        _className = embedded
            ? $"PeerCastNovaBbsSidePanel-{Guid.NewGuid():N}"
            : $"PeerCastNovaBbsPopup-{Guid.NewGuid():N}";
        _windowProcedure = ProcessWindowMessage;

        _backgroundBrush = CreateSolidBrush(_palette.Background);
        _borderBrush = CreateSolidBrush(_palette.Border);
        _separatorBrush = CreateSolidBrush(_palette.Separator);
        _scrollbarTrackBrush = CreateSolidBrush(_palette.ScrollbarTrack);
        _scrollbarThumbBrush = CreateSolidBrush(_palette.ScrollbarThumb);
        _hoverHeaderBrush = CreateSolidBrush(_palette.HoverHeader);
        _previewBackgroundBrush = CreateSolidBrush(_palette.PreviewBackground);
        _previewBorderBrush = CreateSolidBrush(_palette.PreviewBorder);
        _arrowCursor = LoadCursorW(0, (nint)CursorArrow);
        _handCursor = LoadCursorW(0, (nint)CursorHand);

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

    public event Action<BbsPost?>? ContextMenuRequested;

    public event Action<BbsPost>? PostQuoteRequested;

    public event Action<string>? UrlOpenRequested;

    public bool IsVisible => _visible && _window != 0;

    internal bool IsLightTheme => _isLightTheme;

    public nint Handle => _window;

    internal bool HasScrollbarTrackBrush => _scrollbarTrackBrush != 0;

    internal bool HasScrollbarThumbBrush => _scrollbarThumbBrush != 0;

    internal bool HasLiveGdiBrushes =>
        _backgroundBrush != 0 ||
        _borderBrush != 0 ||
        _separatorBrush != 0 ||
        _scrollbarTrackBrush != 0 ||
        _scrollbarThumbBrush != 0 ||
        _hoverHeaderBrush != 0 ||
        _previewBackgroundBrush != 0 ||
        _previewBorderBrush != 0;

    public void SetLightTheme(bool isLightTheme)
    {
        if (_disposed || _isLightTheme == isLightTheme)
        {
            return;
        }

        var nextPalette = LibMpvPlaybackBbsThemePalette.For(isLightTheme);
        var nextBackground = CreateSolidBrush(nextPalette.Background);
        var nextBorder = CreateSolidBrush(nextPalette.Border);
        var nextSeparator = CreateSolidBrush(nextPalette.Separator);
        var nextScrollbarTrack = CreateSolidBrush(nextPalette.ScrollbarTrack);
        var nextScrollbarThumb = CreateSolidBrush(nextPalette.ScrollbarThumb);
        var nextHoverHeader = CreateSolidBrush(nextPalette.HoverHeader);
        var nextPreviewBackground = CreateSolidBrush(nextPalette.PreviewBackground);
        var nextPreviewBorder = CreateSolidBrush(nextPalette.PreviewBorder);

        if (OperatingSystem.IsWindows() &&
            (nextBackground == 0 ||
             nextBorder == 0 ||
             nextSeparator == 0 ||
             nextScrollbarTrack == 0 ||
             nextScrollbarThumb == 0 ||
             nextHoverHeader == 0 ||
             nextPreviewBackground == 0 ||
             nextPreviewBorder == 0))
        {
            DeleteBrush(ref nextBackground);
            DeleteBrush(ref nextBorder);
            DeleteBrush(ref nextSeparator);
            DeleteBrush(ref nextScrollbarTrack);
            DeleteBrush(ref nextScrollbarThumb);
            DeleteBrush(ref nextHoverHeader);
            DeleteBrush(ref nextPreviewBackground);
            DeleteBrush(ref nextPreviewBorder);
            return;
        }

        DeleteBrush(ref _backgroundBrush);
        DeleteBrush(ref _borderBrush);
        DeleteBrush(ref _separatorBrush);
        DeleteBrush(ref _scrollbarTrackBrush);
        DeleteBrush(ref _scrollbarThumbBrush);
        DeleteBrush(ref _hoverHeaderBrush);
        DeleteBrush(ref _previewBackgroundBrush);
        DeleteBrush(ref _previewBorderBrush);

        _backgroundBrush = nextBackground;
        _borderBrush = nextBorder;
        _separatorBrush = nextSeparator;
        _scrollbarTrackBrush = nextScrollbarTrack;
        _scrollbarThumbBrush = nextScrollbarThumb;
        _hoverHeaderBrush = nextHoverHeader;
        _previewBackgroundBrush = nextPreviewBackground;
        _previewBorderBrush = nextPreviewBorder;
        _isLightTheme = isLightTheme;
        _palette = nextPalette;

        if (_window != 0 && IsWindow(_window))
        {
            _ = InvalidateRect(_window, 0, true);
        }
    }

    public void UpdatePosts(IReadOnlyList<BbsPost> posts, string? emptyMessage) =>
        UpdatePosts(posts, BbsNgFilter.Empty, emptyMessage);

    public void UpdatePosts(IReadOnlyList<BbsPost> posts, BbsNgFilter ngFilter, string? emptyMessage)
    {
        var effectiveFilter = ngFilter ?? BbsNgFilter.Empty;
        var filteredPosts = effectiveFilter.FilterPosts(posts, out var hiddenCount);
        var effectiveEmptyMessage = filteredPosts.Count == 0 && hiddenCount > 0 && string.IsNullOrWhiteSpace(emptyMessage)
            ? $"表示できるレスがありません（NG 設定により {hiddenCount} 件非表示）。"
            : emptyMessage;

        var filterChanged = !ReferenceEquals(_ngFilter, effectiveFilter);
        var rawChanged = HasPostsChanged(_allPosts, _emptyMessage, posts, effectiveEmptyMessage);
        if (!filterChanged && !rawChanged && !HasPostsChanged(_posts, _emptyMessage, filteredPosts, effectiveEmptyMessage))
        {
            return;
        }

        _allPosts = posts;
        _ngFilter = effectiveFilter;
        var byNumber = new Dictionary<int, BbsPost>(posts.Count);
        for (var i = 0; i < posts.Count; i++)
        {
            byNumber[posts[i].Number] = posts[i];
        }

        _allPostsByNumber = byNumber;

        var previousPosts = _posts;
        var appendedToSameThread = previousPosts.Count > 0 &&
            filteredPosts.Count > previousPosts.Count &&
            previousPosts[0].Number == filteredPosts[0].Number &&
            string.Equals(previousPosts[0].Body, filteredPosts[0].Body, StringComparison.Ordinal);

        _posts = filteredPosts;
        _emptyMessage = effectiveEmptyMessage;

        if (appendedToSameThread)
        {
            _scrollOffsetFromBottom = AdjustScrollOffsetForPostUpdate(
                _scrollOffsetFromBottom,
                previousPosts.Count,
                filteredPosts.Count);
        }
        else if (filteredPosts.Count < previousPosts.Count ||
                 (previousPosts.Count > 0 && filteredPosts.Count > 0 &&
                  (previousPosts[0].Number != filteredPosts[0].Number ||
                   !string.Equals(previousPosts[0].Body, filteredPosts[0].Body, StringComparison.Ordinal))))
        {
            // スレッド切替またはフィルタ変化時は最新位置・プレビュー状態をリセットする。
            _scrollOffsetFromBottom = 0;
            _previewPosts = null;
            _previewPinned = false;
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

    public void ShowAnchorPreview(BbsPost sourcePost)
    {
        var anchors = BbsPostTextAnalyzer.ExtractAnchorNumbers(sourcePost.Body);
        var resolved = ResolveAnchorPreviewPosts(anchors, _allPostsByNumber, _ngFilter);
        if (resolved.Count == 0)
        {
            return;
        }

        _previewPosts = resolved;
        _previewPinned = true;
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
        _hoveredPostNumber = null;
        _previewPosts = null;
        _previewPinned = false;
        _trackingMouseLeave = false;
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
        DeleteBrush(ref _hoverHeaderBrush);
        DeleteBrush(ref _previewBackgroundBrush);
        DeleteBrush(ref _previewBorderBrush);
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

            case WindowMessageMouseMove:
                HandleMouseMove(window, lParam);
                return 0;

            case WindowMessageMouseLeave:
                HandleMouseLeave(window);
                return 0;

            case WindowMessageLeftButtonUp:
                HandleLeftButtonUp(window, lParam);
                return 0;

            case WindowMessageRightButtonUp:
                var (rx, ry) = DecodeClientPoint(lParam);
                var hitPost = TryHitTestPost(_hitRegions, rx, ry, out var hitRegion, out _)
                    ? hitRegion.Post
                    : null;
                ContextMenuRequested?.Invoke(hitPost);
                if (_embedded)
                {
                    RightClicked?.Invoke();
                }

                return 0;

            default:
                return DefWindowProcW(window, message, wParam, lParam);
        }
    }

    private void HandleMouseMove(nint window, nint lParam)
    {
        if (!_trackingMouseLeave)
        {
            var track = new TrackMouseEventData
            {
                Size = (uint)Marshal.SizeOf<TrackMouseEventData>(),
                Flags = TrackMouseEventLeaveFlag,
                Window = window,
                HoverTime = 0,
            };
            _trackingMouseLeave = TrackMouseEvent(ref track);
        }

        var (x, y) = DecodeClientPoint(lParam);
        var hit = TryHitTestPost(_hitRegions, x, y, out var region, out var onHeader);
        var nextHoverNumber = hit ? region.Post.Number : (int?)null;

        var interactive = hit &&
            (onHeader ||
             BbsPostTextAnalyzer.ExtractAnchorNumbers(region.Post.Body, maxCount: 1).Count > 0 ||
             BbsPostTextAnalyzer.ExtractWebUrls(region.Post.Body, maxCount: 1).Count > 0);
        var cursor = interactive ? _handCursor : _arrowCursor;
        if (cursor != 0)
        {
            _ = SetCursor(cursor);
        }

        if (nextHoverNumber == _hoveredPostNumber)
        {
            return;
        }

        _hoveredPostNumber = nextHoverNumber;
        if (!_previewPinned)
        {
            if (hit)
            {
                var anchors = BbsPostTextAnalyzer.ExtractAnchorNumbers(region.Post.Body);
                var resolved = ResolveAnchorPreviewPosts(anchors, _allPostsByNumber, _ngFilter);
                _previewPosts = resolved.Count > 0 ? resolved : null;
            }
            else
            {
                _previewPosts = null;
            }
        }

        _ = InvalidateRect(window, 0, false);
    }

    private void HandleMouseLeave(nint window)
    {
        _trackingMouseLeave = false;
        var changed = _hoveredPostNumber is not null;
        _hoveredPostNumber = null;
        if (!_previewPinned && _previewPosts is not null)
        {
            _previewPosts = null;
            changed = true;
        }

        if (changed)
        {
            _ = InvalidateRect(window, 0, false);
        }
    }

    private void HandleLeftButtonUp(nint window, nint lParam)
    {
        if (_previewPinned)
        {
            _previewPinned = false;
            _previewPosts = null;
            _ = InvalidateRect(window, 0, false);
            return;
        }

        var (x, y) = DecodeClientPoint(lParam);
        if (!TryHitTestPost(_hitRegions, x, y, out var region, out var onHeader))
        {
            return;
        }

        if (onHeader)
        {
            PostQuoteRequested?.Invoke(region.Post);
            return;
        }

        var anchors = BbsPostTextAnalyzer.ExtractAnchorNumbers(region.Post.Body);
        if (anchors.Count > 0)
        {
            var resolved = ResolveAnchorPreviewPosts(anchors, _allPostsByNumber, _ngFilter);
            if (resolved.Count > 0)
            {
                _previewPosts = resolved;
                _previewPinned = true;
                _ = InvalidateRect(window, 0, false);
                return;
            }
        }

        var urls = BbsPostTextAnalyzer.ExtractWebUrls(region.Post.Body, maxCount: 1);
        if (urls.Count > 0)
        {
            UrlOpenRequested?.Invoke(urls[0]);
            return;
        }

        PostQuoteRequested?.Invoke(region.Post);
    }

    private static (int X, int Y) DecodeClientPoint(nint lParam)
    {
        var value = lParam.ToInt64();
        var x = unchecked((short)(value & 0xFFFF));
        var y = unchecked((short)((value >> 16) & 0xFFFF));
        return (x, y);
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
        _hitRegions.Clear();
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
                _ = SetTextColor(hdc, _palette.HeaderMeta);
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
                if (_hoveredPostNumber == post.Number && _hoverHeaderBrush != 0)
                {
                    var highlightRect = headerRect;
                    _ = FillRect(hdc, ref highlightRect, _hoverHeaderBrush);
                }

                _ = SetTextColor(hdc, _palette.HeaderName);
                _ = DrawTextW(hdc, header, header.Length, ref headerRect, DrawTextSingleLineEllipsis);

                var bodyTop = clampedTop + headerHeight + HeaderGap;
                var bodyRect = new WindowRectangle
                {
                    Left = PaddingX + 6,
                    Top = bodyTop,
                    Right = client.Right - PaddingX,
                    Bottom = Math.Max(bodyTop, bottomY - PostGap),
                };
                if (bodyTop < bottomY)
                {
                    var drawBodyRect = bodyRect;
                    _ = SetTextColor(hdc, _palette.Body);
                    _ = DrawTextW(hdc, body, body.Length, ref drawBodyRect, DrawTextWrap);
                }

                var blockRect = new WindowRectangle
                {
                    Left = PaddingX,
                    Top = clampedTop,
                    Right = client.Right - PaddingX,
                    Bottom = bottomY,
                };
                _hitRegions.Add(new RenderedPostHitRegion(post, blockRect, headerRect, bodyRect));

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
            DrawAnchorPreviewOverlay(hdc, client);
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

    private void DrawAnchorPreviewOverlay(nint hdc, WindowRectangle client)
    {
        if (_previewPosts is not { Count: > 0 } previewPosts)
        {
            return;
        }

        var boxWidth = (client.Right - client.Left) - (PaddingX * 2);
        var maxHeight = Math.Max(60, ((client.Bottom - client.Top) / 2));
        if (boxWidth < 80)
        {
            return;
        }

        var innerWidth = Math.Max(40, boxWidth - 16);
        var title = _previewPinned ? "アンカー参照（クリックで閉じる）" : "アンカー参照";
        var titleMeasure = new WindowRectangle { Left = 0, Top = 0, Right = innerWidth, Bottom = 0 };
        var titleHeight = Math.Max(14, DrawTextW(hdc, title, title.Length, ref titleMeasure, DrawTextCalcWrap));

        var totalHeight = 8 + titleHeight + 4;
        var entries = new List<(string Header, string Body, int HeaderHeight, int BodyHeight)>(previewPosts.Count);
        for (var i = 0; i < previewPosts.Count; i++)
        {
            var post = previewPosts[i];
            var header = post.FormatHeader();
            var body = string.IsNullOrWhiteSpace(post.Body) ? " " : post.Body;
            var headerMeasure = new WindowRectangle { Left = 0, Top = 0, Right = innerWidth, Bottom = 0 };
            var bodyMeasure = new WindowRectangle { Left = 0, Top = 0, Right = innerWidth, Bottom = 0 };
            var hh = Math.Max(14, DrawTextW(hdc, header, header.Length, ref headerMeasure, DrawTextCalcWrap));
            var bh = Math.Max(14, DrawTextW(hdc, body, body.Length, ref bodyMeasure, DrawTextCalcWrap));
            var entryHeight = hh + HeaderGap + bh + 4;
            if (totalHeight + entryHeight > maxHeight && entries.Count > 0)
            {
                break;
            }

            totalHeight += entryHeight;
            entries.Add((header, body, hh, bh));
        }

        var cardRect = new WindowRectangle
        {
            Left = PaddingX,
            Top = PaddingY,
            Right = client.Right - PaddingX,
            Bottom = Math.Min(client.Bottom - PaddingY, PaddingY + totalHeight + 4),
        };
        if (_previewBackgroundBrush != 0)
        {
            _ = FillRect(hdc, ref cardRect, _previewBackgroundBrush);
        }

        if (_previewBorderBrush != 0)
        {
            _ = FrameRect(hdc, ref cardRect, _previewBorderBrush);
        }

        var y = cardRect.Top + 6;
        var titleRect = new WindowRectangle
        {
            Left = cardRect.Left + 8,
            Top = y,
            Right = cardRect.Right - 8,
            Bottom = Math.Min(cardRect.Bottom - 4, y + titleHeight),
        };
        _ = SetTextColor(hdc, _palette.HeaderMeta);
        _ = DrawTextW(hdc, title, title.Length, ref titleRect, DrawTextSingleLineEllipsis);
        y += titleHeight + 4;

        for (var i = 0; i < entries.Count && y < cardRect.Bottom - 6; i++)
        {
            var entry = entries[i];
            var headerRect = new WindowRectangle
            {
                Left = cardRect.Left + 8,
                Top = y,
                Right = cardRect.Right - 8,
                Bottom = Math.Min(cardRect.Bottom - 4, y + entry.HeaderHeight),
            };
            _ = SetTextColor(hdc, _palette.HeaderName);
            _ = DrawTextW(hdc, entry.Header, entry.Header.Length, ref headerRect, DrawTextSingleLineEllipsis);
            y += entry.HeaderHeight + HeaderGap;

            if (y >= cardRect.Bottom - 4)
            {
                break;
            }

            var bodyRect = new WindowRectangle
            {
                Left = cardRect.Left + 12,
                Top = y,
                Right = cardRect.Right - 8,
                Bottom = Math.Min(cardRect.Bottom - 4, y + entry.BodyHeight),
            };
            _ = SetTextColor(hdc, _palette.Body);
            _ = DrawTextW(hdc, entry.Body, entry.Body.Length, ref bodyRect, DrawTextWrap);
            y += entry.BodyHeight + 4;
        }
    }

    internal readonly record struct RenderedPostHitRegion(
        BbsPost Post,
        WindowRectangle BlockRect,
        WindowRectangle HeaderRect,
        WindowRectangle BodyRect);

    internal static bool TryHitTestPost(
        IReadOnlyList<RenderedPostHitRegion> regions,
        int x,
        int y,
        out RenderedPostHitRegion region,
        out bool onHeader)
    {
        for (var i = 0; i < regions.Count; i++)
        {
            var candidate = regions[i];
            if (x >= candidate.BlockRect.Left &&
                x <= candidate.BlockRect.Right &&
                y >= candidate.BlockRect.Top &&
                y <= candidate.BlockRect.Bottom)
            {
                region = candidate;
                onHeader = y <= candidate.HeaderRect.Bottom;
                return true;
            }
        }

        region = default;
        onHeader = false;
        return false;
    }

    internal static IReadOnlyList<BbsPost> ResolveAnchorPreviewPosts(
        IReadOnlyList<int> anchorNumbers,
        IReadOnlyDictionary<int, BbsPost> allPostsByNumber,
        BbsNgFilter ngFilter,
        int maxCount = 3)
    {
        if (anchorNumbers.Count == 0 || allPostsByNumber.Count == 0 || maxCount <= 0)
        {
            return [];
        }

        var results = new List<BbsPost>(Math.Min(anchorNumbers.Count, maxCount));
        for (var i = 0; i < anchorNumbers.Count; i++)
        {
            if (!allPostsByNumber.TryGetValue(anchorNumbers[i], out var target))
            {
                continue;
            }

            results.Add(ngFilter.IsBlocked(target)
                ? target with { Name = "NG", Mail = string.Empty, Id = string.Empty, Body = "(NG 設定により非表示)" }
                : target);
            if (results.Count >= maxCount)
            {
                break;
            }
        }

        return results;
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
