using System.Globalization;
using PeerCast.Nova.Core.Recording;

namespace PeerCast.Nova.App;

internal enum GenesisRecordingOutputDirectorySaveResult
{
    Saved,
    Invalid,
    Unavailable,
}

internal sealed record GenesisRecordingOutputDirectoryPresentation(
    string? ConfiguredDirectory,
    string EffectiveDirectory,
    string CurrentRuntimeDirectory,
    bool UsesDefault,
    string Notice,
    string? Error);

/// <summary>
/// App-global destination settings. Saving takes effect immediately for new
/// recording sessions without modifying any already-active writer.
/// </summary>
internal sealed class GenesisRecordingOutputDirectorySettings
{
    internal const string NextStartNotice = "録画保存先の変更は新規録画から即時に反映されます（録画中の出力先はそのまま維持されます）。";
    private readonly NovaSettingsStore _store;
    private readonly string _defaultDirectory;
    private readonly object _gate = new();
    private string? _configuredDirectory;
    private int? _configuredTimeshiftRetentionHours;
    private int? _configuredTimeshiftMaxTotalGigabytes;
    private bool _autoRemuxRecordingToMp4;
    private bool _deleteFlvAfterAutoRemux;
    private string? _error;

    internal event Action<string>? EffectiveDirectoryChanged;
    internal event Action<RecordingTimeshiftPolicy>? TimeshiftPolicyChanged;

    internal GenesisRecordingOutputDirectorySettings(NovaSettingsStore store, string defaultDirectory)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (!TryNormalize(defaultDirectory, out var normalizedDefault))
        {
            throw new ArgumentException("The default recording directory must be absolute.", nameof(defaultDirectory));
        }

        _store = store;
        _defaultDirectory = normalizedDefault!;
        try
        {
            var options = store.Load();
            var configured = options.RecordingOutputDirectory;
            if (configured is not null)
            {
                if (TryNormalize(configured, out var normalized))
                {
                    _configuredDirectory = normalized;
                }
                else
                {
                    _error = "保存済みの録画保存先が無効です。今回は既定の保存先を使用します。";
                }
            }

            if (options.TimeshiftRetentionHours is { } hours)
            {
                if (hours is >= 0 and <= RecordingTimeshiftPolicy.MaxRetentionHours)
                {
                    _configuredTimeshiftRetentionHours = hours;
                }
                else
                {
                    _error ??= "保存済みのタイムシフト保持期限が無効です。既定値を使用します。";
                }
            }

            if (options.TimeshiftMaxTotalGigabytes is { } maxGb)
            {
                if (maxGb is >= 0 and <= RecordingTimeshiftPolicy.MaxTotalGigabytes)
                {
                    _configuredTimeshiftMaxTotalGigabytes = maxGb;
                }
                else
                {
                    _error ??= "保存済みのタイムシフト最大容量が無効です。既定値を使用します。";
                }
            }

            _autoRemuxRecordingToMp4 = options.AutoRemuxRecordingToMp4;
            _deleteFlvAfterAutoRemux = options.DeleteFlvAfterAutoRemux;
        }
        catch (Exception exception) when (IsSettingsFailure(exception))
        {
            _error = "設定を読み込めませんでした。今回は既定の録画保存先を使用します。";
        }
    }

    public string CurrentRuntimeDirectory
    {
        get
        {
            lock (_gate)
            {
                return _configuredDirectory ?? _defaultDirectory;
            }
        }
    }

    internal string DefaultDirectory => _defaultDirectory;

    public int CurrentTimeshiftRetentionHours
    {
        get
        {
            lock (_gate)
            {
                return _configuredTimeshiftRetentionHours ?? RecordingTimeshiftPolicy.DefaultRetentionHours;
            }
        }
    }

    public int CurrentTimeshiftMaxTotalGigabytes
    {
        get
        {
            lock (_gate)
            {
                return _configuredTimeshiftMaxTotalGigabytes ?? RecordingTimeshiftPolicy.DefaultMaxTotalGigabytes;
            }
        }
    }

    public int? ConfiguredTimeshiftRetentionHours
    {
        get
        {
            lock (_gate)
            {
                return _configuredTimeshiftRetentionHours;
            }
        }
    }

    public int? ConfiguredTimeshiftMaxTotalGigabytes
    {
        get
        {
            lock (_gate)
            {
                return _configuredTimeshiftMaxTotalGigabytes;
            }
        }
    }

    public RecordingTimeshiftPolicy EffectiveTimeshiftPolicy
    {
        get
        {
            lock (_gate)
            {
                return RecordingTimeshiftPolicy.FromConfiguredValues(
                    _configuredTimeshiftRetentionHours,
                    _configuredTimeshiftMaxTotalGigabytes);
            }
        }
    }

    public bool AutoRemuxRecordingToMp4
    {
        get
        {
            lock (_gate)
            {
                return _autoRemuxRecordingToMp4;
            }
        }
    }

    public bool DeleteFlvAfterAutoRemux
    {
        get
        {
            lock (_gate)
            {
                return _deleteFlvAfterAutoRemux;
            }
        }
    }

    internal static string FormatAutoRemuxSummary(bool autoRemux, bool deleteFlv) =>
        !autoRemux
            ? "無効"
            : deleteFlv
                ? "有効（変換後に元 FLV を削除）"
                : "有効（元 FLV を保持）";

    internal static string FormatTimeshiftRetentionSummary(int hours, int maxGb)
    {
        var periodText = hours == 0
            ? "無期限"
            : hours % 24 == 0
                ? string.Create(CultureInfo.InvariantCulture, $"{hours / 24}日間（{hours}時間）")
                : string.Create(CultureInfo.InvariantCulture, $"{hours}時間");
        var capacityText = maxGb == 0
            ? "容量無制限"
            : string.Create(CultureInfo.InvariantCulture, $"{maxGb} GB");
        return $"{periodText} / {capacityText}";
    }

    public GenesisRecordingOutputDirectoryPresentation Presentation
    {
        get
        {
            lock (_gate)
            {
                var effective = _configuredDirectory ?? _defaultDirectory;
                return new(_configuredDirectory, effective,
                    effective, _configuredDirectory is null, NextStartNotice, _error);
            }
        }
    }

    internal static GenesisRecordingOutputDirectorySettings CreateSystem() =>
        new(NovaSettingsStore.CreateDefault(), ResolveDefaultDirectory());

    internal static string ResolveDefaultDirectory() => ResolveDefaultDirectory(
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    internal static string ResolveDefaultDirectory(string videos, string localApplicationData) =>
        Path.GetFullPath(Path.Combine(string.IsNullOrWhiteSpace(videos) ? localApplicationData : videos,
            "PeerCast Nova", "Recordings"));

    internal static bool TryNormalize(string? value, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        try
        {
            var candidate = value.Trim();
            if (!Path.IsPathFullyQualified(candidate) || candidate.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            {
                return false;
            }

            if (OperatingSystem.IsWindows())
            {
                // Ordinary absolute drive/UNC paths only. Device paths and
                // invalid component characters are not destination settings.
                if (candidate.StartsWith(@"\\?\", StringComparison.Ordinal) ||
                    candidate.StartsWith(@"\\.\", StringComparison.Ordinal) ||
                    candidate.IndexOfAny(['<', '>', '"', '|', '?', '*']) >= 0 ||
                    candidate[Path.GetPathRoot(candidate)!.Length..].Contains(':'))
                {
                    return false;
                }
                foreach (var component in candidate[Path.GetPathRoot(candidate)!.Length..]
                    .Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
                {
                    if (component is "." or "..") continue;
                    var deviceName = component.Split('.')[0].ToUpperInvariant();
                    if (component.EndsWith('.') || component.EndsWith(' ') ||
                        deviceName is "CON" or "PRN" or "AUX" or "NUL" ||
                        (deviceName.Length == 4 && deviceName[3] is >= '1' and <= '9' &&
                            (deviceName.StartsWith("COM", StringComparison.Ordinal) ||
                             deviceName.StartsWith("LPT", StringComparison.Ordinal))))
                    {
                        return false;
                    }
                }
            }

            normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public GenesisRecordingOutputDirectorySaveResult Save(string? value)
    {
        if (!TryNormalize(value, out var normalized))
        {
            lock (_gate)
            {
                _error = "有効な絶対パスを入力してください。設定は変更されていません。";
            }
            return GenesisRecordingOutputDirectorySaveResult.Invalid;
        }

        return Persist(normalized);
    }

    public GenesisRecordingOutputDirectorySaveResult ResetToDefault() => Persist(null);

    public GenesisRecordingOutputDirectorySaveResult SaveTimeshiftPolicy(
        int? retentionHours,
        int? maxTotalGigabytes)
    {
        if (!TryValidateTimeshiftValues(retentionHours, maxTotalGigabytes, out var validationError))
        {
            lock (_gate)
            {
                _error = validationError;
            }
            return GenesisRecordingOutputDirectorySaveResult.Invalid;
        }

        return PersistTimeshift(retentionHours, maxTotalGigabytes);
    }

    public GenesisRecordingOutputDirectorySaveResult SaveRecordingSettings(
        string? directoryValue,
        bool updateDirectory,
        int? retentionHours,
        int? maxTotalGigabytes,
        bool? autoRemuxToMp4 = null,
        bool? deleteFlvAfterAutoRemux = null)
    {
        string? normalizedDirectory = null;
        if (updateDirectory && !TryNormalize(directoryValue, out normalizedDirectory))
        {
            lock (_gate)
            {
                _error = "有効な絶対パスを入力してください。設定は変更されていません。";
            }
            return GenesisRecordingOutputDirectorySaveResult.Invalid;
        }

        if (!TryValidateTimeshiftValues(retentionHours, maxTotalGigabytes, out var validationError))
        {
            lock (_gate)
            {
                _error = validationError;
            }
            return GenesisRecordingOutputDirectorySaveResult.Invalid;
        }

        string? changedDirectory = null;
        RecordingTimeshiftPolicy? changedPolicy = null;
        lock (_gate)
        {
            try
            {
                var previousEffective = _configuredDirectory ?? _defaultDirectory;
                var previousPolicy = RecordingTimeshiftPolicy.FromConfiguredValues(
                    _configuredTimeshiftRetentionHours,
                    _configuredTimeshiftMaxTotalGigabytes);
                var targetDirectory = updateDirectory ? normalizedDirectory : _configuredDirectory;
                var targetAutoRemux = autoRemuxToMp4 ?? _autoRemuxRecordingToMp4;
                var targetDeleteFlv = deleteFlvAfterAutoRemux ?? _deleteFlvAfterAutoRemux;
                _store.UpdateAsync(current => current with
                {
                    RecordingOutputDirectory = targetDirectory,
                    TimeshiftRetentionHours = retentionHours,
                    TimeshiftMaxTotalGigabytes = maxTotalGigabytes,
                    AutoRemuxRecordingToMp4 = targetAutoRemux,
                    DeleteFlvAfterAutoRemux = targetDeleteFlv,
                }).GetAwaiter().GetResult();

                _configuredDirectory = targetDirectory;
                _configuredTimeshiftRetentionHours = retentionHours;
                _configuredTimeshiftMaxTotalGigabytes = maxTotalGigabytes;
                _autoRemuxRecordingToMp4 = targetAutoRemux;
                _deleteFlvAfterAutoRemux = targetDeleteFlv;
                _error = null;

                var nextEffective = _configuredDirectory ?? _defaultDirectory;
                if (!string.Equals(previousEffective, nextEffective, StringComparison.Ordinal))
                {
                    changedDirectory = nextEffective;
                }

                var nextPolicy = RecordingTimeshiftPolicy.FromConfiguredValues(retentionHours, maxTotalGigabytes);
                if (previousPolicy != nextPolicy)
                {
                    changedPolicy = nextPolicy;
                }
            }
            catch (Exception exception) when (IsSettingsFailure(exception))
            {
                _error = "設定を保存できませんでした。設定は変更されていません。";
                return GenesisRecordingOutputDirectorySaveResult.Unavailable;
            }
        }

        if (changedDirectory is not null)
        {
            EffectiveDirectoryChanged?.Invoke(changedDirectory);
        }

        if (changedPolicy is not null)
        {
            TimeshiftPolicyChanged?.Invoke(changedPolicy);
        }

        return GenesisRecordingOutputDirectorySaveResult.Saved;
    }

    internal void ReloadFromStore()
    {
        string? changedDirectory = null;
        RecordingTimeshiftPolicy? changedPolicy = null;
        lock (_gate)
        {
            var previousEffective = _configuredDirectory ?? _defaultDirectory;
            var previousPolicy = RecordingTimeshiftPolicy.FromConfiguredValues(
                _configuredTimeshiftRetentionHours,
                _configuredTimeshiftMaxTotalGigabytes);
            try
            {
                var options = _store.Load();
                string? nextDirectory = null;
                string? nextError = null;
                if (options.RecordingOutputDirectory is { } configured)
                {
                    if (TryNormalize(configured, out var normalized))
                    {
                        nextDirectory = normalized;
                    }
                    else
                    {
                        nextError = "保存済みの録画保存先が無効です。今回は既定の保存先を使用します。";
                    }
                }

                int? nextRetentionHours = null;
                if (options.TimeshiftRetentionHours is { } hours)
                {
                    if (hours is >= 0 and <= RecordingTimeshiftPolicy.MaxRetentionHours)
                    {
                        nextRetentionHours = hours;
                    }
                    else
                    {
                        nextError ??= "保存済みのタイムシフト保持期限が無効です。既定値を使用します。";
                    }
                }

                int? nextMaxGb = null;
                if (options.TimeshiftMaxTotalGigabytes is { } maxGb)
                {
                    if (maxGb is >= 0 and <= RecordingTimeshiftPolicy.MaxTotalGigabytes)
                    {
                        nextMaxGb = maxGb;
                    }
                    else
                    {
                        nextError ??= "保存済みのタイムシフト最大容量が無効です。既定値を使用します。";
                    }
                }

                _configuredDirectory = nextDirectory;
                _configuredTimeshiftRetentionHours = nextRetentionHours;
                _configuredTimeshiftMaxTotalGigabytes = nextMaxGb;
                _autoRemuxRecordingToMp4 = options.AutoRemuxRecordingToMp4;
                _deleteFlvAfterAutoRemux = options.DeleteFlvAfterAutoRemux;
                _error = nextError;

                var nextEffective = _configuredDirectory ?? _defaultDirectory;
                if (!string.Equals(previousEffective, nextEffective, StringComparison.Ordinal))
                {
                    changedDirectory = nextEffective;
                }

                var nextPolicy = RecordingTimeshiftPolicy.FromConfiguredValues(
                    _configuredTimeshiftRetentionHours,
                    _configuredTimeshiftMaxTotalGigabytes);
                if (previousPolicy != nextPolicy)
                {
                    changedPolicy = nextPolicy;
                }
            }
            catch (Exception exception) when (IsSettingsFailure(exception))
            {
                _error = "設定を読み込めませんでした。";
            }
        }

        if (changedDirectory is not null)
        {
            EffectiveDirectoryChanged?.Invoke(changedDirectory);
        }

        if (changedPolicy is not null)
        {
            TimeshiftPolicyChanged?.Invoke(changedPolicy);
        }
    }

    private static bool TryValidateTimeshiftValues(
        int? retentionHours,
        int? maxTotalGigabytes,
        out string? error)
    {
        if (retentionHours is { } h && (h < 0 || h > RecordingTimeshiftPolicy.MaxRetentionHours))
        {
            error = $"タイムシフト保持時間は 0〜{RecordingTimeshiftPolicy.MaxRetentionHours} の整数で入力してください（0=無期限）。";
            return false;
        }

        if (maxTotalGigabytes is { } gb && (gb < 0 || gb > RecordingTimeshiftPolicy.MaxTotalGigabytes))
        {
            error = $"タイムシフト最大容量は 0〜{RecordingTimeshiftPolicy.MaxTotalGigabytes} GB の整数で入力してください（0=無制限）。";
            return false;
        }

        error = null;
        return true;
    }

    private GenesisRecordingOutputDirectorySaveResult PersistTimeshift(int? retentionHours, int? maxTotalGigabytes)
    {
        RecordingTimeshiftPolicy? changedPolicy = null;
        lock (_gate)
        {
            try
            {
                var previousPolicy = RecordingTimeshiftPolicy.FromConfiguredValues(
                    _configuredTimeshiftRetentionHours,
                    _configuredTimeshiftMaxTotalGigabytes);
                _store.UpdateAsync(current => current with
                {
                    TimeshiftRetentionHours = retentionHours,
                    TimeshiftMaxTotalGigabytes = maxTotalGigabytes,
                }).GetAwaiter().GetResult();
                _configuredTimeshiftRetentionHours = retentionHours;
                _configuredTimeshiftMaxTotalGigabytes = maxTotalGigabytes;
                _error = null;
                var nextPolicy = RecordingTimeshiftPolicy.FromConfiguredValues(retentionHours, maxTotalGigabytes);
                if (previousPolicy != nextPolicy)
                {
                    changedPolicy = nextPolicy;
                }
            }
            catch (Exception exception) when (IsSettingsFailure(exception))
            {
                _error = "設定を保存できませんでした。タイムシフト設定は変更されていません。";
                return GenesisRecordingOutputDirectorySaveResult.Unavailable;
            }
        }

        if (changedPolicy is not null)
        {
            TimeshiftPolicyChanged?.Invoke(changedPolicy);
        }

        return GenesisRecordingOutputDirectorySaveResult.Saved;
    }

    private GenesisRecordingOutputDirectorySaveResult Persist(string? configured)
    {
        string? changedDirectory = null;
        lock (_gate)
        {
            try
            {
                var previousEffective = _configuredDirectory ?? _defaultDirectory;
                // Read the current document rather than writing a startup
                // snapshot over unrelated settings (including NAT options).
                _store.UpdateAsync(current => current with { RecordingOutputDirectory = configured })
                    .GetAwaiter().GetResult();
                _configuredDirectory = configured;
                _error = null;
                var nextEffective = _configuredDirectory ?? _defaultDirectory;
                if (!string.Equals(previousEffective, nextEffective, StringComparison.Ordinal))
                {
                    changedDirectory = nextEffective;
                }
            }
            catch (Exception exception) when (IsSettingsFailure(exception))
            {
                _error = "設定を保存できませんでした。保存先の設定は変更されていません。";
                return GenesisRecordingOutputDirectorySaveResult.Unavailable;
            }
        }

        if (changedDirectory is not null)
        {
            EffectiveDirectoryChanged?.Invoke(changedDirectory);
        }

        return GenesisRecordingOutputDirectorySaveResult.Saved;
    }

    private static bool IsSettingsFailure(Exception exception) =>
        exception is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or
            NotSupportedException or ArgumentException;
}
