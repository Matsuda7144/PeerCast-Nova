namespace PeerCast.Nova.App.Tests;

public sealed class GenesisChannelSearchBoxPlacementTests
{
    [Fact]
    public void SearchControlsReserveYellowPageFilterAtRightEdge()
    {
        const int totalWidth = 1096;

        Assert.True(GenesisChannelSearchBoxBridge.TryResolveControlLayout(
            totalWidth,
            out var editWidth,
            out var yellowPageFilterLeft));

        Assert.Equal(
            totalWidth - GenesisGuiNextTopBarLayout.FilterWidth,
            yellowPageFilterLeft);
        Assert.Equal(
            yellowPageFilterLeft -
                GenesisGuiNextTopBarLayout.FilterGap -
                GenesisGuiNextTopBarLayout.SearchLabelWidth,
            editWidth);
        Assert.True(editWidth >= GenesisChannelSearchBoxBridge.MinimumSearchEditWidth);
    }

    [Fact]
    public void SearchControlsRejectWidthThatWouldCollapseSearchEdit()
    {
        var totalWidth =
            GenesisGuiNextTopBarLayout.SearchLabelWidth +
            GenesisChannelSearchBoxBridge.MinimumSearchEditWidth +
            GenesisGuiNextTopBarLayout.FilterGap +
            GenesisGuiNextTopBarLayout.FilterWidth - 1;

        Assert.False(GenesisChannelSearchBoxBridge.TryResolveControlLayout(
            totalWidth,
            out _,
            out _));
    }

    [Fact]
    public void NativeYellowPageSelectionMapsAllAndProviderOptions()
    {
        GenesisGuiNextYellowPageFilterOption[] options =
        [
            new("yp-a", "YP A"),
            new("yp-b", "YP B"),
        ];

        Assert.Equal(
            0,
            GenesisChannelSearchBoxBridge.ResolveYellowPageSelectionIndex(
                options,
                selectedYellowPageId: null));
        Assert.Equal(
            2,
            GenesisChannelSearchBoxBridge.ResolveYellowPageSelectionIndex(
                options,
                "yp-b"));

        Assert.True(GenesisChannelSearchBoxBridge.TryResolveYellowPageId(
            options,
            0,
            out var allId));
        Assert.Null(allId);

        Assert.True(GenesisChannelSearchBoxBridge.TryResolveYellowPageId(
            options,
            1,
            out var firstId));
        Assert.Equal("yp-a", firstId);

        Assert.False(GenesisChannelSearchBoxBridge.TryResolveYellowPageId(
            options,
            3,
            out _));
    }
}
