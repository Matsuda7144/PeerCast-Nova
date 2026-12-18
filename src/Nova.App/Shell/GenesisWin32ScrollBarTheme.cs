using System.Runtime.InteropServices;
using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

/// <summary>
/// Win32 スクロールバー向けダークテーマ適用ヘルパー（ハイコントラスト時はシステム既定を維持）。
/// </summary>
internal static class GenesisWin32ScrollBarTheme
{
    internal const string DarkModeExplorerAppName = "DarkMode_Explorer";
    internal const string LightExplorerAppName = "Explorer";
    internal const string DisabledThemeValue = " ";
    private const uint ListViewMessageGetHeader = 0x101F;

    internal static (string? ApplicationName, string? SubIdList) ResolveListViewTheme(bool? highContrast) =>
        ResolveDarkScrollBarTheme(highContrast);

    internal static (string? ApplicationName, string? SubIdList) ResolveListViewTheme(bool? highContrast, bool isLightTheme) =>
        ResolveScrollBarTheme(highContrast, isLightTheme);

    internal static (string? ApplicationName, string? SubIdList) ResolveDarkScrollBarTheme(bool? highContrast) =>
        ResolveScrollBarTheme(highContrast, isLightTheme: false);

    internal static (string? ApplicationName, string? SubIdList) ResolveScrollBarTheme(bool? highContrast, bool isLightTheme) =>
        highContrast == false
            ? (isLightTheme ? LightExplorerAppName : DarkModeExplorerAppName, null)
            : (null, null);

    internal static bool ApplyListViewTheme(
        nint listView,
        Func<bool?> highContrast,
        Func<nint, string?, string?, int> setTheme,
        Func<nint, nint> getHeader,
        Func<bool>? isLightTheme = null)
    {
        ArgumentNullException.ThrowIfNull(highContrast);
        ArgumentNullException.ThrowIfNull(setTheme);
        ArgumentNullException.ThrowIfNull(getHeader);

        if (listView == 0)
        {
            return false;
        }

        var (applicationName, subIdList) = ResolveListViewTheme(highContrast(), isLightTheme?.Invoke() ?? false);
        _ = setTheme(listView, applicationName, subIdList);

        var header = getHeader(listView);
        if (header != 0)
        {
            _ = setTheme(header, DisabledThemeValue, DisabledThemeValue);
        }

        return true;
    }

    internal static bool ApplyDarkScrollBarTheme(
        nint control,
        Func<bool?> highContrast,
        Func<nint, string?, string?, int> setTheme,
        Func<bool>? isLightTheme = null)
    {
        ArgumentNullException.ThrowIfNull(highContrast);
        ArgumentNullException.ThrowIfNull(setTheme);

        if (control == 0)
        {
            return false;
        }

        var (applicationName, subIdList) = ResolveScrollBarTheme(highContrast(), isLightTheme?.Invoke() ?? false);
        _ = setTheme(control, applicationName, subIdList);
        return true;
    }

    internal static void ApplyListViewTheme(nint listView)
    {
        if (!OperatingSystem.IsWindows() || listView == 0)
        {
            return;
        }

        _ = ApplyListViewTheme(
            listView,
            GenesisGuiNextWindowChrome.ReadHighContrast,
            SafeSetWindowTheme,
            static lv => SendMessageW(lv, ListViewMessageGetHeader, 0, 0),
            static () => GenesisGuiNextDesign.IsLightTheme);
    }

    internal static void ApplyDarkScrollBarTheme(nint control)
    {
        if (!OperatingSystem.IsWindows() || control == 0)
        {
            return;
        }

        _ = ApplyDarkScrollBarTheme(
            control,
            GenesisGuiNextWindowChrome.ReadHighContrast,
            SafeSetWindowTheme,
            static () => GenesisGuiNextDesign.IsLightTheme);
    }

    internal static bool ApplyComboBoxDropDownScrollBarTheme(
        nint comboBox,
        Func<bool?> highContrast,
        Func<nint, string?, string?, int> setTheme,
        Func<nint, nint> getDropDownList,
        Func<bool>? isLightTheme = null)
    {
        ArgumentNullException.ThrowIfNull(highContrast);
        ArgumentNullException.ThrowIfNull(setTheme);
        ArgumentNullException.ThrowIfNull(getDropDownList);

        if (comboBox == 0)
        {
            return false;
        }

        var listWindow = getDropDownList(comboBox);
        if (listWindow == 0)
        {
            return false;
        }

        return ApplyDarkScrollBarTheme(listWindow, highContrast, setTheme, isLightTheme);
    }

    internal static nint TryGetComboBoxListWindow(nint comboBox)
    {
        if (!OperatingSystem.IsWindows() || comboBox == 0)
        {
            return 0;
        }

        var info = new Win32ComboBoxInfo { Size = (uint)Marshal.SizeOf<Win32ComboBoxInfo>() };
        return GetComboBoxInfo(comboBox, ref info) ? info.ListWindow : 0;
    }

    internal static void ApplyComboBoxDropDownScrollBarTheme(nint comboBox)
    {
        if (!OperatingSystem.IsWindows() || comboBox == 0)
        {
            return;
        }

        _ = ApplyComboBoxDropDownScrollBarTheme(
            comboBox,
            GenesisGuiNextWindowChrome.ReadHighContrast,
            SafeSetWindowTheme,
            TryGetComboBoxListWindow,
            static () => GenesisGuiNextDesign.IsLightTheme);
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
