using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;

namespace PeerCast.Nova.Windows;

internal enum LibMpvMouseGestureDirection
{
    Up,
    Down,
    Left,
    Right,
}

internal enum LibMpvMouseGestureAction
{
    None = 0,
    VolumeUp = 1,
    VolumeDown = 2,
    ToggleMute = 3,
    SeekBack5 = 4,
    SeekForward5 = 5,
    TogglePause = 6,
    Reload = 7,
    ToggleFullscreen = 8,
    ToggleBorderless = 9,
    ToggleAlwaysOnTop = 10,
    Screenshot = 11,
    Scale100 = 12,
    Minimize = 13,
    Close = 14,
    FocusBbsInput = 15,
    ToggleMiniPlayer = 16,
}

internal enum LibMpvRightWheelAction
{
    WindowScale = 0,
    Seek = 1,
    Volume = 2,
    None = 3,
}

internal readonly record struct LibMpvMouseGestureCompletion(
    bool SuppressContextMenu,
    string Sequence);

internal static class LibMpvMouseGestureCatalog
{
    internal static IReadOnlyDictionary<string, LibMpvMouseGestureAction> DefaultBindings { get; } =
        new ReadOnlyDictionary<string, LibMpvMouseGestureAction>(
            new Dictionary<string, LibMpvMouseGestureAction>(StringComparer.Ordinal)
            {
                ["U"] = LibMpvMouseGestureAction.VolumeUp,
                ["D"] = LibMpvMouseGestureAction.VolumeDown,
                ["L"] = LibMpvMouseGestureAction.SeekBack5,
                ["R"] = LibMpvMouseGestureAction.SeekForward5,
                ["UD"] = LibMpvMouseGestureAction.Reload,
                ["DU"] = LibMpvMouseGestureAction.TogglePause,
                ["DR"] = LibMpvMouseGestureAction.Close,
                ["DL"] = LibMpvMouseGestureAction.ToggleMute,
                ["UR"] = LibMpvMouseGestureAction.ToggleFullscreen,
                ["UL"] = LibMpvMouseGestureAction.ToggleBorderless,
                ["RU"] = LibMpvMouseGestureAction.ToggleAlwaysOnTop,
                ["RD"] = LibMpvMouseGestureAction.Screenshot,
                ["LU"] = LibMpvMouseGestureAction.Scale100,
                ["LD"] = LibMpvMouseGestureAction.Minimize,
            });

    internal static IReadOnlyList<LibMpvRightWheelAction> RightWheelOptions { get; } =
    [
        LibMpvRightWheelAction.WindowScale,
        LibMpvRightWheelAction.Seek,
        LibMpvRightWheelAction.Volume,
        LibMpvRightWheelAction.None,
    ];

    internal static IReadOnlyList<LibMpvMouseGestureAction> MiddleClickOptions { get; } =
    [
        LibMpvMouseGestureAction.ToggleMute,
        LibMpvMouseGestureAction.TogglePause,
        LibMpvMouseGestureAction.Scale100,
        LibMpvMouseGestureAction.ToggleFullscreen,
        LibMpvMouseGestureAction.ToggleBorderless,
        LibMpvMouseGestureAction.ToggleMiniPlayer,
        LibMpvMouseGestureAction.ToggleAlwaysOnTop,
        LibMpvMouseGestureAction.FocusBbsInput,
        LibMpvMouseGestureAction.None,
    ];

    private static readonly string[] OrderedHelpSequences =
    [
        "U", "D", "L", "R",
        "UD", "DU", "DR", "DL",
        "UR", "UL", "RU", "RD",
        "LU", "LD",
    ];

    public static string? NormalizeSequence(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var builder = new StringBuilder(LibMpvMouseGestureTracker.MaxSteps);
        char? previous = null;
        foreach (var ch in raw.Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                continue;
            }

            var normalized = ch switch
            {
                'U' or 'u' or '↑' => 'U',
                'D' or 'd' or '↓' => 'D',
                'L' or 'l' or '←' => 'L',
                'R' or 'r' or '→' => 'R',
                _ => '\0',
            };

            if (normalized == '\0')
            {
                return null;
            }

            if (previous == normalized)
            {
                continue;
            }

            if (builder.Length >= LibMpvMouseGestureTracker.MaxSteps)
            {
                return null;
            }

            builder.Append(normalized);
            previous = normalized;
        }

        return builder.Length > 0 ? builder.ToString() : null;
    }

    public static string FormatArrows(string? sequence)
    {
        if (string.IsNullOrEmpty(sequence))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(sequence.Length);
        foreach (var ch in sequence)
        {
            builder.Append(ch switch
            {
                'U' or 'u' or '↑' => '↑',
                'D' or 'd' or '↓' => '↓',
                'L' or 'l' or '←' => '←',
                'R' or 'r' or '→' => '→',
                _ => ch,
            });
        }

        return builder.ToString();
    }

    public static LibMpvMouseGestureAction ResolveAction(
        string? sequence,
        IReadOnlyDictionary<string, string>? overrides)
    {
        var normalized = NormalizeSequence(sequence);
        if (normalized is null)
        {
            return LibMpvMouseGestureAction.None;
        }

        if (overrides is not null && overrides.TryGetValue(normalized, out var customName) &&
            Enum.TryParse<LibMpvMouseGestureAction>(customName, ignoreCase: true, out var customAction) &&
            Enum.IsDefined(customAction))
        {
            return customAction;
        }

        return DefaultBindings.TryGetValue(normalized, out var defaultAction)
            ? defaultAction
            : LibMpvMouseGestureAction.None;
    }

    public static Dictionary<string, string>? NormalizeOverrides(IReadOnlyDictionary<string, string>? raw)
    {
        if (raw is null || raw.Count == 0)
        {
            return null;
        }

        var normalized = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in raw)
        {
            var seq = NormalizeSequence(key);
            if (seq is null || string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            if (!Enum.TryParse<LibMpvMouseGestureAction>(value.Trim(), ignoreCase: true, out var action) ||
                !Enum.IsDefined(action))
            {
                continue;
            }

            normalized[seq] = action.ToString();
        }

        return normalized.Count == 0 ? null : normalized;
    }

    public static string GetActionLabel(LibMpvMouseGestureAction action) => action switch
    {
        LibMpvMouseGestureAction.VolumeUp => "音量を上げる (+10%)",
        LibMpvMouseGestureAction.VolumeDown => "音量を下げる (-10%)",
        LibMpvMouseGestureAction.ToggleMute => "ミュート切替",
        LibMpvMouseGestureAction.SeekBack5 => "5秒戻す",
        LibMpvMouseGestureAction.SeekForward5 => "5秒進める",
        LibMpvMouseGestureAction.TogglePause => "再生 / 一時停止",
        LibMpvMouseGestureAction.Reload => "再読込",
        LibMpvMouseGestureAction.ToggleFullscreen => "フルスクリーン切替",
        LibMpvMouseGestureAction.ToggleBorderless => "枠なし表示切替",
        LibMpvMouseGestureAction.ToggleMiniPlayer => "ミニプレイヤー切替",
        LibMpvMouseGestureAction.ToggleAlwaysOnTop => "最前面に固定切替",
        LibMpvMouseGestureAction.Screenshot => "スナップショット保存",
        LibMpvMouseGestureAction.Scale100 => "倍率 100%",
        LibMpvMouseGestureAction.Minimize => "最小化",
        LibMpvMouseGestureAction.Close => "プレイヤーを閉じる",
        LibMpvMouseGestureAction.FocusBbsInput => "BBS 書き込み欄へフォーカス",
        _ => "なし",
    };

    public static string GetRightWheelLabel(LibMpvRightWheelAction action) => action switch
    {
        LibMpvRightWheelAction.WindowScale => "ウィンドウ拡大 / 縮小 (±10%)",
        LibMpvRightWheelAction.Seek => "シーク (±5秒)",
        LibMpvRightWheelAction.Volume => "音量変更 (±5%)",
        _ => "なし",
    };

    public static string FormatOsdPreview(string sequence, LibMpvMouseGestureAction action)
    {
        var arrows = FormatArrows(sequence);
        if (string.IsNullOrEmpty(arrows))
        {
            return string.Empty;
        }

        return action == LibMpvMouseGestureAction.None
            ? $"ジェスチャー: {arrows}"
            : $"ジェスチャー: {arrows}  {GetActionLabel(action)}";
    }

    public static string FormatHelpText(
        bool enabled,
        LibMpvRightWheelAction rightWheelAction,
        LibMpvMouseGestureAction middleClickAction,
        IReadOnlyDictionary<string, string>? overrides)
    {
        var builder = new StringBuilder();
        builder.AppendLine(CultureInfo.InvariantCulture, $"右ドラッグ マウスジェスチャー: {(enabled ? "有効" : "無効")}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"右クリック + ホイール: {GetRightWheelLabel(rightWheelAction)}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"ミドルクリック: {GetActionLabel(middleClickAction)}");
        builder.AppendLine();
        builder.AppendLine("【割り当て一覧（映像エリア上で右ドラッグ）】");

        var displayed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var seq in OrderedHelpSequences)
        {
            _ = displayed.Add(seq);
            var action = ResolveAction(seq, overrides);
            builder.AppendLine(CultureInfo.InvariantCulture, $"  {FormatArrows(seq),-4} : {GetActionLabel(action)}");
        }

        if (overrides is not null)
        {
            foreach (var seq in overrides.Keys.OrderBy(static k => k, StringComparer.Ordinal))
            {
                if (displayed.Contains(seq))
                {
                    continue;
                }

                var action = ResolveAction(seq, overrides);
                builder.AppendLine(CultureInfo.InvariantCulture, $"  {FormatArrows(seq),-4} : {GetActionLabel(action)}");
            }
        }

        builder.AppendLine();
        builder.Append("※ ドラッグ中に Esc キーを押すとジェスチャーをキャンセルできます。");
        return builder.ToString();
    }
}

internal sealed class LibMpvMouseGestureTracker
{
    public const int DefaultStrokeThreshold = 28;
    public const int MaxSteps = 6;

    private readonly int _strokeThresholdSquared;
    private readonly List<LibMpvMouseGestureDirection> _steps = new(MaxSteps);
    private int _anchorX;
    private int _anchorY;

    public LibMpvMouseGestureTracker(int strokeThreshold = DefaultStrokeThreshold)
    {
        var clampedThreshold = Math.Max(4, strokeThreshold);
        _strokeThresholdSquared = clampedThreshold * clampedThreshold;
    }

    public bool IsActive { get; private set; }

    public bool WheelUsed { get; private set; }

    public int StepCount => _steps.Count;

    public string Sequence
    {
        get
        {
            if (_steps.Count == 0)
            {
                return string.Empty;
            }

            Span<char> chars = stackalloc char[_steps.Count];
            for (var i = 0; i < _steps.Count; i++)
            {
                chars[i] = _steps[i] switch
                {
                    LibMpvMouseGestureDirection.Up => 'U',
                    LibMpvMouseGestureDirection.Down => 'D',
                    LibMpvMouseGestureDirection.Left => 'L',
                    LibMpvMouseGestureDirection.Right => 'R',
                    _ => ' ',
                };
            }

            return new string(chars);
        }
    }

    public void Begin(int x, int y)
    {
        _steps.Clear();
        _anchorX = x;
        _anchorY = y;
        IsActive = true;
        WheelUsed = false;
    }

    public bool Update(int x, int y)
    {
        if (!IsActive || WheelUsed)
        {
            return false;
        }

        var dx = x - _anchorX;
        var dy = y - _anchorY;
        var distanceSquared = ((long)dx * dx) + ((long)dy * dy);
        if (distanceSquared < _strokeThresholdSquared)
        {
            return false;
        }

        _anchorX = x;
        _anchorY = y;

        var direction = Math.Abs(dx) >= Math.Abs(dy)
            ? (dx >= 0 ? LibMpvMouseGestureDirection.Right : LibMpvMouseGestureDirection.Left)
            : (dy >= 0 ? LibMpvMouseGestureDirection.Down : LibMpvMouseGestureDirection.Up);

        if (_steps.Count > 0 && _steps[^1] == direction)
        {
            return false;
        }

        if (_steps.Count >= MaxSteps)
        {
            return false;
        }

        _steps.Add(direction);
        return true;
    }

    public void MarkWheelUsed()
    {
        if (IsActive)
        {
            WheelUsed = true;
        }
    }

    public LibMpvMouseGestureCompletion End()
    {
        if (!IsActive)
        {
            return new(false, string.Empty);
        }

        var suppressMenu = WheelUsed || _steps.Count > 0;
        var sequence = WheelUsed ? string.Empty : Sequence;
        Reset();
        return new(suppressMenu, sequence);
    }

    public bool Cancel()
    {
        var hadSteps = IsActive && _steps.Count > 0;
        Reset();
        return hadSteps;
    }

    private void Reset()
    {
        _steps.Clear();
        IsActive = false;
        WheelUsed = false;
    }
}
