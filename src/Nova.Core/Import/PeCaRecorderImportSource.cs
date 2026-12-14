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
                var iniReader = new PeCaRecorderIniReader(_fileExists, _directoryExists);
                iniReader.Parse(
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
                var filterReader = new PeCaRecorderFilterIniReader(_fileExists);
                filterReader.Parse(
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

    internal static bool TryNormalizeYellowPageUri(
        string rawUrl,
        out Uri? uri,
        out bool wasNormalized,
        out string? errorReason) =>
        PeCaRecorderIniReader.TryNormalizeYellowPageUri(rawUrl, out uri, out wasNormalized, out errorReason);

    internal static ImportFilterFields MapStValuesFields(uint flags) =>
        PeCaRecorderFilterIniReader.MapStValuesFields(flags);

    internal static string? TrimOptionalPath(string? value)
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

    internal static bool IsValidLocalFilePath(
        string path,
        string? requiredExtension,
        Func<string, bool> fileExists)
    {
        if (string.IsNullOrWhiteSpace(path) ||
            IsUncOrDevicePath(path) ||
            path.Any(static ch => ch < ' ' || ch is '"' or '<' or '>' or '|' or '?' or '*'))
        {
            return false;
        }

        if (!Path.IsPathFullyQualified(path))
        {
            return false;
        }

        var fileName = Path.GetFileName(path);
        if (string.IsNullOrEmpty(fileName) || fileName.Contains(':', StringComparison.Ordinal))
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

    internal static bool IsValidExistingDirectoryPath(
        string path,
        Func<string, bool> directoryExists)
    {
        if (string.IsNullOrWhiteSpace(path) ||
            IsUncOrDevicePath(path) ||
            path.Any(static ch => ch < ' ' || ch is '"' or '<' or '>' or '|' or '?' or '*'))
        {
            return false;
        }

        if (!Path.IsPathFullyQualified(path))
        {
            return false;
        }

        return directoryExists(path);
    }

    private static bool IsUncOrDevicePath(string path) =>
        path.Length >= 2 &&
        path[0] is '\\' or '/' &&
        path[1] is '\\' or '/';
}
