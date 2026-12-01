using System.Text.Json;
using System.Text.Json.Serialization;
using PeerCast.Nova.Foundation.Configuration;
using PeerCast.Nova.Foundation.Logging;

namespace PeerCast.Nova.App;

internal sealed record GenesisMainWindowPlacement(
    int Left,
    int Top,
    int Width,
    int Height,
    bool Maximized,
    int? DetailsHeight = null,
    GenesisChannelSort? ChannelSort = null)
{
    public GenesisMainWindowPlacement ClampToWorkArea(
        int workLeft,
        int workTop,
        int workRight,
        int workBottom,
        int minWidth,
        int minHeight)
    {
        var safeMinWidth = Math.Max(1, minWidth);
        var safeMinHeight = Math.Max(1, minHeight);
        var availableWidth = Math.Max(safeMinWidth, workRight - workLeft);
        var availableHeight = Math.Max(safeMinHeight, workBottom - workTop);
        var clampedWidth = Math.Clamp(Width, safeMinWidth, availableWidth);
        var clampedHeight = Math.Clamp(Height, safeMinHeight, availableHeight);
        var maxLeft = Math.Max(workLeft, workRight - clampedWidth);
        var maxTop = Math.Max(workTop, workBottom - clampedHeight);
        var clampedLeft = Math.Clamp(Left, workLeft, maxLeft);
        var clampedTop = Math.Clamp(Top, workTop, maxTop);
        return new(clampedLeft, clampedTop, clampedWidth, clampedHeight, Maximized, DetailsHeight, ChannelSort);
    }
}

internal sealed class GenesisMainWindowPlacementStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;

    public GenesisMainWindowPlacementStore(string? path = null)
    {
        _path = string.IsNullOrWhiteSpace(path) ? ResolveDefaultPath() : path;
    }

    public static string ResolveDefaultPath() =>
        NovaAppDataPaths.GetPrimaryFilePath("main-window-placement.json");

    public GenesisMainWindowPlacement? Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return null;
            }

            var json = File.ReadAllText(_path);
            var placement = JsonSerializer.Deserialize<GenesisMainWindowPlacement>(json, SerializerOptions);
            if (placement is not { Width: > 0, Height: > 0 })
            {
                return null;
            }

            if (placement.ChannelSort is { } sort &&
                (!Enum.IsDefined(sort.Column) || !Enum.IsDefined(sort.Direction)))
            {
                return placement with { ChannelSort = null };
            }

            return placement;
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to load main window placement.", exception);
            return null;
        }
    }

    public void Save(GenesisMainWindowPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        if (placement.Width <= 0 || placement.Height <= 0)
        {
            return;
        }

        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(placement, SerializerOptions);
            File.WriteAllText(_path, json);
        }
        catch (Exception exception)
        {
            // ウィンドウ配置の保存失敗でアプリの終了やリサイズを妨げない。
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to save main window placement.", exception);
        }
    }
}
