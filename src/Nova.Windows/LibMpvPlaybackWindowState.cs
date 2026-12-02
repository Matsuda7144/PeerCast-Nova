namespace PeerCast.Nova.Windows;

internal sealed record LibMpvPlaybackWindowState(
    int? Left = null,
    int? Top = null,
    int VideoWidth = 960,
    int VideoHeight = 540,
    int Volume = LibMpvPlaybackAudioState.MaxVolume,
    bool Muted = false,
    bool AlwaysOnTop = false,
    bool Borderless = false,
    bool BbsUseSage = true,
    bool AutoResizeTo100PercentOnStart = false,
    bool MouseGesturesEnabled = true,
    LibMpvRightWheelAction RightWheelAction = LibMpvRightWheelAction.WindowScale,
    LibMpvMouseGestureAction MiddleClickAction = LibMpvMouseGestureAction.ToggleMute,
    Dictionary<string, string>? MouseGestureBindings = null,
    bool BbsCommentOverlayEnabled = true)
{
    public const int MinVideoWidth = 160;
    public const int MinVideoHeight = 90;
    public const int MaxVideoWidth = 7680;
    public const int MaxVideoHeight = 4320;
    public const int DefaultSnapDistance = 12;

    public static int[] ScalePresets { get; } = [25, 50, 75, 100, 125, 150, 200];

    public static LibMpvPlaybackWindowState Default { get; } = new();

    public LibMpvPlaybackAudioState AudioState => new LibMpvPlaybackAudioState(Volume, Muted).Normalized();

    public LibMpvPlaybackWindowState Normalized() => this with
    {
        VideoWidth = Math.Clamp(VideoWidth, MinVideoWidth, MaxVideoWidth),
        VideoHeight = Math.Clamp(VideoHeight, MinVideoHeight, MaxVideoHeight),
        Volume = LibMpvPlaybackAudioState.ClampVolume(Volume),
        RightWheelAction = Enum.IsDefined(RightWheelAction)
            ? RightWheelAction
            : LibMpvRightWheelAction.WindowScale,
        MiddleClickAction = Enum.IsDefined(MiddleClickAction)
            ? MiddleClickAction
            : LibMpvMouseGestureAction.ToggleMute,
        MouseGestureBindings = LibMpvMouseGestureCatalog.NormalizeOverrides(MouseGestureBindings),
    };

    public bool Equals(LibMpvPlaybackWindowState? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return Left == other.Left &&
               Top == other.Top &&
               VideoWidth == other.VideoWidth &&
               VideoHeight == other.VideoHeight &&
               Volume == other.Volume &&
               Muted == other.Muted &&
               AlwaysOnTop == other.AlwaysOnTop &&
               Borderless == other.Borderless &&
               BbsUseSage == other.BbsUseSage &&
               AutoResizeTo100PercentOnStart == other.AutoResizeTo100PercentOnStart &&
               MouseGesturesEnabled == other.MouseGesturesEnabled &&
               RightWheelAction == other.RightWheelAction &&
               MiddleClickAction == other.MiddleClickAction &&
               AreBindingsEqual(MouseGestureBindings, other.MouseGestureBindings) &&
               BbsCommentOverlayEnabled == other.BbsCommentOverlayEnabled;
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Left);
        hash.Add(Top);
        hash.Add(VideoWidth);
        hash.Add(VideoHeight);
        hash.Add(Volume);
        hash.Add(Muted);
        hash.Add(AlwaysOnTop);
        hash.Add(Borderless);
        hash.Add(BbsUseSage);
        hash.Add(AutoResizeTo100PercentOnStart);
        hash.Add(MouseGesturesEnabled);
        hash.Add(RightWheelAction);
        hash.Add(MiddleClickAction);
        hash.Add(BbsCommentOverlayEnabled);
        if (MouseGestureBindings is not null)
        {
            foreach (var pair in MouseGestureBindings.OrderBy(static entry => entry.Key, StringComparer.Ordinal))
            {
                hash.Add(pair.Key, StringComparer.Ordinal);
                hash.Add(pair.Value, StringComparer.Ordinal);
            }
        }

        return hash.ToHashCode();
    }

    private static bool AreBindingsEqual(
        Dictionary<string, string>? left,
        Dictionary<string, string>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null || left.Count != right.Count)
        {
            return false;
        }

        foreach (var (key, value) in left)
        {
            if (!right.TryGetValue(key, out var otherValue) ||
                !string.Equals(value, otherValue, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    public static (int Width, int Height) StepVideoSize(
        int currentWidth,
        int currentHeight,
        int nativeWidth,
        int nativeHeight,
        int stepNotches,
        int stepPercent = 10)
    {
        var baseWidth = Math.Clamp(currentWidth > 0 ? currentWidth : 960, MinVideoWidth, MaxVideoWidth);
        var baseHeight = Math.Clamp(currentHeight > 0 ? currentHeight : 540, MinVideoHeight, MaxVideoHeight);
        if (stepNotches == 0)
        {
            return (baseWidth, baseHeight);
        }

        var ratio = nativeWidth > 0 && nativeHeight > 0
            ? (double)nativeWidth / nativeHeight
            : (double)baseWidth / baseHeight;
        var factor = Math.Pow(1.0 + (Math.Clamp(stepPercent, 1, 50) / 100.0), stepNotches);
        var nextWidth = Math.Clamp((int)Math.Round(baseWidth * factor), MinVideoWidth, MaxVideoWidth);
        var nextHeight = Math.Clamp((int)Math.Round(nextWidth / ratio), MinVideoHeight, MaxVideoHeight);
        return (nextWidth, nextHeight);
    }

    public static (int Width, int Height) ScaleVideoSize(int nativeWidth, int nativeHeight, int scalePercent)
    {
        var baseWidth = nativeWidth > 0 ? nativeWidth : 960;
        var baseHeight = nativeHeight > 0 ? nativeHeight : 540;
        var clampedScale = Math.Clamp(scalePercent, 25, 400);
        var width = Math.Clamp((int)Math.Round(baseWidth * clampedScale / 100.0), MinVideoWidth, MaxVideoWidth);
        var height = Math.Clamp((int)Math.Round(baseHeight * clampedScale / 100.0), MinVideoHeight, MaxVideoHeight);
        return (width, height);
    }

    public static (int Left, int Top) SnapToWorkArea(
        int left,
        int top,
        int width,
        int height,
        int workLeft,
        int workTop,
        int workRight,
        int workBottom,
        int snapDistance = DefaultSnapDistance)
    {
        var snappedLeft = left;
        var snappedTop = top;

        if (Math.Abs(left - workLeft) <= snapDistance)
        {
            snappedLeft = workLeft;
        }
        else if (Math.Abs((left + width) - workRight) <= snapDistance)
        {
            snappedLeft = workRight - width;
        }

        if (Math.Abs(top - workTop) <= snapDistance)
        {
            snappedTop = workTop;
        }
        else if (Math.Abs((top + height) - workBottom) <= snapDistance)
        {
            snappedTop = workBottom - height;
        }

        return (snappedLeft, snappedTop);
    }
}
