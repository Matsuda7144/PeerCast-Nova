using System.Diagnostics;
using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

internal enum GenesisRecordingFileContextCommand
{
    None = 0,
    PlayFile = 1,
    RevealInExplorer = 2,
    CopyPath = 3,
    DeleteFile = 4,
    PlayInInternalPlayer = 5,
    PromoteToPermanent = 6,
    RemoveFromLibrary = 7,
    RemuxToMp4 = 8,
}

internal sealed record GenesisRecordingFileContextTarget(
    string FilePath,
    string DisplayName,
    bool IsLibraryRow,
    string? ChannelTitle = null,
    bool IsTimeshift = false)
{
    public bool CanRemuxToMp4 =>
        string.Equals(Path.GetExtension(FilePath), ".flv", StringComparison.OrdinalIgnoreCase);
}

internal interface IGenesisRecordingFileContextEffects
{
    bool FileExists(string filePath);
    void PlayFile(string filePath);
    void RevealInExplorer(string filePath);
    void CopyPath(string filePath);
    bool ConfirmDelete(string displayName, string filePath);
    void DeleteFile(string filePath);
    void ReportError(string title, string message);
    void ReportInfo(string title, string message) { }

    ValueTask<GenesisTimeshiftPlaybackCommandOutcome> PlayInInternalPlayerAsync(
        string filePath,
        string? displayTitle) =>
        ValueTask.FromResult(new GenesisTimeshiftPlaybackCommandOutcome(
            GenesisTimeshiftPlaybackCommandKind.Unavailable,
            "内蔵プレイヤーでの録画再生は利用できません。"));

    ValueTask<GenesisRecordingPromoteResult> PromoteToPermanentAsync(string filePath) =>
        ValueTask.FromResult(new GenesisRecordingPromoteResult(
            GenesisRecordingPromoteStatus.Failed,
            Message: "永久保存への昇格は利用できません。"));

    ValueTask<GenesisRecordingLibraryExcludeResult> RemoveFromLibraryAsync(string filePath) =>
        ValueTask.FromResult(new GenesisRecordingLibraryExcludeResult(
            GenesisRecordingLibraryExcludeStatus.Failed,
            "ライブラリからの削除は利用できません。"));

    ValueTask<GenesisRecordingRemuxResult> RemuxToMp4Async(string filePath) =>
        ValueTask.FromResult(new GenesisRecordingRemuxResult(
            GenesisRecordingRemuxStatus.Failed,
            Message: "MP4 への変換は利用できません。"));
}

internal static class GenesisRecordingFileContextActions
{
    private static readonly string[] AllowedPlayableExtensions =
    [
        ".flv",
        ".mp4",
        ".mkv",
        ".ts",
        ".wmv",
    ];

    internal static bool TryValidateLocalRecordingPath(
        string? filePath,
        string operationLabel,
        out string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(filePath) || filePath.Any(char.IsControl))
        {
            errorMessage = $"{operationLabel}の録画ファイルパスが不正です。";
            return false;
        }

        if (filePath.Length >= 2 &&
            filePath[0] is '\\' or '/' &&
            filePath[1] is '\\' or '/')
        {
            errorMessage = $"UNC パスやデバイスパスは{operationLabel}できません:\n{filePath}";
            return false;
        }

        if (!Path.IsPathFullyQualified(filePath))
        {
            errorMessage = $"完全修飾されていないパスは{operationLabel}できません:\n{filePath}";
            return false;
        }

        var fileName = Path.GetFileName(filePath);
        if (string.IsNullOrEmpty(fileName) || fileName.Contains(':', StringComparison.Ordinal))
        {
            errorMessage = $"不正な録画ファイル名です:\n{filePath}";
            return false;
        }

        errorMessage = null;
        return true;
    }

    internal static bool TryValidatePlayableRecordingPath(
        string? filePath,
        out string? errorMessage)
    {
        if (!TryValidateLocalRecordingPath(filePath, "外部再生", out errorMessage))
        {
            return false;
        }

        var extension = Path.GetExtension(filePath!);
        if (!AllowedPlayableExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            errorMessage = $"許可されていない拡張子のファイルは外部再生できません ({extension}):\n{filePath}";
            return false;
        }

        errorMessage = null;
        return true;
    }

    public static bool TryCapture(
        GenesisGuiNextNativeTabRow? row,
        out GenesisRecordingFileContextTarget? target)
    {
        if (row?.RecordingLibrary is { } libraryRow)
        {
            var path = libraryRow.Path;
            if (!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
            {
                var displayName = !string.IsNullOrWhiteSpace(libraryRow.Entry.Filename)
                    ? libraryRow.Entry.Filename
                    : Path.GetFileName(path);
                target = new(
                    path,
                    displayName,
                    IsLibraryRow: true,
                    ChannelTitle: libraryRow.Channel,
                    IsTimeshift: libraryRow.Entry.StorageKind == GenesisRecordingStorageKind.Timeshift);
                return true;
            }
        }
        else if (row?.RecordingHistory is { } historyRow)
        {
            var path = historyRow.Fact.WriteResult?.Path;
            if (!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
            {
                var displayName = !string.IsNullOrWhiteSpace(historyRow.Filename) &&
                    historyRow.Filename != "—"
                    ? historyRow.Filename
                    : Path.GetFileName(path);
                target = new(
                    path,
                    displayName,
                    IsLibraryRow: false,
                    ChannelTitle: historyRow.Channel,
                    IsTimeshift: historyRow.IsTimeshift);
                return true;
            }
        }

        target = null;
        return false;
    }

    public static async Task<bool> ExecuteAsync(
        GenesisRecordingFileContextTarget target,
        GenesisRecordingFileContextCommand command,
        IGenesisRecordingFileContextEffects effects,
        Func<Task>? refreshAfterDelete = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(effects);

        try
        {
            switch (command)
            {
                case GenesisRecordingFileContextCommand.PlayInInternalPlayer:
                    if (!effects.FileExists(target.FilePath))
                    {
                        effects.ReportError(
                            "録画ファイル操作",
                            $"録画ファイルが見つかりません:\n{target.FilePath}");
                        return false;
                    }

                    var playTitle = !string.IsNullOrWhiteSpace(target.ChannelTitle) && target.ChannelTitle != "不明"
                        ? target.ChannelTitle
                        : target.DisplayName;
                    var playOutcome = await effects.PlayInInternalPlayerAsync(target.FilePath, playTitle)
                        .ConfigureAwait(false);
                    if (playOutcome.Kind != GenesisTimeshiftPlaybackCommandKind.Started)
                    {
                        effects.ReportError(
                            "録画ファイルの再生",
                            playOutcome.ErrorMessage ?? "内蔵プレイヤーでの録画再生を開始できませんでした。");
                        return false;
                    }

                    return true;

                case GenesisRecordingFileContextCommand.PromoteToPermanent:
                    if (!target.IsTimeshift)
                    {
                        effects.ReportError(
                            "永久保存への昇格",
                            "このファイルはタイムシフト保管ではありません。");
                        return false;
                    }

                    if (!effects.FileExists(target.FilePath))
                    {
                        effects.ReportError(
                            "録画ファイル操作",
                            $"録画ファイルが見つかりません:\n{target.FilePath}");
                        return false;
                    }

                    var promoteResult = await effects.PromoteToPermanentAsync(target.FilePath)
                        .ConfigureAwait(false);
                    if (!promoteResult.Succeeded)
                    {
                        effects.ReportError(
                            "永久保存への昇格",
                            promoteResult.Message ?? "永久保存への移動に失敗しました。");
                        return false;
                    }

                    if (refreshAfterDelete is not null)
                    {
                        try
                        {
                            await refreshAfterDelete().ConfigureAwait(false);
                        }
                        catch
                        {
                        }
                    }

                    return true;

                case GenesisRecordingFileContextCommand.RemuxToMp4:
                    if (!target.CanRemuxToMp4)
                    {
                        effects.ReportError(
                            "MP4 変換（無劣化）",
                            "無劣化 MP4 変換は .flv ファイルのみ対応しています。");
                        return false;
                    }

                    if (!effects.FileExists(target.FilePath))
                    {
                        effects.ReportError(
                            "録画ファイル操作",
                            $"録画ファイルが見つかりません:\n{target.FilePath}");
                        return false;
                    }

                    var remuxResult = await effects.RemuxToMp4Async(target.FilePath)
                        .ConfigureAwait(false);
                    if (!remuxResult.Succeeded)
                    {
                        effects.ReportError(
                            "MP4 変換（無劣化）",
                            remuxResult.Message ?? "MP4 への変換に失敗しました。");
                        return false;
                    }

                    if (refreshAfterDelete is not null)
                    {
                        try
                        {
                            await refreshAfterDelete().ConfigureAwait(false);
                        }
                        catch
                        {
                        }
                    }

                    effects.ReportInfo(
                        "MP4 変換（無劣化）",
                        remuxResult.Message ?? $"無劣化 MP4 変換が完了しました:\n{remuxResult.DestinationPath}");
                    return true;

                case GenesisRecordingFileContextCommand.PlayFile:
                    if (!TryValidatePlayableRecordingPath(target.FilePath, out var playValidationError))
                    {
                        effects.ReportError(
                            "録画ファイル操作",
                            playValidationError!);
                        return false;
                    }

                    if (!effects.FileExists(target.FilePath))
                    {
                        effects.ReportError(
                            "録画ファイル操作",
                            $"録画ファイルが見つかりません:\n{target.FilePath}");
                        return false;
                    }

                    effects.PlayFile(target.FilePath);
                    return true;

                case GenesisRecordingFileContextCommand.RevealInExplorer:
                    if (!TryValidateLocalRecordingPath(target.FilePath, "エクスプローラー表示", out var revealValidationError))
                    {
                        effects.ReportError(
                            "録画ファイル操作",
                            revealValidationError!);
                        return false;
                    }

                    if (!effects.FileExists(target.FilePath))
                    {
                        effects.ReportError(
                            "録画ファイル操作",
                            $"録画ファイルが見つかりません:\n{target.FilePath}");
                        return false;
                    }

                    effects.RevealInExplorer(target.FilePath);
                    return true;

                case GenesisRecordingFileContextCommand.CopyPath:
                    effects.CopyPath(target.FilePath);
                    return true;

                case GenesisRecordingFileContextCommand.RemoveFromLibrary:
                    var excludeResult = await effects.RemoveFromLibraryAsync(target.FilePath)
                        .ConfigureAwait(false);
                    if (!excludeResult.Succeeded)
                    {
                        effects.ReportError(
                            "ライブラリから削除",
                            excludeResult.Message ?? "ライブラリから削除できませんでした。");
                        return false;
                    }

                    if (refreshAfterDelete is not null)
                    {
                        try
                        {
                            await refreshAfterDelete().ConfigureAwait(false);
                        }
                        catch
                        {
                        }
                    }

                    return true;

                case GenesisRecordingFileContextCommand.DeleteFile:
                    if (!TryValidateLocalRecordingPath(target.FilePath, "削除", out var deleteValidationError))
                    {
                        effects.ReportError(
                            "録画ファイル操作",
                            deleteValidationError!);
                        return false;
                    }

                    if (!effects.FileExists(target.FilePath))
                    {
                        effects.ReportError(
                            "録画ファイル操作",
                            $"録画ファイルが見つかりません:\n{target.FilePath}");
                        return false;
                    }

                    if (!effects.ConfirmDelete(target.DisplayName, target.FilePath))
                    {
                        return false;
                    }

                    effects.DeleteFile(target.FilePath);
                    if (refreshAfterDelete is not null)
                    {
                        try
                        {
                            await refreshAfterDelete().ConfigureAwait(false);
                        }
                        catch
                        {
                            // ファイル削除自体は完了しているため、一覧更新の例外は握りつぶす。
                        }
                    }

                    return true;

                default:
                    return false;
            }
        }
        catch (Exception exception)
        {
            effects.ReportError(
                "録画ファイル操作",
                $"録画ファイルの操作に失敗しました:\n{exception.Message}");
            return false;
        }
    }
}

internal sealed class SystemGenesisRecordingFileContextEffects(
    nint owner,
    GenesisMainViewModel? viewModel = null)
    : IGenesisRecordingFileContextEffects
{
    private const uint MbOk = 0x00000000;
    private const uint MbYesNo = 0x00000004;
    private const uint MbIconError = 0x00000010;
    private const uint MbIconWarning = 0x00000030;
    private const uint MbIconInformation = 0x00000040;
    private const uint MbDefButton2 = 0x00000100;
    private const int IdYes = 6;

    public bool FileExists(string filePath) => File.Exists(filePath);

    public void PlayFile(string filePath)
    {
        if (!GenesisRecordingFileContextActions.TryValidatePlayableRecordingPath(filePath, out var validationError))
        {
            throw new InvalidOperationException(validationError);
        }

        _ = Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
    }

    public void RevealInExplorer(string filePath)
    {
        if (!GenesisRecordingFileContextActions.TryValidateLocalRecordingPath(filePath, "エクスプローラー表示", out var validationError))
        {
            throw new InvalidOperationException(validationError);
        }

        if (!filePath.Contains('"', StringComparison.Ordinal))
        {
            _ = Process.Start(
                new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"")
                {
                    UseShellExecute = true,
                });
            return;
        }

        var parentDirectory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(parentDirectory))
        {
            var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
            start.ArgumentList.Add(parentDirectory);
            _ = Process.Start(start);
        }
    }

    public void CopyPath(string filePath) =>
        _ = GenesisChannelContextMenuNative.CopySourceToClipboard(owner, filePath);

    public bool ConfirmDelete(string displayName, string filePath) =>
        MessageBoxW(
            owner,
            $"次の録画ファイルを削除しますか？\n\n{displayName}\n{filePath}\n\nこの操作は元に戻せません。",
            "録画ファイルの削除",
            MbYesNo | MbIconWarning | MbDefButton2) == IdYes;

    public void DeleteFile(string filePath)
    {
        if (!GenesisRecordingFileContextActions.TryValidateLocalRecordingPath(filePath, "削除", out var validationError))
        {
            throw new InvalidOperationException(validationError);
        }

        File.Delete(filePath);
    }

    public void ReportError(string title, string message) =>
        _ = MessageBoxW(owner, message, title, MbOk | MbIconError);

    public void ReportInfo(string title, string message) =>
        _ = MessageBoxW(owner, message, title, MbOk | MbIconInformation);

    public ValueTask<GenesisTimeshiftPlaybackCommandOutcome> PlayInInternalPlayerAsync(
        string filePath,
        string? displayTitle) =>
        viewModel is not null
            ? viewModel.PlayRecordedFileInInternalPlayerAsync(filePath, displayTitle)
            : ValueTask.FromResult(new GenesisTimeshiftPlaybackCommandOutcome(
                GenesisTimeshiftPlaybackCommandKind.Unavailable,
                "内蔵プレイヤーでの録画再生は利用できません。"));

    public ValueTask<GenesisRecordingPromoteResult> PromoteToPermanentAsync(string filePath) =>
        viewModel is not null
            ? viewModel.PromoteTimeshiftToPermanentAsync(filePath)
            : ValueTask.FromResult(new GenesisRecordingPromoteResult(
                GenesisRecordingPromoteStatus.Failed,
                Message: "永久保存への昇格は利用できません。"));

    public ValueTask<GenesisRecordingLibraryExcludeResult> RemoveFromLibraryAsync(string filePath) =>
        viewModel is not null
            ? viewModel.RemoveFromRecordingLibraryAsync(filePath)
            : ValueTask.FromResult(new GenesisRecordingLibraryExcludeResult(
                GenesisRecordingLibraryExcludeStatus.Failed,
                "ライブラリからの削除は利用できません。"));

    public ValueTask<GenesisRecordingRemuxResult> RemuxToMp4Async(string filePath) =>
        viewModel is not null
            ? viewModel.RemuxRecordedFileToMp4Async(filePath)
            : ValueTask.FromResult(new GenesisRecordingRemuxResult(
                GenesisRecordingRemuxStatus.Failed,
                Message: "MP4 への変換は利用できません。"));
}
