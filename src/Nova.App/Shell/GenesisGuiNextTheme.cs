using Microsoft.Win32;
using PeerCast.Nova.Foundation.Configuration;

namespace PeerCast.Nova.App;

internal enum GenesisGuiNextEffectiveTheme
{
    Dark = 0,
    Light = 1,
}

/// <summary>Win32 COLORREF (0x00BBGGRR) ベースの UI 配色パレット。</summary>
internal sealed record GenesisGuiNextThemePalette(
    int Background,
    int Sidebar,
    int Panel,
    int Input,
    int List,
    int Header,
    int Border,
    int Separator,
    int Selected,
    int Hover,
    int Accent,
    int Text,
    int SecondaryText,
    int DisabledText,
    int PrimaryButton,
    int PrimaryButtonText,
    int Success,
    int Recording,
    int Warning,
    int Special,
    int RelayFull,
    int RelaySelf,
    int LogError,
    int LogWarning,
    int LogInfo,
    int WindowBackgroundFallback)
{
    internal static GenesisGuiNextThemePalette Dark { get; } = new(
        Background: 0x00201708,
        Sidebar: 0x00301C09,
        Panel: 0x0033230D,
        Input: 0x00422B10,
        List: 0x002E1F0B,
        Header: 0x003C2910,
        Border: 0x006D4920,
        Separator: 0x00463016,
        Selected: 0x00C65B08,
        Hover: 0x005B3512,
        Accent: 0x00FFBF00,
        Text: 0x00FFF7EC,
        SecondaryText: 0x00CBB69A,
        DisabledText: 0x0093826C,
        PrimaryButton: 0x0055320F,
        PrimaryButtonText: 0x00FFF7EC,
        Success: 0x0075D942,
        Recording: 0x006660EE,
        Warning: 0x004ABCF5,
        Special: 0x00DA8AB6,
        RelayFull: 0x00FFB055,
        RelaySelf: 0x00F5EA5C,
        LogError: 0x008080FF,
        LogWarning: 0x0080C8FF,
        LogInfo: 0x00F7F4F2,
        WindowBackgroundFallback: 0x00412917);

    internal static GenesisGuiNextThemePalette Light { get; } = new(
        Background: 0x00F8F3EE,
        Sidebar: 0x00F6EEE6,
        Panel: 0x00FBF8F5,
        Input: 0x00FFFFFF,
        List: 0x00FFFFFF,
        Header: 0x00F7F1EB,
        Border: 0x00D8CABC,
        Separator: 0x00EEE5DC,
        Selected: 0x00FFEAD8,
        Hover: 0x00FCF3EA,
        Accent: 0x00CE630B,
        Text: 0x00302214,
        SecondaryText: 0x006B5947,
        DisabledText: 0x00A09283,
        PrimaryButton: 0x00CE630B,
        PrimaryButtonText: 0x00FFFFFF,
        Success: 0x00477315,
        Recording: 0x002B1EC8,
        Warning: 0x00005B9A,
        Special: 0x00CE227E,
        RelayFull: 0x000953B4,
        RelaySelf: 0x0090740E,
        LogError: 0x002B1EC8,
        LogWarning: 0x00005B9A,
        LogInfo: 0x00302214,
        WindowBackgroundFallback: 0x00F8F3EE);
}

internal static class GenesisGuiNextTheme
{
    private const string PersonalizeKeyPath = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppsUseLightThemeValueName = "AppsUseLightTheme";

    internal static bool? ReadSystemUsesLightTheme()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            var value = Registry.GetValue(PersonalizeKeyPath, AppsUseLightThemeValueName, null);
            return value is int intValue ? intValue != 0 : null;
        }
        catch
        {
            return null;
        }
    }

    internal static GenesisGuiNextEffectiveTheme ResolveEffectiveTheme(
        NovaThemeMode mode,
        Func<bool?>? readSystemUsesLightTheme = null) => mode switch
        {
            NovaThemeMode.Light => GenesisGuiNextEffectiveTheme.Light,
            NovaThemeMode.System => (readSystemUsesLightTheme ?? ReadSystemUsesLightTheme)() == true
                ? GenesisGuiNextEffectiveTheme.Light
                : GenesisGuiNextEffectiveTheme.Dark,
            _ => GenesisGuiNextEffectiveTheme.Dark,
        };

    internal static GenesisGuiNextThemePalette PaletteFor(GenesisGuiNextEffectiveTheme effectiveTheme) =>
        effectiveTheme == GenesisGuiNextEffectiveTheme.Light
            ? GenesisGuiNextThemePalette.Light
            : GenesisGuiNextThemePalette.Dark;
}
