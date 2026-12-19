using PeerCast.Nova.Playback.Bbs;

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
    bool BbsCommentOverlayEnabled = true,
    bool PerChannelVolumeEnabled = true,
    LibMpvLoudnessNormalizationMode LoudnessNormalization = LibMpvLoudnessNormalizationMode.Off,
    Dictionary<string, int>? ChannelVolumes = null,
    bool BbsSidePanelEnabled = false,
    int BbsSidePanelWidth = LibMpvPlaybackWindowState.DefaultBbsSidePanelWidth,
    int? MiniPlayerLeft = null,
    int? MiniPlayerTop = null,
    int MiniPlayerWidth = LibMpvPlaybackWindowState.DefaultMiniPlayerWidth,
    int MiniPlayerHeight = LibMpvPlaybackWindowState.DefaultMiniPlayerHeight,
    List<string>? BbsNgWords = null,
    List<string>? BbsNgIds = null,
    LibMpvHardwareDecodeMode HardwareDecodeMode = LibMpvHardwareDecodeMode.AutoSafe,
    string? ScreenshotOutputDirectory = null,
    bool ExclusiveAudioFocusEnabled = false,
    bool StatusBarShowClock = false)
{
    public const int MinVideoWidth = 160;
    public const int MinVideoHeight = 90;
    public const int MaxVideoWidth = 7680;
    public const int MaxVideoHeight = 4320;
    public const int DefaultSnapDistance = 12;
    public const int MaxChannelVolumeEntries = 256;
    public const int MaxChannelVolumeKeyLength = 200;
    public const int MinBbsSidePanelWidth = 240;
    public const int MaxBbsSidePanelWidth = 640;
    public const int DefaultBbsSidePanelWidth = 340;
    public const int MinMiniPlayerWidth = 240;
    public const int MinMiniPlayerHeight = 135;
    public const int MaxMiniPlayerWidth = 1280;
    public const int MaxMiniPlayerHeight = 720;
    public const int DefaultMiniPlayerWidth = 400;
    public const int DefaultMiniPlayerHeight = 225;
    public const int MiniPlayerEdgeMargin = 16;

    public static int[] ScalePresets { get; } = [25, 50, 75, 100, 125, 150, 200];

    public static LibMpvPlaybackWindowState Default { get; } = new();

    public LibMpvPlaybackAudioState AudioState => new LibMpvPlaybackAudioState(Volume, Muted).Normalized();

    public int RememberedChannelVolumeCount => ChannelVolumes?.Count ?? 0;

    public static string? NormalizeChannelVolumeKey(string? channelName)
    {
        if (string.IsNullOrWhiteSpace(channelName))
        {
            return null;
        }

        var trimmed = channelName.Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxChannelVolumeKeyLength)
        {
            return null;
        }

        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch))
            {
                return null;
            }
        }

        return trimmed.ToLowerInvariant();
    }

    public static Dictionary<string, int>? NormalizeChannelVolumes(IReadOnlyDictionary<string, int>? volumes)
    {
        if (volumes is null || volumes.Count == 0)
        {
            return null;
        }

        var normalized = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (rawKey, rawValue) in volumes)
        {
            var key = NormalizeChannelVolumeKey(rawKey);
            if (key is null)
            {
                continue;
            }

            normalized.Remove(key);
            normalized.Add(key, LibMpvPlaybackAudioState.ClampVolume(rawValue));
        }

        if (normalized.Count == 0)
        {
            return null;
        }

        if (normalized.Count > MaxChannelVolumeEntries)
        {
            var removeCount = normalized.Count - MaxChannelVolumeEntries;
            var keysToRemove = normalized.Keys.Take(removeCount).ToArray();
            foreach (var key in keysToRemove)
            {
                normalized.Remove(key);
            }
        }

        return normalized;
    }

    public bool TryGetChannelVolume(string? channelName, out int volume)
    {
        var key = NormalizeChannelVolumeKey(channelName);
        if (key is not null &&
            ChannelVolumes is { Count: > 0 } volumes &&
            volumes.TryGetValue(key, out var stored))
        {
            volume = LibMpvPlaybackAudioState.ClampVolume(stored);
            return true;
        }

        volume = 0;
        return false;
    }

    public LibMpvPlaybackAudioState ResolveInitialAudioState(string? channelName, out bool restoredFromChannelMemory)
    {
        if (PerChannelVolumeEnabled && TryGetChannelVolume(channelName, out var channelVolume))
        {
            restoredFromChannelMemory = true;
            return new LibMpvPlaybackAudioState(channelVolume, AudioState.Muted).Normalized();
        }

        restoredFromChannelMemory = false;
        return AudioState;
    }

    public LibMpvPlaybackWindowState WithChannelVolume(string? channelName, int volume)
    {
        var key = NormalizeChannelVolumeKey(channelName);
        if (key is null)
        {
            return this;
        }

        var next = new Dictionary<string, int>(StringComparer.Ordinal);
        if (ChannelVolumes is { Count: > 0 } existing)
        {
            foreach (var (existingKey, existingValue) in existing)
            {
                if (string.Equals(existingKey, key, StringComparison.Ordinal))
                {
                    continue;
                }

                next.Add(existingKey, existingValue);
            }
        }

        next.Add(key, LibMpvPlaybackAudioState.ClampVolume(volume));
        if (next.Count > MaxChannelVolumeEntries)
        {
            var trimCount = next.Count - MaxChannelVolumeEntries;
            var trimmed = new Dictionary<string, int>(MaxChannelVolumeEntries, StringComparer.Ordinal);
            var index = 0;
            foreach (var (k, v) in next)
            {
                if (index++ < trimCount)
                {
                    continue;
                }

                trimmed.Add(k, v);
            }

            next = trimmed;
        }

        return this with { ChannelVolumes = next };
    }

    public LibMpvPlaybackWindowState WithoutChannelVolume(string? channelName)
    {
        var key = NormalizeChannelVolumeKey(channelName);
        if (key is null || ChannelVolumes is null || !ChannelVolumes.ContainsKey(key))
        {
            return this;
        }

        var next = new Dictionary<string, int>(ChannelVolumes, StringComparer.Ordinal);
        next.Remove(key);
        return this with { ChannelVolumes = next.Count == 0 ? null : next };
    }

    public LibMpvPlaybackWindowState WithoutAllChannelVolumes() =>
        ChannelVolumes is null or { Count: 0 } ? this : this with { ChannelVolumes = null };

    public BbsNgFilter CreateBbsNgFilter() => BbsNgFilter.Create(BbsNgWords, BbsNgIds);

    public LibMpvPlaybackWindowState WithAddedBbsNgWord(string? word)
    {
        var normalized = BbsNgFilter.NormalizeEntry(word);
        if (normalized is null)
        {
            return this;
        }

        var next = BbsNgWords is { Count: > 0 } ? new List<string>(BbsNgWords) : [];
        next.RemoveAll(existing => string.Equals(existing, normalized, StringComparison.OrdinalIgnoreCase));
        next.Add(normalized);
        return this with { BbsNgWords = BbsNgFilter.NormalizeList(next, ignoreCase: true) };
    }

    public LibMpvPlaybackWindowState WithoutBbsNgWord(string? word)
    {
        var normalized = BbsNgFilter.NormalizeEntry(word);
        if (normalized is null || BbsNgWords is null or { Count: 0 })
        {
            return this;
        }

        var next = new List<string>(BbsNgWords);
        if (next.RemoveAll(existing => string.Equals(existing, normalized, StringComparison.OrdinalIgnoreCase)) == 0)
        {
            return this;
        }

        return this with { BbsNgWords = BbsNgFilter.NormalizeList(next, ignoreCase: true) };
    }

    public LibMpvPlaybackWindowState WithAddedBbsNgId(string? id)
    {
        var normalized = BbsNgFilter.NormalizeEntry(id);
        if (normalized is null || string.Equals(normalized, "???", StringComparison.Ordinal))
        {
            return this;
        }

        var next = BbsNgIds is { Count: > 0 } ? new List<string>(BbsNgIds) : [];
        next.RemoveAll(existing => string.Equals(existing, normalized, StringComparison.Ordinal));
        next.Add(normalized);
        return this with { BbsNgIds = BbsNgFilter.NormalizeList(next, ignoreCase: false) };
    }

    public LibMpvPlaybackWindowState WithoutBbsNgId(string? id)
    {
        var normalized = BbsNgFilter.NormalizeEntry(id);
        if (normalized is null || BbsNgIds is null or { Count: 0 })
        {
            return this;
        }

        var next = new List<string>(BbsNgIds);
        if (next.RemoveAll(existing => string.Equals(existing, normalized, StringComparison.Ordinal)) == 0)
        {
            return this;
        }

        return this with { BbsNgIds = BbsNgFilter.NormalizeList(next, ignoreCase: false) };
    }

    public LibMpvPlaybackWindowState WithoutAllBbsNgRules() =>
        BbsNgWords is null or { Count: 0 } && BbsNgIds is null or { Count: 0 }
            ? this
            : this with { BbsNgWords = null, BbsNgIds = null };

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
        LoudnessNormalization = Enum.IsDefined(LoudnessNormalization)
            ? LoudnessNormalization
            : LibMpvLoudnessNormalizationMode.Off,
        ChannelVolumes = NormalizeChannelVolumes(ChannelVolumes),
        BbsSidePanelWidth = Math.Clamp(BbsSidePanelWidth, MinBbsSidePanelWidth, MaxBbsSidePanelWidth),
        MiniPlayerWidth = Math.Clamp(MiniPlayerWidth, MinMiniPlayerWidth, MaxMiniPlayerWidth),
        MiniPlayerHeight = Math.Clamp(MiniPlayerHeight, MinMiniPlayerHeight, MaxMiniPlayerHeight),
        BbsNgWords = BbsNgFilter.NormalizeList(BbsNgWords, ignoreCase: true),
        BbsNgIds = BbsNgFilter.NormalizeList(BbsNgIds, ignoreCase: false),
        HardwareDecodeMode = LibMpvHardwareDecodeModes.Normalize(HardwareDecodeMode),
        ScreenshotOutputDirectory = LibMpvScreenshotPaths.NormalizeCustomDirectory(ScreenshotOutputDirectory),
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
               BbsCommentOverlayEnabled == other.BbsCommentOverlayEnabled &&
               PerChannelVolumeEnabled == other.PerChannelVolumeEnabled &&
               LoudnessNormalization == other.LoudnessNormalization &&
               AreChannelVolumesEqual(ChannelVolumes, other.ChannelVolumes) &&
               BbsSidePanelEnabled == other.BbsSidePanelEnabled &&
               BbsSidePanelWidth == other.BbsSidePanelWidth &&
               MiniPlayerLeft == other.MiniPlayerLeft &&
               MiniPlayerTop == other.MiniPlayerTop &&
               MiniPlayerWidth == other.MiniPlayerWidth &&
               MiniPlayerHeight == other.MiniPlayerHeight &&
               AreStringListsEqual(BbsNgWords, other.BbsNgWords, StringComparison.OrdinalIgnoreCase) &&
               AreStringListsEqual(BbsNgIds, other.BbsNgIds, StringComparison.Ordinal) &&
               HardwareDecodeMode == other.HardwareDecodeMode &&
               string.Equals(ScreenshotOutputDirectory, other.ScreenshotOutputDirectory, StringComparison.OrdinalIgnoreCase) &&
               ExclusiveAudioFocusEnabled == other.ExclusiveAudioFocusEnabled &&
               StatusBarShowClock == other.StatusBarShowClock;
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
        hash.Add(PerChannelVolumeEnabled);
        hash.Add(LoudnessNormalization);
        hash.Add(BbsSidePanelEnabled);
        hash.Add(BbsSidePanelWidth);
        hash.Add(MiniPlayerLeft);
        hash.Add(MiniPlayerTop);
        hash.Add(MiniPlayerWidth);
        hash.Add(MiniPlayerHeight);
        hash.Add(HardwareDecodeMode);
        hash.Add(ScreenshotOutputDirectory, StringComparer.OrdinalIgnoreCase);
        hash.Add(ExclusiveAudioFocusEnabled);
        hash.Add(StatusBarShowClock);
        if (MouseGestureBindings is not null)
        {
            foreach (var pair in MouseGestureBindings.OrderBy(static entry => entry.Key, StringComparer.Ordinal))
            {
                hash.Add(pair.Key, StringComparer.Ordinal);
                hash.Add(pair.Value, StringComparer.Ordinal);
            }
        }

        if (ChannelVolumes is not null)
        {
            foreach (var pair in ChannelVolumes.OrderBy(static entry => entry.Key, StringComparer.Ordinal))
            {
                hash.Add(pair.Key, StringComparer.Ordinal);
                hash.Add(pair.Value);
            }
        }

        if (BbsNgWords is not null)
        {
            foreach (var word in BbsNgWords)
            {
                hash.Add(word, StringComparer.OrdinalIgnoreCase);
            }
        }

        if (BbsNgIds is not null)
        {
            foreach (var id in BbsNgIds)
            {
                hash.Add(id, StringComparer.Ordinal);
            }
        }

        return hash.ToHashCode();
    }

    private static bool AreChannelVolumesEqual(
        Dictionary<string, int>? left,
        Dictionary<string, int>? right)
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
            if (!right.TryGetValue(key, out var otherValue) || value != otherValue)
            {
                return false;
            }
        }

        return true;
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

    private static bool AreStringListsEqual(
        List<string>? left,
        List<string>? right,
        StringComparison comparison)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null || left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i], right[i], comparison))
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

    public static (int Left, int Top, int Width, int Height) ComputeMiniPlayerBounds(
        int? savedLeft,
        int? savedTop,
        int savedWidth,
        int savedHeight,
        int workLeft,
        int workTop,
        int workRight,
        int workBottom,
        bool savedPositionVisibleOnAnyMonitor = false)
    {
        var workWidth = Math.Max(MinMiniPlayerWidth, workRight - workLeft);
        var workHeight = Math.Max(MinMiniPlayerHeight, workBottom - workTop);
        var width = Math.Min(workWidth, Math.Clamp(savedWidth > 0 ? savedWidth : DefaultMiniPlayerWidth, MinMiniPlayerWidth, MaxMiniPlayerWidth));
        var height = Math.Min(workHeight, Math.Clamp(savedHeight > 0 ? savedHeight : DefaultMiniPlayerHeight, MinMiniPlayerHeight, MaxMiniPlayerHeight));

        if (savedLeft is { } left && savedTop is { } top)
        {
            if (savedPositionVisibleOnAnyMonitor)
            {
                return (left, top, width, height);
            }

            if (left + width > workLeft && left < workRight && top + height > workTop && top < workBottom)
            {
                var clampedLeft = Math.Clamp(left, workLeft, Math.Max(workLeft, workRight - width));
                var clampedTop = Math.Clamp(top, workTop, Math.Max(workTop, workBottom - height));
                return (clampedLeft, clampedTop, width, height);
            }
        }

        var defaultLeft = Math.Max(workLeft, workRight - width - MiniPlayerEdgeMargin);
        var defaultTop = Math.Max(workTop, workBottom - height - MiniPlayerEdgeMargin);
        return (defaultLeft, defaultTop, width, height);
    }
}
