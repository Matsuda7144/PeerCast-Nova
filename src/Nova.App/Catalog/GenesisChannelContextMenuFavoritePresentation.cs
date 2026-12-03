namespace PeerCast.Nova.App;

internal static class GenesisChannelContextMenuFavoritePresentation
{
    internal const string AddFavoriteText = "Add Favorite";
    internal const string RemoveFavoriteText = "Remove Favorite";

    public static string? Resolve(
        GenesisGuiNextTabsViewModel? tabs,
        GenesisGuiNextNativeTabRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (tabs is null || tabs.SelectedTab is GenesisGuiNextTab.Playing or
            GenesisGuiNextTab.Recording or GenesisGuiNextTab.Filters)
        {
            return null;
        }

        if (tabs.IsManualFavorite(row.DisplayChannel))
        {
            return RemoveFavoriteText;
        }

        return row.InteractiveChannel is null
            ? null
            : AddFavoriteText;
    }
}

internal static class GenesisChannelContextMenuNgPresentation
{
    internal const string AddNgText = "NGに追加";
    internal const string RemoveNgText = "NGから削除";

    public static string? Resolve(
        GenesisGuiNextTabsViewModel? tabs,
        GenesisGuiNextNativeTabRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (tabs is null || tabs.SelectedTab is GenesisGuiNextTab.Playing or
            GenesisGuiNextTab.Recording or GenesisGuiNextTab.Filters)
        {
            return null;
        }

        if (tabs.IsManualNg(row.DisplayChannel))
        {
            return RemoveNgText;
        }

        return row.InteractiveChannel is null
            ? null
            : AddNgText;
    }
}
