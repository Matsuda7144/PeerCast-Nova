using System.Globalization;
using System.Runtime.InteropServices;

using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

/// <summary>
/// バックアップ ZIP の保存／開くダイアログおよび復元確認メッセージボックスを提供する。
/// </summary>
internal static class NovaBackupFileDialog
{
    private const uint OverwritePrompt = 0x00000002;
    private const uint PathMustExist = 0x00000800;
    private const uint FileMustExist = 0x00001000;
    private const uint NoChangeDirectory = 0x00000008;
    private const uint MessageBoxYesNo = 0x00000004;
    private const uint MessageBoxIconWarning = 0x00000030;
    private const uint MessageBoxIconInformation = 0x00000040;
    private const uint MessageBoxDefButton2 = 0x00000100;
    private const int DialogResultYes = 6;
    private const string ZipFilter = "PeerCast Nova バックアップ (*.zip)\0*.zip\0すべてのファイル (*.*)\0*.*\0\0";

    internal readonly record struct BrowseResult(string? SelectedPath, bool Failed);

    internal delegate bool ShowFileDialog(ref GenesisGuiNextPlaybackSettingsWindow.OpenFileName dialog);

    internal static string CreateSuggestedBackupFileName() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"peercast-nova-backup-{DateTime.Now:yyyyMMdd-HHmmss}.zip");

    internal static BrowseResult BrowseForExportZip(nint owner, string? suggestedFileName = null) =>
        BrowseForExportZip(
            owner,
            suggestedFileName,
            GetSaveFileNameW,
            CommDlgExtendedError,
            Marshal.FreeHGlobal,
            Console.Error.WriteLine);

    internal static BrowseResult BrowseForExportZip(
        nint owner,
        string? suggestedFileName,
        ShowFileDialog showDialog,
        Func<uint> getExtendedError,
        Action<nint> releaseBuffer,
        Action<string> reportFailure) =>
        BrowseZipFile(
            owner,
            string.IsNullOrWhiteSpace(suggestedFileName) ? CreateSuggestedBackupFileName() : suggestedFileName,
            "設定バックアップの保存先を選択",
            OverwritePrompt | PathMustExist | NoChangeDirectory,
            "Backup export",
            showDialog,
            getExtendedError,
            releaseBuffer,
            reportFailure);

    internal static BrowseResult BrowseForImportZip(nint owner) =>
        BrowseForImportZip(
            owner,
            GetOpenFileNameW,
            CommDlgExtendedError,
            Marshal.FreeHGlobal,
            Console.Error.WriteLine);

    internal static BrowseResult BrowseForImportZip(
        nint owner,
        ShowFileDialog showDialog,
        Func<uint> getExtendedError,
        Action<nint> releaseBuffer,
        Action<string> reportFailure) =>
        BrowseZipFile(
            owner,
            null,
            "復元するバックアップ ZIP を選択",
            FileMustExist | PathMustExist | NoChangeDirectory,
            "Backup restore",
            showDialog,
            getExtendedError,
            releaseBuffer,
            reportFailure);

    internal static bool ConfirmRestore(nint owner, NovaBackupInspection inspection)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        if (!OperatingSystem.IsWindows() || owner == 0)
        {
            return false;
        }

        var localTime = inspection.Manifest.CreatedAtUtc.ToLocalTime()
            .ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture);
        var summary = inspection.Summary;
        var message = string.Create(
            CultureInfo.InvariantCulture,
            $"以下のバックアップ内容で現在の設定・リストを上書き復元しますか？\r\n" +
            $"（実行前に現在の設定は自動でバックアップ退避されます）\r\n\r\n" +
            $"作成日時: {localTime}\r\n" +
            $"作成アプリ: {inspection.Manifest.AppVersion}\r\n" +
            $"内容: YP {summary.YellowPageCount}件 / お気に入り {summary.FavoriteCount}件 / NG {summary.NgChannelCount}件 / " +
            $"フィルタ {summary.ChannelFilterCount}件 / 録画ルール {summary.RecordingRuleCount}件 / チャンネル別音量 {summary.RememberedChannelVolumeCount}件");
        if (inspection.Warnings.Count > 0)
        {
            message += "\r\n\r\n注意:\r\n・" + string.Join("\r\n・", inspection.Warnings);
        }

        return MessageBoxW(
            owner,
            message,
            "バックアップから復元",
            MessageBoxYesNo | MessageBoxIconWarning | MessageBoxDefButton2) == DialogResultYes;
    }

    internal static void ShowResultDialog(nint owner, string title, NovaBackupOperationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!OperatingSystem.IsWindows() || owner == 0)
        {
            return;
        }

        _ = MessageBoxW(
            owner,
            result.Message,
            title,
            result.Succeeded ? MessageBoxIconInformation : MessageBoxIconWarning);
    }

    private static BrowseResult BrowseZipFile(
        nint owner,
        string? initialFileName,
        string title,
        uint flags,
        string failureSubject,
        ShowFileDialog showDialog,
        Func<uint> getExtendedError,
        Action<nint> releaseBuffer,
        Action<string> reportFailure)
    {
        nint fileBuffer = 0;
        try
        {
            var capacity = GenesisGuiNextPlaybackSettingsWindow.BrowseFileCapacity;
            var characters = new char[capacity];
            if (!string.IsNullOrWhiteSpace(initialFileName))
            {
                var trimmed = initialFileName.Trim();
                if (trimmed.Length < characters.Length &&
                    !trimmed.Any(static ch => ch < ' ' || ch is '"' or '<' or '>' or '|' or '?' or '*'))
                {
                    trimmed.CopyTo(0, characters, 0, trimmed.Length);
                }
            }

            fileBuffer = Marshal.AllocHGlobal(checked(characters.Length * sizeof(char)));
            Marshal.Copy(characters, 0, fileBuffer, characters.Length);
            var dialog = new GenesisGuiNextPlaybackSettingsWindow.OpenFileName
            {
                StructSize = (uint)Marshal.SizeOf<GenesisGuiNextPlaybackSettingsWindow.OpenFileName>(),
                Owner = owner,
                Filter = ZipFilter,
                File = fileBuffer,
                MaximumFile = (uint)capacity,
                Title = title,
                Flags = flags,
                DefaultExtension = "zip",
            };
            if (!showDialog(ref dialog))
            {
                var error = getExtendedError();
                if (error == 0)
                {
                    return default;
                }

                reportFailure($"{failureSubject} failed: CommonDialogError=0x{error:X8}");
                return new(null, true);
            }

            Marshal.Copy(fileBuffer, characters, 0, characters.Length);
            var terminator = Array.IndexOf(characters, '\0');
            if (terminator <= 0 ||
                !GenesisGuiNextPlaybackSettingsWindow.TryResolveBrowsePath(
                    new string(characters, 0, terminator),
                    out var selectedPath))
            {
                reportFailure($"{failureSubject} failed: InvalidSelectionBuffer");
                return new(null, true);
            }

            return new(selectedPath, false);
        }
        catch (Exception exception) when (exception is ArgumentException or
            MarshalDirectiveException or TypeLoadException or NotSupportedException or
            InvalidOperationException or OutOfMemoryException)
        {
            reportFailure($"{failureSubject} failed: {exception.GetType().Name}");
            return new(null, true);
        }
        finally
        {
            if (fileBuffer != 0)
            {
                releaseBuffer(fileBuffer);
            }
        }
    }
}
