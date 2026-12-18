namespace PeerCast.Nova.App;

internal readonly record struct GenesisGuiNextSettingsLayout(int Width, int Height)
{
    internal const int InputHeight = 24;
    private static GenesisGuiNextAppShellPlacement.WindowRectangle Box(int x, int y, int w, int h) => new(x, y, x + w, y + h);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle Title => Box(16, 12, Width - 32, 28);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle PlaybackTab => Box(16, 54, 72, 30);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle RecordingTab => Box(94, 54, 120, 30);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle NotificationsTab => Box(220, 54, 72, 30);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle ConnectionTab => Box(298, 54, 72, 30);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle YellowPagesTab => Box(376, 54, 56, 30);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle BackupTab => Box(438, 54, 116, 30);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle UpdateTab => Box(560, 54, 72, 30);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle AppearanceTab => Box(638, 54, 72, 30);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle AppearanceNotice => Box(32, 150, Width - 64, 36);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle ThemeDarkChoice => Box(32, 198, 168, 34);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle ThemeLightChoice => Box(212, 198, 168, 34);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle ThemeSystemChoice => Box(392, 198, 200, 34);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle AppearanceStatus => Box(32, 248, Width - 64, 40);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle Card => Box(16, 100, Width - 32, Height - 164);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle CardTitle => Box(32, 116, Width - 64, 24);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle UpdateNotice => Box(32, 150, Width - 64, 36);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle UpdateStatus => Box(32, 196, Width - 64, 44);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle CheckUpdates => Box(32, 250, 148, 30);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle InstallUpdate => Box(192, 250, 224, 30);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle OpenReleasePage => Box(428, 250, 176, 30);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle Back => Box(16, Height - 44, 108, 30);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle Cancel => Box(Width - 240, Height - 44, 108, 30);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle Save => Box(Width - 124, Height - 44, 108, 30);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle InternalPlayerChoice => Box(32, 150, 192, 30);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle ExternalPlayerChoice => Box(232, 150, 192, 30);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle LowLatencyPlayback => Box(448, 152, Width - 480, 26);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle ExternalPlayerArgsLabel => Box(436, 154, 60, 22);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle ExternalPlayerArgsInput => Box(500, 153, Width - 532, InputHeight);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle PathNotice(bool playback) => Box(32, playback ? 182 : 142, Width - 64, 40);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle PathRuntime(bool playback) => Box(32, playback ? 224 : 184, Width - 64, playback ? 20 : 18);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle PathSaved(bool playback) => Box(32, playback ? 246 : 203, Width - 64, 18);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle PathInput(bool playback) => Box(32, playback ? 266 : 223, Width - 172, InputHeight);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle Browse(bool playback)
    {
        var input = PathInput(playback);
        return Box(Width - 128, input.Top, 96, input.Height);
    }
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle TimeshiftRetentionLabel => Box(32, 253, 160, 20);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle TimeshiftRetentionInput => Box(196, 251, 56, InputHeight);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle TimeshiftMaxGbLabel => Box(264, 253, 152, 20);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle TimeshiftMaxGbInput => Box(420, 251, 56, InputHeight);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle TimeshiftSummaryLabel => Box(488, 253, Math.Max(40, Width - 520), 20);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle AutoRemuxToMp4Check => Box(32, 279, 364, 20);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle DeleteFlvAfterAutoRemuxCheck => Box(408, 279, Math.Max(40, Width - 440), 20);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle PathStatus(bool playback) => Box(32, playback ? 294 : 301, Width - 64, playback ? 22 : 18);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle Reset => Box(Width - 440, Height - 44, 188, 30);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle SetupLibMpv => Box(Width - 452, Height - 44, 200, 30);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle SoundTest => Box(Width - 176, Height - 44, 160, 30);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle NotificationSoundReset => Box(Width - 320, Height - 44, 136, 30);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle NotificationCheck(int index) => Box(32, 192 + index * 24, Width - 64, 22);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle NotificationSoundLabel => Box(32, 268, 104, 22);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle NotificationSoundPath => Box(140, 267, Width - 280, InputHeight);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle NotificationSoundBrowse => Box(Width - 128, 267, 96, InputHeight);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle NotificationStatus => Box(32, 296, Width - 64, 20);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle BackupNotice => Box(32, 144, Width - 64, 66);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle BackupSummary => Box(32, 214, Width - 64, 44);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle BackupExport => Box(32, 262, 180, 30);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle BackupRestore => Box(224, 262, 180, 30);
    internal static GenesisGuiNextAppShellPlacement.WindowRectangle BackupImportPeCaRecorder => Box(416, 262, 240, 30);
    internal GenesisGuiNextAppShellPlacement.WindowRectangle BackupStatus => Box(32, 296, Width - 64, Math.Max(22, Card.Bottom - 300));
}
