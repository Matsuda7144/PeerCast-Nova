using static PeerCast.Nova.App.GenesisGuiNextAppShellBridge;
using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

/// <summary>
/// メインウィンドウ内の統合設定ページ（再生・録画・通知・通信・YP・バックアップ・更新）を管理するコントローラー。
/// </summary>
internal sealed partial class GenesisIntegratedSettingsController
{
    private readonly IGenesisGuiNextShellHost _host;
    private nint _settingsPane;
    private nint _settingsTitle;
    private nint _generalTitle;
    private nint _generalRuntime;
    private nint _generalConfigured;
    private nint _generalNotice;
    private nint _generalStatus;
    private nint _updateStatus;
    private nint _updateCategory;
    private nint _generalSave;
    private nint _generalCancel;
    private nint _generalBack;
    private nint _checkUpdates;
    private nint _installUpdate;
    private nint _openReleasePage;
    private bool _checkingUpdates;
    private bool _installingUpdate;
    private string? _updateInstallStatusText;
    private NovaUpdateCheckResult? _lastUpdateResult;

    internal GenesisIntegratedSettingsController(IGenesisGuiNextShellHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
    }

    internal bool IsOpen => _settingsCategory is not null;
    internal nint PaneWindow => _settingsPane;
    internal nint[] DarkScrollBarControls => _settingsPane == 0 ? [] : [_connectionBody, _ypList];

    private bool UpdateCategory => _settingsCategory == GenesisIntegratedSettingsCategory.Update;

    private nint[] SettingsButtons => _settingsPane == 0 ? [] :
    [
        _updateCategory,
        _checkUpdates,
        _installUpdate,
        _openReleasePage,
        _generalSave,
        _generalCancel,
        _generalBack,
        .. AdditionalSettingsButtons,
    ];

    private nint[] SettingsTexts => _settingsPane == 0 ? [] :
    [
        _settingsTitle,
        _generalTitle,
        _generalRuntime,
        _generalConfigured,
        _generalNotice,
        _generalStatus,
        _updateStatus,
        _externalPlayerArgsLabel,
        _timeshiftRetentionLabel,
        _timeshiftMaxGbLabel,
        _timeshiftSummaryLabel,
        _notifySoundLabel,
    ];

    internal nint[] VisualControls => _settingsPane == 0 ? [] :
    [
        .. SettingsButtons,
        .. SettingsTexts,
        .. BackupSettingsTexts,
        .. AppearanceTexts,
        _settingsPath,
        _externalPlayerArgs,
        _timeshiftRetentionInput,
        _timeshiftMaxGbInput,
        _notifySoundPath,
        .. SettingsChecks,
        .. NetworkSettingsInputs,
        .. NetworkSettingsTexts,
        _ypList,
    ];

    internal void Create(string className, nint instance)
    {
        ControllersByOwner[_host.Owner] = this;
        _settingsPane = CreateWindowExW(
            0x00010000,
            className,
            string.Empty,
            WindowStyleChild | 0x02000000,
            0,
            0,
            1,
            1,
            GetParent(_host.DetailsPane),
            0,
            instance,
            0); // WS_EX_CONTROLPARENT
        if (_settingsPane == 0)
        {
            _ = ControllersByOwner.TryRemove(_host.Owner, out _);
            return;
        }

        nint Text(string text) => CreateWindowExW(
            0,
            "STATIC",
            text,
            WindowStyleChild | WindowStyleVisible,
            0,
            0,
            1,
            1,
            _settingsPane,
            0,
            instance,
            0);

        nint Button(string text, int id) => _host.CreateOwnerDrawButton(text, _settingsPane, id, 0, instance);
        _settingsTitle = Text("設定");
        _generalTitle = Text(string.Empty);
        _generalRuntime = Text(string.Empty);
        _generalConfigured = Text(string.Empty);
        _generalNotice = Text(string.Empty);
        _generalStatus = Text(string.Empty);
        _updateStatus = Text("「更新を確認」を押すと GitHub Releases の最新バージョンを確認します。");
        _updateCategory = Button("更新", UpdateCategoryId);
        _checkUpdates = Button("更新を確認", CheckUpdatesId);
        _installUpdate = Button("ダウンロードして更新", InstallUpdateId);
        _openReleasePage = Button("配布ページを開く", OpenReleasePageId);
        _generalBack = Button("戻る", GeneralBackId);
        _generalCancel = Button("キャンセル", GeneralCancelId);
        _generalSave = Button("保存", GeneralSaveId);
        CreateSettingsCategories(instance);
        if (VisualControls.Any(control => control == 0) || !_host.RegisterContainerWindow(_settingsPane))
        {
            Destroy();
            return;
        }

        foreach (var control in VisualControls)
        {
            _host.ApplyDefaultFont(control);
        }
    }

    internal void Detach()
    {
        _ = ControllersByOwner.TryRemove(_host.Owner, out _);
        _pathSettings?.Release();
        CloseNatSettingsPage();
        CloseNetworkSettingsPages();
        _settingsCategory = null;
    }

    internal void Destroy()
    {
        _ = ControllersByOwner.TryRemove(_host.Owner, out _);
        CloseNatSettingsPage();
        CloseNetworkSettingsPages();
        _pathSettings?.Release();
        _pathSettings = null;
        _settingsCategory = null;
        _host.UnregisterContainerWindow(_settingsPane);
        _host.DestroyWindowIfPresent(_settingsPane);
        _settingsPane = 0;
    }

    internal bool Open()
    {
        if (_settingsPane == 0)
        {
            return false;
        }

        if (!IsOpen)
        {
            var initial = ResolveInitialCategory();
            if (!TryOpenCategory(initial))
            {
                return false;
            }
        }

        _ = ShowWindow(_settingsPane, ShowWindowShowNoActivate);
        _host.SynchronizeMainPaneVisibility();
        Refresh();
        _host.ResetFavoriteUpdates();
        _host.SynchronizeNativeSelection();
        _ = SetFocus(ResolveInitialFocus(_settingsCategory!.Value));
        return true;
    }

    internal void Close(bool synchronizeVisibility = true)
    {
        if (!IsOpen)
        {
            return;
        }

        CloseNetworkSettingsPages();
        _pathSettings!.Close();
        _settingsCategoryRevision++;
        _settingsCategory = null; // 画面を閉じると未保存下書きのみ破棄し、即時反映済みの通知設定は保持する。
        _ = ShowWindow(_settingsPane, ShowWindowHide);
        if (synchronizeVisibility)
        {
            _host.SynchronizeMainPaneVisibility();
            _host.ResetFavoriteUpdates();
            _host.SynchronizeNativeSelection();
        }
    }

    internal bool ProcessCommand(int id, nint control)
    {
        if (!IsOpen)
        {
            return false;
        }

        if (id == UpdateCategoryId && control == _updateCategory)
        {
            SelectSettingsCategory(GenesisIntegratedSettingsCategory.Update);
            return true;
        }

        if (ProcessSettingsCategoryCommand(id, control))
        {
            return true;
        }

        if (id == GeneralBackId && control == _generalBack)
        {
            Close();
            _host.RestoreViewFocusFromSettings();
            return true;
        }

        if (UpdateCategory)
        {
            if (id == CheckUpdatesId && control == _checkUpdates)
            {
                StartUpdateCheck();
                return true;
            }

            if (id == InstallUpdateId && control == _installUpdate)
            {
                StartUpdateInstall();
                return true;
            }

            if (id == OpenReleasePageId && control == _openReleasePage)
            {
                if (!NovaReleaseUpdateChecker.TryOpenApprovedReleaseUrl(_lastUpdateResult?.ReleasePageUrl))
                {
                    _ = SetWindowTextW(_updateStatus, "配布ページを開けませんでした。URL を確認してください。");
                }

                return true;
            }

            return false;
        }
        else if (PathCategory)
        {
            if (id == GeneralSaveId && control == _generalSave)
            {
                if (ReadSettingsPath(out var path))
                {
                    if (path != _pathSettings!.Draft)
                    {
                        _pathSettings.Edit(path);
                    }

                    if (PlaybackCategory && _pathSettings.CanEditExternalPlayerArguments && ReadExternalPlayerArguments(out var args))
                    {
                        _pathSettings.EditExternalPlayerArguments(args);
                    }

                    if (!PlaybackCategory)
                    {
                        if (ReadSettingsTextBox(_timeshiftRetentionInput, 16, out var hoursText) &&
                            hoursText != _pathSettings.TimeshiftRetentionHoursDraft)
                        {
                            _pathSettings.EditTimeshiftRetentionHours(hoursText);
                        }

                        if (ReadSettingsTextBox(_timeshiftMaxGbInput, 16, out var maxGbText) &&
                            maxGbText != _pathSettings.TimeshiftMaxGigabytesDraft)
                        {
                            _pathSettings.EditTimeshiftMaxGigabytes(maxGbText);
                        }
                    }

                    if (PlaybackCategory)
                    {
                        _ = _pathSettings.Save();
                    }
                    else if (_pathSettings.BeginRecordingSave() is { } save)
                    {
                        ObserveRecordingSave(save, focusBackOnSuccess: true);
                    }
                }
            }
            else if (id == GeneralCancelId && control == _generalCancel)
            {
                _pathSettings!.Cancel();
            }
            else
            {
                return false;
            }
        }
        else
        {
            return false;
        }

        Refresh();
        if ((control == _generalSave || control == _generalCancel) &&
            !(PathCategory && (_pathSettings!.IsDirty || _pathSettings.IsSaving)))
        {
            _ = SetFocus(_generalBack);
        }

        return true;
    }

    internal bool ProcessInput(int id, int code, nint control) =>
        ProcessSettingsPathInput(id, code, control) || ProcessNetworkSettingsInput(id, code, control);

    internal void RefreshOnActivation(nint window, uint message, nuint value)
    {
        if (IsOpen && window == _host.Owner && message == 0x0006 && (value & 0xffff) != 0)
        {
            Refresh();
        }
    }

    private void Refresh()
    {
        if (!IsOpen)
        {
            return;
        }

        if (UpdateCategory)
        {
            var currentVersion = NovaReleaseUpdateChecker.GetCurrentVersion().ToTagString();
            _ = SetWindowTextW(_generalTitle, $"アプリの更新（現在: {currentVersion}）");
            _ = SetWindowTextW(_generalNotice, "GitHub Releases の最新バージョンを確認し、SHA-256 検証付きで自動更新できます。");
            var updateStatusText = _installingUpdate
                ? _updateInstallStatusText ?? "更新パッケージをダウンロードしています…"
                : _checkingUpdates
                    ? "GitHub Releases で最新バージョンを確認しています…"
                    : _updateInstallStatusText ??
                      _lastUpdateResult?.Message ??
                      "「更新を確認」を押すと GitHub Releases の最新バージョンを確認します。";
            _ = SetWindowTextW(_updateStatus, updateStatusText);
            _ = SetWindowTextW(_checkUpdates, _checkingUpdates ? "確認中…" : "更新を確認");
            _ = EnableWindow(_checkUpdates, !_checkingUpdates && !_installingUpdate);
            _ = SetWindowTextW(_installUpdate, _installingUpdate ? "更新を準備中…" : "ダウンロードして更新");
            _ = EnableWindow(_installUpdate, !_checkingUpdates && !_installingUpdate && _lastUpdateResult is { CanSelfUpdate: true });
            var canOpenRelease = !_checkingUpdates &&
                !_installingUpdate &&
                _lastUpdateResult?.Status == NovaUpdateCheckStatus.UpdateAvailable &&
                NovaReleaseUpdateChecker.IsApprovedReleasePageUrl(_lastUpdateResult.ReleasePageUrl);
            _ = EnableWindow(_openReleasePage, canOpenRelease);
        }
        else
        {
            RefreshAdditionalSettings();
        }

        _ = RedrawWindow(_settingsPane, 0, 0, 0x0001 | 0x0004 | 0x0080);
    }

    internal void Place(int width, int height)
    {
        if (_settingsPane == 0)
        {
            return;
        }

        var layout = new GenesisGuiNextSettingsLayout(width, height);
        void MoveControl(nint control, GenesisGuiNextAppShellPlacement.WindowRectangle b) =>
            _ = MoveWindow(control, _host.Scale(b.Left), _host.Scale(b.Top), _host.Scale(b.Width), _host.Scale(b.Height), true);
        MoveControl(_settingsTitle, layout.Title);
        MoveControl(_generalTitle, layout.CardTitle);
        MoveControl(_updateCategory, GenesisGuiNextSettingsLayout.UpdateTab);
        if (UpdateCategory)
        {
            MoveControl(_generalNotice, layout.UpdateNotice);
        }

        MoveControl(_updateStatus, layout.UpdateStatus);
        MoveControl(_checkUpdates, GenesisGuiNextSettingsLayout.CheckUpdates);
        MoveControl(_installUpdate, GenesisGuiNextSettingsLayout.InstallUpdate);
        MoveControl(_openReleasePage, GenesisGuiNextSettingsLayout.OpenReleasePage);
        MoveControl(_generalSave, layout.Save);
        MoveControl(_generalCancel, layout.Cancel);
        MoveControl(_generalBack, layout.Back);
        PlaceSettingsCategory(layout);
    }

    internal bool PaintBackground(nint pane, nint dc)
    {
        if (pane != _settingsPane || !GetClientRect(pane, out var client))
        {
            return false;
        }

        _ = FillRect(dc, ref client, _host.MainBrush);
        var card = new GenesisGuiNextSettingsLayout(_host.LogicalWidth(client.Right), _host.LogicalWidth(client.Bottom)).Card;
        var box = new Win32Rect
        {
            Left = _host.Scale(card.Left),
            Top = _host.Scale(card.Top),
            Right = _host.Scale(card.Right),
            Bottom = _host.Scale(card.Bottom),
        };
        _ = FillRect(dc, ref box, _host.TopBrush);
        using var pen = new GenesisVisualPen(dc, _host.Scale(1), GenesisGuiNextDesign.Border);
        _ = GdiRectangle(dc, box.Left, box.Top, box.Right, box.Bottom);
        PaintNetworkSettingsFrames(dc);
        if (PathCategory)
        {
            var layout = new GenesisGuiNextSettingsLayout(_host.LogicalWidth(client.Right), _host.LogicalWidth(client.Bottom));
            var input = layout.PathInput(PlaybackCategory);
            using var focus = new GenesisVisualPen(dc, _host.Scale(1), GetFocus() == _settingsPath ? GenesisGuiNextDesign.Accent : GenesisGuiNextDesign.Border);
            _ = GdiRectangle(dc, _host.Scale(input.Left) - 1, _host.Scale(input.Top) - 1, _host.Scale(input.Right) + 1, _host.Scale(input.Bottom) + 1);
            if (PlaybackCategory && _pathSettings?.PlayerMode == GenesisPlaybackPlayerMode.External)
            {
                var argsInput = layout.ExternalPlayerArgsInput;
                using var argsFocus = new GenesisVisualPen(dc, _host.Scale(1), GetFocus() == _externalPlayerArgs ? GenesisGuiNextDesign.Accent : GenesisGuiNextDesign.Border);
                _ = GdiRectangle(dc, _host.Scale(argsInput.Left) - 1, _host.Scale(argsInput.Top) - 1, _host.Scale(argsInput.Right) + 1, _host.Scale(argsInput.Bottom) + 1);
            }
            else if (!PlaybackCategory)
            {
                var hoursBox = GenesisGuiNextSettingsLayout.TimeshiftRetentionInput;
                using var hoursFocus = new GenesisVisualPen(dc, _host.Scale(1), GetFocus() == _timeshiftRetentionInput ? GenesisGuiNextDesign.Accent : GenesisGuiNextDesign.Border);
                _ = GdiRectangle(dc, _host.Scale(hoursBox.Left) - 1, _host.Scale(hoursBox.Top) - 1, _host.Scale(hoursBox.Right) + 1, _host.Scale(hoursBox.Bottom) + 1);

                var gbBox = GenesisGuiNextSettingsLayout.TimeshiftMaxGbInput;
                using var gbFocus = new GenesisVisualPen(dc, _host.Scale(1), GetFocus() == _timeshiftMaxGbInput ? GenesisGuiNextDesign.Accent : GenesisGuiNextDesign.Border);
                _ = GdiRectangle(dc, _host.Scale(gbBox.Left) - 1, _host.Scale(gbBox.Top) - 1, _host.Scale(gbBox.Right) + 1, _host.Scale(gbBox.Bottom) + 1);
            }
        }
        else if (_settingsCategory == GenesisIntegratedSettingsCategory.Notifications)
        {
            var layout = new GenesisGuiNextSettingsLayout(_host.LogicalWidth(client.Right), _host.LogicalWidth(client.Bottom));
            var soundInput = layout.NotificationSoundPath;
            using var focus = new GenesisVisualPen(dc, _host.Scale(1), GetFocus() == _notifySoundPath ? GenesisGuiNextDesign.Accent : GenesisGuiNextDesign.Border);
            _ = GdiRectangle(dc, _host.Scale(soundInput.Left) - 1, _host.Scale(soundInput.Top) - 1, _host.Scale(soundInput.Right) + 1, _host.Scale(soundInput.Bottom) + 1);
        }

        return true;
    }

    internal bool IsDarkReadOnlyControl(nint control) =>
        control != 0 && control == _notifySoundPath;

    internal bool PaintText(nint control, uint message)
    {
        if (!(SettingsTexts.Contains(control) || NetworkSettingsTexts.Contains(control) || BackupSettingsTexts.Contains(control) || AppearanceTexts.Contains(control)))
        {
            return false;
        }

        if (message == 0x0014)
        {
            return true;
        }

        if (message != WindowMessagePaint)
        {
            return false;
        }

        var dc = BeginPaint(control, out var paint);
        try
        {
            if (dc == 0 || !GetClientRect(control, out var box))
            {
                return true;
            }

            _ = FillRect(dc, ref box, control == _settingsTitle ? _host.MainBrush : _host.TopBrush);
            var title = control == _settingsTitle || control == _generalTitle;
            var portCheckState = control == _connectionPortCheckStatus
                ? _host.ViewModel.NetworkSettingsAdapter?.ReadSnapshot().PortCheck?.State
                : null;
            var color = control == _connectionPortCheckStatus
                ? portCheckState switch
                {
                    NovaPortCheckState.Open => GenesisGuiNextDesign.Success,
                    NovaPortCheckState.Closed or NovaPortCheckState.Failed => GenesisGuiNextDesign.Recording,
                    NovaPortCheckState.Checking => GenesisGuiNextDesign.Warning,
                    _ => GenesisGuiNextDesign.SecondaryText,
                }
                : ((control == _generalStatus || control == _connectionStatus) && SettingsError ||
                    control == _natSettingsStatus && _natSettingsError ||
                    control == _appearanceStatus && _appearanceError ||
                    control == _updateStatus && !_checkingUpdates && _lastUpdateResult?.Status == NovaUpdateCheckStatus.Failed)
                    ? GenesisGuiNextDesign.Warning
                    : title ? GenesisGuiNextDesign.Text : GenesisGuiNextDesign.SecondaryText;
            _host.DrawCardLabel(
                dc,
                box,
                _host.ReadControlText(control),
                color,
                title ? _host.CardTitleFontHandle : _host.VisualFontHandle,
                control,
                control == _generalNotice || control == _generalStatus || control == _backupSummary || control == _updateStatus || control == _natSettingsStatus || control == _connectionPortCheckStatus || control == _appearanceStatus || ConnectionCategory && ConnectionBodyTexts.Contains(control)
                    ? 0x0010u | 0x8000
                    : DrawTextSingleLine | DrawTextVerticalCenter | 0x8000);
            return true;
        }
        finally
        {
            _ = EndPaint(control, ref paint);
        }
    }

    internal bool DrawButton(Win32DrawItem draw)
    {
        if (!IsOwnerDrawButton(draw.ControlType) || !SettingsButtons.Contains(draw.ControlWindow))
        {
            return false;
        }

        var selected = draw.ControlId == PlaybackCategoryId && _settingsCategory == GenesisIntegratedSettingsCategory.Playback ||
            draw.ControlId == RecordingCategoryId && _settingsCategory == GenesisIntegratedSettingsCategory.Recording ||
            draw.ControlId == ConnectionCategoryId && _settingsCategory == GenesisIntegratedSettingsCategory.Connection ||
            draw.ControlId == YellowPagesCategoryId && _settingsCategory == GenesisIntegratedSettingsCategory.YellowPages ||
            draw.ControlId == NotificationsCategoryId && _settingsCategory == GenesisIntegratedSettingsCategory.Notifications ||
            draw.ControlId == BackupCategoryId && _settingsCategory == GenesisIntegratedSettingsCategory.Backup ||
            draw.ControlId == UpdateCategoryId && _settingsCategory == GenesisIntegratedSettingsCategory.Update ||
            draw.ControlId == AppearanceCategoryId && _settingsCategory == GenesisIntegratedSettingsCategory.Appearance ||
            draw.ControlId == ThemeDarkChoiceId && AppearanceCategory && GenesisGuiNextDesign.CurrentMode == PeerCast.Nova.Foundation.Configuration.NovaThemeMode.Dark ||
            draw.ControlId == ThemeLightChoiceId && AppearanceCategory && GenesisGuiNextDesign.CurrentMode == PeerCast.Nova.Foundation.Configuration.NovaThemeMode.Light ||
            draw.ControlId == ThemeSystemChoiceId && AppearanceCategory && GenesisGuiNextDesign.CurrentMode == PeerCast.Nova.Foundation.Configuration.NovaThemeMode.System ||
            draw.ControlId == InternalPlayerChoiceId && PlaybackCategory && _pathSettings?.PlayerMode == GenesisPlaybackPlayerMode.Internal ||
            draw.ControlId == ExternalPlayerChoiceId && PlaybackCategory && _pathSettings?.PlayerMode == GenesisPlaybackPlayerMode.External;
        var disabled = (draw.ItemState & DrawItemDisabled) != 0;
        var hot = _host.HoverControl == draw.ControlWindow;
        var pressed = (draw.ItemState & 1) != 0;
        var focused = (draw.ItemState & DrawItemFocused) != 0;
        var colors = selected
            ? GenesisGuiNextDesign.RecordingButtonColors(true, disabled, hot, pressed, focused)
            : GenesisGuiNextDesign.TopButtonColors(draw.ControlId == GeneralSaveId || draw.ControlId == InstallUpdateId, disabled, hot, pressed, focused);
        _host.FillRectangle(draw.DeviceContext, draw.ItemRectangle, colors.Background);
        using var pen = new GenesisVisualPen(draw.DeviceContext, _host.Scale(1), colors.Border);
        var box = draw.ItemRectangle;
        _ = GdiRectangle(draw.DeviceContext, box.Left, box.Top, box.Right, box.Bottom);
        box.Left += _host.Scale(5);
        box.Right -= _host.Scale(5);
        _host.DrawCardLabel(
            draw.DeviceContext,
            box,
            _host.ReadControlText(draw.ControlWindow),
            colors.Text,
            _host.VisualFontHandle,
            draw.ControlWindow,
            DrawTextSingleLine | DrawTextVerticalCenter | 1 | 0x8000);
        if (focused)
        {
            box.Top += _host.Scale(3);
            box.Bottom -= _host.Scale(3);
            _ = DrawFocusRect(draw.DeviceContext, ref box);
        }

        return true;
    }
}
