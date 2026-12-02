namespace PeerCast.Nova.Core.Recording;

/// <summary>
/// タイムシフト保管ファイルの保持期限および最大合計容量ポリシー。
/// </summary>
public sealed record RecordingTimeshiftPolicy
{
    public const int DefaultRetentionHours = 168;
    public const int DefaultMaxTotalGigabytes = 20;
    public const int MaxRetentionHours = 8760;
    public const int MaxTotalGigabytes = 100_000;

    private const long BytesPerGibibyte = 1024L * 1024L * 1024L;

    public RecordingTimeshiftPolicy(TimeSpan? retentionPeriod, long? maxTotalBytes)
    {
        if (retentionPeriod is { } period && period <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(retentionPeriod),
                "Retention period must be positive when specified.");
        }

        if (maxTotalBytes is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxTotalBytes),
                "Maximum total bytes must be positive when specified.");
        }

        RetentionPeriod = retentionPeriod;
        MaxTotalBytes = maxTotalBytes;
    }

    public static RecordingTimeshiftPolicy Default { get; } =
        FromConfiguredValues(DefaultRetentionHours, DefaultMaxTotalGigabytes);

    public static RecordingTimeshiftPolicy Unlimited { get; } = new(null, null);

    public TimeSpan? RetentionPeriod { get; }

    public long? MaxTotalBytes { get; }

    public static RecordingTimeshiftPolicy FromConfiguredValues(
        int? retentionHours,
        int? maxTotalGigabytes)
    {
        var effectiveHours = retentionHours ?? DefaultRetentionHours;
        if (effectiveHours is < 0 or > MaxRetentionHours)
        {
            throw new ArgumentOutOfRangeException(
                nameof(retentionHours),
                $"Retention hours must be between 0 and {MaxRetentionHours}.");
        }

        var effectiveGb = maxTotalGigabytes ?? DefaultMaxTotalGigabytes;
        if (effectiveGb is < 0 or > MaxTotalGigabytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxTotalGigabytes),
                $"Maximum gigabytes must be between 0 and {MaxTotalGigabytes}.");
        }

        TimeSpan? period = effectiveHours == 0 ? null : TimeSpan.FromHours(effectiveHours);
        long? maxBytes = effectiveGb == 0 ? null : checked(effectiveGb * BytesPerGibibyte);
        return new RecordingTimeshiftPolicy(period, maxBytes);
    }
}
