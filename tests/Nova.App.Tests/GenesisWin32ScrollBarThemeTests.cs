using System.Runtime.InteropServices;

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

    [Theory]
    [InlineData(false, true, GenesisWin32ScrollBarTheme.LightExplorerAppName)]
    [InlineData(false, false, GenesisWin32ScrollBarTheme.DarkModeExplorerAppName)]
    [InlineData(true, true, null)]
    [InlineData(null, true, null)]
    public void ResolveScrollBarThemeSupportsLightAndDarkWhileRespectingHighContrast(
        bool? highContrast,
        bool isLightTheme,
        string? expectedAppName)
    {
        var (appName, subIdList) = GenesisWin32ScrollBarTheme.ResolveScrollBarTheme(highContrast, isLightTheme);
        Assert.Equal(expectedAppName, appName);
        Assert.Null(subIdList);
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

    [Theory]
    [InlineData(false, GenesisWin32ScrollBarTheme.DarkModeExplorerAppName)]
    [InlineData(true, null)]
    [InlineData(null, null)]
    public void ApplyComboBoxDropDownScrollBarThemeTargetsListWindowOnly(
        bool? highContrast,
        string? expectedAppName)
    {
        var calls = new List<(nint Window, string? AppName, string? SubIdList)>();
        var comboBox = (nint)0x4001;
        var listWindow = (nint)0x4002;

        Assert.False(GenesisWin32ScrollBarTheme.ApplyComboBoxDropDownScrollBarTheme(
            0,
            () => highContrast,
            (window, appName, subIdList) => { calls.Add((window, appName, subIdList)); return 0; },
            _ => listWindow));
        Assert.False(GenesisWin32ScrollBarTheme.ApplyComboBoxDropDownScrollBarTheme(
            comboBox,
            () => highContrast,
            (window, appName, subIdList) => { calls.Add((window, appName, subIdList)); return 0; },
            _ => 0));
        Assert.Empty(calls);

        Assert.True(GenesisWin32ScrollBarTheme.ApplyComboBoxDropDownScrollBarTheme(
            comboBox,
            () => highContrast,
            (window, appName, subIdList) => { calls.Add((window, appName, subIdList)); return 0; },
            cb =>
            {
                Assert.Equal(comboBox, cb);
                return listWindow;
            }));

        Assert.Equal([(listWindow, expectedAppName, (string?)null)], calls);
    }

    [Fact]
    public void NativeComboBoxExposesDropDownListWindowForScrollBarTheme()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var owner = CreateWindowExW(0, "STATIC", "ComboBox theme test owner", 0,
            0, 0, 320, 240, 0, 0, 0, 0);
        Assert.NotEqual(0, owner);
        try
        {
            var combo = CreateWindowExW(
                0,
                "COMBOBOX",
                string.Empty,
                0x40000000u | 0x00200000u | 0x0003u, // WS_CHILD | WS_VSCROLL | CBS_DROPDOWNLIST
                8,
                8,
                180,
                200,
                owner,
                0,
                0,
                0);
            Assert.NotEqual(0, combo);
            var listWindow = GenesisWin32ScrollBarTheme.TryGetComboBoxListWindow(combo);
            Assert.NotEqual(0, listWindow);
            GenesisWin32ScrollBarTheme.ApplyComboBoxDropDownScrollBarTheme(combo);
        }
        finally
        {
            _ = DestroyWindow(owner);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint extended, string className, string text, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint window);
}
