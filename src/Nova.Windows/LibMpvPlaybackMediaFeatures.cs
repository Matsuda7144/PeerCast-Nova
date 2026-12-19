using System.Globalization;

namespace PeerCast.Nova.Windows;

internal sealed record LibMpvPlaybackStats(
    int VideoWidth,
    int VideoHeight,
    double? VideoFps,
    double? TotalBitrateBps,
    double? CacheDurationSeconds,
    double? TimePositionSeconds = null,
    double? CacheEndSeconds = null,
    bool? IsPaused = null,
    double? DurationSeconds = null)
{
    public string FormatCompact()
    {
        var parts = new List<string>(4);
        if (VideoWidth > 0 && VideoHeight > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{VideoWidth}x{VideoHeight}"));
        }

        if (TotalBitrateBps is > 0)
        {
            var kbps = (int)Math.Round(TotalBitrateBps.Value / 1000.0);
            if (kbps > 0)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{kbps} kbps"));
            }
        }

        if (VideoFps is > 0.5)
        {
            var fps = (int)Math.Round(VideoFps.Value);
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"({fps})"));
        }

        return string.Join(' ', parts);
    }
}

internal sealed record LibMpvVideoAdjustment(
    int Brightness = 0,
    int Contrast = 0,
    int Saturation = 0,
    int Gamma = 0)
{
    public const int MinValue = -100;
    public const int MaxValue = 100;
    public const int Step = 10;

    public static LibMpvVideoAdjustment Default { get; } = new();

    public bool IsDefault => Brightness == 0 && Contrast == 0 && Saturation == 0 && Gamma == 0;

    public LibMpvVideoAdjustment Clamped() => new(
        Math.Clamp(Brightness, MinValue, MaxValue),
        Math.Clamp(Contrast, MinValue, MaxValue),
        Math.Clamp(Saturation, MinValue, MaxValue),
        Math.Clamp(Gamma, MinValue, MaxValue));
}

internal static class LibMpvAudioDelay
{
    public const double MinSeconds = -5.0;
    public const double MaxSeconds = 5.0;
    public const double StepSeconds = 0.05;

    public static double Clamp(double seconds)
    {
        if (!double.IsFinite(seconds))
        {
            return 0.0;
        }

        var clamped = Math.Clamp(seconds, MinSeconds, MaxSeconds);
        var rounded = Math.Round(clamped * 1000.0) / 1000.0;
        return rounded == 0.0 ? 0.0 : rounded;
    }

    public static string FormatLabel(double seconds)
    {
        var clamped = Clamp(seconds);
        var ms = (int)Math.Round(clamped * 1000.0);
        if (ms == 0)
        {
            return "0ms";
        }

        return ms > 0
            ? string.Create(CultureInfo.InvariantCulture, $"+{ms}ms")
            : string.Create(CultureInfo.InvariantCulture, $"{ms}ms");
    }
}

internal enum LibMpvAspectRatioMode
{
    Auto = 0,
    Ratio16x9 = 1,
    Ratio4x3 = 2,
    Ratio21x9 = 3,
    Ratio1x1 = 4,
}

internal sealed record LibMpvVideoTransform(
    LibMpvAspectRatioMode AspectRatio = LibMpvAspectRatioMode.Auto,
    double Zoom = 0.0,
    bool CropBlackBars = false)
{
    public const double MinZoom = -0.5;
    public const double MaxZoom = 1.0;
    public const double ZoomStep = 0.1;

    public static LibMpvVideoTransform Default { get; } = new();

    public bool IsDefault
    {
        get
        {
            var c = Clamped();
            return c.AspectRatio == LibMpvAspectRatioMode.Auto &&
                   Math.Abs(c.Zoom) < 0.001 &&
                   !c.CropBlackBars;
        }
    }

    public LibMpvVideoTransform Clamped()
    {
        var aspect = Enum.IsDefined(AspectRatio) ? AspectRatio : LibMpvAspectRatioMode.Auto;
        var rawZoom = double.IsFinite(Zoom) ? Math.Clamp(Zoom, MinZoom, MaxZoom) : 0.0;
        var roundedZoom = Math.Round(rawZoom * 100.0) / 100.0;
        if (roundedZoom == 0.0)
        {
            roundedZoom = 0.0;
        }

        return new(aspect, roundedZoom, CropBlackBars);
    }

    public string ToAspectRatioOption() => Clamped().AspectRatio switch
    {
        LibMpvAspectRatioMode.Ratio16x9 => "16:9",
        LibMpvAspectRatioMode.Ratio4x3 => "4:3",
        LibMpvAspectRatioMode.Ratio21x9 => "21:9",
        LibMpvAspectRatioMode.Ratio1x1 => "1:1",
        _ => "-1",
    };

    public string FormatAspectRatioLabel() => Clamped().AspectRatio switch
    {
        LibMpvAspectRatioMode.Ratio16x9 => "16:9",
        LibMpvAspectRatioMode.Ratio4x3 => "4:3",
        LibMpvAspectRatioMode.Ratio21x9 => "21:9",
        LibMpvAspectRatioMode.Ratio1x1 => "1:1",
        _ => "自動",
    };

    public string FormatZoomPercent()
    {
        var percent = (int)Math.Round(Math.Pow(2.0, Clamped().Zoom) * 100.0);
        return string.Create(CultureInfo.InvariantCulture, $"{percent}%");
    }

    public LibMpvVideoTransform CycleAspectRatio()
    {
        var current = Clamped().AspectRatio;
        var next = current switch
        {
            LibMpvAspectRatioMode.Auto => LibMpvAspectRatioMode.Ratio16x9,
            LibMpvAspectRatioMode.Ratio16x9 => LibMpvAspectRatioMode.Ratio4x3,
            LibMpvAspectRatioMode.Ratio4x3 => LibMpvAspectRatioMode.Ratio21x9,
            LibMpvAspectRatioMode.Ratio21x9 => LibMpvAspectRatioMode.Ratio1x1,
            _ => LibMpvAspectRatioMode.Auto,
        };
        return Clamped() with { AspectRatio = next };
    }
}

internal enum LibMpvHardwareDecodeMode
{
    AutoSafe = 0,
    AutoCopy = 1,
    D3d11va = 2,
    Software = 3,
}

internal static class LibMpvHardwareDecodeModes
{
    public static LibMpvHardwareDecodeMode[] All { get; } =
    [
        LibMpvHardwareDecodeMode.AutoSafe,
        LibMpvHardwareDecodeMode.AutoCopy,
        LibMpvHardwareDecodeMode.D3d11va,
        LibMpvHardwareDecodeMode.Software,
    ];

    public static LibMpvHardwareDecodeMode Normalize(LibMpvHardwareDecodeMode mode) =>
        Enum.IsDefined(mode) ? mode : LibMpvHardwareDecodeMode.AutoSafe;

    public static string ToMpvOption(LibMpvHardwareDecodeMode mode) => Normalize(mode) switch
    {
        LibMpvHardwareDecodeMode.AutoCopy => "auto-copy",
        LibMpvHardwareDecodeMode.D3d11va => "d3d11va",
        LibMpvHardwareDecodeMode.Software => "no",
        _ => "auto-safe",
    };

    public static string FormatLabel(LibMpvHardwareDecodeMode mode) => Normalize(mode) switch
    {
        LibMpvHardwareDecodeMode.AutoCopy => "自動・コピーバック",
        LibMpvHardwareDecodeMode.D3d11va => "Direct3D 11",
        LibMpvHardwareDecodeMode.Software => "オフ（ソフトウェア）",
        _ => "自動（推奨）",
    };
}

internal static class LibMpvScreenshotPaths
{
    public static string ResolveDefaultDirectory()
    {
        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        var root = string.IsNullOrWhiteSpace(pictures)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : pictures;
        return Path.Combine(root, "PeerCast Nova", "Screenshots");
    }

    public static string? NormalizeCustomDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return null;
        }

        var trimmed = directory.Trim();
        if (trimmed.Any(char.IsControl) ||
            (trimmed.Length >= 2 && (trimmed[0] is '\\' or '/') && (trimmed[1] is '\\' or '/')))
        {
            return null;
        }

        // Reject NTFS alternate data streams or unexpected colons beyond drive letter (e.g. C:\...).
        var colonIndex = trimmed.IndexOf(':', StringComparison.Ordinal);
        if (colonIndex >= 0)
        {
            if (colonIndex != 1 || !char.IsAsciiLetter(trimmed[0]) || trimmed.IndexOf(':', 2) >= 0)
            {
                return null;
            }
        }

        if (ContainsInvalidDirectoryCharacters(trimmed) || !Path.IsPathFullyQualified(trimmed))
        {
            return null;
        }

        try
        {
            var fullPath = Path.GetFullPath(trimmed);
            if (fullPath.Length >= 2 && (fullPath[0] is '\\' or '/') && (fullPath[1] is '\\' or '/'))
            {
                return null;
            }

            var fullColonIndex = fullPath.IndexOf(':', StringComparison.Ordinal);
            if (fullColonIndex >= 0 &&
                (fullColonIndex != 1 || !char.IsAsciiLetter(fullPath[0]) || fullPath.IndexOf(':', 2) >= 0))
            {
                return null;
            }

            if (ContainsInvalidDirectoryCharacters(fullPath))
            {
                return null;
            }

            var root = Path.GetPathRoot(fullPath);
            if (!string.IsNullOrEmpty(root) &&
                !string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase))
            {
                fullPath = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }

            return fullPath;
        }
        catch
        {
            return null;
        }
    }

    private static bool ContainsInvalidDirectoryCharacters(string path)
    {
        var invalidPathChars = Path.GetInvalidPathChars();
        for (var i = 0; i < path.Length; i++)
        {
            var ch = path[i];
            if (ch is '*' or '?' or '<' or '>' or '|' or '"' || Array.IndexOf(invalidPathChars, ch) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsUnsafeDirectoryPath(string? directory) =>
        !string.IsNullOrWhiteSpace(directory) && NormalizeCustomDirectory(directory) is null;

    public static string ResolveDirectory(string? customDirectory) =>
        NormalizeCustomDirectory(customDirectory) ?? ResolveDefaultDirectory();

    public static string CreateFilePath(string directory, DateTimeOffset timestamp)
    {
        var fileName = string.Create(
            CultureInfo.InvariantCulture,
            $"Nova_{timestamp:yyyyMMdd_HHmmss_fff}.png");
        return Path.Combine(directory, fileName);
    }
}
