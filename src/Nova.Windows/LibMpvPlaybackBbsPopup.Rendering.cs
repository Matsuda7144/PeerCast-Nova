using System.Runtime.InteropServices;
using PeerCast.Nova.Playback.Bbs;
using static PeerCast.Nova.Windows.Win32WindowNativeMethods;

namespace PeerCast.Nova.Windows;

internal sealed partial class LibMpvPlaybackBbsPopup
{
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
}
