using System.Collections.Concurrent;
using System.Runtime.InteropServices;

using static PeerCast.Nova.App.GenesisGuiNextAppShellBridge;
using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

/// <summary>
/// お気に入りグループ名を入力する簡易モーダル Win32 ダイアログ。
/// </summary>
internal static class GenesisFavoriteGroupDialog
{
    private const int InputControlId = 4102;
    private const int OkButtonId = 1;
    private const int CancelButtonId = 2;

    private static readonly ConcurrentDictionary<nint, State> States = new();
    private static readonly Win32WindowProcedure Procedure = WindowProc;

    internal static bool TryPrompt(nint owner, string initialGroup, out string groupName)
    {
        groupName = string.Empty;
        if (!OperatingSystem.IsWindows() || owner == 0 || !IsWindow(owner))
        {
            return false;
        }

        var instance = GetModuleHandleW(null);
        var useDarkTheme = GenesisGuiNextWindowChrome.ReadHighContrast() == false;
        var panelBrush = useDarkTheme ? CreateSolidBrush((uint)GenesisGuiNextDesign.Panel) : 0;
        var inputBrush = useDarkTheme ? CreateSolidBrush((uint)GenesisGuiNextDesign.Input) : 0;
        var className = $"PeerCastNovaFavoriteGroup-{Guid.NewGuid():N}";
        var windowClass = new Win32WindowClassEx
        {
            Size = (uint)Marshal.SizeOf<Win32WindowClassEx>(),
            WindowProcedure = Marshal.GetFunctionPointerForDelegate(Procedure),
            Instance = instance,
            Cursor = LoadCursorW(0, (nint)32512),
            BackgroundBrush = panelBrush != 0 ? panelBrush : (nint)6,
            ClassName = className,
        };
        if (RegisterClassExW(ref windowClass) == 0)
        {
            if (panelBrush != 0) _ = DeleteObject(panelBrush);
            if (inputBrush != 0) _ = DeleteObject(inputBrush);
            return false;
        }

        nint window = 0;
        GenesisGuiNextWindowChrome? chrome = null;
        var wasEnabled = IsWindowEnabled(owner);
        var dpi = GenesisMainWindowResizeGuard.GetDpi(owner);
        int S(int logical) => GenesisMainWindowLayout.Scale(logical, dpi);

        var state = new State(dpi, useDarkTheme, panelBrush, inputBrush);
        try
        {
            var width = S(380);
            var height = S(162);
            var x = 120;
            var y = 120;
            if (GetWindowRect(owner, out var ownerRect))
            {
                x = ownerRect.Left + Math.Max(0, ((ownerRect.Right - ownerRect.Left) - width) / 2);
                y = ownerRect.Top + Math.Max(0, ((ownerRect.Bottom - ownerRect.Top) - height) / 2);
            }

            window = CreateWindowExW(
                0x00000001, // WS_EX_DLGMODALFRAME
                className,
                "お気に入りグループを設定",
                0x10C80000, // WS_VISIBLE | WS_CAPTION | WS_SYSMENU
                x,
                y,
                width,
                height,
                owner,
                0,
                instance,
                0);
            if (window == 0)
            {
                return false;
            }

            States[window] = state;
            chrome = GenesisGuiNextWindowChrome.TryCreate(window);

            var label = CreateWindowExW(
                0,
                "STATIC",
                "グループ名（例: ゲーム、雑談 / 空欄で解除）:",
                WindowStyleChild | WindowStyleVisible,
                S(16),
                S(14),
                S(332),
                S(20),
                window,
                0,
                instance,
                0);

            var defaultText = GenesisFavoriteChannel.NormalizeGroup(initialGroup) ?? string.Empty;
            state.Input = CreateWindowExW(
                0x00000200, // WS_EX_CLIENTEDGE
                "EDIT",
                defaultText,
                WindowStyleChild | WindowStyleVisible | WindowStyleTabStop | 0x0080, // ES_AUTOHSCROLL
                S(16),
                S(40),
                S(332),
                S(26),
                window,
                (nint)InputControlId,
                instance,
                0);
            _ = SendMessageW(state.Input, 0x00C5, (nuint)GenesisFavoriteChannel.MaximumGroupCharacters, 0);

            var okButton = CreateWindowExW(
                0,
                "BUTTON",
                "保存",
                WindowStyleChild | WindowStyleVisible | WindowStyleTabStop | 0x0001,
                S(172),
                S(80),
                S(84),
                S(28),
                window,
                (nint)OkButtonId,
                instance,
                0);
            var cancelButton = CreateWindowExW(
                0,
                "BUTTON",
                "キャンセル",
                WindowStyleChild | WindowStyleVisible | WindowStyleTabStop,
                S(264),
                S(80),
                S(84),
                S(28),
                window,
                (nint)CancelButtonId,
                instance,
                0);

            var font = GetStockObject(17); // DEFAULT_GUI_FONT
            if (font != 0)
            {
                foreach (var h in new[] { label, state.Input, okButton, cancelButton })
                {
                    if (h != 0)
                    {
                        _ = SendMessageW(h, 0x0030, (nuint)font, 1);
                    }
                }
            }

            if (useDarkTheme)
            {
                GenesisWin32ScrollBarTheme.ApplyDarkScrollBarTheme(okButton);
                GenesisWin32ScrollBarTheme.ApplyDarkScrollBarTheme(cancelButton);
            }

            if (wasEnabled)
            {
                _ = EnableWindow(owner, false);
            }

            _ = ShowWindow(window, 1);
            _ = SetForegroundWindow(window);
            _ = SetFocus(state.Input);
            _ = SendMessageW(state.Input, 0x00B1, 0, -1);

            while (!state.Closed)
            {
                var result = GetMessageW(out var msg, 0, 0, 0);
                if (result <= 0)
                {
                    if (result == 0)
                    {
                        PostQuitMessage((int)msg.WParam);
                    }

                    break;
                }

                if (!IsDialogMessageW(window, ref msg))
                {
                    _ = TranslateMessage(ref msg);
                    _ = DispatchMessageW(ref msg);
                }
            }

            if (state.Confirmed)
            {
                groupName = state.ResultText;
                return true;
            }

            return false;
        }
        finally
        {
            chrome?.Dispose();
            if (wasEnabled && IsWindow(owner))
            {
                _ = EnableWindow(owner, true);
                _ = SetForegroundWindow(owner);
            }

            if (window != 0)
            {
                _ = States.TryRemove(window, out _);
                if (IsWindow(window))
                {
                    _ = DestroyWindow(window);
                }
            }

            _ = UnregisterClassW(className, instance);
            if (panelBrush != 0) _ = DeleteObject(panelBrush);
            if (inputBrush != 0) _ = DeleteObject(inputBrush);
        }
    }

    private static void CommitAndClose(nint window, State state)
    {
        var raw = ReadInputText(state.Input);
        state.ResultText = GenesisFavoriteChannel.NormalizeGroup(raw) ?? string.Empty;
        state.Confirmed = true;
        state.Closed = true;
        _ = DestroyWindow(window);
    }

    private static string ReadInputText(nint edit)
    {
        if (edit == 0)
        {
            return string.Empty;
        }

        var length = GetWindowTextLengthW(edit);
        if (length is <= 0 or > 256)
        {
            return string.Empty;
        }

        var buffer = new char[length + 1];
        var copied = GetWindowTextW(edit, buffer, buffer.Length);
        return copied > 0 ? new string(buffer, 0, copied) : string.Empty;
    }

    private static nint WindowProc(nint window, uint message, nuint wParam, nint lParam)
    {
        if (States.TryGetValue(window, out var state))
        {
            if (message == WindowMessageCommand)
            {
                var notifyCode = (int)((wParam >> 16) & 0xFFFF);
                if (notifyCode == 0)
                {
                    var id = (int)(wParam & 0xFFFF);
                    if (id == OkButtonId)
                    {
                        CommitAndClose(window, state);
                        return 0;
                    }

                    if (id == CancelButtonId)
                    {
                        state.Closed = true;
                        _ = DestroyWindow(window);
                        return 0;
                    }
                }
            }
            else if (state.UseDarkTheme && message is 0x0138 or 0x0135 && wParam != 0)
            {
                var hdc = (nint)wParam;
                _ = SetTextColor(hdc, GenesisGuiNextDesign.Text);
                _ = SetBkColor(hdc, GenesisGuiNextDesign.Panel);
                if (state.PanelBrush != 0)
                {
                    return state.PanelBrush;
                }
            }
            else if (state.UseDarkTheme && message == 0x0133 && wParam != 0)
            {
                var hdc = (nint)wParam;
                _ = SetTextColor(hdc, GenesisGuiNextDesign.Text);
                _ = SetBkColor(hdc, GenesisGuiNextDesign.Input);
                if (state.InputBrush != 0)
                {
                    return state.InputBrush;
                }
            }
            else if (message == 0x0010)
            {
                state.Closed = true;
                _ = DestroyWindow(window);
                return 0;
            }
            else if (message == 0x0002)
            {
                state.Closed = true;
                return 0;
            }
        }

        return DefWindowProcW(window, message, wParam, lParam);
    }

    private sealed class State(uint dpi, bool useDarkTheme, nint panelBrush, nint inputBrush)
    {
        public uint Dpi { get; } = dpi;
        public bool UseDarkTheme { get; } = useDarkTheme;
        public nint PanelBrush { get; } = panelBrush;
        public nint InputBrush { get; } = inputBrush;
        public nint Input { get; set; }
        public bool Confirmed { get; set; }
        public bool Closed { get; set; }
        public string ResultText { get; set; } = string.Empty;
    }
}

internal static class GenesisChannelFavoriteMenuHelper
{
    private const uint MenuFlagString = 0x0000;
    private const uint MenuFlagChecked = 0x0008;
    private const uint MenuFlagSeparator = 0x0800;
    private const uint TrackPopupReturnCommand = 0x0100;
    private const uint TrackPopupRightButton = 0x0002;

    internal static bool CanConfigureFavorite(GenesisGuiNextTabsViewModel? tabs, GenesisGuiNextNativeTabRow row) =>
        tabs is not null &&
        tabs.SelectedTab is not (GenesisGuiNextTab.Playing or GenesisGuiNextTab.Recording or GenesisGuiNextTab.Filters) &&
        tabs.IsManualFavorite(row.DisplayChannel);

    internal static void PromptAndSetFavoriteGroup(
        nint owner,
        GenesisGuiNextTabsViewModel tabs,
        GenesisGuiNextNativeTabRow row)
    {
        var favorite = tabs.FindManualFavorite(row.DisplayChannel);
        if (favorite is null)
        {
            return;
        }

        var existingGroups = tabs.FavoriteGroups;
        if (existingGroups.Count > 0 && GetCursorPos(out var cursor))
        {
            var menu = CreatePopupMenu();
            if (menu != 0)
            {
                try
                {
                    const uint cmdNewGroup = 1001;
                    const uint cmdClearGroup = 1002;
                    const uint cmdSelectBase = 2000;
                    for (var i = 0; i < existingGroups.Count; i++)
                    {
                        var groupName = existingGroups[i];
                        var flags = MenuFlagString | (string.Equals(groupName, favorite.Group, StringComparison.OrdinalIgnoreCase) ? MenuFlagChecked : 0u);
                        _ = AppendMenuW(menu, flags, cmdSelectBase + (uint)i, groupName.Replace("&", "&&", StringComparison.Ordinal));
                    }

                    _ = AppendMenuW(menu, MenuFlagSeparator, 0, string.Empty);
                    _ = AppendMenuW(menu, MenuFlagString, cmdNewGroup, "新しいグループを作成…");
                    if (!string.IsNullOrWhiteSpace(favorite.Group))
                    {
                        _ = AppendMenuW(menu, MenuFlagString, cmdClearGroup, "グループを解除");
                    }

                    var selected = TrackPopupMenuEx(
                        menu,
                        TrackPopupReturnCommand | TrackPopupRightButton,
                        cursor.X,
                        cursor.Y,
                        owner,
                        0);
                    if (selected == 0)
                    {
                        return;
                    }

                    if (selected == cmdClearGroup)
                    {
                        _ = tabs.SetFavoriteGroup(favorite.StableKey, null);
                        return;
                    }

                    if (selected >= cmdSelectBase && selected < cmdSelectBase + (uint)existingGroups.Count)
                    {
                        var chosen = existingGroups[(int)(selected - cmdSelectBase)];
                        _ = tabs.SetFavoriteGroup(favorite.StableKey, chosen);
                        return;
                    }

                    if (selected != cmdNewGroup)
                    {
                        return;
                    }
                }
                finally
                {
                    _ = DestroyMenu(menu);
                }
            }
        }

        if (GenesisFavoriteGroupDialog.TryPrompt(owner, favorite.Group ?? string.Empty, out var enteredGroup))
        {
            _ = tabs.SetFavoriteGroup(favorite.StableKey, string.IsNullOrWhiteSpace(enteredGroup) ? null : enteredGroup);
        }
    }

    internal static void PromptAndSetCustomNotificationSound(
        nint owner,
        GenesisGuiNextTabsViewModel tabs,
        GenesisGuiNextNativeTabRow row)
    {
        var favorite = tabs.FindManualFavorite(row.DisplayChannel);
        if (favorite is null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(favorite.CustomNotificationSoundPath) && GetCursorPos(out var cursor))
        {
            var menu = CreatePopupMenu();
            if (menu != 0)
            {
                try
                {
                    const uint cmdChangeSound = 1;
                    const uint cmdClearSound = 2;
                    _ = AppendMenuW(menu, MenuFlagString, cmdChangeSound, "通知音ファイルを選択…");
                    _ = AppendMenuW(menu, MenuFlagString, cmdClearSound, "個別通知音を解除（既定に戻す）");
                    var selected = TrackPopupMenuEx(
                        menu,
                        TrackPopupReturnCommand | TrackPopupRightButton,
                        cursor.X,
                        cursor.Y,
                        owner,
                        0);
                    if (selected == 0)
                    {
                        return;
                    }

                    if (selected == cmdClearSound)
                    {
                        _ = tabs.SetFavoriteCustomNotificationSound(favorite.StableKey, null);
                        return;
                    }
                }
                finally
                {
                    _ = DestroyMenu(menu);
                }
            }
        }

        var browseResult = GenesisWin32FileDialog.BrowseForNotificationSoundFile(
            owner,
            favorite.CustomNotificationSoundPath ?? string.Empty);
        if (browseResult.SelectedPath is null)
        {
            return;
        }

        var (normalizedPath, errorMessage) = GenesisNotificationSoundPath.Validate(browseResult.SelectedPath);
        if (errorMessage is not null)
        {
            _ = MessageBoxW(owner, errorMessage, "通知音の設定", 0x30);
            return;
        }

        _ = tabs.SetFavoriteCustomNotificationSound(favorite.StableKey, normalizedPath);
    }
}
