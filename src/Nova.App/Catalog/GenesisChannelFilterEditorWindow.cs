using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;

using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

/// <summary>
/// PeCaRecorder 準拠のチャンネルフィルタ編集モーダルダイアログ。
/// </summary>
internal static class GenesisChannelFilterEditorWindow
{
    internal const string Title = "チャンネルフィルタ";
    private const int TabCount = 5;
    private static readonly string[] TabLabels = ["基本検索", "AND検索", "NOT検索", "数値・状態", "詳細設定"];
    private static readonly (GenesisChannelFilterFields Flag, string Label, int Col, int Row)[] FieldLayout =
    [
        (GenesisChannelFilterFields.ChannelName, "チャンネル名", 0, 0),
        (GenesisChannelFilterFields.YellowPageName, "YP名", 0, 2),
        (GenesisChannelFilterFields.YellowPageUrl, "YPURL", 0, 3),
        (GenesisChannelFilterFields.Genre, "ジャンル", 1, 0),
        (GenesisChannelFilterFields.Artist, "アーティスト", 1, 1),
        (GenesisChannelFilterFields.ContactUrl, "コンタクトURL", 1, 2),
        (GenesisChannelFilterFields.TrackContactUrl, "トラックURL", 1, 3),
        (GenesisChannelFilterFields.Detail, "詳細", 2, 0),
        (GenesisChannelFilterFields.Title, "タイトル", 2, 1),
        (GenesisChannelFilterFields.Type, "タイプ", 2, 2),
        (GenesisChannelFilterFields.Status, "ステータス", 2, 3),
        (GenesisChannelFilterFields.Comment, "コメント", 3, 0),
        (GenesisChannelFilterFields.Album, "アルバム", 3, 1),
        (GenesisChannelFilterFields.ChannelId, "ID", 3, 2),
        (GenesisChannelFilterFields.TrackerIp, "TIP", 3, 3),
    ];

    private static readonly ConcurrentDictionary<nint, State> States = new();
    private static readonly Win32WindowProcedure Procedure = WindowProc;

    public static bool ShowModal(
        nint owner,
        GenesisChannelFilterRule initialRule,
        Func<GenesisChannelFilterRule, (bool Saved, string? ErrorMessage)> onSave)
    {
        ArgumentNullException.ThrowIfNull(initialRule);
        ArgumentNullException.ThrowIfNull(onSave);
        if (!OperatingSystem.IsWindows() || owner == 0 || !IsWindow(owner))
        {
            return false;
        }

        var instance = GetModuleHandleW(null);
        var className = $"PeerCastNovaChannelFilterEditor-{Guid.NewGuid():N}";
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
        try
        {
            window = CreateWindowExW(
                0,
                className,
                Title,
                0x00C00000 | 0x00080000 | 0x02000000,
                unchecked((int)0x80000000),
                unchecked((int)0x80000000),
                GenesisMainWindowLayout.Scale(660, dpi),
                GenesisMainWindowLayout.Scale(520, dpi),
                owner,
                0,
                instance,
                0);
            if (window == 0)
            {
                return false;
            }

            var state = new State(window, instance, initialRule, onSave, dpi);
            States[window] = state;
            if (!state.CreateControls())
            {
                return false;
            }

            _ = EnableWindow(owner, false);
            _ = ShowWindow(window, 1);
            _ = SetForegroundWindow(window);
            _ = SetFocus(state.NameControl);
            while (state.Open)
            {
                var result = GetMessageW(out var message, 0, 0, 0);
                if (result <= 0)
                {
                    if (result == 0)
                    {
                        PostQuitMessage((int)message.WParam);
                    }
                    break;
                }

                if (!IsDialogMessageW(window, ref message))
                {
                    _ = TranslateMessage(ref message);
                    _ = DispatchMessageW(ref message);
                }
            }

            return state.Saved;
        }
        finally
        {
            if (window != 0)
            {
                _ = States.TryRemove(window, out _);
                if (IsWindow(window))
                {
                    _ = DestroyWindow(window);
                }
            }

            _ = UnregisterClassW(className, instance);
            if (wasEnabled && IsWindow(owner))
            {
                _ = EnableWindow(owner, true);
                _ = SetForegroundWindow(owner);
            }
        }
    }

    private static nint WindowProc(nint window, uint message, nuint wParam, nint lParam)
    {
        if (States.TryGetValue(window, out var state))
        {
            if (message == 0x0082)
            {
                state.Close();
            }
            else if (message == 0x0010)
            {
                state.Close();
                return 0;
            }
            else if (message == 0x0111 && ((wParam >> 16) & 0xffff) == 0)
            {
                state.Command((int)(wParam & 0xffff));
                return 0;
            }
        }

        return DefWindowProcW(window, message, wParam, lParam);
    }

    private sealed class State(
        nint window,
        nint instance,
        GenesisChannelFilterRule initialRule,
        Func<GenesisChannelFilterRule, (bool Saved, string? ErrorMessage)> onSave,
        uint dpi)
    {
        private const int NameId = 10;
        private const int EnabledId = 11;
        private const int FavoriteId = 12;
        private const int IgnoreId = 13;
        private const int TabBaseId = 20;
        private const int SearchBaseId = 100; // 100..199: 0=Basic, 1=And, 2=Not (stride 30)
        private const int BitrateMinId = 200;
        private const int BitrateMaxId = 201;
        private const int ListenersMinId = 202;
        private const int ListenersMaxId = 203;
        private const int RelaysMinId = 204;
        private const int RelaysMaxId = 205;
        private const int UptimeMinId = 206;
        private const int UptimeMaxId = 207;
        private const int OnlyNewId = 208;
        private const int TextColorCheckId = 300;
        private const int TextColorEditId = 301;
        private const int TextColorPickId = 302;
        private const int BgColorCheckId = 303;
        private const int BgColorEditId = 304;
        private const int BgColorPickId = 305;
        private const int FilterSortId = 306;
        private const int SuppressNotifyId = 307;
        private const int StatusId = 400;

        private readonly Dictionary<int, nint> _controls = [];
        private readonly List<nint>[] _tabPanels = Enumerable.Range(0, TabCount).Select(_ => new List<nint>()).ToArray();
        private readonly int[] _customColors = new int[16];
        private int _activeTab;
        private int _closed;

        public bool Open => Volatile.Read(ref _closed) == 0;
        public bool Saved { get; private set; }
        public nint NameControl => _controls[NameId];

        private nint Add(int id, string type, string text, int x, int y, int width, int height, uint extra = 0, int? tabIndex = null)
        {
            var control = CreateWindowExW(
                type == "EDIT" ? 0x200u : 0,
                type,
                text,
                0x40000000 | 0x10000000 | (id == 0 ? 0u : 0x10000u) | extra,
                GenesisMainWindowLayout.Scale(x, dpi),
                GenesisMainWindowLayout.Scale(y, dpi),
                GenesisMainWindowLayout.Scale(width, dpi),
                GenesisMainWindowLayout.Scale(height, dpi),
                window,
                (nint)id,
                instance,
                0);
            if (id != 0)
            {
                _controls[id] = control;
            }

            if (tabIndex is { } tab)
            {
                _tabPanels[tab].Add(control);
            }

            if (control != 0)
            {
                _ = GenesisWindowUiFont.Apply(control);
            }

            return control;
        }

        public bool CreateControls()
        {
            _ = Add(0, "STATIC", "フィルタ名", 16, 18, 90, 22);
            _ = Add(NameId, "EDIT", initialRule.Name, 112, 14, 512, 26, 0x80);
            AddCheck(EnabledId, "有効", initialRule.IsEnabled, 16, 48, 80);
            AddCheck(FavoriteId, "お気に入りリストに追加", initialRule.AddToFavorites, 112, 48, 185);
            AddCheck(IgnoreId, "NG（無視）", initialRule.Ignore, 310, 48, 120);

            for (var i = 0; i < TabCount; i++)
            {
                _ = Add(TabBaseId + i, "BUTTON", TabLabels[i], 16 + (i * 122), 86, 118, 28);
            }

            CreateSearchTab(0, initialRule.BasicSearch ?? new GenesisChannelFilterTextCondition(string.Empty));
            CreateSearchTab(1, initialRule.AndSearch ?? new GenesisChannelFilterTextCondition(string.Empty));
            CreateSearchTab(2, initialRule.NotSearch ?? new GenesisChannelFilterTextCondition(string.Empty));
            CreateNumericTab();
            CreateDetailsTab();

            _ = Add(StatusId, "STATIC", string.Empty, 16, 396, 608, 30);
            _ = Add(1, "BUTTON", "OK", 424, 434, 96, 30, 0x1);
            _ = Add(2, "BUTTON", "キャンセル", 528, 434, 96, 30);

            if (!_controls.Values.All(c => c != 0))
            {
                return false;
            }

            SelectTab(0);
            UpdateColorAvailability();
            return true;
        }

        private void AddCheck(int id, string label, bool isChecked, int x, int y, int width, int? tabIndex = null)
        {
            var button = Add(id, "BUTTON", label, x, y, width, 24, 0x3, tabIndex);
            _ = SendMessageW(button, 0xF1, isChecked ? 1u : 0u, 0);
        }

        private void CreateSearchTab(int tabIndex, GenesisChannelFilterTextCondition condition)
        {
            var baseId = SearchBaseId + (tabIndex * 30);
            _ = Add(0, "STATIC", "検索文字列", 16, 130, 90, 22, tabIndex: tabIndex);
            _ = Add(baseId, "EDIT", condition.Pattern, 112, 126, 512, 26, 0x80, tabIndex);
            AddCheck(baseId + 1, "正規表現を使う", condition.UseRegex, 112, 160, 160, tabIndex);
            AddCheck(baseId + 2, "大文字小文字を区別しない", condition.IgnoreCase, 286, 160, 210, tabIndex);

            foreach (var (flag, label, col, row) in FieldLayout)
            {
                var x = 16 + (col * 154);
                var y = 196 + (row * 30);
                AddCheck(baseId + 5 + (int)Math.Log2((int)flag), label, (condition.Fields & flag) != 0, x, y, 148, tabIndex);
            }
        }

        private void CreateNumericTab()
        {
            AddRangeRow(BitrateMinId, BitrateMaxId, "ビットレート (kbps)", initialRule.BitrateKbps, 132);
            AddRangeRow(ListenersMinId, ListenersMaxId, "リスナー数", initialRule.Listeners, 170);
            AddRangeRow(RelaysMinId, RelaysMaxId, "リレー数", initialRule.Relays, 208);
            AddRangeRow(UptimeMinId, UptimeMaxId, "配信時間 (分)", initialRule.UptimeMinutes, 246);
            AddCheck(OnlyNewId, "新着チャンネルのみ一致させる", initialRule.OnlyNewChannels, 160, 288, 280, tabIndex: 3);
        }

        private void AddRangeRow(int minId, int maxId, string label, GenesisChannelFilterNumericRange? range, int y)
        {
            _ = Add(0, "STATIC", label, 16, y + 4, 140, 22, tabIndex: 3);
            _ = Add(minId, "EDIT", range?.Min?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, 160, y, 100, 26, 0x80, tabIndex: 3);
            _ = Add(0, "STATIC", "〜", 268, y + 4, 24, 22, tabIndex: 3);
            _ = Add(maxId, "EDIT", range?.Max?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, 296, y, 100, 26, 0x80, tabIndex: 3);
        }

        private void CreateDetailsTab()
        {
            AddCheck(TextColorCheckId, "文字色を指定", initialRule.TextColorHex is not null, 16, 132, 130, tabIndex: 4);
            _ = Add(TextColorEditId, "EDIT", initialRule.TextColorHex ?? "#FFFFFF", 156, 130, 110, 26, 0x80, tabIndex: 4);
            _ = Add(TextColorPickId, "BUTTON", "選択…", 276, 130, 76, 26, tabIndex: 4);

            AddCheck(BgColorCheckId, "背景色を指定", initialRule.BackgroundColorHex is not null, 16, 170, 130, tabIndex: 4);
            _ = Add(BgColorEditId, "EDIT", initialRule.BackgroundColorHex ?? "#1E293B", 156, 168, 110, 26, 0x80, tabIndex: 4);
            _ = Add(BgColorPickId, "BUTTON", "選択…", 276, 168, 76, 26, tabIndex: 4);

            AddCheck(FilterSortId, "フィルタソートのソート対象にする", initialRule.IncludeInFilterSort, 16, 214, 300, tabIndex: 4);
            AddCheck(SuppressNotifyId, "通知を抑止する", initialRule.SuppressNotification, 16, 248, 220, tabIndex: 4);
        }

        private void SelectTab(int tabIndex)
        {
            _activeTab = tabIndex;
            for (var i = 0; i < TabCount; i++)
            {
                var visible = i == tabIndex ? 5 : 0;
                foreach (var ctrl in _tabPanels[i])
                {
                    _ = ShowWindow(ctrl, visible);
                }

                var label = i == tabIndex ? $"[{TabLabels[i]}]" : TabLabels[i];
                _ = SetWindowTextW(_controls[TabBaseId + i], label);
            }
        }

        private void UpdateColorAvailability()
        {
            var textOn = Checked(TextColorCheckId);
            _ = EnableWindow(_controls[TextColorEditId], textOn);
            _ = EnableWindow(_controls[TextColorPickId], textOn);

            var bgOn = Checked(BgColorCheckId);
            _ = EnableWindow(_controls[BgColorEditId], bgOn);
            _ = EnableWindow(_controls[BgColorPickId], bgOn);
        }

        public void Command(int id)
        {
            if (id == 2)
            {
                Close();
                return;
            }

            if (id >= TabBaseId && id < TabBaseId + TabCount)
            {
                SelectTab(id - TabBaseId);
                return;
            }

            if (id is TextColorCheckId or BgColorCheckId)
            {
                UpdateColorAvailability();
                return;
            }

            if (id == TextColorPickId)
            {
                PickColor(TextColorEditId);
                return;
            }

            if (id == BgColorPickId)
            {
                PickColor(BgColorEditId);
                return;
            }

            if (id != 1)
            {
                return;
            }

            if (!TryBuildRule(out var built, out var buildError))
            {
                _ = SetWindowTextW(_controls[StatusId], buildError ?? "入力内容を確認してください。");
                return;
            }

            var (saved, saveError) = onSave(built!);
            if (!saved)
            {
                _ = SetWindowTextW(_controls[StatusId], saveError ?? "保存に失敗しました。");
                return;
            }

            Saved = true;
            Close();
        }

        private void PickColor(int editId)
        {
            var initialColor = GenesisChannelFilterValidator.TryParseColorRef(Text(editId), out var parsed)
                ? parsed
                : 0x00FFFFFF;
            var customColorsPtr = Marshal.AllocHGlobal(sizeof(int) * _customColors.Length);
            try
            {
                Marshal.Copy(_customColors, 0, customColorsPtr, _customColors.Length);
                var cc = new Win32ChooseColor
                {
                    StructSize = (uint)Marshal.SizeOf<Win32ChooseColor>(),
                    Owner = window,
                    ResultColor = initialColor,
                    CustomColors = customColorsPtr,
                    Flags = 0x00000001 | 0x00000002, // CC_RGBINIT | CC_FULLOPEN
                };
                if (ChooseColorW(ref cc))
                {
                    Marshal.Copy(customColorsPtr, _customColors, 0, _customColors.Length);
                    _ = SetWindowTextW(_controls[editId], GenesisChannelFilterValidator.FormatHex(cc.ResultColor));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(customColorsPtr);
            }
        }

        private bool TryBuildRule(out GenesisChannelFilterRule? rule, out string? errorMessage)
        {
            rule = null;
            if (!TryParseRange(BitrateMinId, BitrateMaxId, "ビットレート", out var bitrate, out errorMessage) ||
                !TryParseRange(ListenersMinId, ListenersMaxId, "リスナー数", out var listeners, out errorMessage) ||
                !TryParseRange(RelaysMinId, RelaysMaxId, "リレー数", out var relays, out errorMessage) ||
                !TryParseRange(UptimeMinId, UptimeMaxId, "配信時間", out var uptime, out errorMessage))
            {
                return false;
            }

            var candidate = new GenesisChannelFilterRule(
                initialRule.Id,
                Text(NameId),
                IsEnabled: Checked(EnabledId),
                AddToFavorites: Checked(FavoriteId),
                Ignore: Checked(IgnoreId),
                BasicSearch: ReadSearchTab(0),
                AndSearch: ReadSearchTab(1),
                NotSearch: ReadSearchTab(2),
                BitrateKbps: bitrate,
                Listeners: listeners,
                Relays: relays,
                UptimeMinutes: uptime,
                OnlyNewChannels: Checked(OnlyNewId),
                SuppressNotification: Checked(SuppressNotifyId),
                IncludeInFilterSort: Checked(FilterSortId),
                TextColorHex: Checked(TextColorCheckId) ? Text(TextColorEditId) : null,
                BackgroundColorHex: Checked(BgColorCheckId) ? Text(BgColorEditId) : null);

            var (normalized, validationError) = GenesisChannelFilterValidator.Validate(candidate);
            if (normalized is null || validationError is not null)
            {
                errorMessage = validationError;
                return false;
            }

            rule = normalized;
            errorMessage = null;
            return true;
        }

        private GenesisChannelFilterTextCondition? ReadSearchTab(int tabIndex)
        {
            var baseId = SearchBaseId + (tabIndex * 30);
            var pattern = Text(baseId);
            if (string.IsNullOrEmpty(pattern))
            {
                return null;
            }

            var fields = GenesisChannelFilterFields.None;
            foreach (var (flag, _, _, _) in FieldLayout)
            {
                if (Checked(baseId + 5 + (int)Math.Log2((int)flag)))
                {
                    fields |= flag;
                }
            }

            return new GenesisChannelFilterTextCondition(
                pattern,
                fields,
                Checked(baseId + 1),
                Checked(baseId + 2));
        }

        private bool TryParseRange(
            int minId,
            int maxId,
            string label,
            out GenesisChannelFilterNumericRange? range,
            out string? errorMessage)
        {
            range = null;
            errorMessage = null;
            var minText = Text(minId).Trim();
            var maxText = Text(maxId).Trim();
            int? min = null;
            int? max = null;

            if (minText.Length > 0)
            {
                if (!int.TryParse(minText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedMin))
                {
                    errorMessage = $"{label}の最小値は整数で入力してください。";
                    return false;
                }

                min = parsedMin;
            }

            if (maxText.Length > 0)
            {
                if (!int.TryParse(maxText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedMax))
                {
                    errorMessage = $"{label}の最大値は整数で入力してください。";
                    return false;
                }

                max = parsedMax;
            }

            if (min is not null || max is not null)
            {
                range = new GenesisChannelFilterNumericRange(min, max);
            }

            return true;
        }

        public void Close() => Interlocked.Exchange(ref _closed, 1);

        private bool Checked(int id) => SendMessageW(_controls[id], 0xF0, 0, 0) == 1;

        private string Text(int id)
        {
            var buffer = new char[GetWindowTextLengthW(_controls[id]) + 1];
            var len = GetWindowTextW(_controls[id], buffer, buffer.Length);
            return new string(buffer, 0, len);
        }
    }
}
