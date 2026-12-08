using System.Runtime.InteropServices;

using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

/// <summary>
/// Win32 ファイル選択ダイアログと選択パスの正規化・フィードバックを担当する共通ヘルパー。
/// </summary>
internal static class GenesisWin32FileDialog
{
    private const int FileMustExist = 0x00001000;
    private const int PathMustExist = 0x00000800;
    private const int NoChangeDirectory = 0x00000008;
    internal const int BrowseFileCapacity = 32768;

    internal static bool TryResolveBrowsePath(string? selectedPath, out string? normalizedPath)
    {
        normalizedPath = GenesisGuiNextPlaybackSettings.NormalizePath(selectedPath);
        return !string.IsNullOrWhiteSpace(normalizedPath);
    }

    internal delegate bool ShowOpenFileDialog(ref OpenFileName dialog);

    internal readonly record struct BrowseResult(string? SelectedPath, bool Failed);

    internal static BrowseResult BrowseForPlayerFile(nint owner, string? currentPath, bool library = false) =>
        BrowseForPlayerFile(owner, currentPath, GetOpenFileNameW, CommDlgExtendedError, Marshal.FreeHGlobal, Console.Error.WriteLine, library);

    internal static BrowseResult BrowseForPlayerFile(
        nint owner,
        string? currentPath,
        ShowOpenFileDialog showDialog,
        Func<uint> getExtendedError,
        Action<nint> releaseBuffer,
        Action<string> reportFailure,
        bool library = false) =>
        BrowseForFile(
            owner,
            currentPath,
            library ? "libmpv DLL (*.dll)\0*.dll\0\0" :
                "Executable files (*.exe)\0*.exe\0All files (*.*)\0*.*\0\0",
            library ? "内蔵プレイヤーの libmpv DLL を選択" : "外部プレイヤーの実行ファイルを選択",
            library ? "dll" : "exe",
            library ? "libmpv DLL" : "External player",
            showDialog,
            getExtendedError,
            releaseBuffer,
            reportFailure);

    internal static BrowseResult BrowseForNotificationSoundFile(nint owner, string? currentPath) =>
        BrowseForNotificationSoundFile(owner, currentPath, GetOpenFileNameW, CommDlgExtendedError, Marshal.FreeHGlobal, Console.Error.WriteLine);

    internal static BrowseResult BrowseForNotificationSoundFile(
        nint owner,
        string? currentPath,
        ShowOpenFileDialog showDialog,
        Func<uint> getExtendedError,
        Action<nint> releaseBuffer,
        Action<string> reportFailure) =>
        BrowseForFile(
            owner,
            currentPath,
            "音声ファイル (*.wav;*.mp3;*.m4a;*.aac;*.wma;*.flac;*.ogg;*.mid)\0*.wav;*.mp3;*.m4a;*.aac;*.wma;*.flac;*.ogg;*.mid\0WAV ファイル (*.wav)\0*.wav\0MP3 ファイル (*.mp3)\0*.mp3\0すべてのファイル (*.*)\0*.*\0\0",
            "通知音の音声ファイルを選択",
            "wav",
            "Notification sound",
            showDialog,
            getExtendedError,
            releaseBuffer,
            reportFailure);

    private static BrowseResult BrowseForFile(
        nint owner,
        string? currentPath,
        string filter,
        string title,
        string defaultExtension,
        string failureSubject,
        ShowOpenFileDialog showDialog,
        Func<uint> getExtendedError,
        Action<nint> releaseBuffer,
        Action<string> reportFailure)
    {
        nint fileBuffer = 0;
        try
        {
            var characters = new char[BrowseFileCapacity];
            var current = GenesisGuiNextPlaybackSettings.NormalizePath(currentPath);
            if (current is not null && current.Length < characters.Length &&
                !current.Any(static character => character < ' ' || character is '"' or '<' or '>' or '|' or '?' or '*'))
            {
                current.CopyTo(0, characters, 0, current.Length);
            }

            fileBuffer = Marshal.AllocHGlobal(checked(characters.Length * sizeof(char)));
            Marshal.Copy(characters, 0, fileBuffer, characters.Length);
            var dialog = new OpenFileName
            {
                StructSize = (uint)Marshal.SizeOf<OpenFileName>(),
                Owner = owner,
                Filter = filter,
                File = fileBuffer,
                MaximumFile = BrowseFileCapacity,
                Title = title,
                Flags = FileMustExist | PathMustExist | NoChangeDirectory,
                DefaultExtension = defaultExtension,
            };
            if (!showDialog(ref dialog))
            {
                // 別のネイティブ呼び出しや解放処理の前にコモンダイアログのエラーコードを取得する。
                var error = getExtendedError();
                if (error == 0) return default;
                ReportBrowseFailure($"CommonDialogError=0x{error:X8}", reportFailure, failureSubject);
                return new(null, true);
            }

            // 構造体が書き換えられた場合でも自前で確保したバッファのみを参照する。
            Marshal.Copy(fileBuffer, characters, 0, characters.Length);
            var terminator = Array.IndexOf(characters, '\0');
            if (terminator <= 0 ||
                !TryResolveBrowsePath(new string(characters, 0, terminator), out var selectedPath))
            {
                ReportBrowseFailure("InvalidSelectionBuffer", reportFailure, failureSubject);
                return new(null, true);
            }
            return new(selectedPath, false);
        }
        catch (Exception exception) when (exception is ArgumentException or
            MarshalDirectiveException or TypeLoadException or NotSupportedException or
            System.ComponentModel.Win32Exception or COMException)
        {
            ReportBrowseFailure(exception.GetType().Name, reportFailure, failureSubject);
            return new(null, true);
        }
        finally
        {
            if (fileBuffer != 0) releaseBuffer(fileBuffer);
        }
    }

    private static void ReportBrowseFailure(string diagnostic, Action<string> reportFailure, string failureSubject)
    {
        try
        {
            reportFailure($"{failureSubject} browse failed: {diagnostic}.");
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            // 診断ストリームが閉じられていても回復可能なダイアログ失敗を致命的にしない。
        }
    }

    internal static string GetPlayerPathSaveFeedback(
        GenesisGuiNextPlaybackSettingsUpdateResult result,
        string? requestedPath,
        bool library = false)
    {
        var fileLabel = library ? "libmpv DLL" : "実行ファイル";
        return result switch
        {
            GenesisGuiNextPlaybackSettingsUpdateResult.PersistenceFailed =>
                "設定を保存できませんでした。保存場所を確認してください。",
            GenesisGuiNextPlaybackSettingsUpdateResult.InvalidPath =>
                "有効な絶対パスを入力してください。",
            GenesisGuiNextPlaybackSettingsUpdateResult.LibraryRequired =>
                "内蔵プレイヤーで使用する libmpv DLL（.dll）を指定してください。",
            GenesisGuiNextPlaybackSettingsUpdateResult.UnsupportedFileExtension =>
                library ? "libmpv DLL（.dll）を指定してください。" : ".exeファイルを指定してください。",
            GenesisGuiNextPlaybackSettingsUpdateResult.FileNotFound =>
                $"指定した{fileLabel}が見つかりません。",
            GenesisGuiNextPlaybackSettingsUpdateResult.DirectorySelected =>
                library ? "libmpv DLL のファイルを指定してください。" : "フォルダーではなく実行ファイルを指定してください。",
            GenesisGuiNextPlaybackSettingsUpdateResult.AccessDenied =>
                $"{fileLabel}を確認できません。アクセス権を確認してください。",
            GenesisGuiNextPlaybackSettingsUpdateResult.PathCheckFailed =>
                $"{fileLabel}を確認できません。パスを確認してください。",
            GenesisGuiNextPlaybackSettingsUpdateResult.Unchanged when
                GenesisGuiNextPlaybackSettings.NormalizePath(requestedPath) is null =>
                "外部プレイヤーは未設定です。次の再生では環境変数またはPATHを使います。",
            GenesisGuiNextPlaybackSettingsUpdateResult.Unchanged =>
                "外部プレイヤーの設定は既に保存されています。次の再生から使用します。",
            _ when GenesisGuiNextPlaybackSettings.NormalizePath(requestedPath) is null =>
                "未設定に戻しました。次の再生では環境変数またはPATHを使います。",
            _ => "外部プレイヤーの設定を保存しました。次の再生から使用します。",
        };
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct OpenFileName
    {
        public uint StructSize;
        public nint Owner;
        public nint Instance;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Filter;
        public nint CustomFilter;
        public uint MaximumCustomFilter;
        public uint FilterIndex;
        public nint File;
        public uint MaximumFile;
        public nint FileTitle;
        public uint MaximumFileTitle;
        public nint InitialDirectory;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Title;
        public uint Flags;
        public ushort FileOffset;
        public ushort FileExtension;
        [MarshalAs(UnmanagedType.LPWStr)] public string? DefaultExtension;
        public nint CustomData;
        public nint Hook;
        public nint TemplateName;
        public nint Reserved;
        public uint ReservedValue;
        public uint ExtendedFlags;
    }
}
