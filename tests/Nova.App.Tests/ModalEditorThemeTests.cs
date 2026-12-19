using System.Runtime.InteropServices;
using PeerCast.Nova.Core.Recording;

namespace PeerCast.Nova.App.Tests;

public sealed class ModalEditorThemeTests
{
    [Fact]
    public async Task RecordingRuleEditorAppliesUnifiedThemeControls()
    {
        if (!OperatingSystem.IsWindows()) return;
        var directory = Path.Combine(Path.GetTempPath(), "NovaRuleThemeTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var owner = CreateWindowExW(0, "STATIC", "Rule theme test owner", 0, 0, 0, 800, 800, 0, 0, 0, 0);
        Assert.NotEqual(0, owner);
        try
        {
            var path = Path.Combine(directory, "rules.json");
            await using var repository = new GenesisRecordingRuleRepository(path, RecordingRuleFileStore.SaveAsync);
            await using var mutations = new GenesisRecordingRuleMutationController(repository, (_, _) => { });
            await using var editor = new GenesisRecordingRuleEditor(mutations);
            var snapshot = await repository.GetSnapshotAsync();
            var draft = editor.BeginCreate(snapshot);
            Assert.NotNull(draft);

            using var handle = GenesisRecordingRuleEditorWindow.TryCreateForTest(owner, editor, draft!);
            Assert.NotNull(handle);
            var window = handle!.Window;
            var dpi = GetDpiForWindow(window);
            if (dpi == 0) dpi = 96;
            var expectedEditHeight = GenesisMainWindowLayout.Scale(GenesisGuiNextSettingsLayout.InputHeight, dpi);
            var expectedComboSelectionHeight = Math.Max(1, GenesisMainWindowLayout.Scale(GenesisGuiNextSettingsLayout.InputHeight - 6, dpi));
            var expectedComboItemHeight = Math.Max(1, GenesisMainWindowLayout.Scale(26, dpi));

            foreach (var editId in new[] { 10, 13, 15, 16, 18, 20, 22, 23 })
            {
                var edit = GetDlgItem(window, editId);
                Assert.NotEqual(0, edit);
                Assert.Equal(0u, unchecked((uint)GetWindowLongW(edit, -20)) & 0x0200u); // WS_EX_CLIENTEDGE なし
                Assert.True(GetWindowRect(edit, out var rect));
                Assert.Equal(expectedEditHeight, rect.Bottom - rect.Top);
                Assert.NotEqual(0, SendMessageW(window, 0x0133, 0, edit)); // WM_CTLCOLOREDIT
            }

            foreach (var comboId in new[] { 12, 25, 17, 19, 21 })
            {
                var combo = GetDlgItem(window, comboId);
                Assert.NotEqual(0, combo);
                Assert.Equal(0x0210u, unchecked((uint)GetWindowLongW(combo, -16)) & 0x0210u); // CBS_OWNERDRAWFIXED | CBS_HASSTRINGS
                Assert.Equal((nint)expectedComboSelectionHeight, SendMessageW(combo, 0x0154, nuint.MaxValue, 0));
                Assert.Equal((nint)expectedComboItemHeight, SendMessageW(combo, 0x0154, 0, 0));
                Assert.NotEqual(0, SendMessageW(window, 0x0134, 0, combo)); // WM_CTLCOLORLISTBOX
            }

            Assert.Equal((nint)((0x534B << 16) | 1), SendMessageW(window, 0x0400, 0, 0)); // DM_GETDEFID
            Assert.NotEqual(0, SendMessageW(window, 0x0138, 0, GetDlgItem(window, 24))); // WM_CTLCOLORSTATIC (status)
            Assert.NotEqual(0, SendMessageW(window, 0x0135, 0, GetDlgItem(window, 11))); // WM_CTLCOLORBTN (checkbox)

            foreach (var buttonId in new[] { 1, 2 })
            {
                var button = GetDlgItem(window, buttonId);
                Assert.Equal(0x0Bu, unchecked((uint)GetWindowLongW(button, -16)) & 0x0Fu); // BS_OWNERDRAW
                Assert.Equal((nint)1, SendMessageW(button, 0x0014, 0, 0)); // WM_ERASEBKGND 抑止
                var dlgCode = unchecked((uint)SendMessageW(button, 0x0087, 0, 0)); // WM_GETDLGCODE
                Assert.NotEqual(0u, dlgCode & (buttonId == 1 ? 0x0010u : 0x0020u));
                AssertDrawItemReturnsOne(window, button, (uint)buttonId, controlType: 4, itemId: 0);
            }

            var actionCombo = GetDlgItem(window, 12);
            AssertDrawItemReturnsOne(window, actionCombo, 12, controlType: 3, itemId: 0);

            // 無効 EDIT（MatchAll ON）でも WM_CTLCOLORSTATIC が非ゼロブラシを返すこと
            _ = SendMessageW(GetDlgItem(window, 14), 0x00F1, 1, 0); // BM_SETCHECK = BST_CHECKED
            handle.EditorState.Command(14);
            Assert.NotEqual(0, SendMessageW(window, 0x0138, 0, GetDlgItem(window, 15)));
        }
        finally
        {
            _ = DestroyWindow(owner);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void ChannelFilterEditorAppliesUnifiedThemeControlsAndTabSwitching()
    {
        if (!OperatingSystem.IsWindows()) return;
        var owner = CreateWindowExW(0, "STATIC", "Filter theme test owner", 0, 0, 0, 800, 800, 0, 0, 0, 0);
        Assert.NotEqual(0, owner);
        try
        {
            var rule = new GenesisChannelFilterRule(Guid.NewGuid(), "テストフィルタ");
            using var handle = GenesisChannelFilterEditorWindow.TryCreateForTest(owner, rule, _ => (true, null));
            Assert.NotNull(handle);
            var window = handle!.Window;
            var dpi = GetDpiForWindow(window);
            if (dpi == 0) dpi = 96;
            var expectedEditHeight = GenesisMainWindowLayout.Scale(GenesisGuiNextSettingsLayout.InputHeight, dpi);

            foreach (var editId in new[] { 10, 100, 130, 160, 200, 201, 202, 203, 204, 205, 206, 207, 301, 304 })
            {
                var edit = GetDlgItem(window, editId);
                Assert.NotEqual(0, edit);
                Assert.Equal(0u, unchecked((uint)GetWindowLongW(edit, -20)) & 0x0200u);
                Assert.True(GetWindowRect(edit, out var rect));
                Assert.Equal(expectedEditHeight, rect.Bottom - rect.Top);
                Assert.NotEqual(0, SendMessageW(window, 0x0133, 0, edit));
            }

            Assert.Equal((nint)((0x534B << 16) | 1), SendMessageW(window, 0x0400, 0, 0)); // DM_GETDEFID
            Assert.NotEqual(0, SendMessageW(window, 0x0138, 0, GetDlgItem(window, 400))); // status
            Assert.NotEqual(0, SendMessageW(window, 0x0138, 0, GetDlgItem(window, 301))); // 無効色 EDIT
            Assert.NotEqual(0, SendMessageW(window, 0x0135, 0, GetDlgItem(window, 11)));  // checkbox

            foreach (var buttonId in new[] { 1, 2, 20, 21, 22, 23, 24, 302, 305 })
            {
                var button = GetDlgItem(window, buttonId);
                Assert.Equal(0x0Bu, unchecked((uint)GetWindowLongW(button, -16)) & 0x0Fu); // BS_OWNERDRAW
                Assert.Equal((nint)1, SendMessageW(button, 0x0014, 0, 0)); // WM_ERASEBKGND 抑止
                if (buttonId is 1 or 2)
                {
                    var dlgCode = unchecked((uint)SendMessageW(button, 0x0087, 0, 0)); // WM_GETDLGCODE
                    Assert.NotEqual(0u, dlgCode & (buttonId == 1 ? 0x0010u : 0x0020u));
                }
                AssertDrawItemReturnsOne(window, button, (uint)buttonId, controlType: 4, itemId: 0);
            }

            for (var tab = 0; tab < 5; tab++)
            {
                handle.EditorState.SelectTab(tab);
            }
        }
        finally
        {
            _ = DestroyWindow(owner);
        }
    }

    private static void AssertDrawItemReturnsOne(nint ownerWindow, nint control, uint controlId, uint controlType, uint itemId)
    {
        var dc = GetDC(control);
        Assert.NotEqual(0, dc);
        var buffer = Marshal.AllocHGlobal(Marshal.SizeOf<Win32NativeMethods.Win32DrawItem>());
        try
        {
            var drawItem = new Win32NativeMethods.Win32DrawItem
            {
                ControlType = controlType,
                ControlId = controlId,
                ItemId = itemId,
                ItemAction = 1,
                ItemState = 0,
                ControlWindow = control,
                DeviceContext = dc,
                ItemRectangle = new Win32NativeMethods.Win32Rect { Left = 0, Top = 0, Right = 120, Bottom = 28 },
            };
            Marshal.StructureToPtr(drawItem, buffer, false);
            Assert.Equal((nint)1, SendMessageW(ownerWindow, 0x002B, controlId, buffer)); // WM_DRAWITEM
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            _ = ReleaseDC(control, dc);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint extended, string className, string text, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll")] private static extern nint GetDlgItem(nint window, int id);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint SendMessageW(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint window, out Win32NativeMethods.Win32Rect rect);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint deviceContext);
}
