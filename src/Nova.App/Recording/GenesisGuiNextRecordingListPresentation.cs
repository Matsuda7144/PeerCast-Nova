using System.Globalization;

namespace PeerCast.Nova.App;

/// <summary>Mode-specific native schema. All transformations remain I/O-free.</summary>
internal static class GenesisGuiNextRecordingListPresentation
{
    private static readonly IReadOnlyList<GenesisNativeListColumnPresentation> ChannelColumns =
        Array.AsReadOnly(GenesisChannelListPresentation.Columns.Select(static column =>
            new GenesisNativeListColumnPresentation(column.Header, column.PreferredWidth, column.Alignment)).ToArray());

    public static IReadOnlyList<GenesisNativeListColumnPresentation> Columns(
        GenesisGuiNextTab tab, GenesisGuiNextRecordingPageMode mode) =>
        tab == GenesisGuiNextTab.Publishing ? GenesisGuiNextPublishingPresentation.Columns :
        tab == GenesisGuiNextTab.Logs ? GenesisGuiNextLogProjection.Columns :
        tab == GenesisGuiNextTab.Filters ? GenesisChannelFiltersListPresentation.Columns
        : tab != GenesisGuiNextTab.Recording ? ChannelColumns : mode switch
        {
            GenesisGuiNextRecordingPageMode.History => GenesisRecordingHistoryListPresentation.Columns,
            GenesisGuiNextRecordingPageMode.Library => GenesisRecordingLibraryListPresentation.Columns,
            GenesisGuiNextRecordingPageMode.Rules => GenesisRecordingRulesListPresentation.Columns,
            _ => ChannelColumns,
        };

    internal static bool UsesChannelColumns(IReadOnlyList<GenesisNativeListColumnPresentation>? columns) =>
        ReferenceEquals(columns, ChannelColumns);

    public static string[] Values(GenesisGuiNextNativeTabRow row) =>
        row.Publishing is { } publishing ? GenesisGuiNextPublishingPresentation.Values(publishing) :
        row.Log is { } log ? GenesisGuiNextLogProjection.Values(log) :
        row.ChannelFilter is { } filter ? GenesisChannelFiltersListPresentation.CreateRowValues(filter)
        : row.RecordingHistory is { } history ? GenesisRecordingHistoryListPresentation.CreateRowValues(history)
        : row.RecordingLibrary is { } library ? GenesisRecordingLibraryListPresentation.CreateRowValues(library)
        : row.RecordingRule is { } rule ? GenesisRecordingRulesListPresentation.CreateRowValues(rule)
        : GenesisChannelListPresentation.CreateRowValues(row.DisplayChannel);

    internal static string[] ModernValues(GenesisGuiNextNativeTabRow row, GenesisGuiNextTab tab,
        IReadOnlyList<GenesisNativeListColumnPresentation> columns)
    {
        var values = Values(row);
        if (tab != GenesisGuiNextTab.Channels && UsesChannelColumns(columns))
            for (var i = (int)GenesisChannelColumn.ListenerRelay; i < values.Length; i++)
                if (string.IsNullOrEmpty(values[i])) values[i] = "—";
        return values;
    }

    // Remove rows before changing their schema. On failure, erase partial columns
    // and leave an inert empty list rather than pairing old payloads with new cells.
    public static bool TryReplaceColumns(Func<bool> clearRows, Func<bool> replaceColumns, Action clearColumns)
    {
        if (!clearRows()) return false;
        if (replaceColumns()) return true;
        clearColumns();
        return false;
    }
}

internal sealed class GenesisNativeColumnWidthMemory
{
    private const int MinimumColumnWidth = 24;
    private readonly Dictionary<IReadOnlyList<GenesisNativeListColumnPresentation>, int[]> _widthsBySchema =
        new(ReferenceEqualityComparer.Instance);

    public void Capture(
        IReadOnlyList<GenesisNativeListColumnPresentation>? schema,
        IReadOnlyList<int> widths)
    {
        ArgumentNullException.ThrowIfNull(widths);
        if (schema is null || widths.Count != schema.Count || schema.Count == 0)
        {
            return;
        }

        var normalized = new int[widths.Count];
        for (var i = 0; i < widths.Count; i++)
        {
            if (widths[i] <= 0)
            {
                return;
            }

            normalized[i] = Math.Max(MinimumColumnWidth, widths[i]);
        }

        _widthsBySchema[schema] = normalized;
    }

    public IReadOnlyList<GenesisNativeListColumnPresentation> ApplySavedWidths(
        IReadOnlyList<GenesisNativeListColumnPresentation> schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        if (!_widthsBySchema.TryGetValue(schema, out var saved) || saved.Length != schema.Count)
        {
            return schema;
        }

        var adjusted = new GenesisNativeListColumnPresentation[schema.Count];
        for (var i = 0; i < schema.Count; i++)
        {
            var column = schema[i];
            adjusted[i] = column with { PreferredWidth = saved[i] };
        }

        return Array.AsReadOnly(adjusted);
    }
}

internal static class GenesisChannelFiltersListPresentation
{
    public static IReadOnlyList<GenesisNativeListColumnPresentation> Columns { get; } =
        Array.AsReadOnly(
            new GenesisNativeListColumnPresentation[]
            {
                new("状態", 64, GenesisChannelColumnAlignment.Left),
                new("フィルタ名", 200, GenesisChannelColumnAlignment.Left),
                new("処理", 160, GenesisChannelColumnAlignment.Left),
                new("優先順", 72, GenesisChannelColumnAlignment.Right),
                new("条件概要", 640, GenesisChannelColumnAlignment.Left),
            });

    public static string[] CreateRowValues(GenesisGuiNextChannelFilterRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return
        [
            row.Rule.IsEnabled ? "有効" : "無効",
            row.Rule.Name,
            row.ActionSummary,
            row.PersistedIndex.ToString(CultureInfo.InvariantCulture),
            row.CriteriaSummary,
        ];
    }
}
