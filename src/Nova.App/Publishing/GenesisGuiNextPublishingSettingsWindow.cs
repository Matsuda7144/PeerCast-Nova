using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using PeerCast.Nova.Foundation.Logging;
using PeerCast.Nova.Network.Publishing;

using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

internal enum GenesisPublishingSettingsKeyAction { None, Next, Previous, Close, ActivateButton }

/// <summary>Owned Win32 editor. Async saving never calls native controls from its worker.</summary>
internal sealed class GenesisGuiNextPublishingSettingsWindow : IGenesisPublishingSettingsWindow
{
    private const string ClassName = "PeerCastNovaPublishingSettingsV1";
    private const uint Close = 0x0010, NcDestroy = 0x0082, PaintMessage = 0x000F, EraseBkgndMessage = 0x0014;
    private const uint SetFocusMessage = 0x0007, KillFocusMessage = 0x0008, EnableMessage = 0x000A, DrawItemMessage = 0x002B, NcPaintMessage = 0x0085, Command = 0x0111;
    private const uint CtlColorEdit = 0x0133, CtlColorListBox = 0x0134, CtlColorBtn = 0x0135, CtlColorStatic = 0x0138;
    private const uint LeftButtonDownMessage = 0x0201, LeftButtonUpMessage = 0x0202, CaptureChangedMessage = 0x0215;
    private const uint Saved = 0x8001, CloseRequested = 0x8002, ThemeChangedMessage = 0x8003;
    private const uint ComboBoxStyle = 0x210213u; // WS_VSCROLL | WS_TABSTOP | CBS_DROPDOWNLIST | CBS_OWNERDRAWFIXED | CBS_HASSTRINGS
    private const int ModeComboId = 1006, NicComboId = 1007, YpAnnounceComboId = 1011;
    private const int SaveId = 1020, CancelId = 1021, StatusId = 1022, NoticeId = 1023, RevisionId = 1024;
    private static bool IsComboBoxId(int id) => id is ModeComboId or NicComboId or YpAnnounceComboId;
    private static uint Background => (uint)GenesisGuiNextDesign.Panel;
    private static uint EditBackground => (uint)GenesisGuiNextDesign.Input;
    private static uint TextColor => (uint)GenesisGuiNextDesign.Text;
    internal static readonly string[] FieldLabels = ["チャンネル名", "ジャンル", "概要", "配信者コメント", "コンタクトURL", "ビットレート (kbps)"];
    private static readonly ConcurrentDictionary<nint, WindowState> States = new();
    private static readonly Win32WindowProcedure Procedure = ProcessMessage;
    private static readonly Win32SubclassProcedure ControlProcedure = ProcessControl;
    private static readonly Lazy<bool> Registered = new(Register);
    private static long _nextToken;
    private readonly nint _window;
    private readonly WindowState _state;
    private GenesisGuiNextPublishingSettingsWindow(nint window, WindowState state) { _window = window; _state = state; }
    public bool IsOpen => !_state.Closed && States.TryGetValue(_window, out var state) && ReferenceEquals(state, _state) && IsWindow(_window);

    internal static IGenesisPublishingSettingsWindow? TryCreate(nint owner, PublishingSettingsController settings, Func<bool> isPublishing)
    {
        if (!OperatingSystem.IsWindows() || owner == 0 || !IsWindow(owner) ||
            GetWindowThreadProcessId(owner, out _) != GetCurrentThreadId() || !Registered.Value) return null;
        var dpi = GetDpiForWindow(owner);
        if (dpi == 0) dpi = 96;
        var monitor = new Win32MonitorInfo { Size = (uint)Marshal.SizeOf<Win32MonitorInfo>() };
        if (!GetMonitorInfoW(MonitorFromWindow(owner, 2), ref monitor)) return null;
        var work = monitor.Work;
        var width = Math.Min(Scale(700, dpi), work.Right - work.Left - 24);
        var height = Math.Min(Scale(820, dpi), work.Bottom - work.Top - 24);
        var window = CreateWindowExW(0, ClassName, "配信設定", 0x02EF0000,
            work.Left + 12, work.Top + 12, width, height, owner, 0, GetModuleHandleW(null), 0);
        if (window == 0) return null;
        WindowState? state = null;
        try
        {
            state = new(window, owner, settings, isPublishing, dpi);
            if (!States.TryAdd(window, state) || !state.CreateControls()) throw new InvalidOperationException("Cannot create publishing settings controls.");
            state.Initialize();
            state.ApplyLayout();
            _ = ShowWindow(window, 1);
            _ = SetForegroundWindow(window);
            _ = SetFocus(GetDlgItem(window, 1005));
            return new GenesisGuiNextPublishingSettingsWindow(window, state);
        }
        catch
        {
            _ = DestroyWindow(window);
            state?.MarkClosed();
            return null;
        }
    }

    private static bool Register()
    {
        // One process-lifetime class, with no class-owned GDI resources.
        var wc = new Win32WindowClassEx
        {
            Size = (uint)Marshal.SizeOf<Win32WindowClassEx>(),
            Instance = GetModuleHandleW(null),
            WindowProcedure = Marshal.GetFunctionPointerForDelegate(Procedure),
            Cursor = LoadCursorW(0, (nint)32512),
            ClassName = ClassName,
        };
        return RegisterClassExW(ref wc) != 0;
    }
    internal static int Scale(int value, uint dpi) => checked((int)((value * (long)dpi + 48) / 96));

    private static GenesisPublishingSettingsKeyAction ResolveKey(uint message, nuint key, bool shift, bool button) =>
        message != 0x0100 ? GenesisPublishingSettingsKeyAction.None : key switch
        {
            9 => shift ? GenesisPublishingSettingsKeyAction.Previous : GenesisPublishingSettingsKeyAction.Next,
            27 => GenesisPublishingSettingsKeyAction.Close,
            13 when button => GenesisPublishingSettingsKeyAction.ActivateButton,
            _ => GenesisPublishingSettingsKeyAction.None,
        };
    public void Activate() { if (IsOpen) { _ = ShowWindow(_window, 1); _ = SetForegroundWindow(_window); } }
    public void Dispose()
    {
        if (!IsOpen) return;
        if (_state.Thread == GetCurrentThreadId()) _state.CloseNative(restoreFocus: false);
        else _ = PostMessageW(_window, CloseRequested, _state.Token, 0);
    }

    private static nint ProcessMessage(nint window, uint message, nuint wParam, nint lParam)
    {
        if (message == NcDestroy && States.TryRemove(window, out var removed)) removed.MarkClosed();
        if (!States.TryGetValue(window, out var state)) return DefWindowProcW(window, message, wParam, lParam);
        try
        {
            switch (message)
            {
                case Close: state.CloseNative(restoreFocus: true); return 0;
                case CloseRequested: if (wParam == state.Token) state.CloseNative(restoreFocus: false); return 0;
                case ThemeChangedMessage: if (wParam == state.Token) state.ApplyTheme(); return 0;
                case Command: state.Command((int)(wParam & 0xffff), (int)(wParam >> 16)); return 0;
                case Saved: state.CompleteSave(wParam); return 0;
                case EraseBkgndMessage: return 1;
                case PaintMessage: state.Paint(); return 0;
                case 0x0005: state.ApplyLayout(); return 0;
                case 0x0115: state.Scroll((int)(wParam & 0xffff)); return 0;
                case 0x020A: state.ScrollBy(-((short)(wParam >> 16) * Scale(48, state.Dpi) / 120)); return 0;
                case CtlColorEdit:
                case CtlColorListBox: return state.Color((nint)wParam, lParam, edit: true);
                case CtlColorBtn:
                case CtlColorStatic: return state.Color((nint)wParam, lParam, edit: false);
                case DrawItemMessage: return WindowState.DrawItem(lParam, state.Dpi) ? 1 : 0;
                case 0x02E0:
                    state.Dpi = (uint)(wParam & 0xffff);
                    var bounds = Marshal.PtrToStructure<Win32Rect>(lParam);
                    _ = SetWindowPos(window, 0, bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, 0x0014);
                    state.ApplyComboItemHeights();
                    state.ApplyLayout();
                    return 0;
                case 0x0024:
                    var limits = Marshal.PtrToStructure<Win32MinMaxInfo>(lParam);
                    limits.MinTrackSize.X = Scale(460, state.Dpi);
                    limits.MinTrackSize.Y = Scale(280, state.Dpi);
                    Marshal.StructureToPtr(limits, lParam, false);
                    return 0;
            }
        }
        catch { state.ShowFailure(); } // Native callbacks must not leak managed exceptions.
        return DefWindowProcW(window, message, wParam, lParam);
    }

    private static nint ProcessControl(nint control, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == NcDestroy) _ = RemoveWindowSubclass(control, ControlProcedure, id);
        if (!States.TryGetValue(unchecked((nint)data), out var state) || state.Closed) return DefSubclassProc(control, message, wParam, lParam);
        var controlId = GetDlgCtrlID(control);
        var isActionButton = controlId is SaveId or CancelId;
        var isComboBox = IsComboBoxId(controlId);
        if (isActionButton && message == EraseBkgndMessage) return 1;
        if (message == SetFocusMessage)
        {
            state.EnsureVisible(control);
            if (isComboBox) _ = RedrawWindow(control, 0, 0, 0x0001 | 0x0400);
            _ = InvalidateRect(state.Window, 0, false);
        }
        else if (message == KillFocusMessage)
        {
            if (isComboBox) _ = RedrawWindow(control, 0, 0, 0x0001 | 0x0400);
            _ = InvalidateRect(state.Window, 0, false);
        }
        if (isComboBox)
        {
            if (message is PaintMessage or NcPaintMessage or LeftButtonDownMessage or LeftButtonUpMessage or CaptureChangedMessage)
            {
                var painted = DefSubclassProc(control, message, wParam, lParam);
                state.PaintComboBoxFrame(control);
                return painted;
            }
            if (message == EnableMessage)
            {
                var enabledResult = DefSubclassProc(control, message, wParam, lParam);
                _ = RedrawWindow(control, 0, 0, 0x0001 | 0x0400);
                return enabledResult;
            }
        }

        if (message == 0x020A)
        {
            if (isComboBox && SendMessageW(control, 0x0157, 0, 0) != 0) // CB_GETDROPPEDSTATE
            {
                return DefSubclassProc(control, message, wParam, lParam);
            }

            _ = PostMessageW(state.Window, message, wParam, lParam);
            return 0;
        }
        var action = ResolveKey(message, wParam, GetKeyState(0x10) < 0, isActionButton);
        switch (action)
        {
            case GenesisPublishingSettingsKeyAction.Next:
            case GenesisPublishingSettingsKeyAction.Previous:
                var next = GetNextDlgTabItem(state.Window, control, action == GenesisPublishingSettingsKeyAction.Previous);
                if (next != 0) _ = SetFocus(next);
                return 0;
            case GenesisPublishingSettingsKeyAction.Close:
                if (isComboBox && SendMessageW(control, 0x0157, 0, 0) != 0) // CB_GETDROPPEDSTATE
                {
                    return DefSubclassProc(control, message, wParam, lParam);
                }

                _ = PostMessageW(state.Window, Close, 0, 0);
                return 0;
            case GenesisPublishingSettingsKeyAction.ActivateButton: _ = SendMessageW(control, 0x00F5, 0, 0); return 0;
        }
        return DefSubclassProc(control, message, wParam, lParam);
    }

    private sealed record ControlBounds(nint Handle, int X, int Y, int Width, int Height, bool Stretch);

    private sealed class WindowState : IDisposable
    {
        private readonly nint _window;
        private readonly nint _owner;
        private readonly PublishingSettingsController _settings;
        private readonly Func<bool> _isPublishing;
        internal nint Window => _window;
        internal uint Thread { get; } = GetCurrentThreadId();
        internal nuint Token { get; } = unchecked((nuint)Interlocked.Increment(ref _nextToken));
        internal uint Dpi { get; set; }
        private readonly PublishingSettingsEditor _editor;
        private nint _brush = CreateSolidBrush(Background);
        private nint _editBrush = CreateSolidBrush(EditBackground);
        internal nint Brush => _brush;
        private readonly GenesisGuiNextWindowChrome? _chrome;
        private readonly List<ControlBounds> _controls = [];
        private readonly List<nint> _editControls = [];
        private readonly List<nint> _comboControls = [];
        private readonly List<ObsPublishLanInterface> _lanChoices = [];
        private readonly CancellationTokenSource _stop = new();
        private Task _save = Task.CompletedTask;
        private bool _ready, _saving;
        private volatile bool _saveFailed;
        private enum StatusTone { Warning, Success, Error }
        private int _scroll, _page;
        private StatusTone _statusTone = StatusTone.Warning;
        private int _closed;
        internal bool Closed => Volatile.Read(ref _closed) != 0;

        public WindowState(nint window, nint owner, PublishingSettingsController settings, Func<bool> isPublishing, uint dpi)
        {
            _window = window;
            _owner = owner;
            _settings = settings;
            _isPublishing = isPublishing;
            Dpi = dpi;
            _editor = new(settings);
            _chrome = GenesisGuiNextWindowChrome.TryCreate(window);
            GenesisGuiNextDesign.ThemeChanged += OnDesignThemeChanged;
        }

        private void OnDesignThemeChanged()
        {
            if (!Closed && States.TryGetValue(_window, out var active) && ReferenceEquals(active, this))
            {
                _ = PostMessageW(_window, ThemeChangedMessage, Token, 0);
            }
        }

        internal bool CreateControls()
        {
            GenesisWin32ScrollBarTheme.ApplyDarkScrollBarTheme(_window);
            bool Add(string kind, string text, int id, int x, int y, int width, int height, bool stretch = false, uint style = 0)
            {
                var control = CreateWindowExW(0, kind, text, 0x54000000 | style,
                    0, 0, 1, 1, _window, (nint)id, GetModuleHandleW(null), 0);
                if (control == 0 || !GenesisWindowUiFont.Apply(control)) return false;
                if ((style & 0x10000) != 0 && !SetWindowSubclass(control, ControlProcedure, 0x50534554, unchecked((nuint)_window))) return false;
                _controls.Add(new(control, x, y, width, height, stretch));
                if (kind == "EDIT")
                {
                    _ = SendMessageW(control, 0x00C5, 8192, 0); // bounded draft; validation enforces protocol limits
                    _editControls.Add(control);
                }
                else if (kind == "COMBOBOX")
                {
                    _ = SetWindowTheme(control, " ", " ");
                    GenesisWin32ScrollBarTheme.ApplyComboBoxDropDownScrollBarTheme(control);
                    _comboControls.Add(control);
                }
                return true;
            }
            const int inputH = GenesisGuiNextSettingsLayout.InputHeight;
            if (_brush == 0 || _editBrush == 0 ||
                !Add("STATIC", "ストリーム設定", 1030, 20, 16, 640, 24, true) ||
                !Add("STATIC", "OBS/HTTP-FLV：このPCのみ（IPv4）［固定］\r\nソース：OBS（RTMP）［固定］\r\n配信形式：FLV［固定］", 0, 20, 50, 640, 66, true) ||
                !Add("STATIC", FieldLabels[5], 0, 20, 130, 160, 24) ||
                !Add("EDIT", "", 1005, 192, 128, 160, inputH, style: 0x10080) ||
                !Add("STATIC", "配信情報に申告する値です。実際のOBS送信速度ではありません。\r\n空欄にすると申告しません。", 0, 20, 168, 640, 44, true) ||
                !Add("STATIC", "元チャンネル：未対応　　掲載YP：未対応", 0, 20, 226, 640, 24, true) ||
                !Add("STATIC", "チャンネル情報", 1031, 20, 264, 640, 24, true)) return false;
            for (var index = 0; index < 5; index++)
                if (!Add("STATIC", FieldLabels[index], 0, 20, 304 + index * 48, 136, 24) ||
                    !Add("EDIT", "", 1000 + index, 164, 302 + index * 48, 496, inputH, true, 0x10080)) return false;
            if (!Add("STATIC", "PCP公開モード", 0, 20, 548, 160, 24) ||
                !Add("COMBOBOX", "", ModeComboId, 196, 544, 444, 180, true, ComboBoxStyle) ||
                !Add("STATIC", "待受NIC / IPv4", 0, 20, 586, 620, 24, true) ||
                !Add("COMBOBOX", "", NicComboId, 20, 614, 620, 180, true, ComboBoxStyle) ||
                !Add("STATIC", "内部PCPポート (1～65535)", 0, 20, 656, 240, 24) ||
                !Add("EDIT", "", 1008, 272, 654, 160, inputH, style: 0x10080) ||
                !Add("STATIC", "公開IPv4（WANのみ・任意）", 0, 20, 700, 240, 24) ||
                !Add("EDIT", "", 1009, 272, 698, 320, inputH, true, 0x10080) ||
                !Add("STATIC", "外部ポート (1～65535)", 0, 20, 742, 240, 24) ||
                !Add("EDIT", "", 1010, 272, 740, 160, inputH, style: 0x10080) ||
                !Add("STATIC", "YP Announce", 0, 20, 782, 200, 24) ||
                !Add("COMBOBOX", "", YpAnnounceComboId, 272, 780, 320, 120, true, ComboBoxStyle) ||
                !Add("STATIC", "YP name", 0, 20, 824, 200, 24) ||
                !Add("EDIT", "", 1012, 272, 824, 320, inputH, true, 0x10080) ||
                !Add("STATIC", "PCP Announce Endpoint", 0, 20, 866, 240, 24) ||
                !Add("EDIT", "", 1013, 272, 866, 320, inputH, true, 0x10080) ||
                !Add("STATIC", "既定はこのPCのみ。LANは同一Subnetのみ受付。\r\nWANは次の配信開始で明示公開します。\r\n帯域設定時は実測/申告ビットレートとペーサーで制御します。\r\nYP ONは次回StartでTrackerへ接続します。", 0, 20, 916, 640, 88, true) ||
                !Add("STATIC", "", NoticeId, 20, 1018, 640, 44, true) ||
                !Add("STATIC", "", RevisionId, 20, 1070, 640, 24, true) ||
                !Add("BUTTON", "保存", SaveId, 20, 1104, 120, 32, style: 0x1000B) ||
                !Add("BUTTON", "キャンセル", CancelId, 160, 1104, 120, 32, style: 0x1000B) ||
                !Add("STATIC", "", StatusId, 20, 1150, 640, 64, true)) return false;
            ApplyComboItemHeights();
            return true;
        }
        internal void Initialize()
        {
            _ready = false;
            var input = _editor.Input;
            var values = new[] { input.ChannelName, input.Genre, input.Description, input.Comment, input.ContactUrl, input.BitrateKbps };
            for (var index = 0; index < values.Length; index++) SetText(1000 + index, values[index]);
            var modeCombo = GetDlgItem(_window, 1006);
            _ = SendMessageW(modeCombo, 0x014B, 0, 0);
            foreach (var label in new[] { "このPCのみ (Loopback)", "LAN（同一Subnet）", "WAN（明示公開）" })
                _ = SendMessageTextW(modeCombo, 0x0143, 0, label);
            _ = SendMessageW(modeCombo, 0x014E, input.WanEnabled ? 2u : input.LanEnabled ? 1u : 0u, 0);
            var selectedId = input.WanEnabled ? input.WanInterfaceId : input.LanInterfaceId;
            var selectedAddress = input.WanEnabled ? input.WanAddress : input.LanAddress;
            _lanChoices.Clear();
            try
            {
                foreach (var nic in _settings.Interfaces.Read())
                {
                    if (!nic.IsUp) continue;
                    if (input.WanEnabled)
                    {
                        if (PublishingIpv4.IsBindAddress(nic.Address)) _lanChoices.Add(nic);
                    }
                    else if (ObsPublishLanOptions.TryPrivateAddress(nic.Address, out _))
                    {
                        try { _ = new ObsPublishLanBinding(nic); _lanChoices.Add(nic); }
                        catch (ObsPublishLanException) { }
                    }
                }
            }
            catch (Exception exception)
            {
                // Empty list fails closed at Save/Start; never substitute another NIC.
                FileNovaLogger.Default.Log(LogLevel.Debug, "Failed to enumerate LAN interfaces for publishing settings.", exception);
            }
            if (selectedAddress.Length != 0 && !_lanChoices.Any(nic => nic.Id == selectedId && nic.Address == selectedAddress))
                _lanChoices.Add(new(selectedId, "保存済み（未確認）", false, selectedAddress, "", 0));
            var combo = GetDlgItem(_window, 1007);
            _ = SendMessageW(combo, 0x014B, 0, 0);
            for (var index = 0; index < _lanChoices.Count; index++)
            {
                var nic = _lanChoices[index];
                var label = nic.Name.Length > 80 ? nic.Name[..80] : nic.Name;
                _ = SendMessageTextW(combo, 0x0143, 0, $"{label} | {nic.Address}/{nic.PrefixLength}");
                if (nic.Id == selectedId && nic.Address == selectedAddress)
                    _ = SendMessageW(combo, 0x014E, (nuint)index, 0);
            }
            SetText(1008, input.WanEnabled ? input.WanPort : input.LanPort);
            SetText(1009, input.AdvertisedAddress);
            SetText(1010, input.AdvertisedPort);
            var yp = GetDlgItem(_window, 1011);
            _ = SendMessageW(yp, 0x014B, 0, 0);
            _ = SendMessageTextW(yp, 0x0143, 0, "OFF");
            _ = SendMessageTextW(yp, 0x0143, 0, "ON (next Start)");
            _ = SendMessageW(yp, 0x014E, input.AnnounceEnabled ? 1u : 0u, 0);
            SetText(1012, input.AnnounceName);
            SetText(1013, input.AnnounceEndpoint);
            _ = EnableWindow(GetDlgItem(_window, 1007), input.LanEnabled || input.WanEnabled);
            _ = EnableWindow(GetDlgItem(_window, 1008), input.LanEnabled || input.WanEnabled);
            _ = EnableWindow(GetDlgItem(_window, 1009), input.WanEnabled);
            _ = EnableWindow(GetDlgItem(_window, 1010), input.WanEnabled);
            SetText(
                NoticeId,
                _isPublishing()
                    ? "基本設定（チャンネル名・ジャンル・概要・コメント・コンタクトURL・ビットレート）は保存すると配信中へ即時反映されます。\r\n公開範囲・ネットワーク・YP接続先の変更は次回の配信開始から適用されます。"
                    : "保存した設定は次の配信開始から適用されます。");
            SetText(RevisionId, $"保存済み Revision: {_settings.Saved.SettingsRevision} / 適用済み: {_settings.Applied?.SettingsRevision.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "未開始"}");
            SetText(StatusId, _editor.Result.Message);
            _ready = true;
        }
        internal void Command(int id, int notification)
        {
            if (!_ready || Closed) return;
            if (IsComboBoxId(id) && notification is 7 or 8)
            {
                PaintComboBoxFrame(GetDlgItem(_window, id));
                return;
            }
            if (!_saving && id == 1006 && notification == 1)
            {
                var mode = (int)SendMessageW(GetDlgItem(_window, 1006), 0x0147, 0, 0);
                if (mode is < 0 or > 2) return;
                _editor.Edit(_editor.Input with { LanEnabled = mode == 1, WanEnabled = mode == 2 });
                Initialize();
                return;
            }
            if (!_saving && (notification == 0x0300 && (id is >= 1000 and <= 1005 or >= 1008 and <= 1013) ||
                (id == 1007 || id == 1011) && notification == 1))
            {
                var input = _editor.Input;
                var selected = (int)SendMessageW(GetDlgItem(_window, 1007), 0x0147, 0, 0);
                var nic = selected >= 0 && selected < _lanChoices.Count ? _lanChoices[selected] : null;
                _editor.Edit(new(
                    GetText(1000),
                    GetText(1001),
                    GenesisPublishingBasicEditor.NormalizeSingleLineMetadataText(GetText(1002)),
                    GenesisPublishingBasicEditor.NormalizeSingleLineMetadataText(GetText(1003)),
                    GetText(1004),
                    GetText(1005))
                {
                    AnnounceEnabled = SendMessageW(GetDlgItem(_window, 1011), 0x0147, 0, 0) == 1,
                    AnnounceName = GetText(1012),
                    AnnounceEndpoint = GetText(1013),
                    LanEnabled = input.LanEnabled,
                    LanInterfaceId = input.LanEnabled ? nic?.Id ?? "" : input.LanInterfaceId,
                    LanAddress = input.LanEnabled ? nic?.Address ?? "" : input.LanAddress,
                    LanPort = input.LanEnabled ? GetText(1008) : input.LanPort,
                    WanEnabled = input.WanEnabled,
                    WanInterfaceId = input.WanEnabled ? nic?.Id ?? "" : input.WanInterfaceId,
                    WanAddress = input.WanEnabled ? nic?.Address ?? "" : input.WanAddress,
                    WanPort = input.WanEnabled ? GetText(1008) : input.WanPort,
                    AdvertisedAddress = GetText(1009),
                    AdvertisedPort = GetText(1010),
                });
                return;
            }
            if (notification != 0) return;
            if (id == CancelId) { CloseNative(restoreFocus: true); return; }
            if (id != SaveId || _saving) return;
            _saving = true;
            _saveFailed = false;
            EnableInputs(false);
            SetText(StatusId, "保存しています…");
            _save = SaveAsync();
        }
        private async Task SaveAsync()
        {
            try { await _editor.SaveAsync(_stop.Token).ConfigureAwait(false); }
            catch { _saveFailed = true; }
            if (!Closed && States.TryGetValue(_window, out var active) && ReferenceEquals(active, this))
                _ = PostMessageW(_window, Saved, Token, 0);
        }
        internal void CompleteSave(nuint token)
        {
            if (Closed || !_saving || token != Token) return;
            _saving = false;
            EnableInputs(true);
            if (_saveFailed)
            {
                _statusTone = StatusTone.Warning;
                SetText(StatusId, "保存の完了を確認できませんでした。保存済みの値を再確認してください。");
                return;
            }
            _statusTone = _editor.Result.Saved ? StatusTone.Success : StatusTone.Warning;
            Initialize();
            if (_editor.Result.Field is { } field)
            {
                if (field is "WanAddress" or "WanPort" or "AdvertisedAddress" or "AdvertisedPort")
                {
                    SetText(StatusId, _editor.Result.Message);
                    _ = SetFocus(GetDlgItem(_window, field switch { "WanPort" => 1008, "AdvertisedAddress" => 1009, "AdvertisedPort" => 1010, _ => 1007 }));
                    return;
                }
                if (field is "LanAddress" or "LanPort")
                {
                    SetText(StatusId, _editor.Result.Message);
                    _ = SetFocus(GetDlgItem(_window, field == "LanPort" ? 1008 : 1007));
                    return;
                }
                var fields = new[] { "ChannelName", "Genre", "Description", "Comment", "ContactUrl", "BitrateKbps" };
                var index = Array.IndexOf(fields, field);
                if (index >= 0)
                {
                    SetText(StatusId, FieldLabels[index] + "：" + _editor.Result.Message);
                    _ = SetFocus(GetDlgItem(_window, 1000 + index));
                }
            }
        }
        private void EnableInputs(bool enabled)
        {
            for (var index = 0; index < 14; index++) _ = EnableWindow(GetDlgItem(_window, 1000 + index), enabled);
            _ = EnableWindow(GetDlgItem(_window, 1007), enabled && (_editor.Input.LanEnabled || _editor.Input.WanEnabled));
            _ = EnableWindow(GetDlgItem(_window, 1008), enabled && (_editor.Input.LanEnabled || _editor.Input.WanEnabled));
            _ = EnableWindow(GetDlgItem(_window, 1009), enabled && _editor.Input.WanEnabled);
            _ = EnableWindow(GetDlgItem(_window, 1010), enabled && _editor.Input.WanEnabled);
            _ = EnableWindow(GetDlgItem(_window, SaveId), enabled);
        }
        internal void ApplyLayout()
        {
            if (Closed || !GetClientRect(_window, out var area)) return;
            _page = area.Bottom;
            _scroll = PublishingSettingsWindowLayout.ClampScroll(_scroll, _page, Dpi);
            var info = new Win32ScrollInfo
            {
                Size = (uint)Marshal.SizeOf<Win32ScrollInfo>(),
                Mask = 7,
                Maximum = Scale(PublishingSettingsWindowLayout.ContentHeight, Dpi) - 1,
                Page = (uint)Math.Max(1, _page),
                Position = _scroll
            };
            _ = SetScrollInfo(_window, 1, ref info, true);
            foreach (var item in _controls)
                _ = MoveWindow(item.Handle, Scale(item.X, Dpi), Scale(item.Y, Dpi) - _scroll,
                    item.Stretch ? Math.Max(1, area.Right - Scale(item.X + 20, Dpi)) : Scale(item.Width, Dpi), Scale(item.Height, Dpi), false);
            // Repaint only after every child has its final position. The parent clips
            // children, so parent-only invalidation leaves partially exposed STATIC
            // controls with stale/clipped text after scrolling.
            _ = RedrawWindow(_window, 0, 0, 0x0085); // INVALIDATE | ERASE | ALLCHILDREN
        }
        internal void ApplyTheme()
        {
            if (Closed) return;
            var nextBrush = CreateSolidBrush(Background);
            var nextEditBrush = CreateSolidBrush(EditBackground);
            if (nextBrush != 0)
            {
                var oldBrush = _brush;
                _brush = nextBrush;
                if (oldBrush != 0) _ = DeleteObject(oldBrush);
            }
            if (nextEditBrush != 0)
            {
                var oldEditBrush = _editBrush;
                _editBrush = nextEditBrush;
                if (oldEditBrush != 0) _ = DeleteObject(oldEditBrush);
            }
            _chrome?.Refresh();
            GenesisWin32ScrollBarTheme.ApplyDarkScrollBarTheme(_window);
            foreach (var combo in _comboControls)
            {
                _ = SetWindowTheme(combo, " ", " ");
                GenesisWin32ScrollBarTheme.ApplyComboBoxDropDownScrollBarTheme(combo);
            }
            _ = RedrawWindow(_window, 0, 0, 0x0085);
        }
        internal void ApplyComboItemHeights()
        {
            var selectionHeight = Math.Max(1, Scale(GenesisGuiNextSettingsLayout.InputHeight - 6, Dpi));
            var itemHeight = Math.Max(1, Scale(26, Dpi));
            foreach (var combo in _comboControls)
            {
                _ = SendMessageW(combo, 0x0153, nuint.MaxValue, selectionHeight); // CB_SETITEMHEIGHT (selection field)
                _ = SendMessageW(combo, 0x0153, 0, itemHeight); // CB_SETITEMHEIGHT (dropdown items)
            }
        }
        internal void PaintComboBoxFrame(nint control)
        {
            if (Closed || control == 0 || !GetWindowRect(control, out var windowBounds)) return;
            var dc = GetWindowDC(control);
            if (dc == 0) return;
            try
            {
                var bounds = new Win32Rect { Right = windowBounds.Right - windowBounds.Left, Bottom = windowBounds.Bottom - windowBounds.Top };
                if (bounds.Right <= 0 || bounds.Bottom <= 0) return;
                var focus = GetFocus();
                var focused = focus == control || (focus != 0 && GetParent(focus) == control);
                var enabled = IsWindowEnabled(control);
                var borderColor = !enabled ? GenesisGuiNextDesign.Separator :
                    focused ? GenesisGuiNextDesign.Accent : GenesisGuiNextDesign.Border;
                var edgeThickness = Scale(3, Dpi);
                var borderWidth = Scale(1, Dpi);
                FillSolid(dc, new Win32Rect { Left = 0, Top = 0, Right = bounds.Right, Bottom = edgeThickness }, GenesisGuiNextDesign.Input);
                FillSolid(dc, new Win32Rect { Left = 0, Top = Math.Max(0, bounds.Bottom - edgeThickness), Right = bounds.Right, Bottom = bounds.Bottom }, GenesisGuiNextDesign.Input);
                FillSolid(dc, new Win32Rect { Left = 0, Top = 0, Right = edgeThickness, Bottom = bounds.Bottom }, GenesisGuiNextDesign.Input);
                var arrow = new Win32Rect
                {
                    Left = Math.Max(1, bounds.Right - Scale(23, Dpi)),
                    Top = borderWidth,
                    Right = Math.Max(1, bounds.Right - borderWidth),
                    Bottom = Math.Max(1, bounds.Bottom - borderWidth),
                };
                FillSolid(dc, arrow, GenesisGuiNextDesign.Input);
                var x = (arrow.Left + arrow.Right) / 2;
                var y = (arrow.Top + arrow.Bottom) / 2;
                using (var arrowPen = new GenesisVisualPen(dc, borderWidth, enabled ? GenesisGuiNextDesign.SecondaryText : GenesisGuiNextDesign.DisabledText))
                {
                    _ = MoveToEx(dc, x - Scale(4, Dpi), y - Scale(2, Dpi), 0);
                    _ = LineTo(dc, x, y + Scale(2, Dpi));
                    _ = LineTo(dc, x + Scale(4, Dpi), y - Scale(2, Dpi));
                }
                using var borderPen = new GenesisVisualPen(dc, borderWidth, borderColor);
                _ = GdiRectangle(dc, 0, 0, bounds.Right, bounds.Bottom);
            }
            finally
            {
                _ = ReleaseDC(control, dc);
            }
        }
        internal void Paint()
        {
            var dc = BeginPaint(_window, out var paint);
            try
            {
                if (dc == 0 || !GetClientRect(_window, out var area)) return;
                _ = FillRect(dc, ref area, _brush);
                var focus = GetFocus();
                foreach (var edit in _editControls)
                {
                    if (!GetWindowRect(edit, out var rect)) continue;
                    var point = new Win32Point { X = rect.Left, Y = rect.Top };
                    _ = ScreenToClient(_window, ref point);
                    using var pen = new GenesisVisualPen(
                        dc,
                        Scale(1, Dpi),
                        !IsWindowEnabled(edit)
                            ? GenesisGuiNextDesign.Separator
                            : focus == edit
                                ? GenesisGuiNextDesign.Accent
                                : GenesisGuiNextDesign.Border);
                    _ = GdiRectangle(
                        dc,
                        point.X - 1,
                        point.Y - 1,
                        point.X + (rect.Right - rect.Left) + 1,
                        point.Y + (rect.Bottom - rect.Top) + 1);
                }
            }
            finally
            {
                _ = EndPaint(_window, ref paint);
            }
        }
        internal void ScrollBy(int change) { _scroll += change; ApplyLayout(); }
        internal void Scroll(int code)
        {
            var info = new Win32ScrollInfo { Size = (uint)Marshal.SizeOf<Win32ScrollInfo>(), Mask = 0x10 };
            _ = GetScrollInfo(_window, 1, ref info);
            ScrollBy(code switch
            {
                0 => -Scale(24, Dpi),
                1 => Scale(24, Dpi),
                2 => -_page,
                3 => _page,
                4 or 5 => info.TrackPosition - _scroll,
                6 => -_scroll,
                7 => int.MaxValue - _scroll,
                _ => 0
            });
        }
        internal void EnsureVisible(nint control)
        {
            var item = _controls.FirstOrDefault(item => item.Handle == control);
            if (item is null) return;
            var height = _comboControls.Contains(control) ? GenesisGuiNextSettingsLayout.InputHeight : item.Height;
            var top = Scale(item.Y, Dpi);
            var bottom = Scale(item.Y + height + 8, Dpi);
            var previousScroll = _scroll;
            if (top < _scroll) _scroll = top;
            else if (bottom > _scroll + _page) _scroll = bottom - _page;
            if (_scroll != previousScroll) ApplyLayout();
        }
        internal nint Color(nint dc, nint control, bool edit)
        {
            var isEdit = edit || (control != 0 && _editControls.Contains(control));
            if (isEdit)
            {
                var enabled = control == 0 || IsWindowEnabled(control);
                _ = SetTextColor(dc, (uint)(enabled ? GenesisGuiNextDesign.Text : GenesisGuiNextDesign.DisabledText));
                _ = SetBkColor(dc, EditBackground);
                return _editBrush;
            }

            var id = GetDlgCtrlID(control);
            var statusColor = _statusTone switch
            {
                StatusTone.Success => (uint)GenesisGuiNextDesign.Success,
                StatusTone.Error => (uint)GenesisGuiNextDesign.Recording,
                _ => (uint)GenesisGuiNextDesign.Warning,
            };
            _ = SetTextColor(dc, id == StatusId ? statusColor : id is 1030 or 1031 ? (uint)GenesisGuiNextDesign.Accent : TextColor);
            _ = SetBkColor(dc, Background);
            return _brush;
        }
        private static void FillSolid(nint dc, Win32Rect rect, int color)
        {
            var brush = CreateSolidBrush((uint)color);
            if (brush == 0) return;
            try { _ = FillRect(dc, ref rect, brush); }
            finally { _ = DeleteObject(brush); }
        }
        internal static bool DrawItem(nint parameter, uint dpi)
        {
            if (parameter == 0) return false;
            var item = Marshal.PtrToStructure<Win32DrawItem>(parameter);
            if (item.ControlId is SaveId or CancelId)
            {
                DrawButton(item, dpi);
                return true;
            }
            if (item.ControlType == 3 && IsComboBoxId((int)item.ControlId))
            {
                DrawComboBoxItem(item, dpi);
                return true;
            }
            return false;
        }
        private static void DrawComboBoxItem(Win32DrawItem draw, uint dpi)
        {
            var disabled = (draw.ItemState & 4) != 0; // ODS_DISABLED
            var selected = (draw.ItemState & 1) != 0 && !disabled; // ODS_SELECTED
            var focused = (draw.ItemState & 0x10) != 0 && !disabled; // ODS_FOCUS
            FillSolid(draw.DeviceContext, draw.ItemRectangle, selected ? GenesisGuiNextDesign.Selected : GenesisGuiNextDesign.Input);
            if (draw.ItemId == uint.MaxValue) return;
            var length = SendMessageW(draw.ControlWindow, 0x0149, draw.ItemId, 0).ToInt32(); // CB_GETLBTEXTLEN
            if (length is < 0 or > 4096) return;
            var text = new char[length + 1];
            _ = SendMessageW(draw.ControlWindow, 0x0148, draw.ItemId, text); // CB_GETLBTEXT
            var font = SendMessageW(draw.ControlWindow, 0x0031, 0, 0);
            var previousFont = font != 0 ? SelectObject(draw.DeviceContext, font) : 0;
            try
            {
                _ = SetBkMode(draw.DeviceContext, 1);
                _ = SetTextColor(draw.DeviceContext, disabled ? GenesisGuiNextDesign.DisabledText : GenesisGuiNextDesign.Text);
                var bounds = draw.ItemRectangle;
                bounds.Left += Scale(6, dpi);
                bounds.Right -= Scale(4, dpi);
                _ = DrawTextW(draw.DeviceContext, new string(text, 0, length), -1, ref bounds, 0x0020 | 0x0004 | 0x0800 | 0x8000);
                if (focused) _ = DrawFocusRect(draw.DeviceContext, ref bounds);
            }
            finally
            {
                if (previousFont != 0 && previousFont != -1) _ = SelectObject(draw.DeviceContext, previousFont);
            }
        }
        private static void DrawButton(Win32DrawItem item, uint dpi)
        {
            var disabled = (item.ItemState & 4) != 0;
            var isSave = item.ControlId == SaveId;
            var colors = GenesisGuiNextDesign.TopButtonColors(isSave, disabled, hot: false, pressed: (item.ItemState & 1) != 0, focused: (item.ItemState & 0x10) != 0);
            FillSolid(item.DeviceContext, item.ItemRectangle, colors.Background);
            using var borderPen = new GenesisVisualPen(item.DeviceContext, Scale(1, dpi), colors.Border);
            var borderBox = item.ItemRectangle;
            _ = GdiRectangle(item.DeviceContext, borderBox.Left, borderBox.Top, borderBox.Right, borderBox.Bottom);
            var font = SendMessageW(item.ControlWindow, 0x0031, 0, 0);
            var previousFont = font != 0 ? SelectObject(item.DeviceContext, font) : 0;
            var textBox = item.ItemRectangle;
            try
            {
                _ = SetBkMode(item.DeviceContext, 1);
                _ = SetTextColor(item.DeviceContext, colors.Text);
                var pad = Scale(5, dpi);
                textBox.Left += pad;
                textBox.Right -= pad;
                _ = DrawTextW(item.DeviceContext, isSave ? "保存" : "キャンセル", -1, ref textBox, 0x0825);
                if ((item.ItemState & 0x10) != 0)
                {
                    var focusPad = Scale(3, dpi);
                    textBox.Top += focusPad;
                    textBox.Bottom -= focusPad;
                    _ = DrawFocusRect(item.DeviceContext, ref textBox);
                }
            }
            finally
            {
                if (previousFont != 0 && previousFont != -1) _ = SelectObject(item.DeviceContext, previousFont);
            }
        }
        internal void ShowFailure() { if (!Closed) { _statusTone = StatusTone.Error; SetText(StatusId, "操作を完了できませんでした。入力内容を確認してください。"); } }
        internal void CloseNative(bool restoreFocus)
        {
            if (Closed) return;
            var destroyed = DestroyWindow(_window);
            if (destroyed && restoreFocus && IsWindow(_owner)) { _ = SetForegroundWindow(_owner); _ = SetFocus(_owner); }
        }
        public void Dispose() => CloseNative(restoreFocus: false);
        internal void MarkClosed()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            GenesisGuiNextDesign.ThemeChanged -= OnDesignThemeChanged;
            _editor.Dispose();
            _chrome?.Dispose();
            if (_brush != 0) { _ = DeleteObject(_brush); _brush = 0; }
            if (_editBrush != 0) { _ = DeleteObject(_editBrush); _editBrush = 0; }
            _ = ReleaseAsync();
        }
        private async Task ReleaseAsync()
        {
            try { await _stop.CancelAsync().ConfigureAwait(false); await _save.ConfigureAwait(false); }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Debug, "Publishing settings window release observed save termination error.", exception);
            }
            finally { _stop.Dispose(); }
        }
        private void SetText(int id, string text) => _ = SetWindowTextW(GetDlgItem(_window, id), text);
        private string GetText(int id)
        {
            var control = GetDlgItem(_window, id);
            var buffer = new char[GetWindowTextLengthW(control) + 1];
            return new string(buffer, 0, GetWindowTextW(control, buffer, buffer.Length));
        }
    }
}

internal static class PublishingSettingsWindowLayout
{
    internal const int ContentHeight = 1230;
    internal static int ClampScroll(int requested, int page, uint dpi) =>
        Math.Clamp(requested, 0, Math.Max(0, GenesisGuiNextPublishingSettingsWindow.Scale(ContentHeight, dpi) - page));
}
