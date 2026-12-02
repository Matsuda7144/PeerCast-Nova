namespace PeerCast.Nova.Core.Recording;

public enum RecordingTimeshiftDeletionReason
{
    Expired,
    CapacityExceeded,
}

public sealed record RecordingTimeshiftFileCandidate(
    string Path,
    long LengthBytes,
    DateTimeOffset LastWriteTimeUtc,
    bool IsProtected);

public sealed record RecordingTimeshiftDeletionItem(
    string Path,
    long LengthBytes,
    RecordingTimeshiftDeletionReason Reason);

public sealed record RecordingTimeshiftCleanupPlan(
    IReadOnlyList<RecordingTimeshiftDeletionItem> Deletions,
    long TotalScannedBytes,
    long ReclaimableBytes,
    int ProtectedCount);

/// <summary>
/// タイムシフト保管ファイルの保持期限・最大容量に基づく純粋な削除計画立案器。
/// IsProtected が true のファイル（録画中・再生中など）は絶対に削除対象に含めない。
/// </summary>
public static class RecordingTimeshiftRetentionPlanner
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    public static RecordingTimeshiftCleanupPlan Plan(
        IEnumerable<RecordingTimeshiftFileCandidate> candidates,
        RecordingTimeshiftPolicy policy,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(policy);

        var ordered = candidates
            .Where(static candidate => candidate is not null && !string.IsNullOrWhiteSpace(candidate.Path))
            .Select(static candidate => candidate with
            {
                LengthBytes = Math.Max(0L, candidate.LengthBytes),
                LastWriteTimeUtc = candidate.LastWriteTimeUtc.ToUniversalTime(),
            })
            .OrderBy(static candidate => candidate.LastWriteTimeUtc)
            .ThenBy(static candidate => candidate.Path, PathComparer)
            .ToArray();

        if (ordered.Length == 0)
        {
            return new RecordingTimeshiftCleanupPlan(
                Array.Empty<RecordingTimeshiftDeletionItem>(),
                TotalScannedBytes: 0,
                ReclaimableBytes: 0,
                ProtectedCount: 0);
        }

        long totalScannedBytes = 0;
        var protectedCount = 0;
        foreach (var item in ordered)
        {
            totalScannedBytes = checked(totalScannedBytes + item.LengthBytes);
            if (item.IsProtected)
            {
                protectedCount++;
            }
        }

        var deletions = new List<RecordingTimeshiftDeletionItem>();
        var deletedPaths = new HashSet<string>(PathComparer);
        long reclaimableBytes = 0;

        // Phase 1: 保持期限を超過した非保護ファイルを削除対象にする
        if (policy.RetentionPeriod is { } period)
        {
            var cutoffUtc = nowUtc.ToUniversalTime() - period;
            foreach (var item in ordered)
            {
                if (item.IsProtected)
                {
                    continue;
                }

                if (item.LastWriteTimeUtc < cutoffUtc && deletedPaths.Add(item.Path))
                {
                    deletions.Add(new RecordingTimeshiftDeletionItem(
                        item.Path,
                        item.LengthBytes,
                        RecordingTimeshiftDeletionReason.Expired));
                    reclaimableBytes = checked(reclaimableBytes + item.LengthBytes);
                }
            }
        }

        // Phase 2: 残存合計容量（保護ファイル含む）が上限を超える場合、古い非保護ファイルから削除対象にする
        if (policy.MaxTotalBytes is { } maxTotalBytes)
        {
            var remainingBytes = totalScannedBytes - reclaimableBytes;
            if (remainingBytes > maxTotalBytes)
            {
                foreach (var item in ordered)
                {
                    if (remainingBytes <= maxTotalBytes)
                    {
                        break;
                    }

                    if (item.IsProtected || !deletedPaths.Add(item.Path))
                    {
                        continue;
                    }

                    deletions.Add(new RecordingTimeshiftDeletionItem(
                        item.Path,
                        item.LengthBytes,
                        RecordingTimeshiftDeletionReason.CapacityExceeded));
                    reclaimableBytes = checked(reclaimableBytes + item.LengthBytes);
                    remainingBytes -= item.LengthBytes;
                }
            }
        }

        return new RecordingTimeshiftCleanupPlan(
            Array.AsReadOnly(deletions.ToArray()),
            totalScannedBytes,
            reclaimableBytes,
            protectedCount);
    }
}
