using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

/// <summary>
/// Modern（ダーク）モード時の Win32 スクロールバー向けテーマ適用ヘルパー。
/// </summary>
internal static class GenesisWin32ScrollBarTheme
{
    internal const string DarkModeExplorerAppName = "DarkMode_Explorer";
    internal const string DisabledThemeValue = " ";
    private const uint ListViewMessageGetHeader = 0x101F;

    internal static (string? ApplicationName, string? SubIdList) ResolveListViewTheme(
        bool modernAppearance,
        bool? highContrast)
    {
        if (!modernAppearance)
        {
            return (DisabledThemeValue, DisabledThemeValue);
        }

        return ResolveDarkScrollBarTheme(highContrast);
    }

    internal static (string? ApplicationName, string? SubIdList) ResolveDarkScrollBarTheme(bool? highContrast) =>
        highContrast == false
            ? (DarkModeExplorerAppName, null)
            : (null, null);

    internal static bool ApplyListViewTheme(
        nint listView,
        bool modernAppearance,
        Func<bool?> highContrast,
        Func<nint, string?, string?, int> setTheme,
        Func<nint, nint> getHeader)
    {
        ArgumentNullException.ThrowIfNull(highContrast);
        ArgumentNullException.ThrowIfNull(setTheme);
        ArgumentNullException.ThrowIfNull(getHeader);

        if (listView == 0)
        {
            return false;
        }

        var (applicationName, subIdList) = ResolveListViewTheme(modernAppearance, highContrast());
        _ = setTheme(listView, applicationName, subIdList);

        if (modernAppearance)
        {
            var header = getHeader(listView);
            if (header != 0)
            {
                _ = setTheme(header, DisabledThemeValue, DisabledThemeValue);
            }
        }

        return true;
    }

    internal static bool ApplyDarkScrollBarTheme(
        nint control,
        bool applyDarkTheme,
        Func<bool?> highContrast,
        Func<nint, string?, string?, int> setTheme)
    {
        ArgumentNullException.ThrowIfNull(highContrast);
        ArgumentNullException.ThrowIfNull(setTheme);

        if (control == 0 || !applyDarkTheme)
        {
            return false;
        }

        var (applicationName, subIdList) = ResolveDarkScrollBarTheme(highContrast());
        _ = setTheme(control, applicationName, subIdList);
        return true;
    }

    internal static void ApplyListViewTheme(nint listView, bool modernAppearance)
    {
        if (!OperatingSystem.IsWindows() || listView == 0)
        {
            return;
        }

        _ = ApplyListViewTheme(
            listView,
            modernAppearance,
            GenesisGuiNextWindowChrome.ReadHighContrast,
            SafeSetWindowTheme,
            static lv => SendMessageW(lv, ListViewMessageGetHeader, 0, 0));
    }

    internal static void ApplyDarkScrollBarTheme(nint control, bool applyDarkTheme = true)
    {
        if (!OperatingSystem.IsWindows() || !applyDarkTheme || control == 0)
        {
            return;
        }

        _ = ApplyDarkScrollBarTheme(
            control,
            applyDarkTheme,
            GenesisGuiNextWindowChrome.ReadHighContrast,
            SafeSetWindowTheme);
    }

    private static int SafeSetWindowTheme(nint window, string? applicationName, string? subIdList)
    {
        try
        {
            return SetWindowTheme(window, applicationName, subIdList);
        }
        catch (DllNotFoundException)
        {
            return -1;
        }
        catch (EntryPointNotFoundException)
        {
            return -1;
        }
    }
}
