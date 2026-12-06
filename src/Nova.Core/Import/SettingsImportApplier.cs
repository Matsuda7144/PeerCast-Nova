using System.Globalization;

namespace PeerCast.Nova.Core.Import;

/// <summary>
/// 計画された差分を適用前に自動バックアップを取得した上で安全に反映する適用器。
/// </summary>
public static class SettingsImportApplier
{
    public static async ValueTask<SettingsImportApplyResult> ApplyAsync(
        ImportPlan plan,
        IReadOnlySet<ImportCategory> selectedCategories,
        ISettingsImportTarget target,
        bool overwriteConflicts = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(selectedCategories);
        ArgumentNullException.ThrowIfNull(target);
        cancellationToken.ThrowIfCancellationRequested();

        var ypToAdd = new List<ImportYellowPageCandidate>();
        var filtersToAdd = new List<ImportFilterCandidate>();
        ImportAutoRefreshCandidate? autoRefresh = null;
        ImportNotificationCandidate? notifications = null;
        ImportRecordingCandidate? recording = null;
        ImportExternalPlayerCandidate? externalPlayer = null;

        var skippedCount = 0;
        var conflictSkippedCount = 0;
        var unsupportedCount = 0;
        var appliedByCategory = new Dictionary<ImportCategory, int>();

        foreach (var item in plan.Items)
        {
            if (item.Action == ImportPlanItemAction.Unsupported)
            {
                unsupportedCount++;
                continue;
            }

            if (!selectedCategories.Contains(item.Category))
            {
                continue;
            }

            if (item.Action == ImportPlanItemAction.SkipDuplicate)
            {
                skippedCount++;
                continue;
            }

            if (item.Action == ImportPlanItemAction.Conflict && !overwriteConflicts)
            {
                conflictSkippedCount++;
                continue;
            }

            switch (item.Category)
            {
                case ImportCategory.YellowPages when item.Payload is ImportYellowPageCandidate yp:
                    ypToAdd.Add(yp);
                    IncrementCategory(appliedByCategory, ImportCategory.YellowPages);
                    break;
                case ImportCategory.FiltersAndNg when item.Payload is ImportFilterCandidate filter:
                    filtersToAdd.Add(filter);
                    IncrementCategory(appliedByCategory, ImportCategory.FiltersAndNg);
                    break;
                case ImportCategory.AutoRefresh when item.Payload is ImportAutoRefreshCandidate refresh:
                    autoRefresh = refresh;
                    IncrementCategory(appliedByCategory, ImportCategory.AutoRefresh);
                    break;
                case ImportCategory.Notifications when item.Payload is ImportNotificationCandidate notify:
                    notifications = notify;
                    IncrementCategory(appliedByCategory, ImportCategory.Notifications);
                    break;
                case ImportCategory.Recording when item.Payload is ImportRecordingCandidate rec:
                    recording = rec;
                    IncrementCategory(appliedByCategory, ImportCategory.Recording);
                    break;
                case ImportCategory.ExternalPlayer when item.Payload is ImportExternalPlayerCandidate player:
                    externalPlayer = player;
                    IncrementCategory(appliedByCategory, ImportCategory.ExternalPlayer);
                    break;
            }
        }

        var addedCount = ypToAdd.Count + filtersToAdd.Count +
            (autoRefresh is not null ? 1 : 0) +
            (notifications is not null ? 1 : 0) +
            (recording is not null ? 1 : 0) +
            (externalPlayer is not null ? 1 : 0);

        if (addedCount == 0)
        {
            return new SettingsImportApplyResult(
                Succeeded: true,
                BackupPath: null,
                AddedCount: 0,
                SkippedCount: skippedCount,
                ConflictSkippedCount: conflictSkippedCount,
                UnsupportedCount: unsupportedCount,
                AppliedByCategory: appliedByCategory,
                Diagnostics: plan.Diagnostics,
                Message: $"適用対象の新規設定はありませんでした（重複スキップ {skippedCount} 件 / 競合スキップ {conflictSkippedCount} 件 / 未対応 {unsupportedCount} 件）。");
        }

        string backupPath;
        try
        {
            backupPath = await target.CreateBackupAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            return new SettingsImportApplyResult(
                Succeeded: false,
                BackupPath: null,
                AddedCount: 0,
                SkippedCount: skippedCount,
                ConflictSkippedCount: conflictSkippedCount,
                UnsupportedCount: unsupportedCount,
                AppliedByCategory: new Dictionary<ImportCategory, int>(),
                Diagnostics: plan.Diagnostics,
                Message: $"インポート前のバックアップ作成に失敗したため処理を中止しました: {exception.Message}");
        }

        var mutation = new SettingsImportMutation(
            ypToAdd,
            filtersToAdd,
            autoRefresh,
            notifications,
            recording,
            externalPlayer);

        await target.ApplyAsync(mutation, cancellationToken).ConfigureAwait(false);

        var message = string.Create(
            CultureInfo.InvariantCulture,
            $"インポートを完了しました（適用 {addedCount} 件 / 重複スキップ {skippedCount} 件 / 競合スキップ {conflictSkippedCount} 件 / 未対応 {unsupportedCount} 件）。\r\n" +
            $"適用前バックアップ: {backupPath}");

        return new SettingsImportApplyResult(
            Succeeded: true,
            BackupPath: backupPath,
            AddedCount: addedCount,
            SkippedCount: skippedCount,
            ConflictSkippedCount: conflictSkippedCount,
            UnsupportedCount: unsupportedCount,
            AppliedByCategory: appliedByCategory,
            Diagnostics: plan.Diagnostics,
            Message: message);
    }

    private static void IncrementCategory(Dictionary<ImportCategory, int> counts, ImportCategory category) =>
        counts[category] = counts.TryGetValue(category, out var current) ? current + 1 : 1;
}
