using System.Globalization;
using System.Text;
using PeerCast.Nova.Core.Import;

namespace PeerCast.Nova.App;

/// <summary>
/// <see cref="PeCaRecorderImportDialog"/> の UI 非依存な状態・プレビュー整形モデル。
/// </summary>
internal sealed class PeCaRecorderImportDialogModel
{
    internal static readonly ImportCategory[] OrderedCategories =
    [
        ImportCategory.YellowPages,
        ImportCategory.FiltersAndNg,
        ImportCategory.Notifications,
        ImportCategory.AutoRefresh,
        ImportCategory.Recording,
        ImportCategory.ExternalPlayer,
    ];

    private readonly Dictionary<ImportCategory, bool> _selectedCategories = new()
    {
        [ImportCategory.YellowPages] = false,
        [ImportCategory.FiltersAndNg] = false,
        [ImportCategory.Notifications] = false,
        [ImportCategory.AutoRefresh] = false,
        [ImportCategory.Recording] = false,
        [ImportCategory.ExternalPlayer] = false,
    };

    public PeCaRecorderImportInput? Input { get; private set; }
    public ImportCandidateBundle? Bundle { get; private set; }
    public CurrentNovaSettingsSnapshot? CurrentSnapshot { get; private set; }
    public ImportPlan? Plan { get; private set; }
    public SettingsImportApplyResult? LastApplyResult { get; private set; }
    public bool IncludeDisabledYellowPages { get; private set; }
    public bool IsBusy { get; set; }
    public string StatusText { get; set; } = "PeCaRecorder フォルダ、または PeCaRecorder.ini / Filter.ini を選択してください。";

    public bool CanExecute => !IsBusy && Plan is not null && GetSelectedApplicableCount() > 0;

    public string DetectedFilesSummary
    {
        get
        {
            if (Plan is null)
            {
                return "検出ファイル: （未選択）";
            }

            if (Plan.DetectedFiles.Count == 0)
            {
                return "検出ファイル: なし（PeCaRecorder.ini / Filter.ini が見つかりませんでした）";
            }

            return "検出ファイル: " + string.Join(" / ", Plan.DetectedFiles.Select(Path.GetFileName));
        }
    }

    public void SetSource(
        PeCaRecorderImportInput input,
        ImportCandidateBundle bundle,
        CurrentNovaSettingsSnapshot currentSnapshot)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentNullException.ThrowIfNull(currentSnapshot);

        Input = input;
        Bundle = bundle;
        CurrentSnapshot = currentSnapshot;
        LastApplyResult = null;
        RebuildPlan(resetCategorySelection: true);
    }

    public void SetIncludeDisabledYellowPages(bool includeDisabled)
    {
        if (IncludeDisabledYellowPages == includeDisabled)
        {
            return;
        }

        IncludeDisabledYellowPages = includeDisabled;
        if (Bundle is not null && CurrentSnapshot is not null)
        {
            RebuildPlan(resetCategorySelection: false);
        }
    }

    public bool IsCategorySelected(ImportCategory category) =>
        _selectedCategories.TryGetValue(category, out var selected) && selected;

    public void SetCategorySelected(ImportCategory category, bool selected) =>
        _selectedCategories[category] = selected;

    public IReadOnlySet<ImportCategory> GetSelectedCategorySet() =>
        _selectedCategories
            .Where(static pair => pair.Value)
            .Select(static pair => pair.Key)
            .ToHashSet();

    public int GetSelectedApplicableCount()
    {
        if (Plan is null)
        {
            return 0;
        }

        var count = 0;
        foreach (var category in OrderedCategories)
        {
            if (!IsCategorySelected(category))
            {
                continue;
            }

            count += Plan.GetCategorySummary(category).ApplicableCount(overwriteConflicts: false);
        }

        return count;
    }

    public string FormatCategoryLabel(ImportCategory category)
    {
        var name = GetCategoryDisplayName(category);
        if (Plan is null)
        {
            return name;
        }

        var summary = Plan.GetCategorySummary(category);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{name}（追加 {summary.AddCount} / 重複 {summary.SkipDuplicateCount} / 競合 {summary.ConflictCount} / 警告 {summary.WarningCount + summary.UnsupportedCount}）");
    }

    public string BuildPreviewDetailsText()
    {
        if (LastApplyResult is { } applied)
        {
            var resultBuilder = new StringBuilder();
            resultBuilder.AppendLine("=== インポート適用結果 ===");
            resultBuilder.AppendLine(applied.Message);
            if (applied.Diagnostics.Count > 0)
            {
                resultBuilder.AppendLine();
                resultBuilder.AppendLine("=== 診断メッセージ ===");
                foreach (var d in applied.Diagnostics)
                {
                    resultBuilder.AppendLine(CultureInfo.InvariantCulture, $"[{d.Severity}] ({d.SourceFile}{(d.Section is null ? "" : $" [{d.Section}]")}) {d.Message}");
                }
            }

            return resultBuilder.ToString();
        }

        if (Plan is null)
        {
            return "フォルダまたは INI ファイルを選択すると、ここにインポート予定項目と診断メッセージが表示されます。\r\n" +
                   "※ Visual.ini は対象外です。既存設定は上書きせず、適用前に自動バックアップを作成します。";
        }

        var sb = new StringBuilder();
        if (Plan.DisabledYellowPagesExcludedCount > 0)
        {
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"※ 無効 (bCheck=0) の YP {Plan.DisabledYellowPagesExcludedCount} 件は既定で除外されています（上のチェックで含められます）。"));
            sb.AppendLine();
        }

        sb.AppendLine("=== ドライラン予定項目 ===");
        if (Plan.Items.Count == 0)
        {
            sb.AppendLine("（取り込み可能な項目がありません）");
        }
        else
        {
            foreach (var item in Plan.Items)
            {
                var tag = item.Action switch
                {
                    ImportPlanItemAction.Add => "追加",
                    ImportPlanItemAction.SkipDuplicate => "重複スキップ",
                    ImportPlanItemAction.Conflict => "競合維持",
                    ImportPlanItemAction.Unsupported => "未対応",
                    _ => item.Action.ToString(),
                };
                sb.AppendLine(CultureInfo.InvariantCulture, $"[{tag}] {GetCategoryDisplayName(item.Category)}: {item.DisplayName} — {item.Detail}");
            }
        }

        if (Plan.Diagnostics.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("=== 診断・警告メッセージ ===");
            foreach (var d in Plan.Diagnostics)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"[{d.Severity}] ({d.SourceFile}{(d.Section is null ? "" : $" [{d.Section}]")}) {d.Message}");
            }
        }

        return sb.ToString();
    }

    public void RecordApplyResult(SettingsImportApplyResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        LastApplyResult = result;
        StatusText = result.Succeeded
            ? $"インポート完了: {result.AddedCount} 件適用しました。"
            : result.Message;
    }

    public static string GetCategoryDisplayName(ImportCategory category) =>
        category switch
        {
            ImportCategory.YellowPages => "Yellow Pages",
            ImportCategory.FiltersAndNg => "フィルタ・NG",
            ImportCategory.Notifications => "通知設定",
            ImportCategory.AutoRefresh => "自動更新",
            ImportCategory.Recording => "録画設定",
            ImportCategory.ExternalPlayer => "外部プレイヤー",
            _ => category.ToString(),
        };

    private void RebuildPlan(bool resetCategorySelection)
    {
        Plan = SettingsImportPlanner.BuildPlan(
            Bundle!,
            CurrentSnapshot!,
            new SettingsImportOptions(IncludeDisabledYellowPages: IncludeDisabledYellowPages));

        foreach (var category in OrderedCategories)
        {
            var summary = Plan.GetCategorySummary(category);
            if (resetCategorySelection)
            {
                _selectedCategories[category] = summary.AddCount > 0;
            }
        }

        var totalAdd = OrderedCategories.Sum(c => Plan.GetCategorySummary(c).AddCount);
        var totalSkip = OrderedCategories.Sum(c => Plan.GetCategorySummary(c).SkipDuplicateCount);
        var totalWarn = Plan.Diagnostics.Count(static d => d.Severity is ImportDiagnosticSeverity.Warning or ImportDiagnosticSeverity.Error);
        StatusText = string.Create(
            CultureInfo.InvariantCulture,
            $"解析完了: 追加予定 {totalAdd} 件 / 重複スキップ {totalSkip} 件 / 診断警告 {totalWarn} 件");
    }
}
