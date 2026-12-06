using System.Globalization;

namespace PeerCast.Nova.Core.Import;

/// <summary>
/// <c>PeCaRecorder.ini</c>（Yellow Pages・自動更新・通知・録画・外部プレイヤー）の解析を担当する。
/// </summary>
internal sealed class PeCaRecorderIniReader
{
    private const int MaximumYellowPageCount = 1000;
    private const int MaximumPlayerCount = 256;

    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, bool> _directoryExists;

    public PeCaRecorderIniReader(
        Func<string, bool> fileExists,
        Func<string, bool> directoryExists)
    {
        _fileExists = fileExists;
        _directoryExists = directoryExists;
    }

    public void Parse(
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

        // 実データに混在する末尾の「空白（全角含む）+ /」（例: "http://example.com/index.txt /"）を安全に除去する。
        var cleaned = trimmed;
        while (cleaned.EndsWith('/'))
        {
            var withoutSlash = cleaned[..^1];
            var trimmedEnd = withoutSlash.TrimEnd();
            if (trimmedEnd.Length == withoutSlash.Length)
            {
                break;
            }

            cleaned = trimmedEnd;
            wasNormalized = true;
        }

        // .NET の Uri.TryCreate が残余の空白を %20 に補完して通過させないよう明示的に拒否する。
        if (cleaned.Any(char.IsWhiteSpace))
        {
            errorReason = "URL 内に不正な空白文字が含まれています";
            return false;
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
        var rawSoundPath = PeCaRecorderImportSource.TrimOptionalPath(doc.GetValue("Notify", "wsNotifyNewAlarm"));

        string? validatedSoundPath = null;
        if (rawSoundPath is not null)
        {
            if (PeCaRecorderImportSource.IsValidLocalFilePath(rawSoundPath, requiredExtension: null, _fileExists))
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

        var rawDirectory = PeCaRecorderImportSource.TrimOptionalPath(doc.GetValue("Download", "wsDownloadPath"));
        string? validatedDirectory = null;
        if (rawDirectory is not null)
        {
            if (PeCaRecorderImportSource.IsValidExistingDirectoryPath(rawDirectory, _directoryExists))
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

            var rawPath = PeCaRecorderImportSource.TrimOptionalPath(doc.GetValue(section, "wsPath"));
            if (rawPath is null)
            {
                continue;
            }

            if (!PeCaRecorderImportSource.IsValidLocalFilePath(rawPath, ".exe", _fileExists))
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

    internal static string? TryConvertPlayerArguments(string? rawArgs, out string? warning)
    {
        warning = null;
        if (string.IsNullOrWhiteSpace(rawArgs))
        {
            return null;
        }

        var trimmed = rawArgs.Trim();
        var tokens = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 2 &&
            (tokens[0] is "\"$x\"" or "$x") &&
            (tokens[1] is "\"$0\"" or "$0"))
        {
            return "\"{url}\" \"{title}\"";
        }

        if (tokens.Length == 1 && (tokens[0] is "\"$x\"" or "$x"))
        {
            return "\"{url}\"";
        }

        warning = $"外部プレイヤー起動引数 ({trimmed}) には未対応の変数または説明文等が含まれるため、既定引数を使用します。";
        return null;
    }
}
