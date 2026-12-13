namespace PeerCast.Nova.Foundation.Configuration;

/// <summary>アプリケーション UI の外観テーマ設定。</summary>
public enum NovaThemeMode
{
    Dark = 0,
    Light = 1,
    System = 2,
}

/// <summary><see cref="NovaThemeMode"/> と設定文字列の相互変換を行う。</summary>
public static class NovaThemeModeParser
{
    public static NovaThemeMode Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return NovaThemeMode.Dark;
        }

        return value.Trim().ToUpperInvariant() switch
        {
            "LIGHT" => NovaThemeMode.Light,
            "SYSTEM" => NovaThemeMode.System,
            _ => NovaThemeMode.Dark,
        };
    }

    public static string ToSerializedValue(NovaThemeMode mode) => mode switch
    {
        NovaThemeMode.Light => "Light",
        NovaThemeMode.System => "System",
        _ => "Dark",
    };
}

public sealed record NovaOptions
{
    public string NodeName { get; init; } = Environment.MachineName;

    public int ListenPort { get; init; } = 7144;

    public bool EnableDetailedDiagnostics { get; init; }

    public bool AutoPortMapping { get; init; }

    public string? RecordingOutputDirectory { get; init; }

    public int? TimeshiftRetentionHours { get; init; }

    public int? TimeshiftMaxTotalGigabytes { get; init; }

    public bool AutoRemuxRecordingToMp4 { get; init; }

    public bool DeleteFlvAfterAutoRemux { get; init; }

    public bool AutoRefreshAtStart { get; init; } = true;

    public int? AutoRefreshIntervalMinutes { get; init; }

    public int? MaxConcurrentRecordings { get; init; }

    public string? ThemeMode { get; init; }
}
