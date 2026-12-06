using System.Globalization;

namespace PeerCast.Nova.Core.Import;

/// <summary>
/// 抽出された候補と現行 Nova 設定を照合し、重複・競合・未対応を分類するドライラン計画器。
/// </summary>
public static class SettingsImportPlanner
{
    public static ImportPlan BuildPlan(
        ImportCandidateBundle candidates,
        CurrentNovaSettingsSnapshot current,
        SettingsImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(current);
        options ??= new SettingsImportOptions();

        var items = new List<ImportPlanItem>();
        var disabledExcludedCount = 0;

        PlanYellowPages(candidates, current, options, items, ref disabledExcludedCount);
        PlanFilters(candidates, current, items);
        PlanAutoRefresh(candidates, current, items);
        PlanNotifications(candidates, current, items);
        PlanRecording(candidates, current, items);
        PlanExternalPlayers(candidates, current, items);

        foreach (var unsupported in candidates.UnsupportedItems)
        {
            items.Add(new ImportPlanItem(
                unsupported.Category,
                ImportPlanItemAction.Unsupported,
                unsupported.DisplayName,
                unsupported.Reason,
                unsupported));
        }

        return new ImportPlan(
            candidates.DetectedFiles,
            items,
            candidates.Diagnostics,
            disabledExcludedCount);
    }

    private static void PlanYellowPages(
        ImportCandidateBundle candidates,
        CurrentNovaSettingsSnapshot current,
        SettingsImportOptions options,
        List<ImportPlanItem> items,
        ref int disabledExcludedCount)
    {
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var existing in current.YellowPages)
        {
            seenKeys.Add(NormalizeYellowPageUrlKey(existing.IndexUri));
        }

        foreach (var candidate in candidates.YellowPages)
        {
            if (!candidate.IsEnabled && !options.IncludeDisabledYellowPages)
            {
                disabledExcludedCount++;
                continue;
            }

            var key = NormalizeYellowPageUrlKey(candidate.IndexUri);
            var display = $"{candidate.Name} ({candidate.IndexUri.AbsoluteUri})";
            if (!seenKeys.Add(key))
            {
                items.Add(new ImportPlanItem(
                    ImportCategory.YellowPages,
                    ImportPlanItemAction.SkipDuplicate,
                    display,
                    "既存の YP（または同一インポート内）と URL が重複しているためスキップします。",
                    candidate));
                continue;
            }

            items.Add(new ImportPlanItem(
                ImportCategory.YellowPages,
                ImportPlanItemAction.Add,
                display,
                candidate.IsEnabled ? "有効な YP として追加します。" : "無効状態の YP として追加します。",
                candidate));
        }
    }

    private static void PlanFilters(
        ImportCandidateBundle candidates,
        CurrentNovaSettingsSnapshot current,
        List<ImportPlanItem> items)
    {
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var existing in current.Filters)
        {
            seenKeys.Add(CreateFilterIdentityKey(existing));
        }

        foreach (var candidate in candidates.Filters)
        {
            var key = CreateFilterIdentityKey(candidate);
            var kindLabel = candidate.IsIgnoreNg ? "NG" : "フィルタ";
            var display = $"[{kindLabel}] {candidate.Name}";
            if (!seenKeys.Add(key))
            {
                items.Add(new ImportPlanItem(
                    ImportCategory.FiltersAndNg,
                    ImportPlanItemAction.SkipDuplicate,
                    display,
                    "同一条件のルールが既に存在するためスキップします。",
                    candidate));
                continue;
            }

            items.Add(new ImportPlanItem(
                ImportCategory.FiltersAndNg,
                ImportPlanItemAction.Add,
                display,
                candidate.IsEnabled ? "有効ルールとして追加します。" : "無効ルールとして追加します。",
                candidate));
        }
    }

    private static void PlanAutoRefresh(
        ImportCandidateBundle candidates,
        CurrentNovaSettingsSnapshot current,
        List<ImportPlanItem> items)
    {
        if (candidates.AutoRefresh is not { } candidate)
        {
            return;
        }

        var currentInterval = current.AutoRefreshIntervalMinutes ?? 1;
        var display = $"起動時更新={(candidate.AutoRefreshAtStart ? "有効" : "無効")}, 更新間隔={candidate.IntervalMinutes}分";
        if (current.AutoRefreshAtStart == candidate.AutoRefreshAtStart &&
            currentInterval == candidate.IntervalMinutes)
        {
            items.Add(new ImportPlanItem(
                ImportCategory.AutoRefresh,
                ImportPlanItemAction.SkipDuplicate,
                display,
                "現行の自動更新設定と一致するためスキップします。",
                candidate));
            return;
        }

        var isDefault = current.AutoRefreshAtStart && current.AutoRefreshIntervalMinutes is null;
        items.Add(new ImportPlanItem(
            ImportCategory.AutoRefresh,
            isDefault ? ImportPlanItemAction.Add : ImportPlanItemAction.Conflict,
            display,
            isDefault
                ? "自動更新設定を取り込みます。"
                : $"既存の自動更新設定（起動時={(current.AutoRefreshAtStart ? "有効" : "無効")}, 間隔={currentInterval}分）と競合するため既定では維持します。",
            candidate));
    }

    private static void PlanNotifications(
        ImportCandidateBundle candidates,
        CurrentNovaSettingsSnapshot current,
        List<ImportPlanItem> items)
    {
        if (candidates.Notifications is not { } candidate)
        {
            return;
        }

        var display = $"新着={(candidate.NotifyNewChannels ? "ON" : "OFF")}, お気に入り={(candidate.NotifyFavoriteChannels ? "ON" : "OFF")}, 音={(candidate.PlaySound ? "ON" : "OFF")}";
        var sameSound = string.Equals(
            current.CustomNotificationSoundFilePath,
            candidate.CustomSoundFilePath,
            StringComparison.OrdinalIgnoreCase);
        if (current.NotifyNewChannels == candidate.NotifyNewChannels &&
            current.NotifyFavoriteChannels == candidate.NotifyFavoriteChannels &&
            current.PlayNotificationSound == candidate.PlaySound &&
            sameSound)
        {
            items.Add(new ImportPlanItem(
                ImportCategory.Notifications,
                ImportPlanItemAction.SkipDuplicate,
                display,
                "現行の通知設定と一致するためスキップします。",
                candidate));
            return;
        }

        var isDefault = current.NotifyNewChannels &&
            current.NotifyFavoriteChannels &&
            current.PlayNotificationSound &&
            current.CustomNotificationSoundFilePath is null;
        items.Add(new ImportPlanItem(
            ImportCategory.Notifications,
            isDefault ? ImportPlanItemAction.Add : ImportPlanItemAction.Conflict,
            display,
            isDefault
                ? "通知設定を取り込みます。"
                : "既存の通知設定と異なるため、既定では既存設定を維持します。",
            candidate));
    }

    private static void PlanRecording(
        ImportCandidateBundle candidates,
        CurrentNovaSettingsSnapshot current,
        List<ImportPlanItem> items)
    {
        if (candidates.Recording is not { } candidate)
        {
            return;
        }

        var sameDir = candidate.OutputDirectory is null ||
            string.Equals(current.RecordingOutputDirectory, candidate.OutputDirectory, StringComparison.OrdinalIgnoreCase);
        var sameMax = candidate.MaxConcurrentDownloads is null ||
            current.MaxConcurrentRecordings == candidate.MaxConcurrentDownloads;

        var parts = new List<string>();
        if (candidate.OutputDirectory is not null)
        {
            parts.Add($"保存先={candidate.OutputDirectory}");
        }

        if (candidate.MaxConcurrentDownloads is not null)
        {
            parts.Add($"最大同時録画={candidate.MaxConcurrentDownloads}");
        }

        var display = string.Join(", ", parts);
        if (sameDir && sameMax)
        {
            items.Add(new ImportPlanItem(
                ImportCategory.Recording,
                ImportPlanItemAction.SkipDuplicate,
                display,
                "現行の録画設定と一致するためスキップします。",
                candidate));
            return;
        }

        var hasConflict = (candidate.OutputDirectory is not null &&
                current.RecordingOutputDirectory is not null &&
                !string.Equals(current.RecordingOutputDirectory, candidate.OutputDirectory, StringComparison.OrdinalIgnoreCase)) ||
            (candidate.MaxConcurrentDownloads is not null &&
                current.MaxConcurrentRecordings is not null &&
                current.MaxConcurrentRecordings != candidate.MaxConcurrentDownloads);

        items.Add(new ImportPlanItem(
            ImportCategory.Recording,
            hasConflict ? ImportPlanItemAction.Conflict : ImportPlanItemAction.Add,
            display,
            hasConflict
                ? "既存の録画設定と競合するため、既定では既存設定を維持します。"
                : "録画設定を取り込みます。",
            candidate));
    }

    private static void PlanExternalPlayers(
        ImportCandidateBundle candidates,
        CurrentNovaSettingsSnapshot current,
        List<ImportPlanItem> items)
    {
        if (candidates.ExternalPlayers.Count == 0)
        {
            return;
        }

        var primary = candidates.ExternalPlayers[0];
        var sameExe = string.Equals(current.ExternalPlayerExecutablePath, primary.ExecutablePath, StringComparison.OrdinalIgnoreCase);
        var sameArgs = primary.ConvertedArguments is null ||
            string.Equals(current.ExternalPlayerArguments, primary.ConvertedArguments, StringComparison.Ordinal);

        if (sameExe && sameArgs)
        {
            items.Add(new ImportPlanItem(
                ImportCategory.ExternalPlayer,
                ImportPlanItemAction.SkipDuplicate,
                primary.ExecutablePath,
                "現行の外部プレイヤー設定と一致するためスキップします。",
                primary));
            return;
        }

        var hasConflict = !string.IsNullOrWhiteSpace(current.ExternalPlayerExecutablePath) &&
            !string.Equals(current.ExternalPlayerExecutablePath, primary.ExecutablePath, StringComparison.OrdinalIgnoreCase);

        items.Add(new ImportPlanItem(
            ImportCategory.ExternalPlayer,
            hasConflict ? ImportPlanItemAction.Conflict : ImportPlanItemAction.Add,
            primary.ExecutablePath,
            hasConflict
                ? $"既存の外部プレイヤー ({current.ExternalPlayerExecutablePath}) と競合するため、既定では既存設定を維持します。"
                : "外部プレイヤーを取り込みます。",
            primary));
    }

    public static string NormalizeYellowPageUrlKey(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        var path = uri.AbsolutePath;
        if (path.EndsWith("/index.txt", StringComparison.OrdinalIgnoreCase))
        {
            path = path[..^"index.txt".Length];
        }

        if (path.Length > 1 && !path.EndsWith('/'))
        {
            path += "/";
        }

        var portPart = uri.IsDefaultPort
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $":{uri.Port}");
        return $"{uri.Scheme.ToLowerInvariant()}://{uri.Host.ToLowerInvariant()}{portPart}{path.ToLowerInvariant()}";
    }

    public static string CreateFilterIdentityKey(ImportFilterCandidate filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{(filter.IsIgnoreNg ? 1 : 0)}|{(filter.AddToFavorites ? 1 : 0)}|" +
            $"{FormatConditionKey(filter.BasicSearch)}|{FormatConditionKey(filter.AndSearch)}|" +
            $"{filter.TextColorHex ?? string.Empty}|{filter.BackgroundColorHex ?? string.Empty}");
    }

    private static string FormatConditionKey(ImportFilterTextCondition? condition) =>
        condition is null || string.IsNullOrEmpty(condition.Pattern)
            ? string.Empty
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{(int)condition.Fields}:{(condition.UseRegex ? 1 : 0)}:{(condition.IgnoreCase ? 1 : 0)}:{condition.Pattern}");
}
