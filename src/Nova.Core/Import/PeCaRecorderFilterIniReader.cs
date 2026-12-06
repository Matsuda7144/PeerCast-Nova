using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;

namespace PeerCast.Nova.Core.Import;

/// <summary>
/// <c>Filter.ini</c>（<c>stValues</c> / <c>dwAndSearch</c> バイナリ構造および正規表現条件）の解析を担当する。
/// </summary>
internal sealed class PeCaRecorderFilterIniReader
{
    private const int MaximumFilterCount = 2000;
    private const uint KnownStValuesFlagsMask = 0x2D9FFFFFu;
    private const uint KnownAndSearchFlagsMask = 0x0000FFFFu;
    private static readonly TimeSpan RegexValidationTimeout = TimeSpan.FromMilliseconds(200);

    private readonly Func<string, bool> _fileExists;

    public PeCaRecorderFilterIniReader(Func<string, bool> fileExists)
    {
        _fileExists = fileExists;
    }

    public void Parse(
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

            var rawAlarm = PeCaRecorderImportSource.TrimOptionalPath(doc.GetValue(section, "wsAlarm"));
            string? validatedAlarm = null;
            if (rawAlarm is not null)
            {
                if (!PeCaRecorderImportSource.IsValidLocalFilePath(rawAlarm, requiredExtension: null, _fileExists))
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

        if (pattern.Length > PeCaRecorderImportSource.MaximumFilterPatternCharacters)
        {
            failureReason = $"{label}の検索式が上限 ({PeCaRecorderImportSource.MaximumFilterPatternCharacters} 文字) を超えています ({pattern.Length} 文字)";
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
}
