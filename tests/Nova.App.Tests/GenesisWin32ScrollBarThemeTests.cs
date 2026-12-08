namespace PeerCast.Nova.App.Tests;

public sealed class GenesisWin32ScrollBarThemeTests
{
    [Theory]
    [InlineData(false, GenesisWin32ScrollBarTheme.DarkModeExplorerAppName, null)]
    [InlineData(true, null, null)]
    [InlineData(null, null, null)]
    public void ResolveListViewThemeMatchesHighContrast(
        bool? highContrast,
        string? expectedAppName,
        string? expectedSubIdList)
    {
        var (appName, subIdList) = GenesisWin32ScrollBarTheme.ResolveListViewTheme(highContrast);
        Assert.Equal(expectedAppName, appName);
        Assert.Equal(expectedSubIdList, subIdList);
    }

    [Fact]
    public void ApplyListViewThemeAppliesDarkModeExplorerThenResetsHeaderTheme()
    {
        var calls = new List<(nint Window, string? AppName, string? SubIdList)>();
        var listView = (nint)0x1001;
        var header = (nint)0x2002;

        var applied = GenesisWin32ScrollBarTheme.ApplyListViewTheme(
            listView,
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
    public void ApplyListViewThemeReturnsFalseForZeroHandle()
    {
        var calls = 0;
        var applied = GenesisWin32ScrollBarTheme.ApplyListViewTheme(
            0,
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
    public void ApplyDarkScrollBarThemeAppliesExpectedThemeAndIgnoresZeroHandle(
        bool? highContrast,
        string? _)
    {
        var calls = new List<(nint Window, string? AppName, string? SubIdList)>();
        var control = (nint)0x3003;

        Assert.False(GenesisWin32ScrollBarTheme.ApplyDarkScrollBarTheme(
            0,
            () => highContrast,
            (window, appName, subIdList) => { calls.Add((window, appName, subIdList)); return 0; }));
        Assert.Empty(calls);

        Assert.True(GenesisWin32ScrollBarTheme.ApplyDarkScrollBarTheme(
            control,
            () => highContrast,
            (window, appName, subIdList) => { calls.Add((window, appName, subIdList)); return 0; }));

        var expectedApp = highContrast == false ? GenesisWin32ScrollBarTheme.DarkModeExplorerAppName : null;
        Assert.Equal([(control, expectedApp, (string?)null)], calls);
    }
}
