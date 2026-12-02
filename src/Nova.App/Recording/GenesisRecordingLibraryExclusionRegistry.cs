using System.Security;
using System.Text.Json;

namespace PeerCast.Nova.App;

internal enum GenesisRecordingLibraryExcludeStatus
{
    Excluded,
    AlreadyExcluded,
    InvalidPath,
    CapacityReached,
    Failed,
}

internal sealed record GenesisRecordingLibraryExcludeResult(
    GenesisRecordingLibraryExcludeStatus Status,
    string? Message = null)
{
    public bool Succeeded => Status is
        GenesisRecordingLibraryExcludeStatus.Excluded or
        GenesisRecordingLibraryExcludeStatus.AlreadyExcluded;
}

/// <summary>
/// 録画ライブラリ一覧から除外されたファイルパスを保持・永続化するレジストリ。
/// 実ファイルの削除は行わず、一覧表示からのみ除外する。
/// </summary>
internal sealed class GenesisRecordingLibraryExclusionRegistry
{
    internal const int CurrentSchemaVersion = 1;
    internal const int MaximumExcludedPathCount = 10_000;
    internal const int MaximumByteCount = 4 * 1024 * 1024;
    private const string DefaultFileName = "recording-library-exclusions.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        MaxDepth = 8,
    };

    private static StringComparer PathComparer => GenesisRecordingLibraryKnownRootRegistry.PathComparer;

    private readonly object _gate = new();
    private readonly string? _filePath;
    private readonly HashSet<string> _excludedPaths = new(PathComparer);

    internal GenesisRecordingLibraryExclusionRegistry(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath) ? null : Path.GetFullPath(filePath);
        LoadIfExists();
    }

    internal static string? ResolveSiblingPath(string? historyStorePath)
    {
        if (string.IsNullOrWhiteSpace(historyStorePath))
        {
            return null;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(historyStorePath));
        return string.IsNullOrWhiteSpace(directory)
            ? null
            : Path.Combine(directory, DefaultFileName);
    }

    internal IReadOnlySet<string> GetSnapshot()
    {
        lock (_gate)
        {
            return new HashSet<string>(_excludedPaths, PathComparer);
        }
    }

    internal bool Contains(string? path)
    {
        if (!GenesisRecordingLibraryKnownRootRegistry.TryNormalize(path, out var normalized) || normalized is null)
        {
            return false;
        }

        lock (_gate)
        {
            return _excludedPaths.Contains(normalized);
        }
    }

    internal GenesisRecordingLibraryExcludeResult Exclude(string? path)
    {
        if (!GenesisRecordingLibraryKnownRootRegistry.TryNormalize(path, out var normalized) || normalized is null)
        {
            return new(
                GenesisRecordingLibraryExcludeStatus.InvalidPath,
                "指定されたファイルパスが有効ではありません。");
        }

        lock (_gate)
        {
            if (_excludedPaths.Contains(normalized))
            {
                return new(GenesisRecordingLibraryExcludeStatus.AlreadyExcluded);
            }

            if (_excludedPaths.Count >= MaximumExcludedPathCount)
            {
                return new(
                    GenesisRecordingLibraryExcludeStatus.CapacityReached,
                    $"ライブラリ除外パスの上限（{MaximumExcludedPathCount} 件）に達しています。");
            }

            _excludedPaths.Add(normalized);
            if (!TrySaveLocked(out var error))
            {
                _excludedPaths.Remove(normalized);
                return new(
                    GenesisRecordingLibraryExcludeStatus.Failed,
                    error ?? "ライブラリ除外リストを保存できませんでした。");
            }

            return new(GenesisRecordingLibraryExcludeStatus.Excluded);
        }
    }

    internal bool Remove(string? path)
    {
        if (!GenesisRecordingLibraryKnownRootRegistry.TryNormalize(path, out var normalized) || normalized is null)
        {
            return false;
        }

        lock (_gate)
        {
            if (!_excludedPaths.Remove(normalized))
            {
                return false;
            }

            if (!TrySaveLocked(out _))
            {
                _excludedPaths.Add(normalized);
                return false;
            }

            return true;
        }
    }

    private void LoadIfExists()
    {
        if (_filePath is null)
        {
            return;
        }

        try
        {
            if (!File.Exists(_filePath))
            {
                return;
            }

            var info = new FileInfo(_filePath);
            if (info.Length <= 0 || info.Length > MaximumByteCount)
            {
                return;
            }

            var bytes = File.ReadAllBytes(_filePath);
            var document = JsonSerializer.Deserialize<StorageDocument>(bytes, JsonOptions);
            if (document is null ||
                document.SchemaVersion != CurrentSchemaVersion ||
                document.ExcludedPaths is null)
            {
                return;
            }

            foreach (var rawPath in document.ExcludedPaths)
            {
                if (_excludedPaths.Count >= MaximumExcludedPathCount)
                {
                    break;
                }

                if (GenesisRecordingLibraryKnownRootRegistry.TryNormalize(rawPath, out var normalized) &&
                    normalized is not null)
                {
                    _excludedPaths.Add(normalized);
                }
            }
        }
        catch (Exception exception) when (IsSafeLoadFailure(exception))
        {
            _excludedPaths.Clear();
        }
    }

    private bool TrySaveLocked(out string? error)
    {
        error = null;
        if (_filePath is null)
        {
            return true;
        }

        string? temporary = null;
        try
        {
            var document = new StorageDocument
            {
                SchemaVersion = CurrentSchemaVersion,
                ExcludedPaths = _excludedPaths.OrderBy(static p => p, PathComparer).ToArray(),
            };

            var bytes = JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions);
            if (bytes.Length > MaximumByteCount)
            {
                error = "ライブラリ除外リストがサイズ上限を超えています。";
                return false;
            }

            var directory = Path.GetDirectoryName(_filePath)!;
            Directory.CreateDirectory(directory);
            temporary = Path.Combine(directory, $".{Path.GetFileName(_filePath)}.{Guid.NewGuid():N}.tmp");
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, _filePath, overwrite: true);
            return true;
        }
        catch (Exception exception) when (IsSafeSaveFailure(exception))
        {
            error = $"ライブラリ除外リストを保存できませんでした:\n{exception.Message}";
            return false;
        }
        finally
        {
            if (temporary is not null)
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (Exception exception) when (IsSafeSaveFailure(exception))
                {
                }
            }
        }
    }

    private static bool IsSafeLoadFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or SecurityException or
            JsonException or ArgumentException or NotSupportedException;

    private static bool IsSafeSaveFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or SecurityException or
            JsonException or ArgumentException or NotSupportedException;

    private sealed class StorageDocument
    {
        public int SchemaVersion { get; init; }
        public string[]? ExcludedPaths { get; init; }
    }
}
