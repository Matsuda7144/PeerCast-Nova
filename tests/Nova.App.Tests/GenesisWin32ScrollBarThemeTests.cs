namespace PeerCast.Nova.App.Tests;

public sealed class GenesisWin32ScrollBarThemeTests
{
    [Theory]
    [InlineData(false, false, " ", " ")]
    [InlineData(false, true, " ", " ")]
    [InlineData(false, null, " ", " ")]
    [InlineData(true, false, GenesisWin32ScrollBarTheme.DarkModeExplorerAppName, null)]
    [InlineData(true, true, null, null)]
    [InlineData(true, null, null, null)]
    public void ResolveListViewThemeMatchesAppearanceAndHighContrast(
        bool modernAppearance,
        bool? highContrast,
        string? expectedAppName,
        string? expectedSubIdList)
    {
        var (appName, subIdList) = GenesisWin32ScrollBarTheme.ResolveListViewTheme(modernAppearance, highContrast);
        Assert.Equal(expectedAppName, appName);
        Assert.Equal(expectedSubIdList, subIdList);
    }

    [Fact]
    public void ApplyListViewThemeAppliesDarkModeExplorerThenResetsHeaderThemeInModernMode()
    {
        var calls = new List<(nint Window, string? AppName, string? SubIdList)>();
        var listView = (nint)0x1001;
        var header = (nint)0x2002;

        var applied = GenesisWin32ScrollBarTheme.ApplyListViewTheme(
            listView,
            modernAppearance: true,
            () => false,
            (window, appName, subIdList) =>
            {
                calls.Add((window, appName, subIdList));
                return 0;
            },
            lv =>
            {
                Assert.Equal(listView, lv);
                return header;
            });

        Assert.True(applied);
        Assert.Equal(
            [
                (listView, GenesisWin32ScrollBarTheme.DarkModeExplorerAppName, null),
                (header, GenesisWin32ScrollBarTheme.DisabledThemeValue, GenesisWin32ScrollBarTheme.DisabledThemeValue),
            ],
            calls);
    }

    [Fact]
    public void ApplyListViewThemeKeepsClassicModeAndSkipsHeaderLookup()
    {
        var calls = new List<(nint Window, string? AppName, string? SubIdList)>();
        var headerLookups = 0;
        var listView = (nint)0x1001;

        var applied = GenesisWin32ScrollBarTheme.ApplyListViewTheme(
            listView,
            modernAppearance: false,
            () => false,
            (window, appName, subIdList) =>
            {
                calls.Add((window, appName, subIdList));
                return 0;
            },
            _ =>
            {
                headerLookups++;
                return (nint)0x2002;
            });

        Assert.True(applied);
        Assert.Equal(0, headerLookups);
        Assert.Equal(
            [(listView, GenesisWin32ScrollBarTheme.DisabledThemeValue, GenesisWin32ScrollBarTheme.DisabledThemeValue)],
            calls);
    }

    [Fact]
    public void ApplyListViewThemeReturnsFalseForZeroHandle()
    {
        var calls = 0;
        var applied = GenesisWin32ScrollBarTheme.ApplyListViewTheme(
            0,
            modernAppearance: true,
            () => false,
            (_, _, _) => { calls++; return 0; },
            _ => 0);

        Assert.False(applied);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(null, null)]
    public void ApplyDarkScrollBarThemeAppliesExpectedThemeAndIgnoresClassicOrZeroHandle(
        bool? highContrast,
        string? _)
    {
        var calls = new List<(nint Window, string? AppName, string? SubIdList)>();
        var control = (nint)0x3003;

        Assert.False(GenesisWin32ScrollBarTheme.ApplyDarkScrollBarTheme(
            0,
            applyDarkTheme: true,
            () => highContrast,
            (window, appName, subIdList) => { calls.Add((window, appName, subIdList)); return 0; }));
        Assert.False(GenesisWin32ScrollBarTheme.ApplyDarkScrollBarTheme(
            control,
            applyDarkTheme: false,
            () => highContrast,
            (window, appName, subIdList) => { calls.Add((window, appName, subIdList)); return 0; }));
        Assert.Empty(calls);

        Assert.True(GenesisWin32ScrollBarTheme.ApplyDarkScrollBarTheme(
            control,
            applyDarkTheme: true,
            () => highContrast,
            (window, appName, subIdList) => { calls.Add((window, appName, subIdList)); return 0; }));

        var expectedApp = highContrast == false ? GenesisWin32ScrollBarTheme.DarkModeExplorerAppName : null;
        Assert.Equal([(control, expectedApp, (string?)null)], calls);
    }
}
