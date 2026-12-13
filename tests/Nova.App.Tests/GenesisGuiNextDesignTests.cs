using PeerCast.Nova.Foundation.Configuration;

namespace PeerCast.Nova.App.Tests;

public sealed class GenesisGuiNextDesignTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SelectionRemainsDistinctEvenWhenPointerLeavesOrEnters(bool hot)
    {
        Assert.Equal(GenesisGuiNextDesign.Selected, GenesisGuiNextDesign.RowBackground(true, hot));
        Assert.Equal(GenesisGuiNextDesign.Selected, GenesisGuiNextDesign.NavigationBackground(true, hot));
        Assert.NotEqual(GenesisGuiNextDesign.Selected, GenesisGuiNextDesign.RowBackground(false, hot));
        Assert.NotEqual(GenesisGuiNextDesign.Selected, GenesisGuiNextDesign.NavigationBackground(false, hot));
    }

    public static IEnumerable<object[]> PaletteReadabilityPairs()
    {
        foreach (var (name, palette) in new[]
        {
            ("Dark", GenesisGuiNextThemePalette.Dark),
            ("Light", GenesisGuiNextThemePalette.Light),
        })
        {
            yield return [name, "Text/List", palette.Text, palette.List];
            yield return [name, "Text/Selected", palette.Text, palette.Selected];
            yield return [name, "Text/Hover", palette.Text, palette.Hover];
            yield return [name, "SecondaryText/Header", palette.SecondaryText, palette.Header];
            yield return [name, "SecondaryText/Panel", palette.SecondaryText, palette.Panel];
            yield return [name, "SecondaryText/Input", palette.SecondaryText, palette.Input];
            yield return [name, "PrimaryButtonText/PrimaryButton", palette.PrimaryButtonText, palette.PrimaryButton];
            yield return [name, "Success/Panel", palette.Success, palette.Panel];
            yield return [name, "Recording/Panel", palette.Recording, palette.Panel];
            yield return [name, "Warning/Panel", palette.Warning, palette.Panel];
        }
    }

    [Theory]
    [MemberData(nameof(PaletteReadabilityPairs))]
    public void MainTextAndSecondaryLabelsRemainReadable(string paletteName, string pairName, int foreground, int background)
    {
        _ = paletteName;
        _ = pairName;
        var first = Luminance(foreground);
        var second = Luminance(background);
        Assert.True((Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05) >= 4.5);
    }

    [Theory]
    [InlineData(null, NovaThemeMode.Dark)]
    [InlineData("", NovaThemeMode.Dark)]
    [InlineData("unknown", NovaThemeMode.Dark)]
    [InlineData("Dark", NovaThemeMode.Dark)]
    [InlineData(" light ", NovaThemeMode.Light)]
    [InlineData("SYSTEM", NovaThemeMode.System)]
    public void ThemeModeParserHandlesKnownAndFallbackValues(string? raw, NovaThemeMode expected)
    {
        Assert.Equal(expected, NovaThemeModeParser.Parse(raw));
    }

    [Theory]
    [InlineData(NovaThemeMode.Dark, true, false)]
    [InlineData(NovaThemeMode.Dark, false, false)]
    [InlineData(NovaThemeMode.Light, false, true)]
    [InlineData(NovaThemeMode.System, true, true)]
    [InlineData(NovaThemeMode.System, false, false)]
    [InlineData(NovaThemeMode.System, null, false)]
    public void ResolveEffectiveThemeFollowsModeAndSystemPreference(
        NovaThemeMode mode,
        bool? systemUsesLight,
        bool expectedLight)
    {
        var expected = expectedLight ? GenesisGuiNextEffectiveTheme.Light : GenesisGuiNextEffectiveTheme.Dark;
        Assert.Equal(expected, GenesisGuiNextTheme.ResolveEffectiveTheme(mode, () => systemUsesLight));
    }

    private static double Luminance(int color)
    {
        static double Component(int value)
        {
            var fraction = value / 255.0;
            return fraction <= 0.04045 ? fraction / 12.92 : Math.Pow((fraction + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Component(color & 255) + 0.7152 * Component(color >> 8 & 255) + 0.0722 * Component(color >> 16 & 255);
    }
}
