using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using PeerCast.Nova.Core.Import;
using PeerCast.Nova.Foundation.Logging;
using PeerCast.Nova.Foundation.Threading;

using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

/// <summary>
/// PeCaRecorder（<c>PeCaRecorder.ini</c> / <c>Filter.ini</c>）からの設定インポートウィザード／ダイアログ。
/// </summary>
internal static class PeCaRecorderImportDialog
{
    internal const string DialogTitle = "PeCaRecorder から設定をインポート";
    private const uint WmAppInspectCompleted = 0x8010;
    private const uint WmAppApplyCompleted = 0x8011;
    private const uint IniFileFilterFlags = 0x00001000 | 0x00000800 | 0x00000008; // OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR

    private static readonly ConcurrentDictionary<nint, State> States = new();
    private static readonly Win32WindowProcedure Procedure = WindowProc;

    public static bool ShowModal(
        nint owner,
        NovaBackupService backupService,
        out SettingsImportApplyResult? applyResult)
    {
        ArgumentNullException.ThrowIfNull(backupService);
        applyResult = null;
        if (!OperatingSystem.IsWindows() || owner == 0 || !IsWindow(owner))
        {
            return false;
        }

        var instance = GetModuleHandleW(null);
        var className = $"PeerCastNovaPeCaRecorderImport-{Guid.NewGuid():N}";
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
                DialogTitle,
                0x00C00000 | 0x00080000 | 0x02000000,
                unchecked((int)0x80000000),
                unchecked((int)0x80000000),
                GenesisMainWindowLayout.Scale(740, dpi),
                GenesisMainWindowLayout.Scale(620, dpi),
                owner,
                0,
                instance,
                0);
            if (window == 0)
            {
                return false;
            }

            var state = new State(window, instance, backupService, dpi);
            States[window] = state;
            if (!state.CreateControls())
            {
                return false;
            }

            _ = EnableWindow(owner, false);
            _ = ShowWindow(window, 1);
            _ = SetForegroundWindow(window);
            _ = SetFocus(state.InitialFocusControl);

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

            applyResult = state.Model.LastApplyResult;
            return applyResult is { Succeeded: true, AddedCount: > 0 };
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
                if (!state.Model.IsBusy)
                {
                    state.Close();
                }

                return 0;
            }
            else if (message == WmAppInspectCompleted)
            {
                state.CompletePendingInspect();
                return 0;
            }
            else if (message == WmAppApplyCompleted)
            {
                state.CompletePendingApply();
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
        NovaBackupService backupService,
        uint dpi)
    {
        private const int BrowseFolderId = 10;
        private const int BrowsePecaIniId = 11;
        private const int BrowseFilterIniId = 12;
        private const int DetectedLabelId = 13;
        private const int IncludeDisabledYpId = 14;
        private const int CategoryCheckBaseId = 20;
        private const int PreviewEditId = 30;
        private const int StatusLabelId = 40;
        private const int ExecuteButtonId = 1;
        private const int CloseButtonId = 2;

        private readonly Dictionary<int, nint> _controls = [];
        private readonly object _asyncGate = new();
        private (PeCaRecorderImportInput Input, ImportCandidateBundle Bundle, CurrentNovaSettingsSnapshot Snapshot)? _pendingInspect;
        private string? _pendingInspectError;
        private SettingsImportApplyResult? _pendingApplyResult;
        private int _closed;

        public PeCaRecorderImportDialogModel Model { get; } = new();
        public bool Open => Volatile.Read(ref _closed) == 0;
        public nint InitialFocusControl => _controls[BrowseFolderId];

        public bool CreateControls()
        {
            _ = Add(0, "STATIC", "1. PeCaRecorder フォルダ、または PeCaRecorder.ini / Filter.ini を選択してください（Visual.ini は対象外）", 16, 14, 692, 20);
            _ = Add(BrowseFolderId, "BUTTON", "フォルダを選択…", 16, 38, 156, 30);
            _ = Add(BrowsePecaIniId, "BUTTON", "PeCaRecorder.ini を選択…", 184, 38, 210, 30);
            _ = Add(BrowseFilterIniId, "BUTTON", "Filter.ini を選択…", 406, 38, 176, 30);
            _ = Add(DetectedLabelId, "STATIC", Model.DetectedFilesSummary, 16, 76, 692, 20);

            _ = Add(0, "STATIC", "2. インポート対象カテゴリ（チェックした項目のみ既存設定へ追加マージ）", 16, 102, 692, 20);
            AddCheck(IncludeDisabledYpId, "無効な YP (bCheck=0) も含める", Model.IncludeDisabledYellowPages, 16, 124, 300);

            for (var i = 0; i < PeCaRecorderImportDialogModel.OrderedCategories.Length; i++)
            {
                var category = PeCaRecorderImportDialogModel.OrderedCategories[i];
                var y = 150 + (i * 24);
                AddCheck(CategoryCheckBaseId + i, Model.FormatCategoryLabel(category), Model.IsCategorySelected(category), 24, y, 680);
            }

            _ = Add(0, "STATIC", "3. ドライラン結果・診断詳細", 16, 300, 692, 20);
            _ = Add(
                PreviewEditId,
                "EDIT",
                Model.BuildPreviewDetailsText(),
                16,
                322,
                692,
                192,
                0x0004 | 0x0040 | 0x0800 | 0x00200000); // ES_MULTILINE | ES_AUTOVSCROLL | ES_READONLY | WS_VSCROLL

            _ = Add(StatusLabelId, "STATIC", Model.StatusText, 16, 522, 692, 22);
            _ = Add(ExecuteButtonId, "BUTTON", "インポートを実行", 472, 548, 136, 30, 0x1);
            _ = Add(CloseButtonId, "BUTTON", "閉じる", 618, 548, 90, 30);

            if (!_controls.Values.All(static c => c != 0))
            {
                return false;
            }

            RefreshView();
            return true;
        }

        public void Command(int id)
        {
            if (id == CloseButtonId)
            {
                if (!Model.IsBusy)
                {
                    Close();
                }

                return;
            }

            if (Model.IsBusy)
            {
                return;
            }

            if (id == BrowseFolderId)
            {
                var folder = BrowseForFolder(window);
                if (folder is not null)
                {
                    StartInspect(PeCaRecorderImportInput.FromDirectory(folder));
                }

                return;
            }

            if (id == BrowsePecaIniId)
            {
                var file = BrowseForIniFile(window, "PeCaRecorder.ini を選択", "PeCaRecorder.ini (*.ini)\0*.ini\0すべてのファイル (*.*)\0*.*\0\0");
                if (file is not null)
                {
                    StartInspect(PeCaRecorderImportInput.FromFiles(peCaRecorderIniPath: file, filterIniPath: Model.Input?.FilterIniPath));
                }

                return;
            }

            if (id == BrowseFilterIniId)
            {
                var file = BrowseForIniFile(window, "Filter.ini を選択", "Filter.ini (*.ini)\0*.ini\0すべてのファイル (*.*)\0*.*\0\0");
                if (file is not null)
                {
                    StartInspect(PeCaRecorderImportInput.FromFiles(peCaRecorderIniPath: Model.Input?.PeCaRecorderIniPath, filterIniPath: file));
                }

                return;
            }

            if (id == IncludeDisabledYpId)
            {
                Model.SetIncludeDisabledYellowPages(Checked(IncludeDisabledYpId));
                RefreshView();
                return;
            }

            if (id >= CategoryCheckBaseId && id < CategoryCheckBaseId + PeCaRecorderImportDialogModel.OrderedCategories.Length)
            {
                var category = PeCaRecorderImportDialogModel.OrderedCategories[id - CategoryCheckBaseId];
                Model.SetCategorySelected(category, Checked(id));
                RefreshView();
                return;
            }

            if (id == ExecuteButtonId && Model.CanExecute)
            {
                StartApply();
            }
        }

        private void StartInspect(PeCaRecorderImportInput input)
        {
            Model.IsBusy = true;
            Model.StatusText = "設定ファイルを解析しています…";
            RefreshView();

            BackgroundTaskRunner.Run(async () =>
            {
                try
                {
                    var source = new PeCaRecorderImportSource();
                    var bundle = source.Load(input);
                    var target = backupService.CreatePeCaRecorderImportTarget();
                    var snapshot = await target.ReadCurrentAsync().ConfigureAwait(false);
                    lock (_asyncGate)
                    {
                        _pendingInspect = (input, bundle, snapshot);
                        _pendingInspectError = null;
                    }
                }
                catch (Exception exception)
                {
                    FileNovaLogger.Default.Log(LogLevel.Warning, "PeCaRecorder import inspect failed.", exception);
                    lock (_asyncGate)
                    {
                        _pendingInspect = null;
                        _pendingInspectError = $"解析中にエラーが発生しました: {exception.Message}";
                    }
                }

                if (Open && IsWindow(window))
                {
                    _ = PostMessageW(window, WmAppInspectCompleted, 0, 0);
                }
            }, "PeCaRecorderImport.Inspect");
        }

        public void CompletePendingInspect()
        {
            Model.IsBusy = false;
            (PeCaRecorderImportInput Input, ImportCandidateBundle Bundle, CurrentNovaSettingsSnapshot Snapshot)? completed;
            string? error;
            lock (_asyncGate)
            {
                completed = _pendingInspect;
                error = _pendingInspectError;
                _pendingInspect = null;
                _pendingInspectError = null;
            }

            if (error is not null)
            {
                Model.StatusText = error;
            }
            else if (completed is { } data)
            {
                Model.SetSource(data.Input, data.Bundle, data.Snapshot);
            }

            RefreshView();
        }

        private void StartApply()
        {
            if (Model.Plan is not { } plan)
            {
                return;
            }

            var selected = Model.GetSelectedCategorySet();
            Model.IsBusy = true;
            Model.StatusText = "バックアップを作成し、設定をインポートしています…";
            RefreshView();

            BackgroundTaskRunner.Run(async () =>
            {
                SettingsImportApplyResult result;
                try
                {
                    var target = backupService.CreatePeCaRecorderImportTarget();
                    result = await SettingsImportApplier.ApplyAsync(plan, selected, target).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    FileNovaLogger.Default.Log(LogLevel.Warning, "PeCaRecorder import apply failed.", exception);
                    result = new SettingsImportApplyResult(
                        Succeeded: false,
                        BackupPath: null,
                        AddedCount: 0,
                        SkippedCount: 0,
                        ConflictSkippedCount: 0,
                        UnsupportedCount: 0,
                        AppliedByCategory: new Dictionary<ImportCategory, int>(),
                        Diagnostics: plan.Diagnostics,
                        Message: $"インポート適用中にエラーが発生しました: {exception.Message}");
                }

                lock (_asyncGate)
                {
                    _pendingApplyResult = result;
                }

                if (Open && IsWindow(window))
                {
                    _ = PostMessageW(window, WmAppApplyCompleted, 0, 0);
                }
            }, "PeCaRecorderImport.Apply");
        }

        public void CompletePendingApply()
        {
            Model.IsBusy = false;
            SettingsImportApplyResult? result;
            lock (_asyncGate)
            {
                result = _pendingApplyResult;
                _pendingApplyResult = null;
            }

            if (result is not null)
            {
                Model.RecordApplyResult(result);
            }

            RefreshView();
        }

        private void RefreshView()
        {
            _ = SetWindowTextW(_controls[DetectedLabelId], Model.DetectedFilesSummary);
            _ = SendMessageW(_controls[IncludeDisabledYpId], 0xF1, Model.IncludeDisabledYellowPages ? 1u : 0u, 0);
            _ = EnableWindow(_controls[IncludeDisabledYpId], !Model.IsBusy && Model.Plan is not null);

            for (var i = 0; i < PeCaRecorderImportDialogModel.OrderedCategories.Length; i++)
            {
                var category = PeCaRecorderImportDialogModel.OrderedCategories[i];
                var ctrl = _controls[CategoryCheckBaseId + i];
                _ = SetWindowTextW(ctrl, Model.FormatCategoryLabel(category));
                _ = SendMessageW(ctrl, 0xF1, Model.IsCategorySelected(category) ? 1u : 0u, 0);
                _ = EnableWindow(ctrl, !Model.IsBusy && Model.Plan is not null);
            }

            _ = SetWindowTextW(_controls[PreviewEditId], Model.BuildPreviewDetailsText());
            _ = SetWindowTextW(_controls[StatusLabelId], Model.StatusText);
            _ = EnableWindow(_controls[BrowseFolderId], !Model.IsBusy);
            _ = EnableWindow(_controls[BrowsePecaIniId], !Model.IsBusy);
            _ = EnableWindow(_controls[BrowseFilterIniId], !Model.IsBusy);
            _ = EnableWindow(_controls[ExecuteButtonId], Model.CanExecute);
            _ = EnableWindow(_controls[CloseButtonId], !Model.IsBusy);
        }

        private nint Add(int id, string type, string text, int x, int y, int width, int height, uint extra = 0)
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

            if (control != 0)
            {
                _ = GenesisWindowUiFont.Apply(control);
            }

            return control;
        }

        private void AddCheck(int id, string label, bool isChecked, int x, int y, int width)
        {
            var button = Add(id, "BUTTON", label, x, y, width, 22, 0x3);
            _ = SendMessageW(button, 0xF1, isChecked ? 1u : 0u, 0);
        }

        private bool Checked(int id) => SendMessageW(_controls[id], 0xF0, 0, 0) == 1;

        public void Close() => Interlocked.Exchange(ref _closed, 1);

        private static string? BrowseForFolder(nint owner)
        {
            if (!OperatingSystem.IsWindows() || owner == 0)
            {
                return null;
            }

            nint displayName = 0;
            nint selected = 0;
            try
            {
                displayName = Marshal.AllocCoTaskMem(260 * sizeof(char));
                var info = new Win32BrowseInfo
                {
                    Owner = owner,
                    DisplayName = displayName,
                    Title = "PeCaRecorder フォルダを選択してください",
                    Flags = 0x0001, // BIF_RETURNONLYFSDIRS
                };
                selected = SHBrowseForFolderW(ref info);
                if (selected == 0)
                {
                    return null;
                }

                var path = new char[32768];
                if (!SHGetPathFromIDListEx(selected, path, (uint)path.Length, 0))
                {
                    return null;
                }

                var end = Array.IndexOf(path, '\0');
                return end > 0 ? new string(path, 0, end) : null;
            }
            catch (Exception exception) when (exception is ExternalException or ArgumentException or NotSupportedException)
            {
                return null;
            }
            finally
            {
                if (selected != 0) Marshal.FreeCoTaskMem(selected);
                if (displayName != 0) Marshal.FreeCoTaskMem(displayName);
            }
        }

        private static string? BrowseForIniFile(nint owner, string title, string filter)
        {
            nint fileBuffer = 0;
            try
            {
                var capacity = GenesisGuiNextPlaybackSettingsWindow.BrowseFileCapacity;
                var characters = new char[capacity];
                fileBuffer = Marshal.AllocHGlobal(checked(characters.Length * sizeof(char)));
                Marshal.Copy(characters, 0, fileBuffer, characters.Length);
                var dialog = new GenesisGuiNextPlaybackSettingsWindow.OpenFileName
                {
                    StructSize = (uint)Marshal.SizeOf<GenesisGuiNextPlaybackSettingsWindow.OpenFileName>(),
                    Owner = owner,
                    Filter = filter,
                    File = fileBuffer,
                    MaximumFile = (uint)capacity,
                    Title = title,
                    Flags = IniFileFilterFlags,
                    DefaultExtension = "ini",
                };
                if (!GetOpenFileNameW(ref dialog))
                {
                    return null;
                }

                Marshal.Copy(fileBuffer, characters, 0, characters.Length);
                var terminator = Array.IndexOf(characters, '\0');
                if (terminator <= 0)
                {
                    return null;
                }

                return GenesisGuiNextPlaybackSettingsWindow.TryResolveBrowsePath(
                    new string(characters, 0, terminator),
                    out var selectedPath)
                    ? selectedPath
                    : null;
            }
            catch (Exception exception) when (exception is ArgumentException or MarshalDirectiveException or TypeLoadException or NotSupportedException or InvalidOperationException or OutOfMemoryException)
            {
                return null;
            }
            finally
            {
                if (fileBuffer != 0)
                {
                    Marshal.FreeHGlobal(fileBuffer);
                }
            }
        }
    }
}
