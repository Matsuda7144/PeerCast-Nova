using System.Collections.Concurrent;
using System.Runtime.InteropServices;

using static PeerCast.Nova.App.GenesisGuiNextAppShellBridge;
using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

/// <summary>
/// 配信プリセット名を入力する簡易モーダル Win32 ダイアログ。
/// </summary>
internal static class GenesisPublishingPresetNameDialog
{
    private const int InputControlId = 4101;
    private const int OkButtonId = 1;
    private const int CancelButtonId = 2;

    private static readonly ConcurrentDictionary<nint, State> States = new();
    private static readonly Win32WindowProcedure Procedure = WindowProc;

    internal static bool TryPrompt(nint owner, string initialName, out string presetName)
    {
        presetName = string.Empty;
        if (!OperatingSystem.IsWindows() || owner == 0 || !IsWindow(owner))
        {
            return false;
        }

        var instance = GetModuleHandleW(null);
        var className = $"PeerCastNovaPresetName-{Guid.NewGuid():N}";
        var windowClass = new Win32WindowClassEx
        {
            Size = (uint)Marshal.SizeOf<Win32WindowClassEx>(),
            WindowProcedure = Marshal.GetFunctionPointerForDelegate(Procedure),
            Instance = instance,
            Cursor = LoadCursorW(0, (nint)32512),
            BackgroundBrush = (nint)6,
            ClassName = className,
        };
        if (RegisterClassExW(ref windowClass) == 0)
        {
            return false;
        }

        nint window = 0;
        var wasEnabled = IsWindowEnabled(owner);
        var dpi = GenesisMainWindowResizeGuard.GetDpi(owner);
        int S(int logical) => GenesisMainWindowLayout.Scale(logical, dpi);

        var state = new State(dpi);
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
                "配信プリセットを保存",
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

            var label = CreateWindowExW(
                0,
                "STATIC",
                "プリセット名（例: ゲーム配信、雑談）:",
                WindowStyleChild | WindowStyleVisible,
                S(16),
                S(14),
                S(332),
                S(20),
                window,
                0,
                instance,
                0);

            var defaultText = (initialName ?? string.Empty).Trim();
            if (defaultText.Length > PublishingPreset.MaxNameLength)
            {
                defaultText = defaultText[..PublishingPreset.MaxNameLength];
            }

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
            _ = SendMessageW(state.Input, 0x00C5, (nuint)PublishingPreset.MaxNameLength, 0); // EM_SETLIMITTEXT

            var okButton = CreateWindowExW(
                0,
                "BUTTON",
                "保存",
                WindowStyleChild | WindowStyleVisible | WindowStyleTabStop | 0x0001, // BS_DEFPUSHBUTTON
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

            if (wasEnabled)
            {
                _ = EnableWindow(owner, false);
            }

            _ = ShowWindow(window, ShowWindowShowNoActivate);
            _ = SetFocus(state.Input);
            _ = SendMessageW(state.Input, 0x00B1, 0, -1); // EM_SETSEL all

            while (!state.Closed && GetMessageW(out var msg, 0, 0, 0) > 0)
            {
                if (msg.Message == 0x0100) // WM_KEYDOWN
                {
                    if (msg.WParam == 0x0D) // VK_RETURN
                    {
                        CommitAndClose(window, state);
                        continue;
                    }

                    if (msg.WParam == 0x1B) // VK_ESCAPE
                    {
                        state.Closed = true;
                        _ = DestroyWindow(window);
                        continue;
                    }
                }

                _ = TranslateMessage(ref msg);
                _ = DispatchMessageW(ref msg);
            }

            if (state.Confirmed && !string.IsNullOrWhiteSpace(state.ResultText))
            {
                presetName = state.ResultText;
                return true;
            }

            return false;
        }
        finally
        {
            if (wasEnabled && IsWindow(owner))
            {
                _ = EnableWindow(owner, true);
                _ = SetFocus(owner);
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
        }
    }

    private static void CommitAndClose(nint window, State state)
    {
        var raw = ReadInputText(state.Input);
        var normalized = PublishingPreset.NormalizeName(raw);
        if (normalized is null)
        {
            _ = MessageBoxW(window, "プリセット名は 1〜64 文字（制御文字不可）で入力してください。", "配信プリセット", 0x30);
            _ = SetFocus(state.Input);
            return;
        }

        state.ResultText = normalized;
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
            else if (message == 0x0010) // WM_CLOSE
            {
                state.Closed = true;
                _ = DestroyWindow(window);
                return 0;
            }
            else if (message == 0x0002) // WM_DESTROY
            {
                state.Closed = true;
                return 0;
            }
        }

        return DefWindowProcW(window, message, wParam, lParam);
    }

    private sealed class State(uint dpi)
    {
        public uint Dpi { get; } = dpi;
        public nint Input { get; set; }
        public bool Confirmed { get; set; }
        public bool Closed { get; set; }
        public string ResultText { get; set; } = string.Empty;
    }
}
