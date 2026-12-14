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

    [Theory]
    [InlineData(24, 1, 21, 15, 6, 7)]  // Meiryo 96 DPI
    [InlineData(30, 2, 27, 19, 8, 9)]  // Meiryo 120 DPI
    [InlineData(36, 2, 31, 22, 9, 10)] // Meiryo 144 DPI
    [InlineData(48, 2, 42, 30, 12, 14)] // Meiryo 192 DPI
    [InlineData(24, 1, 19, 15, 4, 5)]  // Yu Gothic UI 96 DPI
    [InlineData(24, 1, 14, 12, 2, 0)]  // MS UI Gothic 96 DPI
    public void ResolveEditFrameInsetsKeepsClientAreaInsideBorderAndCentered(
        int windowHeight,
        int borderWidth,
        int tmHeight,
        int tmAscent,
        int tmDescent,
        int tmInternalLeading)
    {
        var insets = GenesisChannelSearchBoxBridge.ResolveEditFrameInsets(
            200,
            windowHeight,
            borderWidth,
            tmHeight,
            tmAscent,
            tmDescent,
            tmInternalLeading);

        Assert.Equal(borderWidth, insets.Left);
        Assert.Equal(borderWidth, insets.Right);
        Assert.True(insets.Top >= borderWidth);
        Assert.True(insets.Bottom >= 0);

        var clientHeight = windowHeight - insets.Top - insets.Bottom;
        Assert.True(clientHeight >= 1);
        Assert.True(insets.Top + clientHeight <= windowHeight - borderWidth || windowHeight - borderWidth * 2 < tmHeight);

        var caret = GenesisChannelSearchBoxBridge.ResolveEditCaretGeometry(
            clientHeight,
            tmHeight,
            tmAscent,
            tmDescent,
            tmInternalLeading);
        var caretWinTop = insets.Top + caret.VisibleTop;
        var caretWinBottom = insets.Top + caret.VisibleBottom;
        Assert.True(caretWinTop >= borderWidth);
        Assert.True(caretWinBottom <= windowHeight - borderWidth);
    }

    [Fact]
    public void ResolveEditFrameInsetsHandlesTinyWindowWithoutUnderflow()
    {
        var tiny = GenesisChannelSearchBoxBridge.ResolveEditFrameInsets(
            2,
            2,
            2,
            21,
            15,
            6,
            7);

        Assert.True(2 - tiny.Left - tiny.Right >= 1);
        Assert.True(2 - tiny.Top - tiny.Bottom >= 1);
    }

    [Theory]
    [InlineData(22, 21, 15, 6, 7, true)]  // Meiryo 96 DPI
    [InlineData(26, 27, 19, 8, 9, true)]  // Meiryo 120 DPI
    [InlineData(20, 19, 15, 4, 5, true)]  // Yu Gothic UI 96 DPI
    [InlineData(14, 14, 12, 2, 0, false)] // MS UI Gothic 96 DPI
    public void ResolveEditCaretGeometryTrimsLeadingOnlyWhenPresent(
        int clientHeight,
        int tmHeight,
        int tmAscent,
        int tmDescent,
        int tmInternalLeading,
        bool expectsTrimmedTop)
    {
        var geometry = GenesisChannelSearchBoxBridge.ResolveEditCaretGeometry(
            clientHeight,
            tmHeight,
            tmAscent,
            tmDescent,
            tmInternalLeading);

        Assert.InRange(geometry.BitmapHeight, 1, clientHeight);
        Assert.InRange(geometry.VisibleTop, 0, geometry.BitmapHeight - 1);
        Assert.InRange(geometry.VisibleBottom, geometry.VisibleTop + 1, geometry.BitmapHeight);
        if (expectsTrimmedTop)
        {
            Assert.True(geometry.VisibleTop > 0);
        }
        else
        {
            Assert.Equal(0, geometry.VisibleTop);
        }
    }

    [Theory]
    [InlineData(1, (byte)0x80)]
    [InlineData(2, (byte)0xC0)]
    public void BuildMonochromeCaretBitmapBitsAlignsWordAndSetsOnlyVisibleRows(
        int caretWidth,
        byte expectedMask)
    {
        var geometry = new GenesisChannelSearchBoxBridge.SearchEditCaretGeometry(
            BitmapHeight: 21,
            VisibleTop: 3,
            VisibleBottom: 18);

        var bits = GenesisChannelSearchBoxBridge.BuildMonochromeCaretBitmapBits(caretWidth, geometry);

        Assert.Equal(21 * 2, bits.Length);
        for (var y = 0; y < 21; y++)
        {
            var expectedFirstByte = y >= 3 && y < 18 ? expectedMask : (byte)0x00;
            Assert.Equal(expectedFirstByte, bits[y * 2]);
            Assert.Equal((byte)0x00, bits[y * 2 + 1]);
        }
    }
}
