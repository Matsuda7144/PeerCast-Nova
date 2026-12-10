using System.Runtime.InteropServices;

namespace PeerCast.Nova.App.Tests;

public sealed class GenesisPublishingEditorPaneNativeTests
{
    [Theory]
    [InlineData(false, 1)] // HTCLIENT: ペイン背景でマウスホイールを受け取る
    [InlineData(true, 7)] // HTVSCROLL: ネイティブスクロールバーでポインター入力を受け取る
    public void EditorPaneUsesNativeScrollBarHitTesting(bool scrollbar, int expected)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var owner = CreateWindowExW(0, "STATIC", "Publishing editor pane hit-test owner", 0,
            0, 0, 420, 300, 0, 0, 0, 0);
        Assert.NotEqual(0, owner);
        try
        {
            var pane = GenesisPublishingTabController.CreateEditorPaneWindow(owner, 0, 0);
            Assert.NotEqual(0, pane);
            Assert.True(MoveWindow(pane, 0, 0, 320, 180, false));
            Assert.True(ShowScrollBar(pane, 1, true));
            Assert.True(GetWindowRect(pane, out var rectangle));
            var x = scrollbar ? rectangle.Right - 2 : rectangle.Left + 8;
            var y = rectangle.Top + 90;
            var point = unchecked((nint)((uint)(ushort)x | ((uint)(ushort)y << 16)));
            Assert.Equal((nint)expected, SendMessageW(pane, 0x0084, 0, point));
        }
        finally
        {
            _ = DestroyWindow(owner);
        }
    }

    [Fact]
    public void AdvancedPlacementCacheSkipsUnchangedLayoutsAndDetectsChanges()
    {
        var baseRows = new[] { 0, 1, 2, 3, 4, 5, 6 };
        var announceRows = new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 };
        var baseMask = GenesisPublishingTabController.ComputeRowMask(baseRows);
        var announceMask = GenesisPublishingTabController.ComputeRowMask(announceRows);
        Assert.NotEqual(baseMask, announceMask);

        Assert.True(GenesisPublishingTabController.ShouldUpdateAdvancedInputsPlacement(
            null, 400, 300, 96u, 0, baseMask));

        var cached = (Right: 400, Bottom: 300, Dpi: 96u, Scroll: 0, RowMask: baseMask);
        Assert.False(GenesisPublishingTabController.ShouldUpdateAdvancedInputsPlacement(
            cached, 400, 300, 96u, 0, baseMask));
        Assert.True(GenesisPublishingTabController.ShouldUpdateAdvancedInputsPlacement(
            cached, 420, 300, 96u, 0, baseMask));
        Assert.True(GenesisPublishingTabController.ShouldUpdateAdvancedInputsPlacement(
            cached, 400, 320, 96u, 0, baseMask));
        Assert.True(GenesisPublishingTabController.ShouldUpdateAdvancedInputsPlacement(
            cached, 400, 300, 144u, 0, baseMask));
        Assert.True(GenesisPublishingTabController.ShouldUpdateAdvancedInputsPlacement(
            cached, 400, 300, 96u, 38, baseMask));
        Assert.True(GenesisPublishingTabController.ShouldUpdateAdvancedInputsPlacement(
            cached, 400, 300, 96u, 0, announceMask));
        Assert.True(GenesisPublishingTabController.ShouldUpdateAdvancedInputsPlacement(
            cached, 400, 300, 96u, 0, baseMask, force: true));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rectangle { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint extended, string className, string text, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveWindow(nint window, int x, int y, int width, int height, [MarshalAs(UnmanagedType.Bool)] bool repaint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowScrollBar(nint window, int bar, [MarshalAs(UnmanagedType.Bool)] bool show);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out Rectangle rectangle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageW(nint window, uint message, nuint wParam, nint lParam);
}
