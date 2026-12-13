using System.Runtime.InteropServices;
using PeerCast.Nova.Playback.Bbs;
using static PeerCast.Nova.Windows.Win32WindowNativeMethods;

namespace PeerCast.Nova.Windows;

internal sealed partial class LibMpvPlaybackBbsPopup : IDisposable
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

    private static void DeleteBrush(ref nint brush)
    {
        if (brush != 0)
        {
            _ = DeleteObject(brush);
            brush = 0;
        }
    }
}
