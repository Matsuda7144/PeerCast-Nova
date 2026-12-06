namespace PeerCast.Nova.Foundation.Configuration;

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

    public NovaGuiMode GuiMode { get; init; } = NovaGuiMode.Modern;

    public bool AutoRefreshAtStart { get; init; } = true;

    public int? AutoRefreshIntervalMinutes { get; init; }

    public int? MaxConcurrentRecordings { get; init; }
}
