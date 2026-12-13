using PeerCast.Nova.Foundation.Logging;
using PeerCast.Nova.Foundation.Threading;
using PeerCast.Nova.Windows;

using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

internal sealed partial class GenesisIntegratedSettingsController
{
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
