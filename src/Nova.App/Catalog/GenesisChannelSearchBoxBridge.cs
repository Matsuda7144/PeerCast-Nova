using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;

using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

internal enum GenesisChannelSearchInputAction
{
    DeferWhileComposing,
    ScheduleDebounce,
    CommitImmediately,
}

internal sealed class GenesisChannelSearchInputGate
{
    internal const uint DebounceMilliseconds = 150;

    public bool IsComposing { get; private set; }

    public void OnCompositionStart() => IsComposing = true;

    public bool OnCompositionEnd()
    {
        IsComposing = false;
        return true;
    }

    public GenesisChannelSearchInputAction OnTextChanged(string text)
    {
        if (IsComposing)
        {
            return GenesisChannelSearchInputAction.DeferWhileComposing;
        }

        return string.IsNullOrEmpty(text)
            ? GenesisChannelSearchInputAction.CommitImmediately
            : GenesisChannelSearchInputAction.ScheduleDebounce;
    }

    public bool OnDebounceTimerElapsed() => !IsComposing;

    public bool OnEnterKey() => !IsComposing;
}

internal sealed class GenesisChannelSearchBoxBridge : IAsyncDisposable
{
    internal const int YellowPageFilterWidth = 176;
    internal const int YellowPageFilterGap = 8;
    internal const int MinimumSearchEditWidth = 120;
    private const uint WindowStyleChild = 0x40000000;
    private const uint WindowStyleVisible = 0x10000000;
    private const uint WindowStyleTabStop = 0x00010000;
    private const uint WindowStyleVerticalScroll = 0x00200000;
    private const uint EditStyleAutoHorizontalScroll = 0x0080;
    private const uint ComboBoxStyleDropDownList = 0x0003;
    private const uint EditMessageSetLimitText = 0x00C5;
    private const uint ComboBoxMessageAddString = 0x0143;
    private const uint ComboBoxMessageGetCurrentSelection = 0x0147;
    private const uint ComboBoxMessageResetContent = 0x014B;
    private const uint ComboBoxMessageSetCurrentSelection = 0x014E;
    private const int EditNotificationChange = 0x0300;
    private const int ComboBoxNotificationSelectionChanged = 1;
    private const int LabelWidth = 52;
    internal const int MinimumWidth = LabelWidth + MinimumSearchEditWidth + YellowPageFilterGap + YellowPageFilterWidth;
    private const int SearchCharacterLimit = 256;
    private const int YellowPageDropDownHeight = 240;
    private readonly nint _label;
    private readonly nint _edit;
    private readonly nint _yellowPageFilter;
    private readonly SearchState _state;
    internal bool IsYellowPageFilter(nint window) => window == _yellowPageFilter;
    internal nint LabelWindow => _label;
    internal nint EditWindow => _edit;
    internal nint FilterWindow => _yellowPageFilter;
    private int _disposed;

    private GenesisChannelSearchBoxBridge(
        nint label,
        nint edit,
        nint yellowPageFilter,
        SearchState state)
    {
        _label = label;
        _edit = edit;
        _yellowPageFilter = yellowPageFilter;
        _state = state;
    }

    public static GenesisChannelSearchBoxBridge? TryCreate(
        nint statusBar,
        int left,
        int width,
        int height,
        GenesisGuiNextTabsViewModel tabs)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        if (statusBar == 0 ||
            !TryResolveControlLayout(width, out var editWidth, out var yellowPageFilterLeft))
        {
            return null;
        }

        const int labelWidth = GenesisGuiNextTopBarLayout.SearchLabelWidth;
        var label = CreateWindowExW(
            0,
            "STATIC",
            "検索",
            WindowStyleChild | WindowStyleVisible,
            left,
            GenesisGuiNextTopBarLayout.ControlTop,
            labelWidth - 4,
            Math.Max(1, height - GenesisGuiNextTopBarLayout.ControlTop * 2),
            statusBar,
            0,
            0,
            0);
        var edit = CreateWindowExW(
            0,
            "EDIT",
            tabs.SearchText,
            WindowStyleChild |
                WindowStyleVisible |
                WindowStyleTabStop |
                EditStyleAutoHorizontalScroll,
            left + labelWidth,
            GenesisGuiNextTopBarLayout.ControlTop,
            editWidth,
            Math.Max(1, height - GenesisGuiNextTopBarLayout.ControlTop * 2),
            statusBar,
            0,
            0,
            0);
        var yellowPageFilter = CreateWindowExW(
            0,
            "COMBOBOX",
            string.Empty,
            WindowStyleChild |
                WindowStyleVisible |
                WindowStyleTabStop |
                WindowStyleVerticalScroll |
                ComboBoxStyleDropDownList | 0x0010u | 0x0200u, // CBS_OWNERDRAWFIXED | CBS_HASSTRINGS
            left + yellowPageFilterLeft,
            GenesisGuiNextTopBarLayout.ControlTop,
            GenesisGuiNextTopBarLayout.FilterWidth,
            YellowPageDropDownHeight,
            statusBar,
            0,
            0,
            0);
        if (label == 0 || edit == 0 || yellowPageFilter == 0)
        {
            DestroyWindowIfPresent(yellowPageFilter);
            DestroyWindowIfPresent(edit);
            DestroyWindowIfPresent(label);
            return null;
        }

        ApplyDefaultFont(label);
        ApplyDefaultFont(edit);
        ApplyDefaultFont(yellowPageFilter);
        _ = SetWindowTheme(edit, " ", " ");
        _ = SetWindowTheme(yellowPageFilter, " ", " ");
        GenesisWin32ScrollBarTheme.ApplyComboBoxDropDownScrollBarTheme(yellowPageFilter);
        _ = SendMessageW(edit, EditMessageSetLimitText, SearchCharacterLimit, 0);
        var state = new SearchState(statusBar, edit, yellowPageFilter, tabs);
        state.Attach();
        state.SynchronizeYellowPageFilter();
        _ = PeerCast.Nova.Windows.Win32AccessibilityAnnotation.SetNameAndDescription(
            edit,
            "チャンネル検索",
            help: "キーワードや -除外ワード でチャンネルを絞り込みます");
        _ = PeerCast.Nova.Windows.Win32AccessibilityAnnotation.SetNameAndDescription(
            yellowPageFilter,
            "Yellow Page 絞り込み",
            help: "表示する Yellow Page を選択します");
        return new(label, edit, yellowPageFilter, state);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _state.Detach();
            _ = PeerCast.Nova.Windows.Win32AccessibilityAnnotation.Clear(_yellowPageFilter);
            _ = PeerCast.Nova.Windows.Win32AccessibilityAnnotation.Clear(_edit);
            DestroyWindowIfPresent(_yellowPageFilter);
            DestroyWindowIfPresent(_edit);
            DestroyWindowIfPresent(_label);
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    internal void ProcessCommand(nuint wParam, nint lParam) =>
        _state.ProcessCommand(wParam, lParam);

    internal void SynchronizeYellowPageFilter() =>
        _state.SynchronizeYellowPageFilter();

    internal void UpdateItemHeight(uint dpi)
    {
        _ = SendMessageW(_yellowPageFilter, 0x0153, nuint.MaxValue,
            GenesisMainWindowLayout.Scale(GenesisGuiNextTopBarLayout.Height - 6, dpi)); // selection field
        _ = SendMessageW(_yellowPageFilter, 0x0153, 0, GenesisMainWindowLayout.Scale(26, dpi));
        var margin = GenesisMainWindowLayout.Scale(8, dpi);
        _ = SendMessageW(_edit, 0x00D3, 3, margin | (margin << 16)); // EM_SETMARGINS; keep native EDIT/IME.
    }

    internal void ApplyLayout(int left, int width, uint dpi)
    {
        if (!TryResolveControlLayout(width, out var editWidth, out var filterLeft)) return;
        int S(int value) => GenesisMainWindowLayout.Scale(value, dpi);
        const int labelWidth = GenesisGuiNextTopBarLayout.SearchLabelWidth;
        const int controlTop = GenesisGuiNextTopBarLayout.ControlTop;
        _ = MoveWindow(_label, S(left), S(controlTop), S(labelWidth - 4), S(GenesisGuiNextTopBarLayout.Height), true);
        _ = MoveWindow(_edit, S(left + labelWidth), S(controlTop), S(editWidth), S(GenesisGuiNextTopBarLayout.Height), true);
        _ = MoveWindow(_yellowPageFilter, S(left + filterLeft), S(controlTop), S(GenesisGuiNextTopBarLayout.FilterWidth), S(YellowPageDropDownHeight), true);
    }

    public bool Focus()
    {
        if (Volatile.Read(ref _disposed) != 0 ||
            _edit == 0 ||
            !IsWindow(_edit))
        {
            return false;
        }

        _ = SetFocus(_edit);
        return GetFocus() == _edit;
    }

    internal static bool TryResolveControlLayout(
        int totalWidth,
        out int editWidth,
        out int yellowPageFilterLeft) =>
        GenesisGuiNextTopBarLayout.TryResolveSearch(totalWidth, out editWidth, out yellowPageFilterLeft);

    internal static int ResolveYellowPageSelectionIndex(
        IReadOnlyList<GenesisGuiNextYellowPageFilterOption> options,
        string? selectedYellowPageId)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(selectedYellowPageId))
        {
            return 0;
        }

        for (var index = 0; index < options.Count; index++)
        {
            if (string.Equals(
                options[index].Id,
                selectedYellowPageId,
                StringComparison.Ordinal))
            {
                return index + 1;
            }
        }

        return 0;
    }

    internal static bool TryResolveYellowPageId(
        IReadOnlyList<GenesisGuiNextYellowPageFilterOption> options,
        int nativeIndex,
        out string? yellowPageId)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (nativeIndex == 0)
        {
            yellowPageId = null;
            return true;
        }

        var optionIndex = nativeIndex - 1;
        if (optionIndex >= 0 && optionIndex < options.Count)
        {
            yellowPageId = options[optionIndex].Id;
            return true;
        }

        yellowPageId = null;
        return false;
    }

    internal readonly record struct SearchEditFrameInsets(int Left, int Top, int Right, int Bottom);

    internal readonly record struct SearchEditCaretGeometry(int BitmapHeight, int VisibleTop, int VisibleBottom);

    internal static SearchEditCaretGeometry ResolveEditCaretGeometry(
        int clientHeight,
        int tmHeight,
        int tmAscent,
        int tmDescent,
        int tmInternalLeading)
    {
        var bitmapHeight = Math.Max(
            1,
            tmHeight > 0 && clientHeight > 0
                ? Math.Min(tmHeight, clientHeight)
                : Math.Max(1, clientHeight > 0 ? clientHeight : tmHeight));
        var visibleTop = Math.Clamp(Math.Max(0, tmInternalLeading / 2), 0, Math.Max(0, bitmapHeight - 1));
        var visualBottom = tmAscent > 0
            ? Math.Min(tmHeight > 0 ? tmHeight : bitmapHeight, tmAscent + Math.Max(2, (Math.Max(0, tmDescent) + 1) / 2))
            : bitmapHeight;
        var visibleBottom = visualBottom <= visibleTop
            ? bitmapHeight
            : Math.Clamp(visualBottom, visibleTop + 1, bitmapHeight);
        return new(bitmapHeight, visibleTop, visibleBottom);
    }

    internal static SearchEditFrameInsets ResolveEditFrameInsets(
        int windowWidth,
        int windowHeight,
        int borderWidth,
        int tmHeight,
        int tmAscent,
        int tmDescent,
        int tmInternalLeading)
    {
        var border = Math.Max(1, borderWidth);
        var maxHorizontal = Math.Max(0, (windowWidth - 1) / 2);
        var left = Math.Min(border, maxHorizontal);
        var right = left;
        var maxVerticalBorder = Math.Max(0, (windowHeight - 1) / 2);
        var verticalBorder = Math.Min(border, maxVerticalBorder);
        var innerHeight = Math.Max(1, windowHeight - verticalBorder * 2);
        if (tmHeight <= 0)
        {
            return new(left, verticalBorder, right, verticalBorder);
        }

        var caret = ResolveEditCaretGeometry(tmHeight, tmHeight, tmAscent, tmDescent, tmInternalLeading);
        var idealTop = verticalBorder + (innerHeight - (caret.VisibleBottom - caret.VisibleTop)) / 2 - caret.VisibleTop;
        var maxTop = Math.Max(verticalBorder, windowHeight - verticalBorder - tmHeight);
        var top = Math.Clamp(idealTop, verticalBorder, maxTop);
        var bottom = Math.Min(verticalBorder, Math.Max(0, windowHeight - top - 1));
        return new(left, top, right, bottom);
    }

    internal static byte[] BuildMonochromeCaretBitmapBits(
        int caretWidth,
        SearchEditCaretGeometry geometry)
    {
        var width = Math.Clamp(caretWidth, 1, 16);
        var height = Math.Max(1, geometry.BitmapHeight);
        var stride = ((width + 15) / 16) * 2; // 16-bit WORD alignment
        var bits = new byte[stride * height];
        var startY = Math.Clamp(geometry.VisibleTop, 0, height);
        var endY = Math.Clamp(geometry.VisibleBottom, startY, height);
        for (var y = startY; y < endY; y++)
        {
            var rowOffset = y * stride;
            for (var x = 0; x < width; x++)
            {
                bits[rowOffset + (x >> 3)] |= (byte)(0x80 >> (x & 7));
            }
        }

        return bits;
    }

    private static void ApplyDefaultFont(nint control) => _ = GenesisWindowUiFont.Apply(control);

    private static string ReadWindowText(nint window)
    {
        var length = GetWindowTextLengthW(window);
        if (length <= 0)
        {
            return string.Empty;
        }

        var characterCapacity = checked(length + 1);
        var buffer = Marshal.AllocHGlobal(checked(characterCapacity * sizeof(char)));
        try
        {
            var copied = GetWindowTextW(window, buffer, characterCapacity);
            return copied <= 0
                ? string.Empty
                : Marshal.PtrToStringUni(buffer, copied);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static bool AddComboBoxItem(nint comboBox, string text)
    {
        var nativeText = Marshal.StringToHGlobalUni(text);
        try
        {
            return SendMessageW(
                comboBox,
                ComboBoxMessageAddString,
                0,
                nativeText).ToInt32() >= 0;
        }
        finally
        {
            Marshal.FreeHGlobal(nativeText);
        }
    }

    private static void DestroyWindowIfPresent(nint window)
    {
        if (window != 0 && IsWindow(window))
        {
            _ = DestroyWindow(window);
        }
    }

    private sealed class SearchState
    {
        private const uint WindowMessageSize = 0x0005;
        private const uint WindowMessageSetFocus = 0x0007;
        private const uint WindowMessageKillFocus = 0x0008;
        private const uint WindowMessageSetFont = 0x0030;
        private const uint WindowMessageGetFont = 0x0031;
        private const uint WindowMessageNcDestroy = 0x0082;
        private const uint WindowMessageNcCalcSize = 0x0083;
        private const uint WindowMessageNcHitTest = 0x0084;
        private const uint WindowMessageKeyDown = 0x0100;
        private const uint WindowMessageImeStartComposition = 0x010D;
        private const uint WindowMessageImeEndComposition = 0x010E;
        private const uint WindowMessageTimer = 0x0113;
        private const nint HitTestClient = 1;
        private const uint SwpFrameChangedFlags = 0x0037;
        private const uint SpiGetCaretWidth = 0x2006;
        private const nuint VirtualKeyReturn = 0x0D;
        private const nuint SearchDebounceTimerId = 0x50435342;
        private const nuint EditSubclassId = 0x50435343;
        private static readonly ConcurrentDictionary<nint, SearchState> StatesByEdit = new();
        private static readonly Win32SubclassProcedure EditSubclassProcedureDelegate = ProcessEditMessage;

        private readonly nint _statusBar;
        private readonly nint _edit;
        private readonly nint _yellowPageFilter;
        private readonly GenesisGuiNextTabsViewModel _tabs;
        private readonly GenesisChannelSearchInputGate _inputGate = new();
        private nint _caretBitmap;
        private bool _updatingFrame;
        private int _detached;
        private bool _editSubclassed;

        public SearchState(
            nint statusBar,
            nint edit,
            nint yellowPageFilter,
            GenesisGuiNextTabsViewModel tabs)
        {
            _statusBar = statusBar;
            _edit = edit;
            _yellowPageFilter = yellowPageFilter;
            _tabs = tabs;
        }

        public void Attach()
        {
            _tabs.PropertyChanged += OnTabsPropertyChanged;
            if (_edit != 0 &&
                IsWindow(_edit) &&
                StatesByEdit.TryAdd(_edit, this))
            {
                if (SetWindowSubclass(_edit, EditSubclassProcedureDelegate, EditSubclassId, 0))
                {
                    _editSubclassed = true;
                    RefreshFrame(_edit);
                }
                else
                {
                    _ = StatesByEdit.TryRemove(_edit, out _);
                }
            }
        }

        public void Detach()
        {
            if (Interlocked.Exchange(ref _detached, 1) == 0)
            {
                _tabs.PropertyChanged -= OnTabsPropertyChanged;
                _ = StatesByEdit.TryRemove(_edit, out _);
                if (_edit != 0 && IsWindow(_edit))
                {
                    _ = KillTimer(_edit, SearchDebounceTimerId);
                    if (_editSubclassed)
                    {
                        _ = RemoveWindowSubclass(_edit, EditSubclassProcedureDelegate, EditSubclassId);
                    }
                }

                ReleaseCaretBitmap();
            }
        }

        public void ProcessCommand(nuint wParam, nint lParam)
        {
            if (Volatile.Read(ref _detached) != 0)
            {
                return;
            }

            var notificationCode = (int)((wParam >> 16) & 0xffff);
            if (notificationCode == EditNotificationChange && lParam == _edit)
            {
                var currentText = ReadWindowText(_edit);
                if (!_editSubclassed)
                {
                    _tabs.SearchText = currentText;
                    return;
                }

                switch (_inputGate.OnTextChanged(currentText))
                {
                    case GenesisChannelSearchInputAction.DeferWhileComposing:
                        break;
                    case GenesisChannelSearchInputAction.CommitImmediately:
                        _ = KillTimer(_edit, SearchDebounceTimerId);
                        _tabs.SearchText = currentText;
                        break;
                    case GenesisChannelSearchInputAction.ScheduleDebounce:
                        _ = SetTimer(_edit, SearchDebounceTimerId, GenesisChannelSearchInputGate.DebounceMilliseconds, 0);
                        break;
                }

                return;
            }

            if (notificationCode != ComboBoxNotificationSelectionChanged ||
                lParam != _yellowPageFilter)
            {
                return;
            }

            var nativeIndex = SendMessageW(
                _yellowPageFilter,
                ComboBoxMessageGetCurrentSelection,
                0,
                0).ToInt32();
            if (TryResolveYellowPageId(
                    _tabs.YellowPageFilters,
                    nativeIndex,
                    out var yellowPageId))
            {
                _tabs.SelectedYellowPageId = yellowPageId;
            }
        }

        public void SynchronizeYellowPageFilter()
        {
            if (Volatile.Read(ref _detached) != 0)
            {
                return;
            }

            _ = SendMessageW(
                _yellowPageFilter,
                ComboBoxMessageResetContent,
                0,
                0);
            if (!AddComboBoxItem(_yellowPageFilter, "YP: All"))
            {
                return;
            }

            foreach (var option in _tabs.YellowPageFilters)
            {
                if (!AddComboBoxItem(
                        _yellowPageFilter,
                        $"YP: {option.DisplayName}"))
                {
                    return;
                }
            }

            var selectedIndex = ResolveYellowPageSelectionIndex(
                _tabs.YellowPageFilters,
                _tabs.SelectedYellowPageId);
            _ = SendMessageW(
                _yellowPageFilter,
                ComboBoxMessageSetCurrentSelection,
                (nuint)selectedIndex,
                0);
            _ = EnableWindow(
                _yellowPageFilter,
                _tabs.YellowPageFilters.Count > 0);
        }

        private void OnTabsPropertyChanged(
            object? sender,
            PropertyChangedEventArgs eventArgs)
        {
            _ = sender;
            if (Volatile.Read(ref _detached) != 0 ||
                (eventArgs.PropertyName != nameof(GenesisGuiNextTabsViewModel.YellowPageFilters) &&
                    eventArgs.PropertyName != nameof(GenesisGuiNextTabsViewModel.SelectedYellowPageId)))
            {
                return;
            }

            _ = PostMessageW(
                _statusBar,
                GenesisGuiNextAppShellBridge.WindowMessageSynchronizeYellowPageFilter,
                0,
                0);
        }

        private void CommitSearchText()
        {
            if (Volatile.Read(ref _detached) == 0 && _edit != 0 && IsWindow(_edit))
            {
                _tabs.SearchText = ReadWindowText(_edit);
            }
        }

        private void RefreshFrame(nint window)
        {
            if (_updatingFrame || window == 0 || !IsWindow(window))
            {
                return;
            }

            _updatingFrame = true;
            try
            {
                _ = SetWindowPos(window, 0, 0, 0, 0, 0, SwpFrameChangedFlags);
            }
            finally
            {
                _updatingFrame = false;
            }
        }

        private void ApplyCustomCaret(nint window)
        {
            if (window == 0 ||
                !IsWindow(window) ||
                !GetClientRect(window, out var client) ||
                client.Bottom <= 0 ||
                !TryReadFontMetrics(window, out var tm))
            {
                return;
            }

            var geometry = ResolveEditCaretGeometry(client.Bottom, tm.Height, tm.Ascent, tm.Descent, tm.InternalLeading);
            var caretWidth = SystemParametersInfoW(SpiGetCaretWidth, 0, out var width, 0)
                ? Math.Clamp((int)width, 1, 8)
                : 1;
            var bits = BuildMonochromeCaretBitmapBits(caretWidth, geometry);
            var newBitmap = CreateBitmap(caretWidth, geometry.BitmapHeight, 1, 1, bits);
            if (newBitmap == 0)
            {
                return;
            }

            var hasPos = GetCaretPos(out var caretPos);
            if (!CreateCaret(window, newBitmap, 0, 0))
            {
                _ = DeleteObject(newBitmap);
                return;
            }

            var previous = Interlocked.Exchange(ref _caretBitmap, newBitmap);
            if (previous != 0)
            {
                _ = DeleteObject(previous);
            }

            if (hasPos)
            {
                _ = SetCaretPos(caretPos.X, caretPos.Y);
            }

            _ = ShowCaret(window);
        }

        private void ReleaseCaretBitmap()
        {
            var previous = Interlocked.Exchange(ref _caretBitmap, 0);
            if (previous != 0)
            {
                _ = DeleteObject(previous);
            }
        }

        private static bool TryReadFontMetrics(nint window, out Win32TextMetric metrics)
        {
            metrics = default;
            var dc = GetDC(window);
            if (dc == 0)
            {
                return false;
            }

            try
            {
                var font = SendMessageW(window, WindowMessageGetFont, 0, 0);
                var previous = font != 0 ? SelectObject(dc, font) : 0;
                try
                {
                    return GetTextMetricsW(dc, out metrics);
                }
                finally
                {
                    if (previous != 0 && previous != -1)
                    {
                        _ = SelectObject(dc, previous);
                    }
                }
            }
            finally
            {
                _ = ReleaseDC(window, dc);
            }
        }

        private static nint ProcessEditMessage(
            nint window,
            uint message,
            nuint wParam,
            nint lParam,
            nuint subclassId,
            nuint referenceData)
        {
            _ = referenceData;
            if (message == WindowMessageNcDestroy)
            {
                if (StatesByEdit.TryRemove(window, out var destroyedState))
                {
                    destroyedState.ReleaseCaretBitmap();
                }

                _ = KillTimer(window, SearchDebounceTimerId);
                _ = RemoveWindowSubclass(window, EditSubclassProcedureDelegate, subclassId);
                return DefSubclassProc(window, message, wParam, lParam);
            }

            if (!StatesByEdit.TryGetValue(window, out var state) ||
                Volatile.Read(ref state._detached) != 0)
            {
                return DefSubclassProc(window, message, wParam, lParam);
            }

            switch (message)
            {
                case WindowMessageNcCalcSize when lParam != 0:
                    {
                        var rect = Marshal.PtrToStructure<Win32Rect>(lParam);
                        var windowWidth = rect.Right - rect.Left;
                        var windowHeight = rect.Bottom - rect.Top;
                        if (windowWidth > 0 && windowHeight > 0)
                        {
                            var dpi = GenesisMainWindowResizeGuard.GetDpi(window);
                            var border = GenesisMainWindowLayout.Scale(1, dpi);
                            var hasMetrics = TryReadFontMetrics(window, out var tm);
                            var insets = hasMetrics
                                ? ResolveEditFrameInsets(
                                    windowWidth,
                                    windowHeight,
                                    border,
                                    tm.Height,
                                    tm.Ascent,
                                    tm.Descent,
                                    tm.InternalLeading)
                                : ResolveEditFrameInsets(windowWidth, windowHeight, border, 0, 0, 0, 0);
                            rect.Left += insets.Left;
                            rect.Top += insets.Top;
                            rect.Right -= insets.Right;
                            rect.Bottom -= insets.Bottom;
                            Marshal.StructureToPtr(rect, lParam, false);
                        }

                        return 0;
                    }

                case WindowMessageNcHitTest:
                    {
                        var hit = DefSubclassProc(window, message, wParam, lParam);
                        if (hit != HitTestClient && GetWindowRect(window, out var windowRect))
                        {
                            var x = (short)((long)lParam & 0xffff);
                            var y = (short)(((long)lParam >> 16) & 0xffff);
                            if (x >= windowRect.Left &&
                                x < windowRect.Right &&
                                y >= windowRect.Top &&
                                y < windowRect.Bottom)
                            {
                                return HitTestClient;
                            }
                        }

                        return hit;
                    }

                case WindowMessageSetFont:
                    {
                        var result = DefSubclassProc(window, message, wParam, lParam);
                        state.RefreshFrame(window);
                        if (GetFocus() == window)
                        {
                            state.ApplyCustomCaret(window);
                        }

                        return result;
                    }

                case WindowMessageSetFocus:
                    {
                        var result = DefSubclassProc(window, message, wParam, lParam);
                        state.ApplyCustomCaret(window);
                        return result;
                    }

                case WindowMessageKillFocus:
                    {
                        var result = DefSubclassProc(window, message, wParam, lParam);
                        state.ReleaseCaretBitmap();
                        return result;
                    }

                case WindowMessageSize:
                    {
                        var result = DefSubclassProc(window, message, wParam, lParam);
                        if (GetFocus() == window)
                        {
                            state.ApplyCustomCaret(window);
                        }

                        return result;
                    }

                case WindowMessageImeStartComposition:
                    _ = KillTimer(window, SearchDebounceTimerId);
                    state._inputGate.OnCompositionStart();
                    return DefSubclassProc(window, message, wParam, lParam);

                case WindowMessageImeEndComposition:
                    {
                        var result = DefSubclassProc(window, message, wParam, lParam);
                        if (state._inputGate.OnCompositionEnd())
                        {
                            _ = KillTimer(window, SearchDebounceTimerId);
                            state.CommitSearchText();
                        }

                        if (GetFocus() == window)
                        {
                            state.ApplyCustomCaret(window);
                        }

                        return result;
                    }

                case WindowMessageTimer when wParam == SearchDebounceTimerId:
                    _ = KillTimer(window, SearchDebounceTimerId);
                    if (state._inputGate.OnDebounceTimerElapsed())
                    {
                        state.CommitSearchText();
                    }

                    return 0;

                case WindowMessageKeyDown when wParam == VirtualKeyReturn:
                    if (state._inputGate.OnEnterKey())
                    {
                        _ = KillTimer(window, SearchDebounceTimerId);
                        state.CommitSearchText();
                    }

                    return DefSubclassProc(window, message, wParam, lParam);

                default:
                    return DefSubclassProc(window, message, wParam, lParam);
            }
        }
    }
}
