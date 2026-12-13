using PeerCast.Nova.Playback.Bbs;
using static PeerCast.Nova.Windows.Win32WindowNativeMethods;

namespace PeerCast.Nova.Windows;

internal sealed partial class LibMpvPlaybackBbsPopup
{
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
}
