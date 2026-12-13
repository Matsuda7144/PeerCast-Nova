using PeerCast.Nova.Foundation.Logging;
using PeerCast.Nova.Foundation.Threading;
using PeerCast.Nova.Windows;

using static PeerCast.Nova.App.GenesisGuiNextAppShellBridge;
using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

internal sealed partial class GenesisIntegratedSettingsController
{
    private GenesisIntegratedSettingsCategory? _settingsCategory;
    private long _settingsCategoryRevision;
    private GenesisPathSettingsPage? _pathSettings;
    private nint _playbackCategory;
    private nint _recordingCategory;
    private nint _notificationsCategory;
    private nint _settingsPath;
    private nint _settingsBrowse;
    private nint _settingsReset;
    private nint _internalPlayerChoice;
    private nint _externalPlayerChoice;
    private nint _lowLatencyPlayback;
    private nint _setupLibMpv;
    private nint _externalPlayerArgsLabel;
    private nint _externalPlayerArgs;
    private nint _timeshiftRetentionLabel;
    private nint _timeshiftRetentionInput;
    private nint _timeshiftMaxGbLabel;
    private nint _timeshiftMaxGbInput;
    private nint _timeshiftSummaryLabel;
    private nint _autoRemuxToMp4;
    private nint _deleteFlvAfterAutoRemux;
    private nint _notifyNew;
    private nint _notifyFavorite;
    private nint _notifySound;
    private nint _notifySoundLabel;
    private nint _notifySoundPath;
    private nint _notifySoundBrowse;
    private nint _notifySoundReset;
    private nint _testSound;
    private bool _updatingSettingsPath;
    private bool _notificationError;
    private bool _settingUpLibMpv;
    private string _notificationMessage = string.Empty;

    private nint[] AdditionalSettingsButtons =>
    [
        _playbackCategory,
        _recordingCategory,
        _notificationsCategory,
        _internalPlayerChoice,
        _externalPlayerChoice,
        _settingsBrowse,
        _settingsReset,
        _setupLibMpv,
        _notifySoundBrowse,
        _notifySoundReset,
        _testSound,
        .. BackupSettingsButtons,
        .. NetworkSettingsButtons,
        .. AppearanceButtons,
    ];

    private nint[] SettingsChecks =>
    [
        _notifyNew,
        _notifyFavorite,
        _notifySound,
        _connectionIpv6,
        _connectionWan,
        _connectionAutoMapping,
        _ypEnabled,
        _lowLatencyPlayback,
        _autoRemuxToMp4,
        _deleteFlvAfterAutoRemux,
    ];

    private bool PlaybackCategory => _settingsCategory == GenesisIntegratedSettingsCategory.Playback;
    private bool PathCategory => PlaybackCategory || _settingsCategory == GenesisIntegratedSettingsCategory.Recording;

    private bool SettingsError => PathCategory
        ? _pathSettings?.IsError == true
        : NetworkCategory
            ? NetworkSettingsError
            : BackupCategory ? _backupError : UpdateCategory ? false : AppearanceCategory ? _appearanceError : _notificationError;

    private void CreateSettingsCategories(nint instance)
    {
        nint Button(string text, int id) => _host.CreateOwnerDrawButton(text, _settingsPane, id, 0, instance);
        nint Check(string text, int id)
        {
            var control = CreateWindowExW(
                0,
                "BUTTON",
                text,
                WindowStyleChild | WindowStyleVisible | WindowStyleTabStop | 3,
                0,
                0,
                1,
                1,
                _settingsPane,
                (nint)id,
                instance,
                0); // BS_AUTOCHECKBOX: キーボード操作およびアクセシビリティ対応
            _ = SetWindowTheme(control, " ", " ");
            return control;
        }

        _playbackCategory = Button("再生", PlaybackCategoryId);
        _recordingCategory = Button("録画・保存先", RecordingCategoryId);
        _notificationsCategory = Button("通知", NotificationsCategoryId);
        _internalPlayerChoice = Button(GenesisPathSettingsPage.PlayerLabel(GenesisPlaybackPlayerMode.Internal), InternalPlayerChoiceId);
        _externalPlayerChoice = Button(GenesisPathSettingsPage.PlayerLabel(GenesisPlaybackPlayerMode.External), ExternalPlayerChoiceId);
        _settingsPath = CreateWindowExW(
            0,
            "EDIT",
            string.Empty,
            WindowStyleChild | WindowStyleVisible | WindowStyleTabStop | 0x0080,
            0,
            0,
            1,
            1,
            _settingsPane,
            (nint)SettingsPathId,
            instance,
            0);
        _ = SendMessageW(_settingsPath, 0x00C5, GenesisWin32FileDialog.BrowseFileCapacity - 1, 0); // EM_SETLIMITTEXT
        _settingsBrowse = Button("参照…", SettingsBrowseId);
        _lowLatencyPlayback = Check("低遅延再生", LowLatencyPlaybackId);
        _externalPlayerArgsLabel = CreateWindowExW(0, "STATIC", "起動引数", WindowStyleChild | WindowStyleVisible, 0, 0, 1, 1, _settingsPane, 0, instance, 0);
        _externalPlayerArgs = CreateWindowExW(
            0,
            "EDIT",
            string.Empty,
            WindowStyleChild | WindowStyleVisible | WindowStyleTabStop | 0x0080,
            0,
            0,
            1,
            1,
            _settingsPane,
            (nint)ExternalPlayerArgsId,
            instance,
            0);
        _ = Win32AccessibilityAnnotation.SetName(_externalPlayerArgs, "外部プレイヤー起動引数");
        _ = Win32AccessibilityAnnotation.SetName(_settingsPath, "プレイヤーまたは libmpv のパス");
        _ = SendMessageW(_externalPlayerArgs, 0x00C5, 1024, 0); // EM_SETLIMITTEXT
        _ = SendMessageTextW(_externalPlayerArgs, 0x1501, 1, "{url} {title} {contact}（空欄で既定）");
        _settingsReset = Button("未設定に戻す", SettingsResetId);
        _setupLibMpv = Button("公式 libmpv を自動導入", SetupLibMpvId);
        _timeshiftRetentionLabel = CreateWindowExW(0, "STATIC", "タイムシフト保持(時間)", WindowStyleChild | WindowStyleVisible, 0, 0, 1, 1, _settingsPane, 0, instance, 0);
        _timeshiftRetentionInput = CreateWindowExW(
            0,
            "EDIT",
            string.Empty,
            WindowStyleChild | WindowStyleVisible | WindowStyleTabStop | 0x2000,
            0,
            0,
            1,
            1,
            _settingsPane,
            (nint)TimeshiftRetentionHoursId,
            instance,
            0); // ES_NUMBER
        _ = SendMessageW(_timeshiftRetentionInput, 0x00C5, 4, 0);
        _ = Win32AccessibilityAnnotation.SetName(_timeshiftRetentionInput, "タイムシフト保持時間（0で無期限）");
        _timeshiftMaxGbLabel = CreateWindowExW(0, "STATIC", "タイムシフト上限(GB)", WindowStyleChild | WindowStyleVisible, 0, 0, 1, 1, _settingsPane, 0, instance, 0);
        _timeshiftMaxGbInput = CreateWindowExW(
            0,
            "EDIT",
            string.Empty,
            WindowStyleChild | WindowStyleVisible | WindowStyleTabStop | 0x2000,
            0,
            0,
            1,
            1,
            _settingsPane,
            (nint)TimeshiftMaxGigabytesId,
            instance,
            0); // ES_NUMBER
        _ = SendMessageW(_timeshiftMaxGbInput, 0x00C5, 6, 0);
        _ = Win32AccessibilityAnnotation.SetName(_timeshiftMaxGbInput, "タイムシフト最大合計容量GB（0で無制限）");
        _timeshiftSummaryLabel = CreateWindowExW(0, "STATIC", string.Empty, WindowStyleChild | WindowStyleVisible, 0, 0, 1, 1, _settingsPane, 0, instance, 0);
        _autoRemuxToMp4 = Check("録画完了後に自動で MP4 に変換する（無劣化）", AutoRemuxToMp4Id);
        _deleteFlvAfterAutoRemux = Check("MP4 変換後に元の FLV ファイルを削除する", DeleteFlvAfterAutoRemuxId);
        _notifySoundLabel = CreateWindowExW(0, "STATIC", "通知音ファイル", WindowStyleChild | WindowStyleVisible, 0, 0, 1, 1, _settingsPane, 0, instance, 0);
        _notifySoundPath = CreateWindowExW(
            0,
            "EDIT",
            string.Empty,
            WindowStyleChild | WindowStyleVisible | WindowStyleTabStop | 0x0080 | 0x0800,
            0,
            0,
            1,
            1,
            _settingsPane,
            (nint)NotifySoundPathId,
            instance,
            0); // ES_AUTOHSCROLL | ES_READONLY
        _ = Win32AccessibilityAnnotation.SetName(_notifySoundPath, "通知音の音声ファイルパス");
        _notifySoundBrowse = Button("参照…", NotifySoundBrowseId);
        _notifySoundReset = Button("既定音に戻す", NotifySoundResetId);
        _testSound = Button("通知音テスト", TestSoundId);
        _notifyNew = Check("新着チャンネル通知", NotifyNewId);
        _notifyFavorite = Check("お気に入りチャンネル通知", NotifyFavoriteId);
        _notifySound = Check("通知音を有効にする", NotifySoundId);
        _pathSettings = new(_host.ViewModel.PlaybackSettings, _host.ViewModel.RecordingOutputSettings);
        CreateNetworkSettingsCategories(instance);
        CreateBackupSettingsCategory(instance);
        CreateAppearanceSettingsControls(instance);
    }

    private GenesisIntegratedSettingsCategory ResolveInitialCategory()
    {
        if (_pathSettings?.Available(GenesisIntegratedSettingsCategory.Playback) == true)
        {
            return GenesisIntegratedSettingsCategory.Playback;
        }

        if (_pathSettings?.Available(GenesisIntegratedSettingsCategory.Recording) == true)
        {
            return GenesisIntegratedSettingsCategory.Recording;
        }

        if (_host.ViewModel.NotificationSettings is not null)
        {
            return GenesisIntegratedSettingsCategory.Notifications;
        }

        if (_connectionPage is not null)
        {
            return GenesisIntegratedSettingsCategory.Connection;
        }

        if (_ypPage is not null)
        {
            return GenesisIntegratedSettingsCategory.YellowPages;
        }

        if (_host.ViewModel.BackupService is not null)
        {
            return GenesisIntegratedSettingsCategory.Backup;
        }

        return GenesisIntegratedSettingsCategory.Update;
    }

    private bool TryOpenCategory(GenesisIntegratedSettingsCategory category)
    {
        if (category is GenesisIntegratedSettingsCategory.Playback or GenesisIntegratedSettingsCategory.Recording && _pathSettings?.Available(category) != true)
        {
            return false;
        }

        if (category == GenesisIntegratedSettingsCategory.Notifications && _host.ViewModel.NotificationSettings is null)
        {
            return false;
        }

        if ((category == GenesisIntegratedSettingsCategory.Connection && _connectionPage is null) ||
            (category == GenesisIntegratedSettingsCategory.YellowPages && _ypPage is null) ||
            (category == GenesisIntegratedSettingsCategory.Backup && _host.ViewModel.BackupService is null))
        {
            return false;
        }

        CloseNetworkSettingsPages();
        _pathSettings?.Close();
        _settingsCategoryRevision++;
        _settingsCategory = category;
        if (PathCategory)
        {
            _ = _pathSettings!.Open(category);
        }
        else if (category == GenesisIntegratedSettingsCategory.Connection)
        {
            _connectionPage!.Open();
        }
        else if (category == GenesisIntegratedSettingsCategory.YellowPages)
        {
            _ypPage!.Open();
        }
        else if (category == GenesisIntegratedSettingsCategory.Backup)
        {
            _backupError = false;
            _backupMessage = "「ZIP にバックアップ…」または「ZIP から復元…」を選択してください。";
        }
        else if (category == GenesisIntegratedSettingsCategory.Notifications)
        {
            _notificationError = false;
            _notificationMessage = "変更は即時に保存・反映されます。保存・キャンセル操作はありません。";
        }

        ShowSettingsCategory();
        return true;
    }

    private nint ResolveInitialFocus(GenesisIntegratedSettingsCategory category) => category switch
    {
        GenesisIntegratedSettingsCategory.Playback =>
            _pathSettings!.PlayerMode == GenesisPlaybackPlayerMode.Internal ? _internalPlayerChoice : _externalPlayerChoice,
        GenesisIntegratedSettingsCategory.Recording => _settingsPath,
        GenesisIntegratedSettingsCategory.Notifications => _notifyNew,
        GenesisIntegratedSettingsCategory.Connection or GenesisIntegratedSettingsCategory.YellowPages => NetworkInitialFocus,
        GenesisIntegratedSettingsCategory.Backup => _backupExport,
        GenesisIntegratedSettingsCategory.Appearance => ResolveAppearanceInitialFocus(),
        _ => _checkUpdates,
    };

    private void SelectSettingsCategory(GenesisIntegratedSettingsCategory category)
    {
        if (_settingsCategory == category || !TryOpenCategory(category))
        {
            return;
        }

        Refresh();
        _ = SetFocus(ResolveInitialFocus(category));
    }

    private void ShowSettingsCategory()
    {
        var update = UpdateCategory;
        var appearance = AppearanceCategory;
        var notification = _settingsCategory == GenesisIntegratedSettingsCategory.Notifications;
        var hidePersistenceFooter = notification || BackupCategory || update || appearance;
        void Show(nint control, bool visible) => _ = ShowWindow(control, visible ? ShowWindowShowNoActivate : ShowWindowHide);
        Show(_updateStatus, update);
        Show(_checkUpdates, update);
        Show(_installUpdate, update);
        Show(_openReleasePage, update);
        Show(_generalNotice, true); // YP タブで非表示にする共通テキストを他カテゴリでは復元する。
        Show(_generalStatus, !update && !appearance);
        Show(_generalRuntime, !hidePersistenceFooter);
        Show(_generalConfigured, !hidePersistenceFooter);
        Show(_generalSave, !hidePersistenceFooter);
        Show(_generalCancel, !hidePersistenceFooter);
        var internalPlayback = PlaybackCategory && _pathSettings!.PlayerMode == GenesisPlaybackPlayerMode.Internal;
        var externalPlayback = PlaybackCategory && _pathSettings!.PlayerMode == GenesisPlaybackPlayerMode.External;
        var recordingCategory = _settingsCategory == GenesisIntegratedSettingsCategory.Recording;
        Show(_internalPlayerChoice, PlaybackCategory);
        Show(_externalPlayerChoice, PlaybackCategory);
        Show(_lowLatencyPlayback, internalPlayback);
        Show(_externalPlayerArgsLabel, externalPlayback);
        Show(_externalPlayerArgs, externalPlayback);
        Show(_settingsPath, PathCategory);
        Show(_settingsBrowse, PathCategory);
        Show(_settingsReset, PathCategory && _pathSettings!.CanReset);
        Show(_setupLibMpv, PlaybackCategory && _pathSettings!.CanSetupLibMpv);
        Show(_timeshiftRetentionLabel, recordingCategory);
        Show(_timeshiftRetentionInput, recordingCategory);
        Show(_timeshiftMaxGbLabel, recordingCategory);
        Show(_timeshiftMaxGbInput, recordingCategory);
        Show(_timeshiftSummaryLabel, recordingCategory);
        Show(_autoRemuxToMp4, recordingCategory);
        Show(_deleteFlvAfterAutoRemux, recordingCategory);
        Show(_notifySoundLabel, notification);
        Show(_notifySoundPath, notification);
        Show(_notifySoundBrowse, notification);
        Show(_notifySoundReset, notification);
        Show(_testSound, notification);
        foreach (var control in new[] { _notifyNew, _notifyFavorite, _notifySound })
        {
            Show(control, notification);
        }

        ShowNetworkSettingsCategory();
        ShowBackupSettingsCategory();
        ShowAppearanceSettingsCategory();
        _ = EnableWindow(_playbackCategory, _pathSettings?.Available(GenesisIntegratedSettingsCategory.Playback) == true);
        _ = EnableWindow(_recordingCategory, _pathSettings?.Available(GenesisIntegratedSettingsCategory.Recording) == true);
        _ = EnableWindow(_notificationsCategory, _host.ViewModel.NotificationSettings is not null);
        if (GetClientRect(_settingsPane, out var bounds))
        {
            Place(_host.LogicalWidth(bounds.Right), _host.LogicalWidth(bounds.Bottom));
        }
    }

    private bool ReadSettingsTextBox(nint control, int maxLength, out string text)
    {
        text = string.Empty;
        var length = GetWindowTextLengthW(control);
        if (length < 0 || length >= maxLength)
        {
            _pathSettings!.ReportInputError("入力が長すぎます。保存値は変更していません。");
            return false;
        }

        var buffer = new char[length + 1];
        var copied = GetWindowTextW(control, buffer, buffer.Length);
        if (copied != length)
        {
            _pathSettings!.ReportInputError("入力を読み取れませんでした。保存値は変更していません。");
            return false;
        }

        text = new string(buffer, 0, copied);
        return true;
    }

    private bool ReadSettingsPath(out string text) =>
        ReadSettingsTextBox(_settingsPath, GenesisWin32FileDialog.BrowseFileCapacity, out text);

    private bool ReadExternalPlayerArguments(out string text) =>
        ReadSettingsTextBox(_externalPlayerArgs, 1025, out text);

    private bool ProcessSettingsPathInput(int id, int code, nint control)
    {
        if (code != 0x0300 || !IsOpen || !PathCategory)
        {
            return false;
        }

        if (id == SettingsPathId && control == _settingsPath)
        {
            if (!_updatingSettingsPath)
            {
                if (ReadSettingsPath(out var text))
                {
                    _pathSettings!.Edit(text);
                }

                Refresh();
            }

            return true;
        }

        if (id == ExternalPlayerArgsId && control == _externalPlayerArgs && PlaybackCategory)
        {
            if (!_updatingSettingsPath)
            {
                if (ReadExternalPlayerArguments(out var text))
                {
                    _pathSettings!.EditExternalPlayerArguments(text);
                }

                Refresh();
            }

            return true;
        }

        if (_settingsCategory == GenesisIntegratedSettingsCategory.Recording &&
            ((id == TimeshiftRetentionHoursId && control == _timeshiftRetentionInput) ||
             (id == TimeshiftMaxGigabytesId && control == _timeshiftMaxGbInput)))
        {
            if (!_updatingSettingsPath)
            {
                if (ReadSettingsTextBox(control, 16, out var text))
                {
                    if (id == TimeshiftRetentionHoursId)
                    {
                        _pathSettings!.EditTimeshiftRetentionHours(text);
                    }
                    else
                    {
                        _pathSettings!.EditTimeshiftMaxGigabytes(text);
                    }
                }

                Refresh();
            }

            return true;
        }

        return false;
    }

    private bool ProcessSettingsCategoryCommand(int id, nint control)
    {
        if (ProcessNetworkSettingsCommand(id, control) || ProcessBackupSettingsCommand(id, control) || ProcessAppearanceSettingsCommand(id, control))
        {
            return true;
        }

        if (id == PlaybackCategoryId && control == _playbackCategory)
        {
            SelectSettingsCategory(GenesisIntegratedSettingsCategory.Playback);
        }
        else if (id == RecordingCategoryId && control == _recordingCategory)
        {
            SelectSettingsCategory(GenesisIntegratedSettingsCategory.Recording);
        }
        else if (id == NotificationsCategoryId && control == _notificationsCategory)
        {
            SelectSettingsCategory(GenesisIntegratedSettingsCategory.Notifications);
        }
        else if (PlaybackCategory &&
            ((id == InternalPlayerChoiceId && control == _internalPlayerChoice) ||
             (id == ExternalPlayerChoiceId && control == _externalPlayerChoice)))
        {
            _settingsCategoryRevision++;
            _pathSettings!.SelectPlayer(id == InternalPlayerChoiceId ? GenesisPlaybackPlayerMode.Internal : GenesisPlaybackPlayerMode.External);
            Refresh();
        }
        else if (id == LowLatencyPlaybackId && control == _lowLatencyPlayback && PlaybackCategory)
        {
            _pathSettings!.SetLowLatencyInternalPlayback(SendMessageW(control, 0x00F0, 0, 0) == 1);
            Refresh();
        }
        else if (id == AutoRemuxToMp4Id && control == _autoRemuxToMp4 && _settingsCategory == GenesisIntegratedSettingsCategory.Recording)
        {
            _pathSettings!.SetAutoRemuxToMp4(SendMessageW(control, 0x00F0, 0, 0) == 1);
            Refresh();
        }
        else if (id == DeleteFlvAfterAutoRemuxId && control == _deleteFlvAfterAutoRemux && _settingsCategory == GenesisIntegratedSettingsCategory.Recording)
        {
            _pathSettings!.SetDeleteFlvAfterAutoRemux(SendMessageW(control, 0x00F0, 0, 0) == 1);
            Refresh();
        }
        else if (id == SettingsBrowseId && control == _settingsBrowse && PathCategory)
        {
            if (!ReadSettingsPath(out var text))
            {
                Refresh();
                return true;
            }

            var category = _settingsCategory;
            var revision = _settingsCategoryRevision;
            // 参照ダイアログによる変更は下書きのみを更新し、永続化は保存ボタン時に行う。
            var selectedPath = PlaybackCategory
                ? GenesisWin32FileDialog.BrowseForPlayerFile(
                    _host.Owner, text, library: _pathSettings!.PlayerMode == GenesisPlaybackPlayerMode.Internal)
                : default;
            var folder = category == GenesisIntegratedSettingsCategory.Recording
                ? GenesisRecordingDirectoryPicker.Browse(_host.Owner)
                : default;
            if (IsOpen && category == _settingsCategory && revision == _settingsCategoryRevision)
            {
                var path = category == GenesisIntegratedSettingsCategory.Playback ? selectedPath.SelectedPath : folder.SelectedPath;
                var failed = category == GenesisIntegratedSettingsCategory.Playback ? selectedPath.Failed : folder.Failed;
                if (path is not null)
                {
                    _pathSettings!.Edit(path);
                }
                else if (failed)
                {
                    _pathSettings!.ReportInputError("フォルダーまたはファイルを選択できませんでした。");
                }

                Refresh();
            }
        }
        else if (id == SettingsResetId && control == _settingsReset && PathCategory)
        {
            if (PlaybackCategory)
            {
                _ = _pathSettings!.Save(reset: true);
            }
            else if (_pathSettings!.BeginRecordingSave(reset: true) is { } save)
            {
                ObserveRecordingSave(save, focusBackOnSuccess: false);
            }

            Refresh();
        }
        else if (id == SetupLibMpvId && control == _setupLibMpv && PlaybackCategory)
        {
            StartLibMpvAutoSetup();
        }
        else if (_settingsCategory == GenesisIntegratedSettingsCategory.Notifications && _host.ViewModel.NotificationSettings is { } notifications)
        {
            if (id == TestSoundId && control == _testSound)
            {
                BackgroundTaskRunner.Observe(RequestSettingsSoundAsync(notifications), "Settings.TestSound");
                _notificationMessage = "通知音テストを要求しました（自動通知音の設定は変更しません）。";
                _notificationError = false;
            }
            else if (id == NotifySoundBrowseId && control == _notifySoundBrowse)
            {
                var revision = _settingsCategoryRevision;
                var selected = GenesisWin32FileDialog.BrowseForNotificationSoundFile(
                    _host.Owner,
                    notifications.Current.CustomSoundFilePath);
                if (IsOpen &&
                    _settingsCategory == GenesisIntegratedSettingsCategory.Notifications &&
                    revision == _settingsCategoryRevision)
                {
                    if (selected.SelectedPath is not null)
                    {
                        var (validatedPath, validationError) = GenesisNotificationSoundPath.Validate(selected.SelectedPath);
                        if (validationError is not null)
                        {
                            _notificationError = true;
                            _notificationMessage = validationError;
                        }
                        else
                        {
                            var result = notifications.SetCustomSoundFilePath(validatedPath);
                            _notificationError = result == GenesisChannelNotificationSettingsMutationResult.PersistenceFailed;
                            _notificationMessage = _notificationError
                                ? "通知音設定を保存できませんでした。既存値を保持しています。"
                                : "通知音の音声ファイルを保存・反映しました。";
                        }
                    }
                    else if (selected.Failed)
                    {
                        _notificationError = true;
                        _notificationMessage = "音声ファイルを選択できませんでした。";
                    }
                }
            }
            else if (id == NotifySoundResetId && control == _notifySoundReset)
            {
                var result = notifications.SetCustomSoundFilePath(null);
                _notificationError = result == GenesisChannelNotificationSettingsMutationResult.PersistenceFailed;
                _notificationMessage = _notificationError
                    ? "通知音設定を保存できませんでした。既存値を保持しています。"
                    : "通知音を既定のシステム音に戻しました。";
            }
            else
            {
                if (!((id == NotifyNewId && control == _notifyNew) ||
                      (id == NotifyFavoriteId && control == _notifyFavorite) ||
                      (id == NotifySoundId && control == _notifySound)))
                {
                    return false;
                }

                var value = SendMessageW(control, 0x00F0, 0, 0) == 1;
                var result = id == NotifyNewId && control == _notifyNew
                    ? notifications.SetNotifyNewChannels(value)
                    : id == NotifyFavoriteId && control == _notifyFavorite
                        ? notifications.SetNotifyFavoriteChannels(value)
                        : id == NotifySoundId && control == _notifySound
                            ? notifications.SetPlaySound(value)
                            : (GenesisChannelNotificationSettingsMutationResult?)null;
                if (result is null)
                {
                    return false;
                }

                _notificationError = result == GenesisChannelNotificationSettingsMutationResult.PersistenceFailed;
                _notificationMessage = _notificationError
                    ? "通知設定を保存できませんでした。既存値を保持しています。"
                    : "通知設定を保存・反映しました。";
            }

            Refresh();
        }
        else
        {
            return false;
        }

        return true;
    }

    private void RefreshAdditionalSettings()
    {
        if (NetworkCategory)
        {
            RefreshNetworkSettings();
            return;
        }

        if (BackupCategory)
        {
            RefreshBackupSettings();
            return;
        }

        if (AppearanceCategory)
        {
            RefreshAppearanceSettings();
            return;
        }

        if (PathCategory)
        {
            var page = _pathSettings!;
            page.Refresh();
            if (PlaybackCategory)
            {
                _ = Win32AccessibilityAnnotation.SetName(_settingsPath, "プレイヤーまたは libmpv のパス");
                var internalSelected = page.PlayerMode == GenesisPlaybackPlayerMode.Internal;
                var libMpvStatus = internalSelected
                    ? LibMpvRuntimeProvisioner.DescribeAvailability(page.Draft, page.Saved)
                    : null;
                _ = SetWindowTextW(_generalTitle, "再生設定");
                _ = SetWindowTextW(_generalNotice, internalSelected
                    ? "内蔵プレイヤーは libmpv DLL を使用し、保存した設定は次の再生から使用します。\r\n低遅延再生では通信状況により途切れやすくなります。"
                    : "保存したプレイヤーとファイルは次の再生から使用します。\r\n空欄では環境変数または PATH を使用します。「未設定に戻す」は即時保存します。");
                var savedMode = page.SavedPlayerMode;
                var savedPath = savedMode == page.PlayerMode ? " / " + (page.Saved.Length == 0 ? "パス未設定" : page.Saved) : string.Empty;
                var savedBadge = internalSelected && savedMode == GenesisPlaybackPlayerMode.Internal && libMpvStatus is not null
                    ? $"（{libMpvStatus.SavedStateBadge}）"
                    : string.Empty;
                _ = SetWindowTextW(_generalRuntime, "保存済み: " + GenesisPathSettingsPage.PlayerLabel(savedMode) + savedBadge + savedPath);
                _ = SetWindowTextW(_generalConfigured, internalSelected ? libMpvStatus!.FieldLabel : "外部プレイヤーの実行ファイル（.exe）");
                SetPlayerChoiceText(_internalPlayerChoice, GenesisPlaybackPlayerMode.Internal, page.PlayerMode);
                SetPlayerChoiceText(_externalPlayerChoice, GenesisPlaybackPlayerMode.External, page.PlayerMode);
                _ = ShowWindow(_lowLatencyPlayback, internalSelected ? ShowWindowShowNoActivate : ShowWindowHide);
                _ = ShowWindow(_externalPlayerArgsLabel, !internalSelected ? ShowWindowShowNoActivate : ShowWindowHide);
                _ = ShowWindow(_externalPlayerArgs, !internalSelected ? ShowWindowShowNoActivate : ShowWindowHide);
                _ = SendMessageW(_lowLatencyPlayback, 0x00F1, page.LowLatencyInternalPlayback ? 1u : 0u, 0);
                _ = EnableWindow(_lowLatencyPlayback, page.CanEditLowLatency);
                _ = EnableWindow(_externalPlayerArgs, page.CanEditExternalPlayerArguments);
            }
            else
            {
                _ = Win32AccessibilityAnnotation.SetName(_settingsPath, "録画保存先フォルダーのパス");
                _ = SetWindowTextW(_generalTitle, "録画・保存先設定");
                _ = SetWindowTextW(_generalNotice, GenesisRecordingOutputDirectorySettings.NextStartNotice +
                    "\r\n「既定値に戻す」は即時保存します。タイムシフトは 0 で無期限・容量無制限になります。");
                _ = SetWindowTextW(_generalRuntime, "現在の保存先: " + page.RuntimeDirectory);
                _ = SetWindowTextW(_generalConfigured, "設定済み保存先: " + page.EffectiveDirectory + (page.Saved.Length == 0 ? "（既定）" : string.Empty));
                _ = SetWindowTextW(_timeshiftSummaryLabel, "現在: " + page.TimeshiftSummaryText + "（0=無制限）");
                _ = SendMessageW(_autoRemuxToMp4, 0x00F1, page.AutoRemuxToMp4Draft ? 1u : 0u, 0);
                _ = SendMessageW(_deleteFlvAfterAutoRemux, 0x00F1, page.DeleteFlvAfterAutoRemuxDraft ? 1u : 0u, 0);
                _ = EnableWindow(_timeshiftRetentionInput, !page.IsSaving);
                _ = EnableWindow(_timeshiftMaxGbInput, !page.IsSaving);
                _ = EnableWindow(_autoRemuxToMp4, !page.IsSaving);
                _ = EnableWindow(_deleteFlvAfterAutoRemux, page.CanEditDeleteFlvAfterAutoRemux && !page.IsSaving);
            }

            _updatingSettingsPath = true;
            try
            {
                if (GetWindowTextLengthW(_settingsPath) != page.Draft.Length || !ReadSettingsPath(out var existing) || existing != page.Draft)
                {
                    _ = SetWindowTextW(_settingsPath, page.Draft);
                }

                if (PlaybackCategory &&
                    (GetWindowTextLengthW(_externalPlayerArgs) != page.ExternalPlayerArguments.Length ||
                     !ReadExternalPlayerArguments(out var existingArgs) ||
                     existingArgs != page.ExternalPlayerArguments))
                {
                    _ = SetWindowTextW(_externalPlayerArgs, page.ExternalPlayerArguments);
                }

                if (!PlaybackCategory)
                {
                    if (!ReadSettingsTextBox(_timeshiftRetentionInput, 16, out var existingHours) ||
                        existingHours != page.TimeshiftRetentionHoursDraft)
                    {
                        _ = SetWindowTextW(_timeshiftRetentionInput, page.TimeshiftRetentionHoursDraft);
                    }

                    if (!ReadSettingsTextBox(_timeshiftMaxGbInput, 16, out var existingGb) ||
                        existingGb != page.TimeshiftMaxGigabytesDraft)
                    {
                        _ = SetWindowTextW(_timeshiftMaxGbInput, page.TimeshiftMaxGigabytesDraft);
                    }
                }
            }
            finally
            {
                _updatingSettingsPath = false;
            }

            _ = SetWindowTextW(_settingsReset, PlaybackCategory ? "未設定に戻す" : "既定値に戻す");
            _ = SetWindowTextW(_generalStatus, page.Message);
            _ = EnableWindow(_settingsPath, !page.IsSaving);
            _ = EnableWindow(_settingsBrowse, !page.IsSaving);
            _ = EnableWindow(_generalSave, page.IsDirty && !page.Conflict && !page.IsSaving);
            _ = EnableWindow(_generalCancel, (page.IsDirty || page.Conflict || page.IsError) && !page.IsSaving);
            _ = ShowWindow(_settingsReset, page.CanReset ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = EnableWindow(_settingsReset, !page.Conflict && !page.IsSaving);
            var setupButtonText = _settingUpLibMpv
                ? "導入中..."
                : PlaybackCategory && page.CanSetupLibMpv
                    ? LibMpvRuntimeProvisioner.DescribeAvailability(page.Draft, page.Saved).ButtonText
                    : "公式 libmpv を自動導入";
            _ = ShowWindow(_setupLibMpv, PlaybackCategory && page.CanSetupLibMpv ? ShowWindowShowNoActivate : ShowWindowHide);
            _ = SetWindowTextW(_setupLibMpv, setupButtonText);
            _ = EnableWindow(_setupLibMpv, !_settingUpLibMpv && !page.Conflict);
        }
        else if (_host.ViewModel.NotificationSettings is { } notifications)
        {
            _ = SetWindowTextW(_generalTitle, "通知設定");
            _ = SetWindowTextW(_generalNotice, "変更は即時に保存・反映されます。このカテゴリに保存・キャンセル操作はありません。\r\n通知音ファイルは「参照…」から変更でき、未設定時は既定のシステム音を再生します。");
            var current = notifications.Current;
            _ = SendMessageW(_notifyNew, 0x00F1, current.NotifyNewChannels ? 1u : 0u, 0);
            _ = SendMessageW(_notifyFavorite, 0x00F1, current.NotifyFavoriteChannels ? 1u : 0u, 0);
            _ = SendMessageW(_notifySound, 0x00F1, current.PlaySound ? 1u : 0u, 0);
            var hasCustomSound = !string.IsNullOrWhiteSpace(current.CustomSoundFilePath);
            _ = SetWindowTextW(_notifySoundPath, hasCustomSound ? current.CustomSoundFilePath! : "既定のシステム音");
            _ = EnableWindow(_notifySoundReset, hasCustomSound);
            _ = SetWindowTextW(_generalStatus, _notificationMessage);
        }
    }

    private static void SetPlayerChoiceText(nint control, GenesisPlaybackPlayerMode mode, GenesisPlaybackPlayerMode selected) =>
        _ = SetWindowTextW(control, GenesisPathSettingsPage.PlayerLabel(mode) + (mode == selected ? "（選択中）" : string.Empty));

    private void PlaceSettingsCategory(GenesisGuiNextSettingsLayout layout)
    {
        void MoveControl(nint control, GenesisGuiNextAppShellPlacement.WindowRectangle b) =>
            _ = MoveWindow(control, _host.Scale(b.Left), _host.Scale(b.Top), _host.Scale(b.Width), _host.Scale(b.Height), true);
        PlaceNetworkSettingsCategory(layout);
        PlaceBackupSettingsCategory(layout);
        PlaceAppearanceSettingsCategory(layout);
        MoveControl(_playbackCategory, GenesisGuiNextSettingsLayout.PlaybackTab);
        MoveControl(_recordingCategory, GenesisGuiNextSettingsLayout.RecordingTab);
        MoveControl(_notificationsCategory, GenesisGuiNextSettingsLayout.NotificationsTab);
        MoveControl(_internalPlayerChoice, GenesisGuiNextSettingsLayout.InternalPlayerChoice);
        MoveControl(_externalPlayerChoice, GenesisGuiNextSettingsLayout.ExternalPlayerChoice);
        MoveControl(_lowLatencyPlayback, layout.LowLatencyPlayback);
        MoveControl(_externalPlayerArgsLabel, GenesisGuiNextSettingsLayout.ExternalPlayerArgsLabel);
        MoveControl(_externalPlayerArgs, layout.ExternalPlayerArgsInput);
        MoveControl(_settingsReset, layout.Reset);
        MoveControl(_setupLibMpv, layout.SetupLibMpv);
        MoveControl(_testSound, layout.SoundTest);
        if (PathCategory)
        {
            MoveControl(_generalNotice, layout.PathNotice(PlaybackCategory));
            MoveControl(_generalRuntime, layout.PathRuntime(PlaybackCategory));
            MoveControl(_generalConfigured, layout.PathSaved(PlaybackCategory));
            MoveControl(_settingsPath, layout.PathInput(PlaybackCategory));
            MoveControl(_settingsBrowse, layout.Browse(PlaybackCategory));
            MoveControl(_timeshiftRetentionLabel, GenesisGuiNextSettingsLayout.TimeshiftRetentionLabel);
            MoveControl(_timeshiftRetentionInput, GenesisGuiNextSettingsLayout.TimeshiftRetentionInput);
            MoveControl(_timeshiftMaxGbLabel, GenesisGuiNextSettingsLayout.TimeshiftMaxGbLabel);
            MoveControl(_timeshiftMaxGbInput, GenesisGuiNextSettingsLayout.TimeshiftMaxGbInput);
            MoveControl(_timeshiftSummaryLabel, layout.TimeshiftSummaryLabel);
            MoveControl(_autoRemuxToMp4, GenesisGuiNextSettingsLayout.AutoRemuxToMp4Check);
            MoveControl(_deleteFlvAfterAutoRemux, layout.DeleteFlvAfterAutoRemuxCheck);
            MoveControl(_generalStatus, layout.PathStatus(PlaybackCategory));
        }
        else if (_settingsCategory == GenesisIntegratedSettingsCategory.Notifications)
        {
            MoveControl(_generalNotice, layout.PathNotice(playback: false));
            MoveControl(_notifySoundLabel, GenesisGuiNextSettingsLayout.NotificationSoundLabel);
            MoveControl(_notifySoundPath, layout.NotificationSoundPath);
            MoveControl(_notifySoundBrowse, layout.NotificationSoundBrowse);
            MoveControl(_notifySoundReset, layout.NotificationSoundReset);
            MoveControl(_generalStatus, layout.NotificationStatus);
        }

        for (var i = 0; i < 3; i++)
        {
            MoveControl(SettingsChecks[i], layout.NotificationCheck(i));
        }
    }

    internal bool IsPane(nint window) => window == _settingsPane && _settingsPane != 0;

    internal void RefreshPathFocus(nint window)
    {
        if ((window == _settingsPath || window == _externalPlayerArgs || window == _timeshiftRetentionInput || window == _timeshiftMaxGbInput || window == _notifySoundPath || NetworkSettingsInputs.Contains(window)) && IsOpen)
        {
            _ = RedrawWindow(_settingsPane, 0, 0, 0x0001 | 0x0004);
        }
    }

    private void StartLibMpvAutoSetup()
    {
        if (_settingUpLibMpv || _pathSettings is null || !_pathSettings.CanSetupLibMpv)
        {
            return;
        }

        _settingUpLibMpv = true;
        _pathSettings.ReportStatus($"公式 libmpv (LGPL {LibMpvRuntimeProvisioner.Version}) の導入を開始しています…", isError: false);
        Refresh();

        var provisioner = new LibMpvRuntimeProvisioner();
        var targetDir = LibMpvRuntimeProvisioner.ResolveDefaultRuntimeDirectory();
        var progress = new Progress<LibMpvSetupProgress>(report => _host.EnqueueUiAction(() =>
        {
            if (_settingUpLibMpv && _pathSettings is not null && PlaybackCategory)
            {
                _pathSettings.ReportStatus(report.FormatStatus(), isError: false);
                _ = SetWindowTextW(_generalStatus, _pathSettings.Message);
            }
        }));

        BackgroundTaskRunner.Run(async () =>
        {
            LibMpvSetupResult result;
            try
            {
                result = await provisioner.ProvisionAsync(targetDir, progress).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "libmpv setup background operation failed.", exception);
                result = new LibMpvSetupResult(false, ErrorMessage: "libmpv の自動導入中にエラーが発生しました。");
            }

            _host.EnqueueUiAction(() =>
            {
                _settingUpLibMpv = false;
                if (_pathSettings is null)
                {
                    return;
                }

                if (result.Succeeded && !string.IsNullOrWhiteSpace(result.LibraryPath))
                {
                    if (PlaybackCategory)
                    {
                        _pathSettings.SelectPlayer(GenesisPlaybackPlayerMode.Internal);
                        _pathSettings.Edit(result.LibraryPath);
                        if (_pathSettings.Save())
                        {
                            _pathSettings.ReportStatus(
                                result.AlreadyPresent
                                    ? $"導入済みの公式 libmpv ({LibMpvRuntimeProvisioner.Version} LGPL) を設定・保存しました。"
                                    : $"公式 libmpv ({LibMpvRuntimeProvisioner.Version} LGPL) を導入して保存しました。次の再生から使用します。",
                                isError: false);
                        }
                    }
                }
                else
                {
                    _pathSettings.ReportStatus(result.ErrorMessage ?? "libmpv の自動導入に失敗しました。", isError: true);
                }

                Refresh();
            });
        }, "Settings.LibMpvSetup");
    }

    private void StartUpdateCheck()
    {
        if (_checkingUpdates || _installingUpdate || _settingsPane == 0)
        {
            return;
        }

        _checkingUpdates = true;
        _updateInstallStatusText = null;
        Refresh();

        BackgroundTaskRunner.Run(async () =>
        {
            NovaUpdateCheckResult result;
            try
            {
                using var checker = new NovaReleaseUpdateChecker();
                result = await checker.CheckForUpdatesAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "Update check background operation failed.", exception);
                result = new NovaUpdateCheckResult(
                    NovaUpdateCheckStatus.Failed,
                    NovaReleaseUpdateChecker.GetCurrentVersion(),
                    null,
                    null,
                    null,
                    null,
                    "更新確認中に予期しないエラーが発生しました。");
            }

            _host.EnqueueUiAction(() =>
            {
                _checkingUpdates = false;
                _lastUpdateResult = result;
                if (_settingsPane == 0)
                {
                    return;
                }

                if (UpdateCategory)
                {
                    Refresh();
                }
            });
        }, "Settings.CheckUpdates");
    }

    private void StartUpdateInstall()
    {
        if (_installingUpdate ||
            _checkingUpdates ||
            _settingsPane == 0 ||
            _lastUpdateResult is not { CanSelfUpdate: true } checkResult ||
            checkResult.LatestVersion is not { } latestVersion)
        {
            return;
        }

        _installingUpdate = true;
        _updateInstallStatusText = $"{latestVersion.ToTagString()} の検証用ハッシュを取得しています…";
        Refresh();

        var progress = new Progress<NovaUpdateInstallProgress>(report => _host.EnqueueUiAction(() =>
        {
            if (!_installingUpdate || _settingsPane == 0)
            {
                return;
            }

            _updateInstallStatusText = report.FormatStatus();
            if (UpdateCategory)
            {
                _ = SetWindowTextW(_updateStatus, _updateInstallStatusText);
            }
        }));

        BackgroundTaskRunner.Run(async () =>
        {
            NovaUpdateDownloadResult result;
            try
            {
                using var updater = new NovaReleaseUpdater();
                result = await updater.DownloadAndVerifyAsync(checkResult, progress: progress).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "Update download background operation failed.", exception);
                result = new NovaUpdateDownloadResult(false, null, null, false, "更新のダウンロード中に予期しないエラーが発生しました。");
            }

            _host.EnqueueUiAction(() =>
            {
                _installingUpdate = false;
                if (_settingsPane == 0)
                {
                    return;
                }

                if (!result.Succeeded)
                {
                    _updateInstallStatusText = result.Message;
                    if (UpdateCategory)
                    {
                        Refresh();
                    }

                    return;
                }

                if (result.IsInstallerExecutable)
                {
                    _updateInstallStatusText = result.Message;
                    if (UpdateCategory)
                    {
                        Refresh();
                    }

                    const uint messageBoxYesNoQuestion = 0x00000024; // MB_YESNO | MB_ICONQUESTION
                    const int dialogResultYes = 6;
                    const uint windowMessageClose = 0x0010;
                    var answer = MessageBoxW(
                        _host.Owner,
                        $"最新バージョン {latestVersion.ToTagString()} のダウンロードと SHA-256 検証が完了しました。\n\nPeerCast-Nova を終了してインストーラーを起動しますか？\n（配信中・録画中の場合は停止後に実行してください）",
                        "PeerCast Nova の更新",
                        messageBoxYesNoQuestion);
                    if (answer == dialogResultYes)
                    {
                        if (NovaReleaseUpdater.TryLaunchVerifiedUpdate(result, out var launchError))
                        {
                            _ = PostMessageW(_host.Owner, windowMessageClose, 0, 0);
                            return;
                        }

                        _updateInstallStatusText = launchError ?? "インストーラーの起動に失敗しました。";
                    }
                    else
                    {
                        _updateInstallStatusText = $"検証済みインストーラーを保存しました: {result.VerifiedFilePath}";
                    }
                }
                else
                {
                    _ = NovaReleaseUpdater.TryLaunchVerifiedUpdate(result, out _);
                    _updateInstallStatusText = $"検証済みパッケージを保存しました: {result.VerifiedFilePath}";
                }

                if (UpdateCategory)
                {
                    Refresh();
                }
            });
        }, "Settings.InstallUpdate");
    }

    private void ObserveRecordingSave(Task<GenesisRecordingOutputDirectorySaveResult> save, bool focusBackOnSuccess)
    {
        BackgroundTaskRunner.Run(async () =>
        {
            try
            {
                _ = await save.ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "Recording settings save background operation failed.", exception);
            }

            _host.EnqueueUiAction(() =>
            {
                if (_pathSettings is null)
                {
                    return;
                }

                var saved = _pathSettings.CompleteRecordingSave(save);
                if (IsOpen && _settingsCategory == GenesisIntegratedSettingsCategory.Recording)
                {
                    Refresh();
                    if (focusBackOnSuccess && saved && !_pathSettings.IsDirty)
                    {
                        _ = SetFocus(_generalBack);
                    }
                }
            });
        }, "Settings.RecordingSave");
    }

    internal static async Task RequestSettingsSoundAsync(GenesisChannelNotificationSettings settings)
    {
        try
        {
            await settings.TestSoundAsync().ConfigureAwait(false);
        }
        catch
        {
            // 既存の通知フィードバックがエラー表示を担当するため、閉じた設定画面への遅延通知は行わない。
        }
    }
}
