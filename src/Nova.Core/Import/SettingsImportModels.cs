namespace PeerCast.Nova.Core.Import;

/// <summary>
/// インポート対象の設定カテゴリ。
/// </summary>
public enum ImportCategory
{
    YellowPages,
    FiltersAndNg,
    Notifications,
    AutoRefresh,
    Recording,
    ExternalPlayer,
}

/// <summary>
/// インポート解析・計画時に記録される診断メッセージの重要度。
/// </summary>
public enum ImportDiagnosticSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>
/// ドライラン計画における各項目の処理分類。
/// </summary>
public enum ImportPlanItemAction
{
    Add,
    SkipDuplicate,
    Conflict,
    Unsupported,
}

/// <summary>
/// PeCaRecorder 互換フィルタの 15 対象フィールド。
/// </summary>
[Flags]
public enum ImportFilterFields
{
    None = 0,
    ChannelName = 1 << 0,
    Genre = 1 << 1,
    Detail = 1 << 2,
    Comment = 1 << 3,
    Artist = 1 << 4,
    Title = 1 << 5,
    Album = 1 << 6,
    YellowPageName = 1 << 7,
    YellowPageUrl = 1 << 8,
    ContactUrl = 1 << 9,
    TrackContactUrl = 1 << 10,
    Type = 1 << 11,
    ChannelId = 1 << 12,
    Status = 1 << 13,
    TrackerIp = 1 << 14,
}

/// <summary>
/// 抽出・解析・計画時に発生した診断メッセージ。
/// </summary>
public sealed record ImportDiagnostic(
    ImportCategory? Category,
    ImportDiagnosticSeverity Severity,
    string Code,
    string SourceFile,
    string? Section,
    string Message);

/// <summary>
/// Yellow Page 候補。
/// </summary>
public sealed record ImportYellowPageCandidate(
    string Name,
    Uri IndexUri,
    string? Namespace,
    bool IsEnabled,
    string SourceSection,
    bool UrlWasNormalized = false);

/// <summary>
/// フィルタのテキスト検索条件候補。
/// </summary>
public sealed record ImportFilterTextCondition(
    string Pattern,
    ImportFilterFields Fields,
    bool UseRegex = true,
    bool IgnoreCase = true);

/// <summary>
/// チャンネルフィルタ／NG ルール候補。
/// </summary>
public sealed record ImportFilterCandidate(
    string Name,
    bool IsEnabled,
    bool AddToFavorites,
    bool IsIgnoreNg,
    ImportFilterTextCondition? BasicSearch,
    ImportFilterTextCondition? AndSearch,
    string? TextColorHex,
    string? BackgroundColorHex,
    bool IncludeInFilterSort,
    bool SuppressNotification,
    string? ValidatedAlarmSoundPath,
    string SourceSection);

/// <summary>
/// 自動更新設定候補。
/// </summary>
public sealed record ImportAutoRefreshCandidate(
    bool AutoRefreshAtStart,
    int IntervalMinutes);

/// <summary>
/// 通知設定候補。
/// </summary>
public sealed record ImportNotificationCandidate(
    bool NotifyNewChannels,
    bool NotifyFavoriteChannels,
    bool PlaySound,
    string? CustomSoundFilePath);

/// <summary>
/// 録画設定候補。
/// </summary>
public sealed record ImportRecordingCandidate(
    string? OutputDirectory,
    int? MaxConcurrentDownloads);

/// <summary>
/// 外部プレイヤー設定候補。
/// </summary>
public sealed record ImportExternalPlayerCandidate(
    string ExecutablePath,
    string? StreamTypes,
    string? RawArguments,
    string? ConvertedArguments,
    string SourceSection);

/// <summary>
/// 未対応・隔離された項目（プレビューの Unsupported 表示用）。
/// </summary>
public sealed record ImportUnsupportedCandidate(
    ImportCategory Category,
    string DisplayName,
    string Reason,
    string SourceSection);

/// <summary>
/// 抽出・解析フェーズの出力バンドル。
/// </summary>
public sealed record ImportCandidateBundle(
    IReadOnlyList<string> DetectedFiles,
    IReadOnlyList<ImportYellowPageCandidate> YellowPages,
    IReadOnlyList<ImportFilterCandidate> Filters,
    ImportAutoRefreshCandidate? AutoRefresh,
    ImportNotificationCandidate? Notifications,
    ImportRecordingCandidate? Recording,
    IReadOnlyList<ImportExternalPlayerCandidate> ExternalPlayers,
    IReadOnlyList<ImportUnsupportedCandidate> UnsupportedItems,
    IReadOnlyList<ImportDiagnostic> Diagnostics);

/// <summary>
/// 現行 Nova 設定のスナップショット（重複・競合判定用）。
/// </summary>
public sealed record CurrentNovaSettingsSnapshot(
    IReadOnlyList<ImportYellowPageCandidate> YellowPages,
    IReadOnlyList<ImportFilterCandidate> Filters,
    bool AutoRefreshAtStart,
    int? AutoRefreshIntervalMinutes,
    bool NotifyNewChannels,
    bool NotifyFavoriteChannels,
    bool PlayNotificationSound,
    string? CustomNotificationSoundFilePath,
    string? RecordingOutputDirectory,
    int? MaxConcurrentRecordings,
    string? ExternalPlayerExecutablePath,
    string? ExternalPlayerArguments);

/// <summary>
/// ドライラン計画作成オプション。
/// </summary>
public sealed record SettingsImportOptions(
    bool IncludeDisabledYellowPages = false,
    bool OverwriteConflicts = false);

/// <summary>
/// ドライラン計画の 1 項目。
/// </summary>
public sealed record ImportPlanItem(
    ImportCategory Category,
    ImportPlanItemAction Action,
    string DisplayName,
    string Detail,
    object? Payload = null);

/// <summary>
/// カテゴリ別の件数集計。
/// </summary>
public sealed record ImportPlanCategorySummary(
    ImportCategory Category,
    int AddCount,
    int SkipDuplicateCount,
    int ConflictCount,
    int UnsupportedCount,
    int WarningCount)
{
    public int ApplicableCount(bool overwriteConflicts) =>
        AddCount + (overwriteConflicts ? ConflictCount : 0);
}

/// <summary>
/// ドライラン結果（差分計画）。
/// </summary>
public sealed record ImportPlan(
    IReadOnlyList<string> DetectedFiles,
    IReadOnlyList<ImportPlanItem> Items,
    IReadOnlyList<ImportDiagnostic> Diagnostics,
    int DisabledYellowPagesExcludedCount)
{
    public ImportPlanCategorySummary GetCategorySummary(ImportCategory category)
    {
        var add = 0;
        var skip = 0;
        var conflict = 0;
        var unsupported = 0;
        foreach (var item in Items)
        {
            if (item.Category != category)
            {
                continue;
            }

            switch (item.Action)
            {
                case ImportPlanItemAction.Add:
                    add++;
                    break;
                case ImportPlanItemAction.SkipDuplicate:
                    skip++;
                    break;
                case ImportPlanItemAction.Conflict:
                    conflict++;
                    break;
                case ImportPlanItemAction.Unsupported:
                    unsupported++;
                    break;
            }
        }

        var warnings = 0;
        foreach (var diagnostic in Diagnostics)
        {
            if (diagnostic.Category == category &&
                diagnostic.Severity is ImportDiagnosticSeverity.Warning or ImportDiagnosticSeverity.Error)
            {
                warnings++;
            }
        }

        return new ImportPlanCategorySummary(category, add, skip, conflict, unsupported, warnings);
    }
}

/// <summary>
/// ターゲットへ実際に適用する差分。
/// </summary>
public sealed record SettingsImportMutation(
    IReadOnlyList<ImportYellowPageCandidate> YellowPagesToAdd,
    IReadOnlyList<ImportFilterCandidate> FiltersToAdd,
    ImportAutoRefreshCandidate? AutoRefresh,
    ImportNotificationCandidate? Notifications,
    ImportRecordingCandidate? Recording,
    ImportExternalPlayerCandidate? ExternalPlayer);

/// <summary>
/// インポート適用の結果サマリー。
/// </summary>
public sealed record SettingsImportApplyResult(
    bool Succeeded,
    string? BackupPath,
    int AddedCount,
    int SkippedCount,
    int ConflictSkippedCount,
    int UnsupportedCount,
    IReadOnlyDictionary<ImportCategory, int> AppliedByCategory,
    IReadOnlyList<ImportDiagnostic> Diagnostics,
    string Message);

/// <summary>
/// Core インポーターが Nova 設定ストアへ読み書きするための抽象境界。
/// </summary>
public interface ISettingsImportTarget
{
    ValueTask<CurrentNovaSettingsSnapshot> ReadCurrentAsync(
        CancellationToken cancellationToken = default);

    ValueTask<string> CreateBackupAsync(
        CancellationToken cancellationToken = default);

    ValueTask ApplyAsync(
        SettingsImportMutation mutation,
        CancellationToken cancellationToken = default);
}
