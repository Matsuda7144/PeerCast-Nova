using PeerCast.Nova.Windows;

using static PeerCast.Nova.App.GenesisGuiNextAppShellBridge;
using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

internal sealed partial class GenesisIntegratedSettingsController
{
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
            if (_connectionBody != 0 && IsWindow(_connectionBody))
            {
                _ = InvalidateRect(_connectionBody, 0, false);
            }
        }
    }
}
