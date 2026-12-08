namespace PeerCast.Nova.App.Tests;

public sealed class GenesisSystemTrayPolicyTests
{
    [Fact]
    public void CloseExitsByDefaultAndMinimizeHidesToTrayUntilExplicitExit()
    {
        var policy = new GenesisSystemTrayPolicy();

        Assert.False(policy.CloseToTrayEnabled);
        Assert.False(policy.ShouldHideOnClose());
        Assert.True(policy.MinimizeToTrayEnabled);
        Assert.False(policy.IsExitRequested);
        Assert.True(policy.ShouldHideOnMinimize());

        Assert.True(policy.TryConsumeFirstHideNotice());
        Assert.False(policy.TryConsumeFirstHideNotice());
        Assert.True(policy.HasShownFirstHideNotice);

        policy.AllowExit();
        Assert.True(policy.IsExitRequested);
        Assert.False(policy.ShouldHideOnClose());
        Assert.False(policy.ShouldHideOnMinimize());
    }

    [Fact]
    public void CloseToTrayOptInAndToggleLabelsWorkAsExpected()
    {
        var closeToTray = new GenesisSystemTrayPolicy { CloseToTrayEnabled = true, MinimizeToTrayEnabled = false };
        Assert.True(closeToTray.ShouldHideOnClose());
        Assert.False(closeToTray.ShouldHideOnMinimize());

        Assert.Equal("トレイに格納", GenesisSystemTrayPolicy.ResolveToggleVisibilityLabel(isWindowVisible: true));
        Assert.Equal("PeerCast Nova を表示", GenesisSystemTrayPolicy.ResolveToggleVisibilityLabel(isWindowVisible: false));
    }

    [Fact]
    public void MinimizeMessageHelpersMatchSystemCommandAndMinimizedSizeOnly()
    {
        Assert.True(GenesisSystemTrayPolicy.IsMinimizeCommand(0x0112, 0xF020));
        Assert.True(GenesisSystemTrayPolicy.IsMinimizeCommand(0x0112, 0xF020 | 0x0001));
        Assert.False(GenesisSystemTrayPolicy.IsMinimizeCommand(0x0112, 0xF030));
        Assert.False(GenesisSystemTrayPolicy.IsMinimizeCommand(0x0112, 0xF060));
        Assert.False(GenesisSystemTrayPolicy.IsMinimizeCommand(0x0005, 0xF020));

        Assert.True(GenesisSystemTrayPolicy.IsMinimizedSize(0x0005, 1));
        Assert.False(GenesisSystemTrayPolicy.IsMinimizedSize(0x0005, 0));
        Assert.False(GenesisSystemTrayPolicy.IsMinimizedSize(0x0005, 2));
        Assert.False(GenesisSystemTrayPolicy.IsMinimizedSize(0x0112, 1));
    }

    [Fact]
    public void ResolveIconSourceCandidatesPrefersAssemblyAndDeduplicatesProcessPath()
    {
        var both = GenesisSystemTrayBridge.ResolveIconSourceCandidates(
            @"C:\Nova\Nova.App.dll",
            @"C:\Program Files\dotnet\dotnet.exe");
        Assert.Equal([@"C:\Nova\Nova.App.dll", @"C:\Program Files\dotnet\dotnet.exe"], both);

        var same = GenesisSystemTrayBridge.ResolveIconSourceCandidates(
            @"C:\Nova\Nova.App.exe",
            @"c:\nova\nova.app.exe");
        Assert.Equal([@"C:\Nova\Nova.App.exe"], same);

        var singleFile = GenesisSystemTrayBridge.ResolveIconSourceCandidates(
            string.Empty,
            @"C:\Nova\Nova.App.exe");
        Assert.Equal([@"C:\Nova\Nova.App.exe"], singleFile);
    }

    [Fact]
    public void LoadTrayIconExtractsEmbeddedApplicationIconOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var icon = GenesisSystemTrayBridge.LoadTrayIcon(out var ownsIcon);
        try
        {
            Assert.NotEqual(0, icon);
            Assert.True(ownsIcon);
        }
        finally
        {
            if (ownsIcon && icon != 0)
            {
                _ = Win32NativeMethods.DestroyIcon(icon);
            }
        }
    }
}
