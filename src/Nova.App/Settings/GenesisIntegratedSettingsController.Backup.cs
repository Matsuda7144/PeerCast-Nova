using System.Globalization;
using PeerCast.Nova.Foundation.Logging;
using PeerCast.Nova.Foundation.Threading;

using static PeerCast.Nova.App.GenesisGuiNextAppShellBridge;
using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

internal sealed partial class GenesisIntegratedSettingsController
{
    private nint _backupCategory;
    private nint _backupSummary;
    private nint _backupExport;
    private nint _backupRestore;
    private nint _backupImportPeCaRecorder;
    private bool _backupBusy;
    private bool _backupError;
    private string _backupMessage = string.Empty;

    private bool BackupCategory => _settingsCategory == GenesisIntegratedSettingsCategory.Backup;

    private nint[] BackupSettingsButtons => [_backupCategory, _backupExport, _backupRestore, _backupImportPeCaRecorder];

    private nint[] BackupSettingsTexts => [_backupSummary];

    private void CreateBackupSettingsCategory(nint instance)
    {
        nint Button(string text, int id) => _host.CreateOwnerDrawButton(text, _settingsPane, id, 0, instance);
        _backupCategory = Button("バックアップ", BackupCategoryId);
        _backupSummary = CreateWindowExW(
            0,
            "STATIC",
            string.Empty,
            WindowStyleChild | WindowStyleVisible,
            0,
            0,
            1,
            1,
            _settingsPane,
            0,
            instance,
            0);
        _backupExport = Button("ZIP にバックアップ…", BackupExportId);
        _backupRestore = Button("ZIP から復元…", BackupRestoreId);
        _backupImportPeCaRecorder = Button("PeCaRecorder からインポート…", BackupImportPeCaRecorderId);
    }

    private void ShowBackupSettingsCategory()
    {
        void Show(nint control, bool visible) => _ = ShowWindow(control, visible ? ShowWindowShowNoActivate : ShowWindowHide);
        var backup = BackupCategory;
        Show(_backupSummary, backup);
        Show(_backupExport, backup);
        Show(_backupRestore, backup);
        Show(_backupImportPeCaRecorder, backup);
        _ = EnableWindow(_backupCategory, _host.ViewModel.BackupService is not null);
    }

    private void PlaceBackupSettingsCategory(GenesisGuiNextSettingsLayout layout)
    {
        void MoveControl(nint control, GenesisGuiNextAppShellPlacement.WindowRectangle b) =>
            _ = MoveWindow(control, _host.Scale(b.Left), _host.Scale(b.Top), _host.Scale(b.Width), _host.Scale(b.Height), true);
        MoveControl(_backupCategory, GenesisGuiNextSettingsLayout.BackupTab);
        if (!BackupCategory)
        {
            return;
        }

        MoveControl(_generalNotice, layout.BackupNotice);
        MoveControl(_backupSummary, layout.BackupSummary);
        MoveControl(_backupExport, GenesisGuiNextSettingsLayout.BackupExport);
        MoveControl(_backupRestore, GenesisGuiNextSettingsLayout.BackupRestore);
        MoveControl(_backupImportPeCaRecorder, GenesisGuiNextSettingsLayout.BackupImportPeCaRecorder);
        MoveControl(_generalStatus, layout.BackupStatus);
    }

    private bool ProcessBackupSettingsCommand(int id, nint control)
    {
        if (id == BackupCategoryId && control == _backupCategory)
        {
            SelectSettingsCategory(GenesisIntegratedSettingsCategory.Backup);
            return true;
        }

        if (!BackupCategory || _host.ViewModel.BackupService is not { } backupService)
        {
            return false;
        }

        if (id == BackupExportId && control == _backupExport)
        {
            StartBackupExport(backupService);
            return true;
        }

        if (id == BackupRestoreId && control == _backupRestore)
        {
            StartBackupRestore(backupService);
            return true;
        }

        if (id == BackupImportPeCaRecorderId && control == _backupImportPeCaRecorder)
        {
            StartPeCaRecorderImport(backupService);
            return true;
        }

        return false;
    }

    private void RefreshBackupSettings()
    {
        _ = SetWindowTextW(_generalTitle, "バックアップ / 復元");
        _ = SetWindowTextW(
            _generalNotice,
            "設定・YP・お気に入り・NG・フィルタ・録画ルール・チャンネル別音量記憶を 1 つの ZIP ファイルに保存・復元します。\r\n" +
            "※ 配信者 ID（publishing-bcid.txt）・録画履歴・ウィンドウ位置は含まれません。復元時は直前の状態を自動退避します。");

        if (_host.ViewModel.BackupService is { } backupService)
        {
            var summary = backupService.GetCurrentSummary();
            _ = SetWindowTextW(
                _backupSummary,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"現在の登録数: YP {summary.YellowPageCount}件 / お気に入り {summary.FavoriteCount}件 / NG {summary.NgChannelCount}件 / " +
                    $"フィルタ {summary.ChannelFilterCount}件 / 録画ルール {summary.RecordingRuleCount}件 / チャンネル別音量 {summary.RememberedChannelVolumeCount}件"));
        }
        else
        {
            _ = SetWindowTextW(_backupSummary, "バックアップ機能を利用できません。");
        }

        var available = !_backupBusy && _host.ViewModel.BackupService is not null;
        _ = EnableWindow(_backupExport, available);
        _ = EnableWindow(_backupRestore, available);
        _ = EnableWindow(_backupImportPeCaRecorder, available);
        _ = SetWindowTextW(_generalStatus, _backupMessage);
    }

    private void StartBackupExport(NovaBackupService backupService)
    {
        if (_backupBusy)
        {
            return;
        }

        var revision = _settingsCategoryRevision;
        var selected = NovaBackupFileDialog.BrowseForExportZip(_host.Owner);
        if (!IsOpen || !BackupCategory || revision != _settingsCategoryRevision)
        {
            return;
        }

        if (selected.SelectedPath is null)
        {
            if (selected.Failed)
            {
                _backupError = true;
                _backupMessage = "保存先ファイルを選択できませんでした。";
                Refresh();
            }

            return;
        }

        _backupBusy = true;
        _backupError = false;
        _backupMessage = "バックアップ ZIP を作成しています…";
        Refresh();

        var path = selected.SelectedPath;
        BackgroundTaskRunner.Run(async () =>
        {
            NovaBackupOperationResult result;
            try
            {
                result = await backupService.ExportAsync(path).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "Backup export background operation failed.", exception);
                result = new NovaBackupOperationResult(false, $"バックアップに失敗しました: {exception.Message}");
            }

            _host.EnqueueUiAction(() =>
            {
                _backupBusy = false;
                _backupError = !result.Succeeded;
                _backupMessage = result.Message;
                if (IsOpen && BackupCategory)
                {
                    Refresh();
                }
            });
        }, "Settings.BackupExport");
    }

    private void StartBackupRestore(NovaBackupService backupService)
    {
        if (_backupBusy)
        {
            return;
        }

        var revision = _settingsCategoryRevision;
        var selected = NovaBackupFileDialog.BrowseForImportZip(_host.Owner);
        if (!IsOpen || !BackupCategory || revision != _settingsCategoryRevision)
        {
            return;
        }

        if (selected.SelectedPath is null)
        {
            if (selected.Failed)
            {
                _backupError = true;
                _backupMessage = "復元元ファイルを選択できませんでした。";
                Refresh();
            }

            return;
        }

        _backupBusy = true;
        _backupError = false;
        _backupMessage = "バックアップ ZIP を検証しています…";
        Refresh();

        var path = selected.SelectedPath;
        BackgroundTaskRunner.Run(async () =>
        {
            NovaBackupInspectResult inspected;
            try
            {
                inspected = await NovaBackupService.InspectAsync(path).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "Backup inspect background operation failed.", exception);
                inspected = new NovaBackupInspectResult(false, $"バックアップファイルを読み込めません: {exception.Message}");
            }

            _host.EnqueueUiAction(() =>
            {
                if (!IsOpen || !BackupCategory || revision != _settingsCategoryRevision)
                {
                    _backupBusy = false;
                    return;
                }

                if (!inspected.Succeeded || inspected.Inspection is null)
                {
                    _backupBusy = false;
                    _backupError = true;
                    _backupMessage = inspected.Message;
                    Refresh();
                    return;
                }

                if (!NovaBackupFileDialog.ConfirmRestore(_host.Owner, inspected.Inspection))
                {
                    _backupBusy = false;
                    _backupError = false;
                    _backupMessage = "復元をキャンセルしました。";
                    Refresh();
                    return;
                }

                _backupMessage = "バックアップから復元しています…";
                Refresh();

                BackgroundTaskRunner.Run(async () =>
                {
                    NovaBackupOperationResult result;
                    try
                    {
                        result = await backupService.RestoreAsync(path).ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        FileNovaLogger.Default.Log(LogLevel.Warning, "Backup restore background operation failed.", exception);
                        result = new NovaBackupOperationResult(false, $"復元の適用中にエラーが発生しました: {exception.Message}");
                    }

                    _host.EnqueueUiAction(() =>
                    {
                        _backupBusy = false;
                        _backupError = !result.Succeeded;
                        _backupMessage = result.Message;

                        if (result.Succeeded)
                        {
                            _host.Tabs.RefreshAfterBackupRestore();
                            if (result.RestoredRecordingRulesSnapshot is { } snapshot)
                            {
                                _host.Tabs.PublishRestoredRecordingRulesSnapshot(snapshot);
                            }

                            _generalSettings?.Refresh();
                            _pathSettings?.Refresh();
                            _connectionPage?.Reload();
                            _host.RequestCatalogRefresh();
                            _host.ResetFavoriteUpdates();
                            _host.SynchronizeNativeSelection();
                        }

                        if (IsOpen && BackupCategory)
                        {
                            Refresh();
                        }
                    });
                }, "Settings.BackupRestore");
            });
        }, "Settings.BackupInspect");
    }

    private void StartPeCaRecorderImport(NovaBackupService backupService)
    {
        if (_backupBusy)
        {
            return;
        }

        if (PeCaRecorderImportDialog.ShowModal(_host.Owner, backupService, out var result))
        {
            _host.Tabs.RefreshAfterBackupRestore();
            _generalSettings?.Refresh();
            _pathSettings?.Refresh();
            _connectionPage?.Reload();
            _host.RequestCatalogRefresh();
            _host.ResetFavoriteUpdates();
            _host.SynchronizeNativeSelection();

            if (result is not null)
            {
                _backupError = false;
                _backupMessage = result.Message;
            }
        }
        else if (result is { Succeeded: false })
        {
            _backupError = true;
            _backupMessage = result.Message;
        }

        if (IsOpen && BackupCategory)
        {
            Refresh();
        }
    }
}
