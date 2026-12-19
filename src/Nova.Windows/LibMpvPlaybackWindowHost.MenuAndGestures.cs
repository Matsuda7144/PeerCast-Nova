using System.Diagnostics;
using static PeerCast.Nova.Windows.Win32WindowNativeMethods;

namespace PeerCast.Nova.Windows;

internal sealed partial class LibMpvPlaybackWindowHost
{
    private void ShowVideoContextMenu(nint window)
    {
        HideBbsPopup();
        var menu = CreatePopupMenu();
        if (menu == 0)
        {
            return;
        }

        try
        {
            _ = AppendMenuW(
                menu,
                MenuFlagString | (_paused ? MenuFlagChecked : 0),
                MenuCmdTogglePause,
                _paused ? "再生を再開 (Space)" : "一時停止 (Space)");

            var speedMenu = CreatePopupMenu();
            if (speedMenu != 0)
            {
                var speedPresets = LibMpvPlaybackClient.SpeedPresets;
                for (var i = 0; i < speedPresets.Length; i++)
                {
                    var preset = speedPresets[i];
                    var label = preset switch
                    {
                        1.0 => "1.0x (標準)",
                        1.25 => "1.25x (追いつき)",
                        _ => LibMpvPlaybackClient.FormatSpeedLabel(preset),
                    };
                    var flags = MenuFlagString | (Math.Abs(_playbackSpeed - preset) < 0.001 ? MenuFlagChecked : 0);
                    _ = AppendMenuW(speedMenu, flags, MenuCmdSpeedBase + (uint)i, label);
                }

                _ = AppendMenuW(menu, MenuFlagPopup, (nuint)speedMenu, "再生速度");
            }

            _ = AppendMenuW(menu, MenuFlagString, MenuCmdReload, "再読込 (R)");

            var seekMenu = CreatePopupMenu();
            if (seekMenu != 0)
            {
                if (IsTimeshift)
                {
                    _ = AppendMenuW(seekMenu, MenuFlagString, MenuCmdSeekToStart, "先頭から再生 (Home)");
                    _ = AppendMenuW(seekMenu, MenuFlagString, MenuCmdJumpToLive, "最新位置へ移動 (End)");
                    _ = AppendMenuW(seekMenu, MenuFlagSeparator, 0, string.Empty);
                }

                _ = AppendMenuW(seekMenu, MenuFlagString, MenuCmdSeekBack30, "30秒戻す (Shift+←)");
                _ = AppendMenuW(seekMenu, MenuFlagString, MenuCmdSeekBack5, "5秒戻す (←)");
                _ = AppendMenuW(seekMenu, MenuFlagString, MenuCmdSeekForward5, "5秒進める (→)");
                _ = AppendMenuW(seekMenu, MenuFlagString, MenuCmdSeekForward30, "30秒進める (Shift+→)");
                _ = AppendMenuW(menu, MenuFlagPopup, (nuint)seekMenu, "シーク");
            }

            _ = AppendMenuW(menu, MenuFlagSeparator, 0, string.Empty);

            var scaleMenu = CreatePopupMenu();
            if (scaleMenu != 0)
            {
                var nativeW = Volatile.Read(ref _nativeVideoWidth);
                var nativeH = Volatile.Read(ref _nativeVideoHeight);
                var currentVideoW = 0;
                var currentVideoH = 0;
                if (GetClientRect(window, out var clientRect))
                {
                    currentVideoW = (clientRect.Right - clientRect.Left) - EffectiveSidePanelTotalWidth;
                    currentVideoH = (clientRect.Bottom - clientRect.Top) - BottomBarsHeight;
                }

                var presets = LibMpvPlaybackWindowState.ScalePresets;
                for (var i = 0; i < presets.Length; i++)
                {
                    var percent = presets[i];
                    var flags = MenuFlagString;
                    if (nativeW > 0 && nativeH > 0)
                    {
                        var (expectedW, expectedH) = LibMpvPlaybackWindowState.ScaleVideoSize(nativeW, nativeH, percent);
                        if (Math.Abs(currentVideoW - expectedW) <= 2 && Math.Abs(currentVideoH - expectedH) <= 2)
                        {
                            flags |= MenuFlagChecked;
                        }
                    }

                    _ = AppendMenuW(scaleMenu, flags, MenuCmdScaleBase + (uint)i, $"{percent}%");
                }

                _ = AppendMenuW(scaleMenu, MenuFlagSeparator, 0, string.Empty);
                _ = AppendMenuW(
                    scaleMenu,
                    MenuFlagString | (_autoResizeTo100PercentOnStart ? MenuFlagChecked : 0),
                    MenuCmdToggleAutoResize100,
                    "起動時に 100% で開く");
                _ = AppendMenuW(menu, MenuFlagPopup, (nuint)scaleMenu, "倍率");
            }

            var sizeMenu = CreatePopupMenu();
            if (sizeMenu != 0)
            {
                _ = AppendMenuW(sizeMenu, MenuFlagString, MenuCmdResizeSmall, "640 × 360");
                _ = AppendMenuW(sizeMenu, MenuFlagString, MenuCmdResizeMedium, "960 × 540");
                _ = AppendMenuW(sizeMenu, MenuFlagString, MenuCmdResizeHd, "1280 × 720");
                _ = AppendMenuW(sizeMenu, MenuFlagString, MenuCmdResizeLarge, "1600 × 900");
                _ = AppendMenuW(menu, MenuFlagPopup, (nuint)sizeMenu, "サイズ");
            }

            AppendVideoDisplaySubmenu(menu);

            _ = AppendMenuW(menu, MenuFlagSeparator, 0, string.Empty);
            _ = AppendMenuW(menu, MenuFlagString | (_alwaysOnTop ? MenuFlagChecked : 0), MenuCmdToggleAlwaysOnTop, "最前面に固定 (T)");
            _ = AppendMenuW(menu, MenuFlagString | (_borderless ? MenuFlagChecked : 0), MenuCmdToggleBorderless, "枠なし表示 (B)");
            _ = AppendMenuW(menu, MenuFlagString | (_miniPlayer ? MenuFlagChecked : 0), MenuCmdToggleMiniPlayer, "ミニプレイヤー (P)");
            _ = AppendMenuW(menu, MenuFlagString | (_fullscreen ? MenuFlagChecked : 0), MenuCmdToggleFullscreen, "フルスクリーン (F)");
            if (HasBbs)
            {
                _ = AppendMenuW(menu, MenuFlagString | (BbsCommentOverlayEnabled ? MenuFlagChecked : 0), MenuCmdToggleBbsCommentOverlay, "新着コメントを映像上に表示");
                _ = AppendMenuW(menu, MenuFlagString | (BbsSidePanelEnabled ? MenuFlagChecked : 0), MenuCmdToggleBbsSidePanel, "掲示板を横に常に表示 (C)");
            }
            _ = AppendMenuW(menu, MenuFlagSeparator, 0, string.Empty);
            AppendScreenshotSubmenu(menu);
            if (SupportsClipExport)
            {
                double? clipStart;
                double? clipEnd;
                bool exporting;
                lock (_timeshiftSync)
                {
                    clipStart = _clipStartSeconds;
                    clipEnd = _clipEndSeconds;
                    exporting = _clipExportInProgress;
                }

                var clipMenu = CreatePopupMenu();
                if (clipMenu != 0)
                {
                    var startLabel = clipStart is { } s
                        ? $"開始点を現在位置に設定 (I) [現在: {FormatTimeshiftClock(s)}]"
                        : "開始点を現在位置に設定 (I)";
                    var endLabel = clipEnd is { } e
                        ? $"終了点を現在位置に設定 (O) [現在: {FormatTimeshiftClock(e)}]"
                        : "終了点を現在位置に設定 (O)";
                    var hasValidRange = clipStart is { } cs && clipEnd is { } ce && ce > cs;
                    var exportLabel = exporting
                        ? "クリップ書き出し中…"
                        : "選択区間を無劣化 MP4 で書き出し (E)";

                    _ = AppendMenuW(clipMenu, MenuFlagString, MenuCmdClipSetStart, startLabel);
                    _ = AppendMenuW(clipMenu, MenuFlagString, MenuCmdClipSetEnd, endLabel);
                    _ = AppendMenuW(clipMenu, MenuFlagSeparator, 0, string.Empty);
                    _ = AppendMenuW(
                        clipMenu,
                        MenuFlagString | (hasValidRange && !exporting ? 0 : MenuFlagGrayed),
                        MenuCmdClipExport,
                        exportLabel);
                    _ = AppendMenuW(
                        clipMenu,
                        MenuFlagString | (clipStart is not null || clipEnd is not null ? 0 : MenuFlagGrayed),
                        MenuCmdClipClear,
                        "選択区間をクリア (X)");
                    _ = AppendMenuW(clipMenu, MenuFlagSeparator, 0, string.Empty);
                    _ = AppendMenuW(
                        clipMenu,
                        MenuFlagString | (!string.IsNullOrWhiteSpace(_options.ClipOutputDirectory) ? 0 : MenuFlagGrayed),
                        MenuCmdClipOpenFolder,
                        "クリップ保存先フォルダを開く");
                    _ = AppendMenuW(menu, MenuFlagPopup, (nuint)clipMenu, "クリップ切り出し (無劣化 MP4)");
                }
            }

            _ = AppendMenuW(menu, MenuFlagSeparator, 0, string.Empty);

            var adjustMenu = CreatePopupMenu();
            if (adjustMenu != 0)
            {
                _ = AppendMenuW(adjustMenu, MenuFlagString, MenuCmdBrightUp, $"明るさ +10 (現在 {_videoAdjustment.Brightness:+0;-0;0})");
                _ = AppendMenuW(adjustMenu, MenuFlagString, MenuCmdBrightDown, "明るさ -10");
                _ = AppendMenuW(adjustMenu, MenuFlagSeparator, 0, string.Empty);
                _ = AppendMenuW(adjustMenu, MenuFlagString, MenuCmdContrastUp, $"コントラスト +10 (現在 {_videoAdjustment.Contrast:+0;-0;0})");
                _ = AppendMenuW(adjustMenu, MenuFlagString, MenuCmdContrastDown, "コントラスト -10");
                _ = AppendMenuW(adjustMenu, MenuFlagSeparator, 0, string.Empty);
                _ = AppendMenuW(adjustMenu, MenuFlagString, MenuCmdSatUp, $"彩度 +10 (現在 {_videoAdjustment.Saturation:+0;-0;0})");
                _ = AppendMenuW(adjustMenu, MenuFlagString, MenuCmdSatDown, "彩度 -10");
                _ = AppendMenuW(adjustMenu, MenuFlagSeparator, 0, string.Empty);
                _ = AppendMenuW(adjustMenu, MenuFlagString, MenuCmdGammaUp, $"ガンマ +10 (現在 {_videoAdjustment.Gamma:+0;-0;0})");
                _ = AppendMenuW(adjustMenu, MenuFlagString, MenuCmdGammaDown, "ガンマ -10");
                _ = AppendMenuW(adjustMenu, MenuFlagSeparator, 0, string.Empty);
                _ = AppendMenuW(adjustMenu, MenuFlagString, MenuCmdVideoAdjustReset, "映像調整をリセット");
                _ = AppendMenuW(menu, MenuFlagPopup, (nuint)adjustMenu, "映像調整");
            }

            _ = AppendMenuW(menu, MenuFlagSeparator, 0, string.Empty);

            LibMpvAudioDevice[] audioDevices = [];
            var volumeMenu = CreatePopupMenu();
            if (volumeMenu != 0)
            {
                var currentAudio = _audio.Current;
                _ = AppendMenuW(volumeMenu, MenuFlagString, MenuCmdVolumeUp, "音量を上げる +5% (↑)");
                _ = AppendMenuW(volumeMenu, MenuFlagString, MenuCmdVolumeDown, "音量を下げる -5% (↓)");
                _ = AppendMenuW(volumeMenu, MenuFlagSeparator, 0, string.Empty);
                for (var i = 0; i < VolumePresets.Length; i++)
                {
                    var preset = VolumePresets[i];
                    var flags = MenuFlagString | (!currentAudio.Muted && currentAudio.Volume == preset ? MenuFlagChecked : 0);
                    _ = AppendMenuW(volumeMenu, flags, MenuCmdVolumePresetBase + (uint)i, $"{preset}%");
                }

                if (AudioDevicesProvider?.Invoke() is { Devices.Count: > 0 } audioDeviceState)
                {
                    audioDevices = audioDeviceState.Devices.Take(MaxAudioDeviceMenuItems).ToArray();
                    var deviceMenu = CreatePopupMenu();
                    if (deviceMenu != 0)
                    {
                        for (var i = 0; i < audioDevices.Length; i++)
                        {
                            var device = audioDevices[i];
                            var label = string.Equals(device.Name, "auto", StringComparison.Ordinal)
                                ? "自動選択"
                                : device.Description;
                            var isCurrent = string.Equals(audioDeviceState.CurrentDevice, device.Name, StringComparison.Ordinal);
                            var flags = MenuFlagString | (isCurrent ? MenuFlagChecked : 0);
                            _ = AppendMenuW(deviceMenu, flags, MenuCmdAudioDeviceBase + (uint)i, label);
                        }

                        _ = AppendMenuW(volumeMenu, MenuFlagSeparator, 0, string.Empty);
                        _ = AppendMenuW(volumeMenu, MenuFlagPopup, (nuint)deviceMenu, "音声出力先");
                    }
                }

                _ = AppendMenuW(volumeMenu, MenuFlagSeparator, 0, string.Empty);

                var loudnessMenu = CreatePopupMenu();
                if (loudnessMenu != 0)
                {
                    var currentLoudness = LoudnessNormalization;
                    for (var i = 0; i < LoudnessNormalizationModes.Length; i++)
                    {
                        var mode = LoudnessNormalizationModes[i];
                        var label = mode switch
                        {
                            LibMpvLoudnessNormalizationMode.Standard => "標準（おすすめ）",
                            LibMpvLoudnessNormalizationMode.Strong => "強め（音量差大・深夜向け）",
                            _ => "オフ",
                        };
                        var flags = MenuFlagString | (currentLoudness == mode ? MenuFlagChecked : 0);
                        _ = AppendMenuW(loudnessMenu, flags, MenuCmdLoudnessNormBase + (uint)i, label);
                    }

                    _ = AppendMenuW(volumeMenu, MenuFlagPopup, (nuint)loudnessMenu, "リアルタイム音量自動調整 (N)");
                }

                _ = AppendMenuW(
                    volumeMenu,
                    MenuFlagString | (_perChannelVolumeEnabled ? MenuFlagChecked : 0),
                    MenuCmdTogglePerChannelVolume,
                    "チャンネル別に音量を記憶");

                if (_channelVolumeKey is not null)
                {
                    _ = AppendMenuW(
                        volumeMenu,
                        MenuFlagString | (_hasRememberedChannelVolume ? 0 : MenuFlagGrayed),
                        MenuCmdResetChannelVolume,
                        "このチャンネルの音量記憶を解除");
                }

                var rememberedCount = RememberedChannelVolumeCountProvider?.Invoke() ?? WindowState.RememberedChannelVolumeCount;
                if (rememberedCount > 0)
                {
                    var clearLabel = string.Create(
                        System.Globalization.CultureInfo.InvariantCulture,
                        $"すべてのチャンネル音量記憶をクリア ({rememberedCount}件)");
                    _ = AppendMenuW(volumeMenu, MenuFlagString, MenuCmdClearAllChannelVolumes, clearLabel);
                }

                _ = AppendMenuW(volumeMenu, MenuFlagSeparator, 0, string.Empty);
                AppendAudioDelaySubmenu(volumeMenu);
                _ = AppendMenuW(
                    volumeMenu,
                    MenuFlagString | (LibMpvExclusiveAudioFocusCoordinator.Shared.IsEnabled ? MenuFlagChecked : 0),
                    MenuCmdToggleExclusiveAudioFocus,
                    "アクティブ窓以外を自動ミュート");
                _ = AppendMenuW(volumeMenu, MenuFlagString | (currentAudio.Muted ? MenuFlagChecked : 0), MenuCmdToggleMute, "ミュート (M)");
                _ = AppendMenuW(menu, MenuFlagPopup, (nuint)volumeMenu, $"音量 ({currentAudio.FormatVolumeLabel()})");
            }

            var gestureMenu = CreatePopupMenu();
            if (gestureMenu != 0)
            {
                _ = AppendMenuW(
                    gestureMenu,
                    MenuFlagString | (_mouseGesturesEnabled ? MenuFlagChecked : 0),
                    MenuCmdToggleMouseGestures,
                    "右ドラッグ ジェスチャーを有効化");
                _ = AppendMenuW(gestureMenu, MenuFlagSeparator, 0, string.Empty);

                var rightWheelMenu = CreatePopupMenu();
                if (rightWheelMenu != 0)
                {
                    var rightWheelOptions = LibMpvMouseGestureCatalog.RightWheelOptions;
                    for (var i = 0; i < rightWheelOptions.Count; i++)
                    {
                        var option = rightWheelOptions[i];
                        var flags = MenuFlagString | (_rightWheelAction == option ? MenuFlagChecked : 0);
                        _ = AppendMenuW(
                            rightWheelMenu,
                            flags,
                            MenuCmdRightWheelBase + (uint)i,
                            LibMpvMouseGestureCatalog.GetRightWheelLabel(option));
                    }

                    _ = AppendMenuW(gestureMenu, MenuFlagPopup, (nuint)rightWheelMenu, "右クリック + ホイール");
                }

                var middleClickMenu = CreatePopupMenu();
                if (middleClickMenu != 0)
                {
                    var middleOptions = LibMpvMouseGestureCatalog.MiddleClickOptions;
                    for (var i = 0; i < middleOptions.Count; i++)
                    {
                        var option = middleOptions[i];
                        var flags = MenuFlagString | (_middleClickAction == option ? MenuFlagChecked : 0);
                        _ = AppendMenuW(
                            middleClickMenu,
                            flags,
                            MenuCmdMiddleClickBase + (uint)i,
                            LibMpvMouseGestureCatalog.GetActionLabel(option));
                    }

                    _ = AppendMenuW(gestureMenu, MenuFlagPopup, (nuint)middleClickMenu, "ミドルクリック");
                }

                _ = AppendMenuW(gestureMenu, MenuFlagSeparator, 0, string.Empty);
                _ = AppendMenuW(gestureMenu, MenuFlagString, MenuCmdShowGestureGuide, "ジェスチャー一覧を表示…");
                _ = AppendMenuW(menu, MenuFlagPopup, (nuint)gestureMenu, "マウスジェスチャー");
            }

            var contactUrl = NormalizeExternalWebUrl(
                _options.BbsSession?.Snapshot.Target.ThreadUrl
                ?? _options.BbsSession?.Snapshot.Target.BoardUrl
                ?? _options.ContactUrl);
            if (!string.IsNullOrWhiteSpace(contactUrl))
            {
                _ = AppendMenuW(menu, MenuFlagSeparator, 0, string.Empty);
                _ = AppendMenuW(menu, MenuFlagString, MenuCmdOpenBrowser, "コンタクトURLをブラウザで開く");
            }

            if (!GetCursorPos(out var cursor))
            {
                return;
            }

            var selected = TrackPopupMenuEx(menu, TrackPopupReturnCmd, cursor.X, cursor.Y, window, 0);
            if (selected >= MenuCmdSpeedBase &&
                selected < MenuCmdSpeedBase + (uint)LibMpvPlaybackClient.SpeedPresets.Length)
            {
                var speed = LibMpvPlaybackClient.SpeedPresets[(int)(selected - MenuCmdSpeedBase)];
                ApplyPlaybackSpeed(speed, forceNotify: true);
                return;
            }

            if (selected >= MenuCmdScaleBase &&
                selected < MenuCmdScaleBase + (uint)LibMpvPlaybackWindowState.ScalePresets.Length)
            {
                var scalePercent = LibMpvPlaybackWindowState.ScalePresets[(int)(selected - MenuCmdScaleBase)];
                ApplyVideoScale(window, scalePercent);
                return;
            }

            if (selected >= MenuCmdVolumePresetBase &&
                selected < MenuCmdVolumePresetBase + (uint)VolumePresets.Length)
            {
                var presetVolume = VolumePresets[(int)(selected - MenuCmdVolumePresetBase)];
                if (_audio.SetVolume(presetVolume))
                {
                    SyncControls();
                }
                return;
            }

            if (selected >= MenuCmdAudioDeviceBase &&
                selected < MenuCmdAudioDeviceBase + (uint)audioDevices.Length)
            {
                AudioDeviceSelected?.Invoke(audioDevices[(int)(selected - MenuCmdAudioDeviceBase)].Name);
                return;
            }

            if (selected >= MenuCmdRightWheelBase &&
                selected < MenuCmdRightWheelBase + (uint)LibMpvMouseGestureCatalog.RightWheelOptions.Count)
            {
                _rightWheelAction = LibMpvMouseGestureCatalog.RightWheelOptions[(int)(selected - MenuCmdRightWheelBase)];
                UpdateSavedWindowState(s => s with { RightWheelAction = _rightWheelAction });
                OsdMessageRequested?.Invoke($"右クリック+ホイール: {LibMpvMouseGestureCatalog.GetRightWheelLabel(_rightWheelAction)}", 1500);
                return;
            }

            if (selected >= MenuCmdMiddleClickBase &&
                selected < MenuCmdMiddleClickBase + (uint)LibMpvMouseGestureCatalog.MiddleClickOptions.Count)
            {
                _middleClickAction = LibMpvMouseGestureCatalog.MiddleClickOptions[(int)(selected - MenuCmdMiddleClickBase)];
                UpdateSavedWindowState(s => s with { MiddleClickAction = _middleClickAction });
                OsdMessageRequested?.Invoke($"ミドルクリック: {LibMpvMouseGestureCatalog.GetActionLabel(_middleClickAction)}", 1500);
                return;
            }

            if (selected >= MenuCmdLoudnessNormBase &&
                selected < MenuCmdLoudnessNormBase + (uint)LoudnessNormalizationModes.Length)
            {
                var mode = LoudnessNormalizationModes[(int)(selected - MenuCmdLoudnessNormBase)];
                ApplyLoudnessNormalization(window, mode);
                return;
            }

            if (TryHandleVideoControlsCommand(window, selected))
            {
                return;
            }

            switch (selected)
            {
                case MenuCmdToggleMouseGestures:
                    _mouseGesturesEnabled = !_mouseGesturesEnabled;
                    UpdateSavedWindowState(s => s with { MouseGesturesEnabled = _mouseGesturesEnabled });
                    OsdMessageRequested?.Invoke(_mouseGesturesEnabled ? "マウスジェスチャー: 有効" : "マウスジェスチャー: 無効", 1500);
                    break;
                case MenuCmdShowGestureGuide:
                    _ = MessageBoxW(
                        window,
                        LibMpvMouseGestureCatalog.FormatHelpText(
                            _mouseGesturesEnabled,
                            _rightWheelAction,
                            _middleClickAction,
                            _mouseGestureBindings),
                        "マウスジェスチャー一覧",
                        0x40);
                    break;
                case MenuCmdTogglePause:
                    TogglePause();
                    break;
                case MenuCmdReload:
                    RequestReload();
                    break;
                case MenuCmdSeekBack30:
                    SeekRequested?.Invoke(-30.0);
                    break;
                case MenuCmdSeekBack5:
                    SeekRequested?.Invoke(-5.0);
                    break;
                case MenuCmdSeekForward5:
                    SeekRequested?.Invoke(5.0);
                    break;
                case MenuCmdSeekForward30:
                    SeekRequested?.Invoke(30.0);
                    break;
                case MenuCmdSeekToStart:
                    SeekToStartRequested?.Invoke();
                    break;
                case MenuCmdJumpToLive:
                    JumpToLiveRequested?.Invoke();
                    break;
                case MenuCmdVolumeUp:
                    if (_audio.AdjustVolume(LibMpvPlaybackAudioState.VolumeStep))
                    {
                        SyncControls();
                    }
                    break;
                case MenuCmdVolumeDown:
                    if (_audio.AdjustVolume(-LibMpvPlaybackAudioState.VolumeStep))
                    {
                        SyncControls();
                    }
                    break;
                case MenuCmdToggleAutoResize100:
                    _autoResizeTo100PercentOnStart = !_autoResizeTo100PercentOnStart;
                    UpdateSavedWindowState(s => s with { AutoResizeTo100PercentOnStart = _autoResizeTo100PercentOnStart });
                    break;
                case MenuCmdToggleAlwaysOnTop:
                    ToggleAlwaysOnTop(window);
                    break;
                case MenuCmdToggleBbsCommentOverlay:
                    ToggleBbsCommentOverlay();
                    break;
                case MenuCmdToggleBbsSidePanel:
                    ToggleBbsSidePanel(window);
                    break;
                case MenuCmdToggleBorderless:
                    ToggleBorderless(window);
                    break;
                case MenuCmdToggleMiniPlayer:
                    ToggleMiniPlayer(window);
                    break;
                case MenuCmdToggleFullscreen:
                    ToggleFullscreen(window);
                    break;
                case MenuCmdScreenshot:
                    ScreenshotRequested?.Invoke();
                    break;
                case MenuCmdOpenScreenshotFolder:
                    OpenConfiguredScreenshotFolder();
                    break;
                case MenuCmdClipSetStart:
                    if (SupportsClipExport)
                    {
                        SetClipStartAtCurrentPosition(window);
                    }
                    break;
                case MenuCmdClipSetEnd:
                    if (SupportsClipExport)
                    {
                        SetClipEndAtCurrentPosition(window);
                    }
                    break;
                case MenuCmdClipExport:
                    if (SupportsClipExport)
                    {
                        RequestClipExport(window);
                    }
                    break;
                case MenuCmdClipClear:
                    if (SupportsClipExport)
                    {
                        ClearClipSelection(window);
                    }
                    break;
                case MenuCmdClipOpenFolder:
                    if (SupportsClipExport)
                    {
                        OpenClipOutputFolder();
                    }
                    break;
                case MenuCmdBrightUp:
                    ApplyVideoAdjustment(_videoAdjustment with { Brightness = _videoAdjustment.Brightness + LibMpvVideoAdjustment.Step }, "明るさ");
                    break;
                case MenuCmdBrightDown:
                    ApplyVideoAdjustment(_videoAdjustment with { Brightness = _videoAdjustment.Brightness - LibMpvVideoAdjustment.Step }, "明るさ");
                    break;
                case MenuCmdContrastUp:
                    ApplyVideoAdjustment(_videoAdjustment with { Contrast = _videoAdjustment.Contrast + LibMpvVideoAdjustment.Step }, "コントラスト");
                    break;
                case MenuCmdContrastDown:
                    ApplyVideoAdjustment(_videoAdjustment with { Contrast = _videoAdjustment.Contrast - LibMpvVideoAdjustment.Step }, "コントラスト");
                    break;
                case MenuCmdSatUp:
                    ApplyVideoAdjustment(_videoAdjustment with { Saturation = _videoAdjustment.Saturation + LibMpvVideoAdjustment.Step }, "彩度");
                    break;
                case MenuCmdSatDown:
                    ApplyVideoAdjustment(_videoAdjustment with { Saturation = _videoAdjustment.Saturation - LibMpvVideoAdjustment.Step }, "彩度");
                    break;
                case MenuCmdGammaUp:
                    ApplyVideoAdjustment(_videoAdjustment with { Gamma = _videoAdjustment.Gamma + LibMpvVideoAdjustment.Step }, "ガンマ");
                    break;
                case MenuCmdGammaDown:
                    ApplyVideoAdjustment(_videoAdjustment with { Gamma = _videoAdjustment.Gamma - LibMpvVideoAdjustment.Step }, "ガンマ");
                    break;
                case MenuCmdVideoAdjustReset:
                    ApplyVideoAdjustment(LibMpvVideoAdjustment.Default, "映像調整をリセット");
                    break;
                case MenuCmdResizeSmall:
                    ResizeVideoArea(window, 640, 360);
                    break;
                case MenuCmdResizeMedium:
                    ResizeVideoArea(window, 960, 540);
                    break;
                case MenuCmdResizeHd:
                    ResizeVideoArea(window, 1280, 720);
                    break;
                case MenuCmdResizeLarge:
                    ResizeVideoArea(window, 1600, 900);
                    break;
                case MenuCmdToggleMute:
                    if (_audio.ToggleMute())
                    {
                        SyncControls();
                    }

                    break;
                case MenuCmdTogglePerChannelVolume:
                    _perChannelVolumeEnabled = !_perChannelVolumeEnabled;
                    UpdateSavedWindowState(s => s with { PerChannelVolumeEnabled = _perChannelVolumeEnabled });
                    OsdMessageRequested?.Invoke(
                        _perChannelVolumeEnabled ? "チャンネル別音量記憶: 有効" : "チャンネル別音量記憶: 無効",
                        1500);
                    break;
                case MenuCmdResetChannelVolume:
                    if (_channelVolumeKey is not null && _hasRememberedChannelVolume)
                    {
                        _hasRememberedChannelVolume = false;
                        UpdateSavedWindowState(s => s.WithoutChannelVolume(_channelVolumeKey));
                        OsdMessageRequested?.Invoke("このチャンネルの音量記憶を解除しました", 1500);
                    }
                    break;
                case MenuCmdClearAllChannelVolumes:
                    _hasRememberedChannelVolume = false;
                    UpdateSavedWindowState(static s => s.WithoutAllChannelVolumes());
                    OsdMessageRequested?.Invoke("すべてのチャンネル音量記憶をクリアしました", 1500);
                    break;
                case MenuCmdOpenBrowser when !string.IsNullOrWhiteSpace(contactUrl):
                    try
                    {
                        _ = Process.Start(new ProcessStartInfo(contactUrl) { UseShellExecute = true });
                    }
                    catch
                    {
                    }

                    break;
            }
        }
        finally
        {
            _ = DestroyMenu(menu);
        }
    }

    private void ApplyVideoScale(nint window, int scalePercent)
    {
        var nativeW = Volatile.Read(ref _nativeVideoWidth);
        var nativeH = Volatile.Read(ref _nativeVideoHeight);
        var (width, height) = LibMpvPlaybackWindowState.ScaleVideoSize(nativeW, nativeH, scalePercent);
        _userResized = true;
        ResizeVideoArea(window, width, height);
    }

    private void ExecuteGestureSequence(nint window, string sequence)
    {
        var action = LibMpvMouseGestureCatalog.ResolveAction(sequence, _mouseGestureBindings);
        if (action == LibMpvMouseGestureAction.None)
        {
            var arrows = LibMpvMouseGestureCatalog.FormatArrows(sequence);
            if (!string.IsNullOrEmpty(arrows))
            {
                OsdMessageRequested?.Invoke($"未割り当てジェスチャー: {arrows}", 1200);
            }

            return;
        }

        ExecuteMouseGestureAction(window, action);
    }

    private void ExecuteMouseGestureAction(nint window, LibMpvMouseGestureAction action)
    {
        switch (action)
        {
            case LibMpvMouseGestureAction.VolumeUp:
                if (_audio.AdjustVolume(LibMpvPlaybackAudioState.VolumeStep * 2))
                {
                    SyncControls();
                }

                OsdMessageRequested?.Invoke($"音量: {_audio.Current.FormatVolumeLabel()}", 1200);
                break;

            case LibMpvMouseGestureAction.VolumeDown:
                if (_audio.AdjustVolume(-(LibMpvPlaybackAudioState.VolumeStep * 2)))
                {
                    SyncControls();
                }

                OsdMessageRequested?.Invoke($"音量: {_audio.Current.FormatVolumeLabel()}", 1200);
                break;

            case LibMpvMouseGestureAction.ToggleMute:
                if (_audio.ToggleMute())
                {
                    SyncControls();
                }

                OsdMessageRequested?.Invoke(_audio.Current.Muted ? "ミュート: ON" : $"ミュート: OFF ({_audio.Current.Volume}%)", 1200);
                break;

            case LibMpvMouseGestureAction.SeekBack5:
                SeekRequested?.Invoke(-5.0);
                break;

            case LibMpvMouseGestureAction.SeekForward5:
                SeekRequested?.Invoke(5.0);
                break;

            case LibMpvMouseGestureAction.TogglePause:
                TogglePause();
                break;

            case LibMpvMouseGestureAction.Reload:
                RequestReload();
                break;

            case LibMpvMouseGestureAction.ToggleFullscreen:
                ToggleFullscreen(window);
                OsdMessageRequested?.Invoke(_fullscreen ? "フルスクリーン: ON" : "フルスクリーン: OFF", 1200);
                break;

            case LibMpvMouseGestureAction.ToggleBorderless:
                ToggleBorderless(window);
                OsdMessageRequested?.Invoke(_borderless ? "枠なし表示: ON" : "枠なし表示: OFF", 1200);
                break;

            case LibMpvMouseGestureAction.ToggleMiniPlayer:
                ToggleMiniPlayer(window);
                break;

            case LibMpvMouseGestureAction.ToggleAlwaysOnTop:
                ToggleAlwaysOnTop(window);
                OsdMessageRequested?.Invoke(_alwaysOnTop ? "最前面に固定: ON" : "最前面に固定: OFF", 1200);
                break;

            case LibMpvMouseGestureAction.Screenshot:
                ScreenshotRequested?.Invoke();
                break;

            case LibMpvMouseGestureAction.Scale100:
                ApplyVideoScale(window, 100);
                OsdMessageRequested?.Invoke("倍率: 100%", 1200);
                break;

            case LibMpvMouseGestureAction.Minimize:
                HideCaptionOverlay();
                HideBbsPopup();
                _ = ShowWindow(window, ShowWindowMinimize);
                break;

            case LibMpvMouseGestureAction.Close:
                HideCaptionOverlay();
                _ = PostMessageW(window, WindowMessageClose, 0, 0);
                break;

            case LibMpvMouseGestureAction.FocusBbsInput:
                if (HasBbs && _bbsInputEdit != 0)
                {
                    _ = SetFocus(_bbsInputEdit);
                    OsdMessageRequested?.Invoke("BBS 書き込み欄", 1000);
                }

                break;
        }
    }

    private void HandleRightWheel(nint window, short wheelDelta)
    {
        var notches = wheelDelta / 120;
        if (notches == 0)
        {
            notches = wheelDelta > 0 ? 1 : -1;
        }

        switch (_rightWheelAction)
        {
            case LibMpvRightWheelAction.WindowScale:
                if (_fullscreen || _borderlessMaximized || !GetClientRect(window, out var client))
                {
                    return;
                }

                var currentW = Math.Max(LibMpvPlaybackWindowState.MinVideoWidth, (client.Right - client.Left) - EffectiveSidePanelTotalWidth);
                var currentH = Math.Max(LibMpvPlaybackWindowState.MinVideoHeight, (client.Bottom - client.Top) - BottomBarsHeight);
                var nativeW = Volatile.Read(ref _nativeVideoWidth);
                var nativeH = Volatile.Read(ref _nativeVideoHeight);
                var (nextW, nextH) = LibMpvPlaybackWindowState.StepVideoSize(currentW, currentH, nativeW, nativeH, notches);
                _userResized = true;
                ResizeVideoArea(window, nextW, nextH);
                OsdMessageRequested?.Invoke($"ウィンドウサイズ: {nextW}×{nextH}", 1000);
                break;

            case LibMpvRightWheelAction.Seek:
                SeekRequested?.Invoke(notches * 5.0);
                break;

            case LibMpvRightWheelAction.Volume:
                if (_audio.ApplyWheelDelta(wheelDelta))
                {
                    SyncControls();
                }

                OsdMessageRequested?.Invoke($"音量: {_audio.Current.FormatVolumeLabel()}", 1000);
                break;
        }
    }

    private void TryApplyInitialAutoScale(nint window)
    {
        if (!_autoResizeTo100PercentOnStart || _appliedInitialAutoResize || _userResized || _fullscreen || _miniPlayer || _borderlessMaximized)
        {
            return;
        }

        var nativeW = Volatile.Read(ref _nativeVideoWidth);
        var nativeH = Volatile.Read(ref _nativeVideoHeight);
        if (nativeW <= 0 || nativeH <= 0)
        {
            return;
        }

        _appliedInitialAutoResize = true;
        var (width, height) = LibMpvPlaybackWindowState.ScaleVideoSize(nativeW, nativeH, 100);
        ResizeVideoArea(window, width, height);
    }

    private void ApplyVideoAdjustment(LibMpvVideoAdjustment next, string label)
    {
        _videoAdjustment = next.Clamped();
        var summary = _videoAdjustment.IsDefault
            ? "映像調整をリセット"
            : $"{label}: 明るさ{_videoAdjustment.Brightness:+0;-0;0} / コントラスト{_videoAdjustment.Contrast:+0;-0;0} / 彩度{_videoAdjustment.Saturation:+0;-0;0} / ガンマ{_videoAdjustment.Gamma:+0;-0;0}";
        VideoAdjustmentChanged?.Invoke(_videoAdjustment, summary);
    }

    internal static string? NormalizeExternalWebUrl(string? value)
    {
        const int maximumCharacters = 2048;
        if (string.IsNullOrWhiteSpace(value) ||
            value.Length > maximumCharacters ||
            value.Any(char.IsControl) ||
            value.Contains('\\'))
        {
            return null;
        }

        var text = value.Trim();
        if (text.Any(char.IsWhiteSpace) ||
            !Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") ||
            string.IsNullOrEmpty(uri.Host) ||
            uri.UserInfo.Length != 0 ||
            uri.AbsoluteUri.Length > maximumCharacters ||
            Uri.UnescapeDataString(text).Any(char.IsControl))
        {
            return null;
        }

        return uri.AbsoluteUri;
    }

    private static void OpenScreenshotFolder()
    {
        try
        {
            var directory = LibMpvScreenshotPaths.ResolveDefaultDirectory();
            Directory.CreateDirectory(directory);
            _ = Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
        }
        catch
        {
        }
    }
}
