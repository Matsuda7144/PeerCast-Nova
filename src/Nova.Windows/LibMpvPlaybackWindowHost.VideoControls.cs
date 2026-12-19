using System.Diagnostics;
using static PeerCast.Nova.Windows.Win32WindowNativeMethods;

namespace PeerCast.Nova.Windows;

internal sealed partial class LibMpvPlaybackWindowHost
{
    private static readonly LibMpvAspectRatioMode[] AspectRatioModes =
    [
        LibMpvAspectRatioMode.Auto,
        LibMpvAspectRatioMode.Ratio16x9,
        LibMpvAspectRatioMode.Ratio4x3,
        LibMpvAspectRatioMode.Ratio21x9,
        LibMpvAspectRatioMode.Ratio1x1,
    ];

    private void AppendVideoDisplaySubmenu(nint menu)
    {
        var displayMenu = CreatePopupMenu();
        if (displayMenu == 0)
        {
            return;
        }

        var transform = _videoTransform.Clamped();
        var aspectMenu = CreatePopupMenu();
        if (aspectMenu != 0)
        {
            for (var i = 0; i < AspectRatioModes.Length; i++)
            {
                var mode = AspectRatioModes[i];
                var candidate = new LibMpvVideoTransform(mode);
                var flags = MenuFlagString | (transform.AspectRatio == mode ? MenuFlagChecked : 0);
                _ = AppendMenuW(aspectMenu, flags, MenuCmdAspectRatioBase + (uint)i, candidate.FormatAspectRatioLabel());
            }

            _ = AppendMenuW(displayMenu, MenuFlagPopup, (nuint)aspectMenu, $"アスペクト比 (G) [{transform.FormatAspectRatioLabel()}]");
        }

        _ = AppendMenuW(
            displayMenu,
            MenuFlagString | (transform.CropBlackBars ? MenuFlagChecked : 0),
            MenuCmdToggleCropBlackBars,
            "黒帯カット (クロップ) (K)");
        _ = AppendMenuW(displayMenu, MenuFlagSeparator, 0, string.Empty);
        _ = AppendMenuW(displayMenu, MenuFlagString, MenuCmdZoomIn, $"ズーム拡大 + (Z) [現在 {transform.FormatZoomPercent()}]");
        _ = AppendMenuW(displayMenu, MenuFlagString, MenuCmdZoomOut, "ズーム縮小 - (Shift+Z)");
        _ = AppendMenuW(
            displayMenu,
            MenuFlagString | (transform.IsDefault ? MenuFlagGrayed : 0),
            MenuCmdVideoTransformReset,
            "映像表示をリセット (0)");
        _ = AppendMenuW(displayMenu, MenuFlagSeparator, 0, string.Empty);

        var hwdecMenu = CreatePopupMenu();
        if (hwdecMenu != 0)
        {
            var currentHwdec = HardwareDecodeMode;
            var allModes = LibMpvHardwareDecodeModes.All;
            for (var i = 0; i < allModes.Length; i++)
            {
                var mode = allModes[i];
                var flags = MenuFlagString | (currentHwdec == mode ? MenuFlagChecked : 0);
                _ = AppendMenuW(hwdecMenu, flags, MenuCmdHwdecBase + (uint)i, LibMpvHardwareDecodeModes.FormatLabel(mode));
            }

            _ = AppendMenuW(displayMenu, MenuFlagPopup, (nuint)hwdecMenu, "ハードウェアデコード");
        }

        _ = AppendMenuW(menu, MenuFlagPopup, (nuint)displayMenu, "映像表示");
    }

    private void AppendScreenshotSubmenu(nint menu)
    {
        var screenshotMenu = CreatePopupMenu();
        if (screenshotMenu == 0)
        {
            return;
        }

        var hasCustomDirectory = !string.IsNullOrEmpty(ScreenshotOutputDirectory);
        _ = AppendMenuW(screenshotMenu, MenuFlagString, MenuCmdScreenshot, "ファイルに保存 (S)");
        _ = AppendMenuW(screenshotMenu, MenuFlagString, MenuCmdScreenshotCopyClipboard, "クリップボードにコピー (Shift+S)");
        _ = AppendMenuW(screenshotMenu, MenuFlagSeparator, 0, string.Empty);
        _ = AppendMenuW(screenshotMenu, MenuFlagString, MenuCmdChangeScreenshotFolder, "保存先フォルダを変更…");
        _ = AppendMenuW(
            screenshotMenu,
            MenuFlagString | (hasCustomDirectory ? 0 : MenuFlagGrayed),
            MenuCmdResetScreenshotFolder,
            "保存先を既定に戻す");
        _ = AppendMenuW(screenshotMenu, MenuFlagString, MenuCmdOpenScreenshotFolder, "保存先フォルダを開く");
        _ = AppendMenuW(menu, MenuFlagPopup, (nuint)screenshotMenu, "スナップショット");
    }

    private void AppendAudioDelaySubmenu(nint volumeMenu)
    {
        var delayMenu = CreatePopupMenu();
        if (delayMenu == 0)
        {
            return;
        }

        var currentLabel = LibMpvAudioDelay.FormatLabel(_audioDelaySeconds);
        _ = AppendMenuW(delayMenu, MenuFlagString, MenuCmdAudioDelayPlus, "音声を遅らせる +50ms (A)");
        _ = AppendMenuW(delayMenu, MenuFlagString, MenuCmdAudioDelayMinus, "音声を早める -50ms (Shift+A)");
        _ = AppendMenuW(delayMenu, MenuFlagSeparator, 0, string.Empty);
        _ = AppendMenuW(
            delayMenu,
            MenuFlagString | (Math.Abs(_audioDelaySeconds) < 0.001 ? MenuFlagGrayed : 0),
            MenuCmdAudioDelayReset,
            $"リセット (現在 {currentLabel})");
        _ = AppendMenuW(volumeMenu, MenuFlagPopup, (nuint)delayMenu, $"音ズレ補正 ({currentLabel})");
    }

    private bool TryHandleVideoControlsCommand(nint window, uint selected)
    {
        if (selected >= MenuCmdAspectRatioBase &&
            selected < MenuCmdAspectRatioBase + (uint)AspectRatioModes.Length)
        {
            var mode = AspectRatioModes[(int)(selected - MenuCmdAspectRatioBase)];
            ApplyVideoTransform(_videoTransform with { AspectRatio = mode }, $"アスペクト比: {new LibMpvVideoTransform(mode).FormatAspectRatioLabel()}");
            return true;
        }

        if (selected >= MenuCmdHwdecBase &&
            selected < MenuCmdHwdecBase + (uint)LibMpvHardwareDecodeModes.All.Length)
        {
            var mode = LibMpvHardwareDecodeModes.All[(int)(selected - MenuCmdHwdecBase)];
            ApplyHardwareDecodeMode(mode);
            return true;
        }

        switch (selected)
        {
            case MenuCmdAudioDelayPlus:
                AdjustAudioDelay(LibMpvAudioDelay.StepSeconds);
                return true;
            case MenuCmdAudioDelayMinus:
                AdjustAudioDelay(-LibMpvAudioDelay.StepSeconds);
                return true;
            case MenuCmdAudioDelayReset:
                SetAudioDelay(0.0);
                return true;
            case MenuCmdZoomIn:
                AdjustVideoZoom(LibMpvVideoTransform.ZoomStep);
                return true;
            case MenuCmdZoomOut:
                AdjustVideoZoom(-LibMpvVideoTransform.ZoomStep);
                return true;
            case MenuCmdToggleCropBlackBars:
                ToggleCropBlackBars();
                return true;
            case MenuCmdVideoTransformReset:
                ResetVideoTransform();
                return true;
            case MenuCmdScreenshotCopyClipboard:
                ScreenshotClipboardRequested?.Invoke();
                return true;
            case MenuCmdChangeScreenshotFolder:
                ChangeScreenshotFolder(window);
                return true;
            case MenuCmdResetScreenshotFolder:
                ResetScreenshotFolder();
                return true;
            case MenuCmdToggleExclusiveAudioFocus:
                ToggleExclusiveAudioFocus();
                return true;
            default:
                return false;
        }
    }

    private void AdjustAudioDelay(double deltaSeconds) =>
        SetAudioDelay(_audioDelaySeconds + deltaSeconds);

    private void SetAudioDelay(double seconds)
    {
        _audioDelaySeconds = LibMpvAudioDelay.Clamp(seconds);
        AudioDelayChanged?.Invoke(_audioDelaySeconds);
        OsdMessageRequested?.Invoke($"音ズレ補正: {LibMpvAudioDelay.FormatLabel(_audioDelaySeconds)}", 1500);
    }

    private void CycleAspectRatio()
    {
        var next = _videoTransform.CycleAspectRatio();
        ApplyVideoTransform(next, $"アスペクト比: {next.FormatAspectRatioLabel()}");
    }

    private void ToggleCropBlackBars()
    {
        var next = _videoTransform.Clamped() with { CropBlackBars = !_videoTransform.CropBlackBars };
        ApplyVideoTransform(next, next.CropBlackBars ? "黒帯カット: ON" : "黒帯カット: OFF");
    }

    private void AdjustVideoZoom(double delta)
    {
        var next = _videoTransform.Clamped() with { Zoom = _videoTransform.Zoom + delta };
        ApplyVideoTransform(next, $"ズーム: {next.FormatZoomPercent()}");
    }

    private void ResetVideoTransform()
    {
        ApplyVideoTransform(LibMpvVideoTransform.Default, "映像表示をリセット");
    }

    private void ApplyVideoTransform(LibMpvVideoTransform next, string summary)
    {
        _videoTransform = next.Clamped();
        VideoTransformChanged?.Invoke(_videoTransform, summary);
    }

    private void ApplyHardwareDecodeMode(LibMpvHardwareDecodeMode mode)
    {
        var normalized = LibMpvHardwareDecodeModes.Normalize(mode);
        Volatile.Write(ref _hardwareDecodeModeValue, (int)normalized);
        UpdateSavedWindowState(s => s with { HardwareDecodeMode = normalized });
        HardwareDecodeModeChanged?.Invoke(normalized);
    }

    private void ToggleExclusiveAudioFocus()
    {
        var next = !LibMpvExclusiveAudioFocusCoordinator.Shared.IsEnabled;
        _exclusiveAudioFocusEnabled = next;
        UpdateSavedWindowState(s => s with { ExclusiveAudioFocusEnabled = next });
        LibMpvExclusiveAudioFocusCoordinator.Shared.SetEnabled(next, _exclusiveFocusWindowId);
        OsdMessageRequested?.Invoke(
            next ? "アクティブ窓以外を自動ミュート: ON" : "アクティブ窓以外を自動ミュート: OFF",
            1800);
    }

    private void SetExclusiveAudioMuted(bool muted)
    {
        Volatile.Write(ref _exclusiveAudioMuted, muted);
        nint window;
        lock (_sync)
        {
            window = _window;
        }

        if (window != 0 && IsWindow(window))
        {
            _ = PostMessageW(window, WindowMessageExclusiveMuteChanged, muted ? 1u : 0u, 0);
        }

        EffectiveMuteChanged?.Invoke(EffectiveMuted);
    }

    private void ChangeScreenshotFolder(nint window)
    {
        var selected = BrowseForScreenshotFolder(window);
        if (selected is null)
        {
            return;
        }

        var normalized = LibMpvScreenshotPaths.NormalizeCustomDirectory(selected);
        if (normalized is null)
        {
            OsdMessageRequested?.Invoke("スナップショット保存先: 無効なパスは指定できません", 2500);
            return;
        }

        lock (_sync)
        {
            _screenshotOutputDirectory = normalized;
        }

        UpdateSavedWindowState(s => s with { ScreenshotOutputDirectory = normalized });
        OsdMessageRequested?.Invoke($"スナップショット保存先: {normalized}", 2500);
    }

    private void ResetScreenshotFolder()
    {
        lock (_sync)
        {
            _screenshotOutputDirectory = null;
        }

        UpdateSavedWindowState(s => s with { ScreenshotOutputDirectory = null });
        OsdMessageRequested?.Invoke("スナップショット保存先を既定に戻しました", 2000);
    }

    private void OpenConfiguredScreenshotFolder()
    {
        try
        {
            var directory = LibMpvScreenshotPaths.ResolveDirectory(ScreenshotOutputDirectory);
            Directory.CreateDirectory(directory);
            _ = Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private static string? BrowseForScreenshotFolder(nint ownerWindow)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        const uint browseReturnOnlyFileSystemDirs = 0x00000001;
        const uint browseNewDialogStyle = 0x00000040;
        var buffer = new char[1024];
        var info = new BrowseInfo
        {
            Owner = ownerWindow,
            Title = "スナップショットの保存先フォルダを選択してください",
            Flags = browseReturnOnlyFileSystemDirs | browseNewDialogStyle,
        };

        var pidl = SHBrowseForFolderW(ref info);
        if (pidl == 0)
        {
            return null;
        }

        try
        {
            if (!SHGetPathFromIDListW(pidl, buffer))
            {
                return null;
            }

            var length = Array.IndexOf(buffer, '\0');
            return length >= 0 ? new string(buffer, 0, length) : new string(buffer);
        }
        finally
        {
            CoTaskMemFree(pidl);
        }
    }
}
