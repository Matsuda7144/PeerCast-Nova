using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using PeerCast.Nova.Core.Recording;

using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

/// <summary>Native modal projection only. Drafts, validation and persistence belong to App.</summary>
internal static class GenesisRecordingRuleEditorWindow
{
    internal const string Title = "録画ルール";
    internal static readonly string[] MatchModes = ["完全一致", "一部一致", "正規表現"];
    private const uint CompletedMessage = 0x8000 + 0x731;
    private const uint ThemeChangedMessage = 0x8000 + 0x732;
    private const uint PaintMessage = 0x000F, EraseBkgndMessage = 0x0014, NcDestroyMessage = 0x0082, NcPaintMessage = 0x0085;
    private const uint SetFocusMessage = 0x0007, KillFocusMessage = 0x0008, EnableMessage = 0x000A, GetDlgCodeMessage = 0x0087;
    private const uint DrawItemMessage = 0x002B, KeyDownMessage = 0x0100, CommandMessage = 0x0111, CloseMessage = 0x0010;
    private const uint CtlColorEdit = 0x0133, CtlColorListBox = 0x0134, CtlColorBtn = 0x0135, CtlColorStatic = 0x0138;
    private const uint MouseMoveMessage = 0x0200, LeftButtonDownMessage = 0x0201, LeftButtonUpMessage = 0x0202, CaptureChangedMessage = 0x0215, MouseLeaveMessage = 0x02A3;
    private const uint DpiChangedMessage = 0x02E0;
    private const nuint VkReturn = 0x0D;
    private const uint BmClickMessage = 0x00F5;
    private const nuint DlgcButton = 0x2000, DlgcDefPushButton = 0x0010, DlgcUndefPushButton = 0x0020;
    private const nuint ControlSubclassId = 0x52524554;
    private const int SaveButtonId = 1, CancelButtonId = 2, StatusLabelId = 24, HintLabelId = 26;
    private static readonly ConcurrentDictionary<nint, State> States = new();
    private static readonly Win32WindowProcedure Procedure = WindowProc;
    private static readonly Win32SubclassProcedure ControlProcedure = ControlProc;

    internal sealed class ModalWindowHandle : IDisposable
    {
        private readonly nint _window;
        private readonly string _className;
        private readonly nint _instance;
        private readonly State _state;
        private int _disposed;

        internal ModalWindowHandle(nint window, string className, nint instance, State state)
        {
            _window = window;
            _className = className;
            _instance = instance;
            _state = state;
        }

        internal nint Window => _window;
        internal State EditorState => _state;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            if (_window != 0)
            {
                _ = States.TryRemove(_window, out _);
                if (IsWindow(_window))
                {
                    _ = DestroyWindow(_window);
                }
            }

            _state.DisposeResources();
            _ = UnregisterClassW(_className, _instance);
        }
    }

    internal static ModalWindowHandle? TryCreateForTest(
        nint owner,
        GenesisRecordingRuleEditor editor,
        GenesisRecordingRuleDraft draft) =>
        CreateSession(owner, editor, draft);

    private static ModalWindowHandle? CreateSession(
        nint owner,
        GenesisRecordingRuleEditor editor,
        GenesisRecordingRuleDraft draft)
    {
        if (!OperatingSystem.IsWindows() || owner == 0 || !IsWindow(owner))
        {
            return null;
        }

        var instance = GetModuleHandleW(null);
        var className = $"PeerCastNovaRecordingRuleEditor-{Guid.NewGuid():N}";
        var windowClass = new Win32WindowClassEx
        {
            Size = (uint)Marshal.SizeOf<Win32WindowClassEx>(),
            WindowProcedure = Marshal.GetFunctionPointerForDelegate(Procedure),
            Instance = instance,
            Cursor = LoadCursorW(0, (nint)32512),
            BackgroundBrush = 0,
            ClassName = className,
        };
        if (RegisterClassExW(ref windowClass) == 0)
        {
            return null;
        }

        var dpi = GenesisMainWindowResizeGuard.GetDpi(owner);
        var window = CreateWindowExW(0, className, Title,
            0x00C00000 | 0x00080000 | 0x02000000, unchecked((int)0x80000000),
            unchecked((int)0x80000000),
            GenesisMainWindowLayout.Scale(690, dpi),
            GenesisMainWindowLayout.Scale(625, dpi),
            owner, 0, instance, 0);
        if (window == 0)
        {
            _ = UnregisterClassW(className, instance);
            return null;
        }

        var state = new State(window, instance, editor, draft, dpi);
        States[window] = state;
        var handle = new ModalWindowHandle(window, className, instance, state);
        if (!state.CreateControls())
        {
            handle.Dispose();
            return null;
        }

        return handle;
    }

    public static bool ShowModal(nint owner, GenesisRecordingRuleEditor editor, GenesisRecordingRuleDraft draft)
    {
        if (!OperatingSystem.IsWindows() || owner == 0 || !IsWindow(owner)) { editor.Cancel(); return false; }
        var wasEnabled = IsWindowEnabled(owner);
        ModalWindowHandle? handle = null;
        try
        {
            handle = CreateSession(owner, editor, draft);
            if (handle is null)
            {
                return false;
            }

            var window = handle.Window;
            var state = handle.EditorState;
            _ = EnableWindow(owner, false);
            _ = ShowWindow(window, 1);
            _ = SetForegroundWindow(window);
            _ = SetFocus(state.NameControl);
            // Native modal message pump stays responsive while Save awaits the App boundary.
            while (state.Open)
            {
                var result = GetMessageW(out var message, 0, 0, 0);
                if (result <= 0)
                {
                    if (result == 0) PostQuitMessage((int)message.WParam);
                    break;
                }
                if (!IsDialogMessageW(window, ref message))
                {
                    _ = TranslateMessage(ref message);
                    _ = DispatchMessageW(ref message);
                }
            }
            return true;
        }
        finally
        {
            editor.Cancel(); // Cancel the attempt, never dispose the application repository.
            if (wasEnabled && IsWindow(owner)) _ = EnableWindow(owner, true);
            handle?.Dispose();
            if (wasEnabled && IsWindow(owner)) _ = SetForegroundWindow(owner);
        }
    }

    private static nint WindowProc(nint window, uint message, nuint wParam, nint lParam)
    {
        if (States.TryGetValue(window, out var state))
        {
            switch (message)
            {
                case NcDestroyMessage:
                    state.Close();
                    break;
                case CloseMessage:
                    state.Close();
                    return 0;
                case EraseBkgndMessage:
                    return 1;
                case PaintMessage:
                    state.Paint();
                    return 0;
                case CtlColorEdit:
                case CtlColorListBox:
                    return state.ColorEdit((nint)wParam, lParam);
                case CtlColorBtn:
                case CtlColorStatic:
                    return state.ColorStatic((nint)wParam, lParam);
                case DrawItemMessage:
                    return state.DrawItem(lParam) ? 1 : 0;
                case GenesisGuiNextModalTheme.DefaultDefIdMessage:
                    return GenesisGuiNextModalTheme.DefaultDefIdResult(SaveButtonId);
                case CommandMessage:
                    {
                        var notifyCode = (wParam >> 16) & 0xffff;
                        var controlId = (int)(wParam & 0xffff);
                        if (notifyCode == 0)
                        {
                            state.Command(controlId);
                            return 0;
                        }

                        if (notifyCode == 1)
                        {
                            state.SelectionChanged(controlId);
                            return 0;
                        }

                        if (notifyCode is 7 or 8 && state.IsComboBox(lParam))
                        {
                            GenesisGuiNextModalTheme.PaintComboBoxFrame(lParam, state.Dpi);
                            return 0;
                        }

                        break;
                    }
                case CompletedMessage:
                    state.Complete();
                    return 0;
                case ThemeChangedMessage:
                    state.ApplyTheme();
                    return 0;
                case DpiChangedMessage:
                    state.ApplyDpi((uint)(wParam & 0xffff), lParam);
                    return 0;
            }
        }
        return DefWindowProcW(window, message, wParam, lParam);
    }

    private static nint ControlProc(nint control, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == NcDestroyMessage)
        {
            _ = RemoveWindowSubclass(control, ControlProcedure, id);
        }

        if (!States.TryGetValue(unchecked((nint)data), out var state) || !state.Open)
        {
            return DefSubclassProc(control, message, wParam, lParam);
        }

        if (state.IsOwnerDrawButton(control))
        {
            if (message == EraseBkgndMessage)
            {
                return 1;
            }

            if (message == GetDlgCodeMessage)
            {
                return unchecked((nint)(DlgcButton | (state.IsDefaultButton(control) ? DlgcDefPushButton : DlgcUndefPushButton)));
            }

            if (message == KeyDownMessage && wParam == VkReturn)
            {
                _ = SendMessageW(control, BmClickMessage, 0, 0);
                return 0;
            }

            if (message == MouseMoveMessage)
            {
                state.SetHover(control);
            }
            else if (message == MouseLeaveMessage)
            {
                state.ClearHover(control);
            }

            return DefSubclassProc(control, message, wParam, lParam);
        }

        if (state.IsComboBox(control))
        {
            if (message is SetFocusMessage or KillFocusMessage or EnableMessage)
            {
                var result = DefSubclassProc(control, message, wParam, lParam);
                _ = RedrawWindow(control, 0, 0, 0x0001 | 0x0400);
                return result;
            }

            if (message is PaintMessage or NcPaintMessage or LeftButtonDownMessage or LeftButtonUpMessage or CaptureChangedMessage)
            {
                var painted = DefSubclassProc(control, message, wParam, lParam);
                GenesisGuiNextModalTheme.PaintComboBoxFrame(control, state.Dpi);
                return painted;
            }

            return DefSubclassProc(control, message, wParam, lParam);
        }

        if (state.IsEdit(control) && message is SetFocusMessage or KillFocusMessage or EnableMessage)
        {
            var result = DefSubclassProc(control, message, wParam, lParam);
            _ = InvalidateRect(unchecked((nint)data), 0, false);
            return result;
        }

        return DefSubclassProc(control, message, wParam, lParam);
    }

    internal sealed class State
    {
        private readonly nint window;
        private readonly nint instance;
        private readonly GenesisRecordingRuleEditor editor;
        private uint dpi;
        private readonly Dictionary<int, nint> controls = [];
        private readonly List<(nint Handle, int X, int Y, int Width, int Height)> _controlLayout = [];
        private readonly List<nint> _editControls = [];
        private readonly List<nint> _comboControls = [];
        private readonly HashSet<nint> _ownerDrawButtons = [];
        private readonly GenesisGuiNextWindowChrome? _chrome;
        private nint _panelBrush = CreateSolidBrush((uint)GenesisGuiNextDesign.Panel);
        private nint _inputBrush = CreateSolidBrush((uint)GenesisGuiNextDesign.Input);
        private nint _hoverControl;
        private GenesisRecordingRuleDraft frozen;
        private GenesisRecordingRuleEditorResult? completed;
        private Task? saveOperation;
        private int closed;
        private int _resourcesDisposed;

        internal State(nint window, nint instance, GenesisRecordingRuleEditor editor, GenesisRecordingRuleDraft draft, uint dpi)
        {
            this.window = window;
            this.instance = instance;
            this.editor = editor;
            frozen = draft;
            this.dpi = dpi;
            _chrome = GenesisGuiNextWindowChrome.TryCreate(window);
            GenesisGuiNextDesign.ThemeChanged += OnDesignThemeChanged;
        }

        private void OnDesignThemeChanged()
        {
            if (Open && IsWindow(window))
            {
                _ = PostMessageW(window, ThemeChangedMessage, 0, 0);
            }
        }

        public bool Open => Volatile.Read(ref closed) == 0;
        public uint Dpi => dpi;
        public nint NameControl => controls[10];
        internal bool IsEdit(nint control) => _editControls.Contains(control);
        internal bool IsComboBox(nint control) => _comboControls.Contains(control);
        internal bool IsOwnerDrawButton(nint control) => _ownerDrawButtons.Contains(control);
        internal bool IsDefaultButton(nint control) => controls.TryGetValue(SaveButtonId, out var save) && save == control;

        private nint Add(int id, string type, string text, int x, int y, int width, int height, uint extra = 0)
        {
            var isCheckBox = type == "BUTTON" && (extra & 0xFu) == 0x3u;
            var isOwnerDrawButton = type == "BUTTON" && id is SaveButtonId or CancelButtonId;
            var effectiveExtra = isOwnerDrawButton ? GenesisGuiNextModalTheme.OwnerDrawButtonStyle : extra;
            var value = CreateWindowExW(0, type, text,
                0x40000000u | 0x10000000u | 0x04000000u | (id == 0 ? 0u : 0x10000u) | effectiveExtra,
                GenesisMainWindowLayout.Scale(x, dpi),
                GenesisMainWindowLayout.Scale(y, dpi),
                GenesisMainWindowLayout.Scale(width, dpi),
                GenesisMainWindowLayout.Scale(height, dpi),
                window, (nint)id, instance, 0);
            if (id != 0) controls[id] = value;
            if (value == 0)
            {
                return 0;
            }

            _controlLayout.Add((value, x, y, width, height));
            _ = GenesisWindowUiFont.Apply(value);
            if (type == "EDIT")
            {
                _editControls.Add(value);
                _ = SetWindowSubclass(value, ControlProcedure, ControlSubclassId, unchecked((nuint)window));
            }
            else if (type == "COMBOBOX")
            {
                GenesisGuiNextModalTheme.ConfigureComboBox(value, dpi);
                _comboControls.Add(value);
                _ = SetWindowSubclass(value, ControlProcedure, ControlSubclassId, unchecked((nuint)window));
            }
            else if (isCheckBox)
            {
                GenesisGuiNextModalTheme.ConfigureCheckBox(value);
            }
            else if (isOwnerDrawButton)
            {
                _ownerDrawButtons.Add(value);
                _ = SetWindowSubclass(value, ControlProcedure, ControlSubclassId, unchecked((nuint)window));
            }

            return value;
        }
        private void Field(int id, string label, string text, int y)
        {
            _ = Add(0, "STATIC", label, 16, y + 3, 125, 22);
            _ = Add(id, "EDIT", text, 148, y, 500, GenesisGuiNextSettingsLayout.InputHeight, 0x80);
        }
        private void Pattern(int id, string label, GenesisRecordingPatternDraft value, int y)
        {
            _ = Add(0, "STATIC", label, 16, y + 3, 125, 22);
            _ = Add(id, "EDIT", value.Value, 148, y, 345, GenesisGuiNextSettingsLayout.InputHeight, 0x80);
            Combo(id + 1, MatchModes, (int)value.Mode, 505, y, 143);
        }
        private void Combo(int id, string[] items, int selection, int x, int y, int width)
        {
            var combo = Add(id, "COMBOBOX", "", x, y, width, 140, GenesisGuiNextModalTheme.ComboBoxOwnerDrawStyle);
            foreach (var item in items) _ = SendMessageTextW(combo, 0x143, 0, item);
            _ = SendMessageW(combo, 0x14E, (nuint)selection, 0);
        }
        public bool CreateControls()
        {
            Field(10, "ルール名", frozen.Name, 16);
            _ = Add(11, "BUTTON", "有効", 148, 52, 85, 24, 0x3);
            _ = SendMessageW(controls[11], 0xF1, frozen.IsEnabled ? 1u : 0, 0);
            _ = Add(0, "STATIC", "動作", 245, 55, 45, 22);
            Combo(12, ["録画", "除外"], (int)frozen.Action, 295, 52, 110);
            _ = Add(0, "STATIC", "優先度", 425, 55, 60, 22);
            _ = Add(13, "EDIT", frozen.Priority, 505, 52, 143, GenesisGuiNextSettingsLayout.InputHeight, 0x80);
            _ = Add(0, "STATIC", "保管方法", 16, 93, 125, 22);
            Combo(25, ["通常保存（永久）", "タイムシフト（自動削除）"], (int)frozen.RetentionMode, 148, 90, 260);
            _ = Add(14, "BUTTON", "すべてのチャンネルに一致", 148, 128, 360, 24, 0x3);
            _ = SendMessageW(controls[14], 0xF1, frozen.MatchAll ? 1u : 0, 0);
            Field(15, "ChannelId (32桁)", frozen.ChannelId, 166);
            Pattern(16, "名前", frozen.NamePattern, 204);
            Pattern(18, "説明", frozen.DescriptionPattern, 242);
            Pattern(20, "StreamType", frozen.StreamTypePattern, 280);
            Field(22, "最小 kbps", frozen.MinimumBitrateKbps, 318);
            Field(23, "最大 kbps", frozen.MaximumBitrateKbps, 356);
            _ = Add(HintLabelId, "STATIC", "指定した条件はすべて一致が必要です。空欄は未指定です。\n変更は次回のチャンネル更新時に反映されます。", 16, 398, 632, 46);
            _ = Add(SaveButtonId, "BUTTON", "保存", 440, 460, 96, 30);
            _ = Add(CancelButtonId, "BUTTON", "キャンセル", 546, 460, 102, 30);
            _ = Add(StatusLabelId, "STATIC", "", 16, 506, 632, 65);
            if (_panelBrush == 0 || _inputBrush == 0 || !controls.Values.All(c => c != 0)) return false;
            SetAvailability();
            return true;
        }
        internal void Paint()
        {
            var dc = BeginPaint(window, out var paint);
            try
            {
                if (dc == 0 || !GetClientRect(window, out var area))
                {
                    return;
                }

                _ = FillRect(dc, ref area, _panelBrush);
                GenesisGuiNextModalTheme.PaintEditFrames(window, dc, _editControls, dpi);
            }
            finally
            {
                _ = EndPaint(window, ref paint);
            }
        }
        internal nint ColorEdit(nint dc, nint control)
        {
            var enabled = control == 0 || IsWindowEnabled(control);
            _ = SetBkColor(dc, (uint)GenesisGuiNextDesign.Input);
            _ = SetTextColor(dc, (uint)(enabled ? GenesisGuiNextDesign.Text : GenesisGuiNextDesign.DisabledText));
            return _inputBrush;
        }
        internal nint ColorStatic(nint dc, nint control)
        {
            if (control != 0 && _editControls.Contains(control))
            {
                return ColorEdit(dc, control);
            }

            var id = control != 0 ? GetDlgCtrlID(control) : 0;
            var enabled = control == 0 || IsWindowEnabled(control);
            var textColor = !enabled
                ? GenesisGuiNextDesign.DisabledText
                : id == StatusLabelId
                    ? GenesisGuiNextDesign.Warning
                    : id == HintLabelId
                        ? GenesisGuiNextDesign.SecondaryText
                        : GenesisGuiNextDesign.Text;
            _ = SetBkColor(dc, (uint)GenesisGuiNextDesign.Panel);
            _ = SetTextColor(dc, (uint)textColor);
            return _panelBrush;
        }
        internal bool DrawItem(nint parameter)
        {
            if (parameter == 0)
            {
                return false;
            }

            var item = Marshal.PtrToStructure<Win32DrawItem>(parameter);
            if (item.ControlId is SaveButtonId or CancelButtonId)
            {
                var label = item.ControlId == SaveButtonId ? "保存" : "キャンセル";
                GenesisGuiNextModalTheme.DrawOwnerDrawButton(
                    item,
                    dpi,
                    label,
                    primary: item.ControlId == SaveButtonId,
                    selected: false,
                    hot: _hoverControl == item.ControlWindow);
                return true;
            }

            if (item.ControlType == 3 && _comboControls.Contains(item.ControlWindow))
            {
                GenesisGuiNextModalTheme.DrawComboBoxItem(item, dpi);
                return true;
            }

            return false;
        }
        internal void SetHover(nint control)
        {
            if (_hoverControl == control)
            {
                return;
            }

            var previous = _hoverControl;
            _hoverControl = control;
            var tracking = new Win32TrackMouseEvent
            {
                Size = (uint)Marshal.SizeOf<Win32TrackMouseEvent>(),
                Flags = 0x00000002, // TME_LEAVE
                Window = control,
            };
            _ = TrackMouseEvent(ref tracking);
            if (previous != 0 && IsWindow(previous))
            {
                _ = InvalidateRect(previous, 0, false);
            }

            if (control != 0 && IsWindow(control))
            {
                _ = InvalidateRect(control, 0, false);
            }
        }
        internal void ClearHover(nint control)
        {
            if (_hoverControl != control)
            {
                return;
            }

            _hoverControl = 0;
            if (control != 0 && IsWindow(control))
            {
                _ = InvalidateRect(control, 0, false);
            }
        }
        public void SelectionChanged(int id)
        {
            if (id == 12) SetAvailability();
        }
        public void Command(int id)
        {
            if (id == CancelButtonId) { Close(); return; }
            if (id == 14) { SetAvailability(); return; }
            if (id != SaveButtonId || saveOperation is { IsCompleted: false } || !editor.CanSave) return;
            var action = (RecordingRuleAction)Selection(12);
            frozen = frozen with
            {
                Name = Text(10),
                IsEnabled = Checked(11),
                Action = action,
                RetentionMode = action == RecordingRuleAction.Record
                    ? (RecordingRetentionMode)Math.Clamp(Selection(25), 0, 1)
                    : RecordingRetentionMode.Permanent,
                Priority = Text(13),
                MatchAll = Checked(14),
                ChannelId = Text(15),
                NamePattern = ReadPattern(16),
                DescriptionPattern = ReadPattern(18),
                StreamTypePattern = ReadPattern(20),
                MinimumBitrateKbps = Text(22),
                MaximumBitrateKbps = Text(23),
            };
            BeginSave(false);
        }
        private void BeginSave(bool confirmed)
        {
            foreach (var pair in controls.Where(p => p.Key is not CancelButtonId and not StatusLabelId and not HintLabelId)) _ = EnableWindow(pair.Value, false);
            _ = SetWindowTextW(controls[StatusLabelId], "保存を確認しています…");
            _ = RedrawWindow(window, 0, 0, 0x0085);
            saveOperation = SaveAsync(confirmed);
        }
        private async Task SaveAsync(bool confirmed)
        {
            try
            {
                completed = await editor.SaveAsync(frozen, confirmed).ConfigureAwait(false);
            }
            catch
            {
                completed = new(null, "録画ルールの保存を確認できませんでした。再読み込みしてください。");
            }
            if (Open) _ = PostMessageW(window, CompletedMessage, 0, 0);
        }
        public void Complete()
        {
            if (!Open || completed is not { } result) return;
            if (result.RequiresConfirmation)
            {
                if (MessageBoxW(window, result.Message, Title, 0x24) == 6) { BeginSave(true); return; }
                _ = SetWindowTextW(controls[StatusLabelId], "保存を取りやめました。");
            }
            else if (result.Applied) { Close(); return; }
            else _ = SetWindowTextW(controls[StatusLabelId], result.Message);
            SetAvailability();
        }
        private void SetAvailability()
        {
            var isRecordAction = Selection(12) == (int)RecordingRuleAction.Record;
            foreach (var pair in controls)
            {
                var enabled = pair.Key switch
                {
                    SaveButtonId => editor.CanSave,
                    25 => isRecordAction,
                    >= 15 and <= 23 => !Checked(14),
                    _ => true,
                };
                _ = EnableWindow(pair.Value, enabled);
            }
            _ = RedrawWindow(window, 0, 0, 0x0085);
        }
        internal void ApplyTheme()
        {
            if (!Open)
            {
                return;
            }

            var nextPanel = CreateSolidBrush((uint)GenesisGuiNextDesign.Panel);
            if (nextPanel != 0)
            {
                var old = _panelBrush;
                _panelBrush = nextPanel;
                if (old != 0) _ = DeleteObject(old);
            }

            var nextInput = CreateSolidBrush((uint)GenesisGuiNextDesign.Input);
            if (nextInput != 0)
            {
                var old = _inputBrush;
                _inputBrush = nextInput;
                if (old != 0) _ = DeleteObject(old);
            }

            _chrome?.Refresh();
            foreach (var combo in _comboControls)
            {
                GenesisGuiNextModalTheme.ConfigureComboBox(combo, dpi);
            }

            _ = RedrawWindow(window, 0, 0, 0x0085);
        }

        internal void ApplyDpi(uint newDpi, nint lParam)
        {
            if (!Open)
            {
                return;
            }

            dpi = newDpi == 0 ? 96u : newDpi;
            if (lParam != 0)
            {
                var bounds = Marshal.PtrToStructure<Win32Rect>(lParam);
                _ = SetWindowPos(window, 0, bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, 0x0014);
            }

            foreach (var item in _controlLayout)
            {
                _ = MoveWindow(
                    item.Handle,
                    GenesisMainWindowLayout.Scale(item.X, dpi),
                    GenesisMainWindowLayout.Scale(item.Y, dpi),
                    GenesisMainWindowLayout.Scale(item.Width, dpi),
                    GenesisMainWindowLayout.Scale(item.Height, dpi),
                    false);
            }

            foreach (var combo in _comboControls)
            {
                GenesisGuiNextModalTheme.ConfigureComboBox(combo, dpi);
            }

            _ = RedrawWindow(window, 0, 0, 0x0085);
        }

        public void Close() { Interlocked.Exchange(ref closed, 1); editor.Cancel(); }
        internal void DisposeResources()
        {
            if (Interlocked.Exchange(ref _resourcesDisposed, 1) != 0)
            {
                return;
            }

            GenesisGuiNextDesign.ThemeChanged -= OnDesignThemeChanged;
            _chrome?.Dispose();
            if (_panelBrush != 0) { _ = DeleteObject(_panelBrush); _panelBrush = 0; }
            if (_inputBrush != 0) { _ = DeleteObject(_inputBrush); _inputBrush = 0; }
        }
        private bool Checked(int id) => SendMessageW(controls[id], 0xF0, 0, 0) == 1;
        private int Selection(int id) => unchecked((int)SendMessageW(controls[id], 0x147, 0, 0));
        private GenesisRecordingPatternDraft ReadPattern(int id) => new(Text(id), (RecordingTextMatchMode)Selection(id + 1));
        private string Text(int id)
        {
            var buffer = new char[GetWindowTextLengthW(controls[id]) + 1];
            var count = GetWindowTextW(controls[id], buffer, buffer.Length);
            return count > 0 ? new string(buffer, 0, count) : "";
        }
    }
}
