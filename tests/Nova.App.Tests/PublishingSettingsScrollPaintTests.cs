using System.Runtime.InteropServices;

namespace PeerCast.Nova.App.Tests;

public sealed class PublishingSettingsScrollPaintTests
{
    [Fact]
    public async Task ScrollingInvalidatesChildPaintAndPreservesInput()
    {
        if (!OperatingSystem.IsWindows()) return;
        var settings = new PublishingSettingsController(new PublishingSettingsTests.MemoryStore());
        await settings.LoadAsync();
        var owner = CreateWindowExW(0, "STATIC", "Publishing scroll test owner", 0, 0, 0, 800, 800, 0, 0, 0, 0);
        Assert.NotEqual(0, owner);
        try
        {
            using var editor = GenesisGuiNextPublishingSettingsWindow.TryCreate(owner, settings, () => false);
            Assert.NotNull(editor);
            var window = FindWindowW("PeerCastNovaPublishingSettingsV1", "配信設定");
            Assert.NotEqual(0, window);
            Assert.Equal(owner, GetWindow(window, 4)); // GW_OWNER
            var heading = GetDlgItem(window, 1031);
            var input = GetDlgItem(window, 1000);
            Assert.True(SetWindowTextW(input, "scroll input 日本語"));
            foreach (var direction in new nuint[] { 1, 1, 0, 0 })
            {
                // Start without dirty regions, as after a completed paint. A scroll must
                // repaint STATIC children too, not just the clipped parent background.
                Assert.True(RedrawWindow(window, 0, 0, 0xA8)); // VALIDATE | NOERASE | ALLCHILDREN
                Assert.False(GetUpdateRect(heading, 0, false));
                _ = SendMessageW(window, 0x0115, direction, 0); // WM_VSCROLL
                Assert.True(GetUpdateRect(heading, 0, false));
                var text = new char[128];
                var length = GetWindowTextW(input, text, text.Length);
                Assert.Equal("scroll input 日本語", new string(text, 0, length));
            }
            Assert.Equal(0, settings.Saved.SettingsRevision);
        }
        finally
        {
            _ = DestroyWindow(owner);
            await settings.DisposeAsync();
        }
    }

    [Fact]
    public async Task EditBoxesUseFlatBorderUnifiedHeightAndActionButtonsSuppressEraseBkgnd()
    {
        if (!OperatingSystem.IsWindows()) return;
        var settings = new PublishingSettingsController(new PublishingSettingsTests.MemoryStore());
        await settings.LoadAsync();
        var owner = CreateWindowExW(0, "STATIC", "Publishing style test owner", 0, 0, 0, 800, 800, 0, 0, 0, 0);
        Assert.NotEqual(0, owner);
        try
        {
            using var editor = GenesisGuiNextPublishingSettingsWindow.TryCreate(owner, settings, () => false);
            Assert.NotNull(editor);
            var window = FindWindowW("PeerCastNovaPublishingSettingsV1", "配信設定");
            Assert.NotEqual(0, window);
            var dpi = GetDpiForWindow(window);
            if (dpi == 0) dpi = 96;
            var expectedHeight = GenesisGuiNextPublishingSettingsWindow.Scale(GenesisGuiNextSettingsLayout.InputHeight, dpi);

            foreach (var id in new[] { 1000, 1001, 1002, 1003, 1004, 1005, 1008, 1009, 1010, 1012, 1013 })
            {
                var edit = GetDlgItem(window, id);
                Assert.NotEqual(0, edit);
                var exStyle = unchecked((uint)GetWindowLongW(edit, -20)); // GWL_EXSTYLE
                Assert.Equal(0u, exStyle & 0x0200u); // WS_EX_CLIENTEDGE が付与されていないこと
                Assert.True(GetWindowRect(edit, out var rect));
                Assert.Equal(expectedHeight, rect.Bottom - rect.Top);
            }

            var save = GetDlgItem(window, 1020);
            var cancel = GetDlgItem(window, 1021);
            var combo = GetDlgItem(window, 1006);
            Assert.NotEqual(0, SendMessageW(window, 0x0135, 0, save)); // WM_CTLCOLORBTN
            Assert.NotEqual(0, SendMessageW(window, 0x0134, 0, combo)); // WM_CTLCOLORLISTBOX
            Assert.Equal((nint)1, SendMessageW(save, 0x0014, 0, 0)); // WM_ERASEBKGND 抑止
            Assert.Equal((nint)1, SendMessageW(cancel, 0x0014, 0, 0));
        }
        finally
        {
            _ = DestroyWindow(owner);
            await settings.DisposeAsync();
        }
    }

    [Fact]
    public async Task ComboBoxesUseOwnerDrawFlatStyleUnifiedHeightAndDrawItem()
    {
        if (!OperatingSystem.IsWindows()) return;
        var settings = new PublishingSettingsController(new PublishingSettingsTests.MemoryStore());
        await settings.LoadAsync();
        var owner = CreateWindowExW(0, "STATIC", "Publishing combo test owner", 0, 0, 0, 800, 800, 0, 0, 0, 0);
        Assert.NotEqual(0, owner);
        try
        {
            using var editor = GenesisGuiNextPublishingSettingsWindow.TryCreate(owner, settings, () => false);
            Assert.NotNull(editor);
            var window = FindWindowW("PeerCastNovaPublishingSettingsV1", "配信設定");
            Assert.NotEqual(0, window);
            var dpi = GetDpiForWindow(window);
            if (dpi == 0) dpi = 96;
            var expectedSelectionHeight = Math.Max(1, GenesisGuiNextPublishingSettingsWindow.Scale(GenesisGuiNextSettingsLayout.InputHeight - 6, dpi));
            var expectedItemHeight = Math.Max(1, GenesisGuiNextPublishingSettingsWindow.Scale(26, dpi));

            foreach (var id in new[] { 1006, 1007, 1011 })
            {
                var combo = GetDlgItem(window, id);
                Assert.NotEqual(0, combo);
                var style = unchecked((uint)GetWindowLongW(combo, -16)); // GWL_STYLE
                Assert.Equal(0x0210u, style & 0x0210u); // CBS_OWNERDRAWFIXED | CBS_HASSTRINGS
                Assert.Equal((nint)expectedSelectionHeight, SendMessageW(combo, 0x0154, nuint.MaxValue, 0)); // CB_GETITEMHEIGHT (selection field)
                Assert.Equal((nint)expectedItemHeight, SendMessageW(combo, 0x0154, 0, 0)); // CB_GETITEMHEIGHT (dropdown item)

                var beforeSelection = SendMessageW(combo, 0x0147, 0, 0); // CB_GETCURSEL
                Assert.True(RedrawWindow(combo, 0, 0, 0x0085));
                _ = SendMessageW(combo, 0x0085, 1, 0); // WM_NCPAINT
                Assert.Equal(beforeSelection, SendMessageW(combo, 0x0147, 0, 0));
            }

            var modeCombo = GetDlgItem(window, 1006);
            var dc = GetDC(modeCombo);
            Assert.NotEqual(0, dc);
            var buffer = Marshal.AllocHGlobal(Marshal.SizeOf<Win32NativeMethods.Win32DrawItem>());
            try
            {
                var cases = new (uint ItemId, uint ItemState)[]
                {
                    (0u, 0u),          // 通常表示
                    (0u, 0x0001u),     // 選択状態
                    (0u, 0x0004u),     // 無効状態
                    (uint.MaxValue, 0u), // 空項目（-1）
                };
                foreach (var (itemId, itemState) in cases)
                {
                    var drawItem = new Win32NativeMethods.Win32DrawItem
                    {
                        ControlType = 3, // ODT_COMBOBOX
                        ControlId = 1006,
                        ItemId = itemId,
                        ItemAction = 1, // ODA_DRAWENTIRE
                        ItemState = itemState,
                        ControlWindow = modeCombo,
                        DeviceContext = dc,
                        ItemRectangle = new Win32NativeMethods.Win32Rect { Left = 0, Top = 0, Right = 200, Bottom = expectedSelectionHeight },
                    };
                    Marshal.StructureToPtr(drawItem, buffer, false);
                    Assert.Equal((nint)1, SendMessageW(window, 0x002B, 1006, buffer)); // WM_DRAWITEM
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                _ = ReleaseDC(modeCombo, dc);
            }
        }
        finally
        {
            _ = DestroyWindow(owner);
            await settings.DisposeAsync();
        }
    }

    [Fact]
    public async Task ComboFocusDoesNotOverScrollDisabledEditUsesBrushAndMinWidthContainsPublicIpv4()
    {
        if (!OperatingSystem.IsWindows()) return;
        var settings = new PublishingSettingsController(new PublishingSettingsTests.MemoryStore());
        await settings.LoadAsync();
        var owner = CreateWindowExW(0, "STATIC", "Publishing layout test owner", 0, 0, 0, 800, 800, 0, 0, 0, 0);
        Assert.NotEqual(0, owner);
        try
        {
            using var editor = GenesisGuiNextPublishingSettingsWindow.TryCreate(owner, settings, () => false);
            Assert.NotNull(editor);
            var window = FindWindowW("PeerCastNovaPublishingSettingsV1", "配信設定");
            Assert.NotEqual(0, window);
            var dpi = GetDpiForWindow(window);
            if (dpi == 0) dpi = 96;

            // 1. 十分大きい高さでコンボボックスにフォーカスしても不要スクロールしないこと
            Assert.True(SetWindowPos(window, 0, 0, 0, GenesisGuiNextPublishingSettingsWindow.Scale(700, dpi), GenesisGuiNextPublishingSettingsWindow.Scale(900, dpi), 0x0016));
            var scrollBefore = GetScrollPos(window, 1);
            var modeCombo = GetDlgItem(window, 1006);
            _ = SendMessageW(modeCombo, 0x0007, 0, 0); // WM_SETFOCUS
            Assert.Equal(scrollBefore, GetScrollPos(window, 1));

            // 2. 無効 EDIT (1009) への WM_CTLCOLORSTATIC が非ゼロブラシを返すこと
            var publicIpv4 = GetDlgItem(window, 1009);
            Assert.NotEqual(0, publicIpv4);
            Assert.False(IsWindowEnabled(publicIpv4));
            var dc = GetDC(publicIpv4);
            try
            {
                Assert.NotEqual(0, SendMessageW(window, 0x0138, (nuint)dc, publicIpv4));
            }
            finally
            {
                if (dc != 0) _ = ReleaseDC(publicIpv4, dc);
            }

            // 3. 最小幅時に公開IPv4入力欄 (1009) がクライアント領域右端からはみ出さないこと
            Assert.True(SetWindowPos(window, 0, 0, 0, GenesisGuiNextPublishingSettingsWindow.Scale(460, dpi), GenesisGuiNextPublishingSettingsWindow.Scale(700, dpi), 0x0016));
            Assert.True(GetClientRect(window, out var client));
            Assert.True(GetWindowRect(publicIpv4, out var editRect));
            var rightTop = new Win32NativeMethods.Win32Point { X = editRect.Right, Y = editRect.Top };
            Assert.True(ScreenToClient(window, ref rightTop));
            Assert.True(rightTop.X <= client.Right);
        }
        finally
        {
            _ = DestroyWindow(owner);
            await settings.DisposeAsync();
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint extended, string className, string text, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowW(string className, string text);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern nint GetDlgItem(nint window, int id);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowTextW(nint window, string text);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint window, [Out] char[] text, int maximum);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool RedrawWindow(nint window, nint rectangle, nint region, uint flags);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetUpdateRect(nint window, nint rectangle, [MarshalAs(UnmanagedType.Bool)] bool erase);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint SendMessageW(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint window, out Win32NativeMethods.Win32Rect rect);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint deviceContext);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern int GetScrollPos(nint window, int bar);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetClientRect(nint window, out Win32NativeMethods.Win32Rect rect);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool ScreenToClient(nint window, ref Win32NativeMethods.Win32Point point);
}
