using PeerCast.Nova.Core.Recording;

namespace PeerCast.Nova.Core.Tests;

public sealed class RecordingTimeshiftRetentionPlannerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Plan_EmptyCandidates_ReturnsEmptyPlan()
    {
        var plan = RecordingTimeshiftRetentionPlanner.Plan(
            [],
            RecordingTimeshiftPolicy.Default,
            Now);

        Assert.Empty(plan.Deletions);
        Assert.Equal(0, plan.TotalScannedBytes);
        Assert.Equal(0, plan.ReclaimableBytes);
        Assert.Equal(0, plan.ProtectedCount);
    }

    [Fact]
    public void Plan_UnlimitedPolicy_DeletesNothing()
    {
        var candidates = new[]
        {
            Candidate("a.flv", 50_000_000_000L, Now.AddDays(-365), isProtected: false),
            Candidate("b.flv", 50_000_000_000L, Now.AddDays(-1), isProtected: false),
        };

        var plan = RecordingTimeshiftRetentionPlanner.Plan(
            candidates,
            RecordingTimeshiftPolicy.Unlimited,
            Now);

        Assert.Empty(plan.Deletions);
        Assert.Equal(100_000_000_000L, plan.TotalScannedBytes);
        Assert.Equal(0, plan.ReclaimableBytes);
    }

    [Fact]
    public void Plan_RetentionPeriod_DeletesOnlyExpiredUnprotectedFiles()
    {
        var policy = new RecordingTimeshiftPolicy(TimeSpan.FromHours(24), maxTotalBytes: null);
        var candidates = new[]
        {
            Candidate("protected-expired.flv", 1000, Now.AddHours(-48), isProtected: true),
            Candidate("expired.flv", 2000, Now.AddHours(-25), isProtected: false),
            Candidate("boundary.flv", 3000, Now.AddHours(-24), isProtected: false),
            Candidate("fresh.flv", 4000, Now.AddHours(-1), isProtected: false),
        };

        var plan = RecordingTimeshiftRetentionPlanner.Plan(candidates, policy, Now);

        var deletion = Assert.Single(plan.Deletions);
        Assert.Equal("expired.flv", deletion.Path);
        Assert.Equal(2000, deletion.LengthBytes);
        Assert.Equal(RecordingTimeshiftDeletionReason.Expired, deletion.Reason);
        Assert.Equal(10_000, plan.TotalScannedBytes);
        Assert.Equal(2000, plan.ReclaimableBytes);
        Assert.Equal(1, plan.ProtectedCount);
    }

    [Fact]
    public void Plan_CapacityLimit_DeletesOldestUnprotectedUntilWithinBudget()
    {
        var policy = new RecordingTimeshiftPolicy(retentionPeriod: null, maxTotalBytes: 5000);
        var candidates = new[]
        {
            Candidate("newest.flv", 2000, Now.AddMinutes(-10), isProtected: false),
            Candidate("protected-oldest.flv", 2000, Now.AddHours(-10), isProtected: true),
            Candidate("oldest-b.flv", 1500, Now.AddHours(-5), isProtected: false),
            Candidate("oldest-a.flv", 1500, Now.AddHours(-5), isProtected: false),
        };

        // 合計 7000B -> 5000B 以下にするため 2000B 以上の削減が必要 -> oldest-a, oldest-b の 2 件削除
        var plan = RecordingTimeshiftRetentionPlanner.Plan(candidates, policy, Now);

        Assert.Equal(2, plan.Deletions.Count);
        Assert.Equal(["oldest-a.flv", "oldest-b.flv"], plan.Deletions.Select(static x => x.Path).ToArray());
        Assert.All(plan.Deletions, static x => Assert.Equal(RecordingTimeshiftDeletionReason.CapacityExceeded, x.Reason));
        Assert.Equal(3000, plan.ReclaimableBytes);
    }

    [Fact]
    public void Plan_ProtectedFilesAreNeverDeletedEvenWhenExceedingBothLimits()
    {
        var policy = new RecordingTimeshiftPolicy(TimeSpan.FromHours(1), maxTotalBytes: 100);
        var candidates = new[]
        {
            Candidate("active-recording.flv", 10_000, Now.AddDays(-10), isProtected: true),
            Candidate("active-playback.flv", 10_000, Now.AddDays(-5), isProtected: true),
        };

        var plan = RecordingTimeshiftRetentionPlanner.Plan(candidates, policy, Now);

        Assert.Empty(plan.Deletions);
        Assert.Equal(2, plan.ProtectedCount);
        Assert.Equal(20_000, plan.TotalScannedBytes);
        Assert.Equal(0, plan.ReclaimableBytes);
    }

    [Fact]
    public void Policy_FromConfiguredValues_HandlesDefaultZeroAndInvalidBounds()
    {
        var defaultPolicy = RecordingTimeshiftPolicy.FromConfiguredValues(null, null);
        Assert.Equal(TimeSpan.FromHours(168), defaultPolicy.RetentionPeriod);
        Assert.Equal(20L * 1024L * 1024L * 1024L, defaultPolicy.MaxTotalBytes);

        var unlimited = RecordingTimeshiftPolicy.FromConfiguredValues(0, 0);
        Assert.Null(unlimited.RetentionPeriod);
        Assert.Null(unlimited.MaxTotalBytes);

        Assert.Throws<ArgumentOutOfRangeException>(() => RecordingTimeshiftPolicy.FromConfiguredValues(-1, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordingTimeshiftPolicy.FromConfiguredValues(8761, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordingTimeshiftPolicy.FromConfiguredValues(24, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordingTimeshiftPolicy.FromConfiguredValues(24, 100_001));
    }

    private static RecordingTimeshiftFileCandidate Candidate(
        string path,
        long lengthBytes,
        DateTimeOffset lastWriteUtc,
        bool isProtected) =>
        new(path, lengthBytes, lastWriteUtc, isProtected);
}
