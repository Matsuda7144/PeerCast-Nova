using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;

namespace PeerCast.Nova.Core.Import;

/// <summary>
/// PeCaRecorder インポートの入力ソース指定（フォルダまたは個別ファイル）。
/// </summary>
public sealed record PeCaRecorderImportInput
{
    public PeCaRecorderImportInput(
        string? directoryPath = null,
        string? peCaRecorderIniPath = null,
        string? filterIniPath = null)
    {
        DirectoryPath = string.IsNullOrWhiteSpace(directoryPath) ? null : Path.GetFullPath(directoryPath);
        PeCaRecorderIniPath = string.IsNullOrWhiteSpace(peCaRecorderIniPath) ? null : Path.GetFullPath(peCaRecorderIniPath);
        FilterIniPath = string.IsNullOrWhiteSpace(filterIniPath) ? null : Path.GetFullPath(filterIniPath);
    }

    public string? DirectoryPath { get; }

    public string? PeCaRecorderIniPath { get; }

    public string? FilterIniPath { get; }

    public static PeCaRecorderImportInput FromDirectory(string directoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        var fullDir = Path.GetFullPath(directoryPath);
        string? pecaIni = null;
        string? filterIni = null;

        if (Directory.Exists(fullDir))
        {
            foreach (var filePath in Directory.EnumerateFiles(fullDir))
            {
                var fileName = Path.GetFileName(filePath);
                if (string.Equals(fileName, "PeCaRecorder.ini", StringComparison.OrdinalIgnoreCase))
                {
                    pecaIni = filePath;
                }
                else if (string.Equals(fileName, "Filter.ini", StringComparison.OrdinalIgnoreCase))
                {
                    filterIni = filePath;
                }
                // Visual.ini は意図的に非対象のため無視する。
            }
        }

        return new PeCaRecorderImportInput(fullDir, pecaIni, filterIni);
    }

    public static PeCaRecorderImportInput FromFiles(
        string? peCaRecorderIniPath = null,
        string? filterIniPath = null) =>
        new(directoryPath: null, peCaRecorderIniPath: peCaRecorderIniPath, filterIniPath: filterIniPath);
}

/// <summary>
/// PeCaRecorder の <c>PeCaRecorder.ini</c> と <c>Filter.ini</c> を解析し、
/// 副作用なしで中間候補モデルと診断ログを生成する抽出器。
/// </summary>
public sealed class PeCaRecorderImportSource
{
    public const int MaximumFilterPatternCharacters = 8192;
    private const int MaximumYellowPageCount = 1000;
    private const int MaximumPlayerCount = 256;
    private const int MaximumFilterCount = 2000;
    private const uint KnownStValuesFlagsMask = 0x2D9FFFFFu;
    private const uint KnownAndSearchFlagsMask = 0x0000FFFFu;
    private static readonly TimeSpan RegexValidationTimeout = TimeSpan.FromMilliseconds(200);

    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, bool> _directoryExists;
    private readonly long _maxFileBytes;

    public PeCaRecorderImportSource(
        Func<string, bool>? fileExists = null,
        Func<string, bool>? directoryExists = null,
        long maxFileBytes = PeCaRecorderTextDecoder.DefaultMaxFileBytes)
    {
        _fileExists = fileExists ?? File.Exists;
        _directoryExists = directoryExists ?? Directory.Exists;
        _maxFileBytes = maxFileBytes > 0
            ? maxFileBytes
            : throw new ArgumentOutOfRangeException(nameof(maxFileBytes), "最大ファイルサイズは正の値である必要があります。");
    }

    public ImportCandidateBundle Load(PeCaRecorderImportInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var detectedFiles = new List<string>();
        var yellowPages = new List<ImportYellowPageCandidate>();
        var filters = new List<ImportFilterCandidate>();
        ImportAutoRefreshCandidate? autoRefresh = null;
        ImportNotificationCandidate? notifications = null;
        ImportRecordingCandidate? recording = null;
        var externalPlayers = new List<ImportExternalPlayerCandidate>();
        var unsupportedItems = new List<ImportUnsupportedCandidate>();
        var diagnostics = new List<ImportDiagnostic>();

        if (input.DirectoryPath is not null && !_directoryExists(input.DirectoryPath))
        {
            diagnostics.Add(new ImportDiagnostic(
                null,
                ImportDiagnosticSeverity.Error,
                "DirectoryNotFound",
                input.DirectoryPath,
                null,
                $"指定されたフォルダが見つかりません: {input.DirectoryPath}"));
        }

        if (input.PeCaRecorderIniPath is { } pecaPath)
        {
            if (PeCaRecorderTextDecoder.TryReadTextFile(pecaPath, _maxFileBytes, out var pecaText, out var readError))
            {
                detectedFiles.Add(pecaPath);
                var doc = WindowsIniDocument.Parse(pecaText);
                ParsePeCaRecorderIni(
                    doc,
                    Path.GetFileName(pecaPath),
                    yellowPages,
                    ref autoRefresh,
                    ref notifications,
                    ref recording,
                    externalPlayers,
                    unsupportedItems,
                    diagnostics);
            }
            else
            {
                diagnostics.Add(new ImportDiagnostic(
                    null,
                    ImportDiagnosticSeverity.Error,
                    "IniReadFailed",
                    pecaPath,
                    null,
                    readError ?? "PeCaRecorder.ini を読み込めませんでした。"));
            }
        }

        if (input.FilterIniPath is { } filterPath)
        {
            if (PeCaRecorderTextDecoder.TryReadTextFile(filterPath, _maxFileBytes, out var filterText, out var readError))
            {
                detectedFiles.Add(filterPath);
                var doc = WindowsIniDocument.Parse(filterText);
                ParseFilterIni(
                    doc,
                    Path.GetFileName(filterPath),
                    filters,
                    unsupportedItems,
                    diagnostics);
            }
            else
            {
                diagnostics.Add(new ImportDiagnostic(
                    ImportCategory.FiltersAndNg,
                    ImportDiagnosticSeverity.Error,
                    "IniReadFailed",
                    filterPath,
                    null,
                    readError ?? "Filter.ini を読み込めませんでした。"));
            }
        }

        if (detectedFiles.Count == 0 && diagnostics.Count == 0)
        {
            diagnostics.Add(new ImportDiagnostic(
                null,
                ImportDiagnosticSeverity.Warning,
                "NoTargetFilesFound",
                input.DirectoryPath ?? string.Empty,
                null,
                "PeCaRecorder.ini または Filter.ini が見つかりませんでした。"));
        }

        return new ImportCandidateBundle(
            detectedFiles,
            yellowPages,
            filters,
            autoRefresh,
            notifications,
            recording,
            externalPlayers,
            unsupportedItems,
            diagnostics);
    }

    private void ParsePeCaRecorderIni(
        WindowsIniDocument doc,
        string sourceFile,
        List<ImportYellowPageCandidate> yellowPages,
        ref ImportAutoRefreshCandidate? autoRefresh,
        ref ImportNotificationCandidate? notifications,
        ref ImportRecordingCandidate? recording,
        List<ImportExternalPlayerCandidate> externalPlayers,
        List<ImportUnsupportedCandidate> unsupportedItems,
        List<ImportDiagnostic> diagnostics)
    {
        ParseYellowPages(doc, sourceFile, yellowPages, unsupportedItems, diagnostics);
        autoRefresh = ParseAutoRefresh(doc, sourceFile, diagnostics);
        notifications = ParseNotifications(doc, sourceFile, diagnostics);
        recording = ParseRecording(doc, sourceFile, unsupportedItems, diagnostics);
        ParseExternalPlayers(doc, sourceFile, externalPlayers, unsupportedItems, diagnostics);
    }

    private static void ParseYellowPages(
        WindowsIniDocument doc,
        string sourceFile,
        List<ImportYellowPageCandidate> yellowPages,
        List<ImportUnsupportedCandidate> unsupportedItems,
        List<ImportDiagnostic> diagnostics)
    {
        if (!doc.HasSection("YellowPage"))
        {
            return;
        }

        var rawCount = doc.GetInt32("YellowPage", "nCount", 0);
        if (rawCount < 0)
        {
            diagnostics.Add(new ImportDiagnostic(
                ImportCategory.YellowPages,
                ImportDiagnosticSeverity.Warning,
                "YpInvalidCount",
                sourceFile,
                "YellowPage",
                $"nCount ({rawCount}) が不正なためスキップしました。"));
            return;
        }

        var count = Math.Min(rawCount, MaximumYellowPageCount);
        if (rawCount > MaximumYellowPageCount)
        {
            diagnostics.Add(new ImportDiagnostic(
                ImportCategory.YellowPages,
                ImportDiagnosticSeverity.Warning,
                "YpCountClamped",
                sourceFile,
                "YellowPage",
                $"YP 件数 ({rawCount}) が上限 {MaximumYellowPageCount} を超えているため切り詰めました。"));
        }

        for (var i = 0; i < count; i++)
        {
            var section = string.Create(CultureInfo.InvariantCulture, $"YellowPage{i}");
            if (!doc.HasSection(section))
            {
                continue;
            }

            var rawName = doc.GetValue(section, "wsName")?.Trim() ?? string.Empty;
            var rawUrl = doc.GetValue(section, "wsURL")?.Trim() ?? string.Empty;
            var rawNs = doc.GetValue(section, "wsNameSpace")?.Trim();
            var isEnabled = doc.GetBoolean(section, "bCheck", false);

            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                var display = rawName.Length > 0 ? rawName : section;
                diagnostics.Add(new ImportDiagnostic(
                    ImportCategory.YellowPages,
                    ImportDiagnosticSeverity.Warning,
                    "YpEmptyUrl",
                    sourceFile,
                    section,
                    $"YP「{display}」は URL が空のためスキップしました。"));
                unsupportedItems.Add(new ImportUnsupportedCandidate(
                    ImportCategory.YellowPages,
                    display,
                    "URL が空です",
                    section));
                continue;
            }

            if (!TryNormalizeYellowPageUri(rawUrl, out var uri, out var wasNormalized, out var errorReason))
            {
                var display = rawName.Length > 0 ? $"{rawName} ({rawUrl})" : rawUrl;
                diagnostics.Add(new ImportDiagnostic(
                    ImportCategory.YellowPages,
                    ImportDiagnosticSeverity.Warning,
                    "YpInvalidScheme",
                    sourceFile,
                    section,
                    $"YP「{display}」は不正な URL のためスキップしました: {errorReason}"));
                unsupportedItems.Add(new ImportUnsupportedCandidate(
                    ImportCategory.YellowPages,
                    display,
                    errorReason ?? "http:// / https:// 以外の不正な URL です",
                    section));
                continue;
            }

            if (wasNormalized)
            {
                diagnostics.Add(new ImportDiagnostic(
                    ImportCategory.YellowPages,
                    ImportDiagnosticSeverity.Warning,
                    "YpNormalizedTrailingGarbage",
                    sourceFile,
                    section,
                    $"YP URL 末尾の余分な空白・スラッシュを正規化しました: '{rawUrl}' → '{uri!.AbsoluteUri}'"));
            }

            var normalizedName = rawName.Length > 0 ? rawName : uri!.Host;
            if (normalizedName.Length > 128)
            {
                normalizedName = normalizedName[..128];
            }

            string? normalizedNs = string.IsNullOrWhiteSpace(rawNs) ? null : rawNs;
            if (normalizedNs is { Length: > 128 })
            {
                normalizedNs = normalizedNs[..128];
            }

            yellowPages.Add(new ImportYellowPageCandidate(
                normalizedName,
                uri!,
                normalizedNs,
                isEnabled,
                section,
                wasNormalized));
        }
    }

    internal static bool TryNormalizeYellowPageUri(
        string rawUrl,
        out Uri? uri,
        out bool wasNormalized,
        out string? errorReason)
    {
        uri = null;
        wasNormalized = false;
        errorReason = null;

        var trimmed = rawUrl.Trim();
        if (trimmed.Any(char.IsControl))
        {
            errorReason = "制御文字が含まれています";
            return false;
        }

        // 実データに混在する末尾の " /"（例: "http://example.com/yp/ /"）を安全に除去する。
        var cleaned = trimmed;
        while (cleaned.EndsWith(" /", StringComparison.Ordinal))
        {
            cleaned = cleaned[..^2].TrimEnd();
            wasNormalized = true;
        }

        if (!string.Equals(cleaned, trimmed, StringComparison.Ordinal))
        {
            wasNormalized = true;
        }

        if (!Uri.TryCreate(cleaned, UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(parsed.Host) ||
            !string.IsNullOrEmpty(parsed.UserInfo))
        {
            errorReason = "http:// または https:// 形式の有効な絶対 URL ではありません";
            return false;
        }

        uri = parsed;
        return true;
    }

    private static ImportAutoRefreshCandidate? ParseAutoRefresh(
        WindowsIniDocument doc,
        string sourceFile,
        List<ImportDiagnostic> diagnostics)
    {
        if (!doc.HasSection("Refresh"))
        {
            return null;
        }

        var autoStart = doc.GetBoolean("Refresh", "bAutoRefreshAtStart", true);
        var rawMinutes = doc.GetInt32("Refresh", "nAutoRefreshMinute", 1);
        var clamped = Math.Clamp(rawMinutes, 1, 60);
        if (clamped != rawMinutes)
        {
            diagnostics.Add(new ImportDiagnostic(
                ImportCategory.AutoRefresh,
                ImportDiagnosticSeverity.Warning,
                "RefreshIntervalClamped",
                sourceFile,
                "Refresh",
                $"自動更新間隔 ({rawMinutes} 分) を有効範囲 1〜60 分 ({clamped} 分) へ補正しました。"));
        }

        return new ImportAutoRefreshCandidate(autoStart, clamped);
    }

    private ImportNotificationCandidate? ParseNotifications(
        WindowsIniDocument doc,
        string sourceFile,
        List<ImportDiagnostic> diagnostics)
    {
        if (!doc.HasSection("Notify"))
        {
            return null;
        }

        var notifyNew = doc.GetBoolean("Notify", "bNotifyNew", true);
        var notifyFavorite = doc.GetBoolean("Notify", "bNotifyFavorite", true);
        var playSound = doc.GetBoolean("Notify", "bNotifyNewAlarm", true);
        var rawSoundPath = TrimOptionalPath(doc.GetValue("Notify", "wsNotifyNewAlarm"));

        string? validatedSoundPath = null;
        if (rawSoundPath is not null)
        {
            if (IsValidLocalFilePath(rawSoundPath, requiredExtension: null, _fileExists))
            {
                validatedSoundPath = rawSoundPath;
            }
            else
            {
                diagnostics.Add(new ImportDiagnostic(
                    ImportCategory.Notifications,
                    ImportDiagnosticSeverity.Warning,
                    "NotifySoundNotFound",
                    sourceFile,
                    "Notify",
                    $"通知音ファイルが見つからないか無効なパスのためスキップしました: {rawSoundPath}"));
            }
        }

        return new ImportNotificationCandidate(notifyNew, notifyFavorite, playSound, validatedSoundPath);
    }

    private ImportRecordingCandidate? ParseRecording(
        WindowsIniDocument doc,
        string sourceFile,
        List<ImportUnsupportedCandidate> unsupportedItems,
        List<ImportDiagnostic> diagnostics)
    {
        if (!doc.HasSection("Download"))
        {
            return null;
        }

        var rawDirectory = TrimOptionalPath(doc.GetValue("Download", "wsDownloadPath"));
        string? validatedDirectory = null;
        if (rawDirectory is not null)
        {
            if (IsValidExistingDirectoryPath(rawDirectory, _directoryExists))
            {
                validatedDirectory = Path.TrimEndingDirectorySeparator(rawDirectory);
            }
            else
            {
                diagnostics.Add(new ImportDiagnostic(
                    ImportCategory.Recording,
                    ImportDiagnosticSeverity.Warning,
                    "DownloadPathNotFound",
                    sourceFile,
                    "Download",
                    $"録画保存先フォルダが存在しないためスキップしました（自動作成は行いません）: {rawDirectory}"));
            }
        }

        int? maxDownloads = null;
        if (doc.GetValue("Download", "nDownloadMax") is not null)
        {
            var rawMax = doc.GetInt32("Download", "nDownloadMax", 0);
            var clamped = Math.Clamp(rawMax, 1, 64);
            if (clamped != rawMax)
            {
                diagnostics.Add(new ImportDiagnostic(
                    ImportCategory.Recording,
                    ImportDiagnosticSeverity.Warning,
                    "DownloadMaxClamped",
                    sourceFile,
                    "Download",
                    $"同時録画上限 ({rawMax}) を有効範囲 1〜64 ({clamped}) へ補正しました。"));
            }

            maxDownloads = clamped;
        }

        var formatFileName = doc.GetValue("Download", "wsFormatFileName")?.Trim();
        if (!string.IsNullOrEmpty(formatFileName))
        {
            diagnostics.Add(new ImportDiagnostic(
                ImportCategory.Recording,
                ImportDiagnosticSeverity.Warning,
                "UnsupportedFormatFileName",
                sourceFile,
                "Download",
                $"録画ファイル名書式 (wsFormatFileName={formatFileName}) は変数体系が異なるため変換対象外です。"));
            unsupportedItems.Add(new ImportUnsupportedCandidate(
                ImportCategory.Recording,
                $"録画ファイル名書式 ({formatFileName})",
                "PeCaRecorder 独自の変数書式は非対応のため変換しません",
                "Download"));
        }

        if (validatedDirectory is null && maxDownloads is null)
        {
            return null;
        }

        return new ImportRecordingCandidate(validatedDirectory, maxDownloads);
    }

    private void ParseExternalPlayers(
        WindowsIniDocument doc,
        string sourceFile,
        List<ImportExternalPlayerCandidate> externalPlayers,
        List<ImportUnsupportedCandidate> unsupportedItems,
        List<ImportDiagnostic> diagnostics)
    {
        if (!doc.HasSection("Player"))
        {
            return;
        }

        var rawCount = doc.GetInt32("Player", "nCount", 0);
        if (rawCount <= 0)
        {
            return;
        }

        var count = Math.Min(rawCount, MaximumPlayerCount);
        for (var i = 0; i < count; i++)
        {
            var section = string.Create(CultureInfo.InvariantCulture, $"Player{i}");
            if (!doc.HasSection(section))
            {
                continue;
            }

            if (!doc.GetBoolean(section, "bCheck", false))
            {
                continue;
            }

            var rawPath = TrimOptionalPath(doc.GetValue(section, "wsPath"));
            if (rawPath is null)
            {
                continue;
            }

            if (!IsValidLocalFilePath(rawPath, ".exe", _fileExists))
            {
                diagnostics.Add(new ImportDiagnostic(
                    ImportCategory.ExternalPlayer,
                    ImportDiagnosticSeverity.Warning,
                    "ExternalPlayerNotFound",
                    sourceFile,
                    section,
                    $"有効な外部プレイヤー実行ファイルが見つからないためスキップしました: {rawPath}"));
                unsupportedItems.Add(new ImportUnsupportedCandidate(
                    ImportCategory.ExternalPlayer,
                    rawPath,
                    "ローカルに実行ファイルが存在しません",
                    section));
                continue;
            }

            var streamTypes = doc.GetValue(section, "wsType")?.Trim();
            var rawArgs = doc.GetValue(section, "wsArg")?.Trim();
            var convertedArgs = TryConvertPlayerArguments(rawArgs, out var argsWarning);
            if (argsWarning is not null)
            {
                diagnostics.Add(new ImportDiagnostic(
                    ImportCategory.ExternalPlayer,
                    ImportDiagnosticSeverity.Warning,
                    "ExternalPlayerArgsNotConverted",
                    sourceFile,
                    section,
                    argsWarning));
            }

            externalPlayers.Add(new ImportExternalPlayerCandidate(
                rawPath,
                string.IsNullOrWhiteSpace(streamTypes) ? null : streamTypes,
                string.IsNullOrWhiteSpace(rawArgs) ? null : rawArgs,
                convertedArgs,
                section));
        }
    }

    private static string? TryConvertPlayerArguments(string? rawArgs, out string? warning)
    {
        warning = null;
        if (string.IsNullOrWhiteSpace(rawArgs))
        {
            return null;
        }

        var trimmed = rawArgs.Trim();
        if (trimmed is "\"$x\" \"$0\"" or "$x $0")
        {
            return "\"{url}\" \"{title}\"";
        }

        if (trimmed is "\"$x\"" or "$x")
        {
            return "\"{url}\"";
        }

        warning = $"外部プレイヤー起動引数 ({trimmed}) は Nova 側の変数体系へ安全に自動変換できないため、既定引数を使用します。";
        return null;
    }

    private void ParseFilterIni(
        WindowsIniDocument doc,
        string sourceFile,
        List<ImportFilterCandidate> filters,
        List<ImportUnsupportedCandidate> unsupportedItems,
        List<ImportDiagnostic> diagnostics)
    {
        if (doc.HasSection("Version"))
        {
            var ver = doc.GetInt32("Version", "nFilterVer", 0);
            if (ver != 39)
            {
                diagnostics.Add(new ImportDiagnostic(
                    ImportCategory.FiltersAndNg,
                    ImportDiagnosticSeverity.Warning,
                    "FilterVersionUnexpected",
                    sourceFile,
                    "Version",
                    $"想定外の Filter.ini バージョン (nFilterVer={ver}) です。nFilterVer=39 仕様で解析を試みます。"));
            }
        }

        if (!doc.HasSection("Filter"))
        {
            return;
        }

        var rawCount = doc.GetInt32("Filter", "nCount", 0);
        if (rawCount < 0)
        {
            diagnostics.Add(new ImportDiagnostic(
                ImportCategory.FiltersAndNg,
                ImportDiagnosticSeverity.Warning,
                "FilterInvalidCount",
                sourceFile,
                "Filter",
                $"nCount ({rawCount}) が不正なためスキップしました。"));
            return;
        }

        var count = Math.Min(rawCount, MaximumFilterCount);
        if (rawCount > MaximumFilterCount)
        {
            diagnostics.Add(new ImportDiagnostic(
                ImportCategory.FiltersAndNg,
                ImportDiagnosticSeverity.Warning,
                "FilterCountClamped",
                sourceFile,
                "Filter",
                $"フィルタ件数 ({rawCount}) が上限 {MaximumFilterCount} を超えているため切り詰めました。"));
        }

        for (var i = 0; i < count; i++)
        {
            var section = string.Create(CultureInfo.InvariantCulture, $"Filter{i}");
            if (!doc.HasSection(section))
            {
                continue;
            }

            var rawName = doc.GetValue(section, "wsName")?.Trim() ?? string.Empty;
            var name = rawName.Length > 0 ? rawName : section;
            if (name.Length > 120)
            {
                name = name[..120];
            }

            var stValuesHex = doc.GetValue(section, "stValues");
            if (!Win32PrivateProfileStructCodec.TryDecode(stValuesHex, out var payload, out var stFailure))
            {
                var code = stFailure == Win32StructDecodeFailure.ChecksumMismatch
                    ? "ChecksumMismatch"
                    : "InvalidHexStruct";
                diagnostics.Add(new ImportDiagnostic(
                    ImportCategory.FiltersAndNg,
                    ImportDiagnosticSeverity.Warning,
                    code,
                    sourceFile,
                    section,
                    $"フィルタ「{name}」の stValues デコードに失敗したためスキップしました ({stFailure})。"));
                unsupportedItems.Add(new ImportUnsupportedCandidate(
                    ImportCategory.FiltersAndNg,
                    name,
                    $"stValues バイナリ検証失敗 ({stFailure})",
                    section));
                continue;
            }

            if (payload.Length < 20)
            {
                diagnostics.Add(new ImportDiagnostic(
                    ImportCategory.FiltersAndNg,
                    ImportDiagnosticSeverity.Warning,
                    "InvalidHexStruct",
                    sourceFile,
                    section,
                    $"フィルタ「{name}」の stValues ペイロード長 ({payload.Length} バイト) が不足しているためスキップしました。"));
                unsupportedItems.Add(new ImportUnsupportedCandidate(
                    ImportCategory.FiltersAndNg,
                    name,
                    $"stValues 長さ不足 ({payload.Length} バイト)",
                    section));
                continue;
            }

            var flags = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(0, 4));
            var isEnabled = (flags & 0x00000001u) != 0;
            var rawFavorite = (flags & 0x00000002u) != 0;
            var rawDownload = (flags & 0x00000004u) != 0;
            var rawIgnore = (flags & 0x00000008u) != 0;
            var isIgnoreNg = rawIgnore || string.Equals(name, "NG", StringComparison.OrdinalIgnoreCase);
            var addToFavorites = !isIgnoreNg && rawFavorite;

            if (rawDownload)
            {
                diagnostics.Add(new ImportDiagnostic(
                    ImportCategory.FiltersAndNg,
                    ImportDiagnosticSeverity.Warning,
                    "FilterDownloadNotMapped",
                    sourceFile,
                    section,
                    $"フィルタ「{name}」のダウンロードリスト追加フラグは自動録画ルールへ自動変換しないため無視しました。"));
            }

            var basicFields = MapStValuesFields(flags);
            var ignoreCase = ResolveIgnoreCase(flags, sourceFile, section, name, diagnostics);

            var unknownFlags = flags & ~KnownStValuesFlagsMask;
            if (unknownFlags != 0)
            {
                diagnostics.Add(new ImportDiagnostic(
                    ImportCategory.FiltersAndNg,
                    ImportDiagnosticSeverity.Warning,
                    "FilterUnknownFlags",
                    sourceFile,
                    section,
                    $"フィルタ「{name}」に未確定のフラグビット (0x{unknownFlags:X8}) が含まれていたため既定値へフォールバックしました。"));
            }

            var hasNonZeroNumericRegion = false;
            for (var b = 20; b < payload.Length; b++)
            {
                if (payload[b] != 0)
                {
                    hasNonZeroNumericRegion = true;
                    break;
                }
            }

            if (hasNonZeroNumericRegion)
            {
                diagnostics.Add(new ImportDiagnostic(
                    ImportCategory.FiltersAndNg,
                    ImportDiagnosticSeverity.Warning,
                    "FilterUnsupportedNumericBytes",
                    sourceFile,
                    section,
                    $"フィルタ「{name}」の数値条件領域 (offset 20..{payload.Length - 1}) に非ゼロ値が含まれていましたが、未確定仕様のため既定値へフォールバックしました。"));
            }

            var enableTextColor = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4, 4)) != 0;
            var textColorRef = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(8, 4));
            var enableBgColor = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(12, 4)) != 0;
            var bgColorRef = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(16, 4));

            var textColorHex = enableTextColor ? Win32ColorRefConverter.ToHex(textColorRef) : null;
            var bgColorHex = enableBgColor ? Win32ColorRefConverter.ToHex(bgColorRef) : null;

            var wsSearch = doc.GetValue(section, "wsSearch") ?? string.Empty;
            if (!TryValidateRegexCondition(
                    wsSearch,
                    basicFields == ImportFilterFields.None ? ImportFilterFields.ChannelName : basicFields,
                    ignoreCase,
                    "基本検索",
                    sourceFile,
                    section,
                    name,
                    diagnostics,
                    out var basicCondition,
                    out var basicFailureReason))
            {
                unsupportedItems.Add(new ImportUnsupportedCandidate(
                    ImportCategory.FiltersAndNg,
                    name,
                    basicFailureReason!,
                    section));
                continue;
            }

            var wsAndSearch = doc.GetValue(section, "wsAndSearch") ?? string.Empty;
            var dwAndSearchHex = doc.GetValue(section, "dwAndSearch");
            ImportFilterTextCondition? andCondition = null;
            if (!string.IsNullOrEmpty(wsAndSearch))
            {
                var andFields = ImportFilterFields.Genre | ImportFilterFields.Detail | ImportFilterFields.Comment |
                    ImportFilterFields.Artist | ImportFilterFields.Title | ImportFilterFields.Album;
                if (Win32PrivateProfileStructCodec.TryDecode(dwAndSearchHex, out var andPayload, out var andFailure) &&
                    andPayload.Length >= 4)
                {
                    var andFlags = BinaryPrimitives.ReadUInt32LittleEndian(andPayload.AsSpan(0, 4));
                    var mappedAndFields = MapAndSearchFields(andFlags);
                    if (mappedAndFields != ImportFilterFields.None)
                    {
                        andFields = mappedAndFields;
                    }

                    if ((andFlags & ~KnownAndSearchFlagsMask) != 0)
                    {
                        diagnostics.Add(new ImportDiagnostic(
                            ImportCategory.FiltersAndNg,
                            ImportDiagnosticSeverity.Warning,
                            "FilterAndSearchUnknownFlags",
                            sourceFile,
                            section,
                            $"フィルタ「{name}」の dwAndSearch に未知の上位ビット (0x{andFlags:X8}) が含まれていました。"));
                    }
                }
                else if (!string.IsNullOrWhiteSpace(dwAndSearchHex))
                {
                    diagnostics.Add(new ImportDiagnostic(
                        ImportCategory.FiltersAndNg,
                        ImportDiagnosticSeverity.Warning,
                        "FilterAndSearchDecodeFailed",
                        sourceFile,
                        section,
                        $"フィルタ「{name}」の dwAndSearch 解析に失敗しました ({andFailure})。既定の検索対象フィールドを使用します。"));
                }

                if (!TryValidateRegexCondition(
                        wsAndSearch,
                        andFields,
                        ignoreCase,
                        "AND検索",
                        sourceFile,
                        section,
                        name,
                        diagnostics,
                        out andCondition,
                        out var andFailureReason))
                {
                    unsupportedItems.Add(new ImportUnsupportedCandidate(
                        ImportCategory.FiltersAndNg,
                        name,
                        andFailureReason!,
                        section));
                    continue;
                }
            }

            var rawAlarm = TrimOptionalPath(doc.GetValue(section, "wsAlarm"));
            string? validatedAlarm = null;
            if (rawAlarm is not null)
            {
                if (!IsValidLocalFilePath(rawAlarm, requiredExtension: null, _fileExists))
                {
                    diagnostics.Add(new ImportDiagnostic(
                        ImportCategory.FiltersAndNg,
                        ImportDiagnosticSeverity.Warning,
                        "FilterAlarmNotFound",
                        sourceFile,
                        section,
                        $"フィルタ「{name}」のアラーム音声ファイルが見つからないため音声設定をスキップしました: {rawAlarm}"));
                }
                else
                {
                    validatedAlarm = rawAlarm;
                    diagnostics.Add(new ImportDiagnostic(
                        ImportCategory.FiltersAndNg,
                        ImportDiagnosticSeverity.Info,
                        "FilterAlarmUnsupportedPerRule",
                        sourceFile,
                        section,
                        $"フィルタ「{name}」の個別アラーム音 ({rawAlarm}) は Nova のフィルタモデルで未対応のため、フィルタ条件のみ取り込みます。"));
                }
            }

            if (!addToFavorites && !isIgnoreNg && textColorHex is null && bgColorHex is null)
            {
                diagnostics.Add(new ImportDiagnostic(
                    ImportCategory.FiltersAndNg,
                    ImportDiagnosticSeverity.Warning,
                    "FilterNoMappedAction",
                    sourceFile,
                    section,
                    $"フィルタ「{name}」はお気に入り・NG・文字色・背景色のいずれも有効でないためスキップしました。"));
                unsupportedItems.Add(new ImportUnsupportedCandidate(
                    ImportCategory.FiltersAndNg,
                    name,
                    "処理（お気に入り・NG・色指定）が未設定です",
                    section));
                continue;
            }

            filters.Add(new ImportFilterCandidate(
                name,
                isEnabled,
                addToFavorites,
                isIgnoreNg,
                basicCondition,
                andCondition,
                textColorHex,
                bgColorHex,
                IncludeInFilterSort: true,
                SuppressNotification: isIgnoreNg,
                validatedAlarm,
                section));
        }
    }

    internal static ImportFilterFields MapStValuesFields(uint flags)
    {
        var result = ImportFilterFields.None;
        if ((flags & (1u << 4)) != 0) result |= ImportFilterFields.ChannelName;
        if ((flags & (1u << 5)) != 0) result |= ImportFilterFields.Genre;
        if ((flags & (1u << 6)) != 0) result |= ImportFilterFields.Detail;
        if ((flags & (1u << 7)) != 0) result |= ImportFilterFields.Comment;
        if ((flags & (1u << 8)) != 0) result |= ImportFilterFields.Artist;
        if ((flags & (1u << 9)) != 0) result |= ImportFilterFields.Title;
        if ((flags & (1u << 10)) != 0) result |= ImportFilterFields.Album;
        if ((flags & (1u << 11)) != 0) result |= ImportFilterFields.YellowPageName;
        if ((flags & (1u << 12)) != 0) result |= ImportFilterFields.YellowPageUrl;
        if ((flags & (1u << 13)) != 0) result |= ImportFilterFields.ContactUrl;
        if ((flags & (1u << 14)) != 0) result |= ImportFilterFields.TrackContactUrl;
        if ((flags & (1u << 15)) != 0) result |= ImportFilterFields.Type;
        // 注意: stValues では bit 16 = Status、bit 17 = ChannelId（Nova の列挙値とは順序が逆）
        if ((flags & (1u << 16)) != 0) result |= ImportFilterFields.Status;
        if ((flags & (1u << 17)) != 0) result |= ImportFilterFields.ChannelId;
        if ((flags & (1u << 18)) != 0) result |= ImportFilterFields.TrackerIp;
        return result;
    }

    private static ImportFilterFields MapAndSearchFields(uint dwAndFlags)
    {
        var result = ImportFilterFields.None;
        if ((dwAndFlags & (1u << 1)) != 0) result |= ImportFilterFields.ChannelName;
        if ((dwAndFlags & (1u << 2)) != 0) result |= ImportFilterFields.Genre;
        if ((dwAndFlags & (1u << 3)) != 0) result |= ImportFilterFields.Detail;
        if ((dwAndFlags & (1u << 4)) != 0) result |= ImportFilterFields.Comment;
        if ((dwAndFlags & (1u << 5)) != 0) result |= ImportFilterFields.Artist;
        if ((dwAndFlags & (1u << 6)) != 0) result |= ImportFilterFields.Title;
        if ((dwAndFlags & (1u << 7)) != 0) result |= ImportFilterFields.Album;
        if ((dwAndFlags & (1u << 8)) != 0) result |= ImportFilterFields.YellowPageName;
        if ((dwAndFlags & (1u << 9)) != 0) result |= ImportFilterFields.YellowPageUrl;
        if ((dwAndFlags & (1u << 10)) != 0) result |= ImportFilterFields.ContactUrl;
        if ((dwAndFlags & (1u << 11)) != 0) result |= ImportFilterFields.TrackContactUrl;
        if ((dwAndFlags & (1u << 12)) != 0) result |= ImportFilterFields.Type;
        if ((dwAndFlags & (1u << 13)) != 0) result |= ImportFilterFields.Status;
        if ((dwAndFlags & (1u << 14)) != 0) result |= ImportFilterFields.ChannelId;
        if ((dwAndFlags & (1u << 15)) != 0) result |= ImportFilterFields.TrackerIp;
        return result;
    }

    private static bool ResolveIgnoreCase(
        uint flags,
        string sourceFile,
        string section,
        string filterName,
        List<ImportDiagnostic> diagnostics)
    {
        var bit19 = (flags & (1u << 19)) != 0;
        var bit20 = (flags & (1u << 20)) != 0;
        if (bit19 == bit20)
        {
            return bit19;
        }

        diagnostics.Add(new ImportDiagnostic(
            ImportCategory.FiltersAndNg,
            ImportDiagnosticSeverity.Warning,
            "FilterAmbiguousCaseFlags",
            sourceFile,
            section,
            $"フィルタ「{filterName}」の検索オプションビット (bit 19/20) が片側のみ有効なため、大文字小文字を区別しない（既定値）へフォールバックしました。"));
        return true;
    }

    private static bool TryValidateRegexCondition(
        string pattern,
        ImportFilterFields fields,
        bool ignoreCase,
        string label,
        string sourceFile,
        string section,
        string filterName,
        List<ImportDiagnostic> diagnostics,
        out ImportFilterTextCondition? condition,
        out string? failureReason)
    {
        condition = null;
        failureReason = null;
        if (string.IsNullOrEmpty(pattern))
        {
            return true;
        }

        if (pattern.Length > MaximumFilterPatternCharacters)
        {
            failureReason = $"{label}の検索式が上限 ({MaximumFilterPatternCharacters} 文字) を超えています ({pattern.Length} 文字)";
            diagnostics.Add(new ImportDiagnostic(
                ImportCategory.FiltersAndNg,
                ImportDiagnosticSeverity.Warning,
                "FilterPatternTooLong",
                sourceFile,
                section,
                $"フィルタ「{filterName}」を隔離しました: {failureReason}"));
            return false;
        }

        try
        {
            var options = RegexOptions.CultureInvariant |
                (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
            _ = new Regex(pattern, options, RegexValidationTimeout);
        }
        catch (ArgumentException exception)
        {
            failureReason = $"{label}の正規表現が不正です: {exception.Message}";
            diagnostics.Add(new ImportDiagnostic(
                ImportCategory.FiltersAndNg,
                ImportDiagnosticSeverity.Warning,
                "FilterInvalidRegex",
                sourceFile,
                section,
                $"フィルタ「{filterName}」を隔離しました: {failureReason}"));
            return false;
        }

        condition = new ImportFilterTextCondition(pattern, fields, UseRegex: true, IgnoreCase: ignoreCase);
        return true;
    }

    private static string? TrimOptionalPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            trimmed = trimmed[1..^1].Trim();
        }

        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    private static bool IsValidLocalFilePath(
        string path,
        string? requiredExtension,
        Func<string, bool> fileExists)
    {
        if (path.Any(static ch => ch < ' ' || ch is '"' or '<' or '>' or '|' or '?' or '*'))
        {
            return false;
        }

        if (!Path.IsPathFullyQualified(path))
        {
            return false;
        }

        if (requiredExtension is not null &&
            !string.Equals(Path.GetExtension(path), requiredExtension, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return fileExists(path);
    }

    private static bool IsValidExistingDirectoryPath(
        string path,
        Func<string, bool> directoryExists)
    {
        if (path.Any(static ch => ch < ' ' || ch is '"' or '<' or '>' or '|' or '?' or '*'))
        {
            return false;
        }

        if (!Path.IsPathFullyQualified(path))
        {
            return false;
        }

        return directoryExists(path);
    }
}
