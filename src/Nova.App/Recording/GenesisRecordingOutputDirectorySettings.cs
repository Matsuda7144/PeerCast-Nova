using System.Globalization;
using PeerCast.Nova.Core.Recording;
using PeerCast.Nova.Foundation.Configuration;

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
    private Task _pendingSave = Task.CompletedTask;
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

    // 同期 API は既存呼び出し元（テスト・従来ウィンドウ）向けの互換ラッパー。
    // ストア側は ConfigureAwait(false) で完結するためデッドロックはしないが、
    // UI スレッドからは *Async を使い、完了処理を UI スレッドへ戻すこと。
    public GenesisRecordingOutputDirectorySaveResult Save(string? value) =>
        SaveAsync(value).GetAwaiter().GetResult();

    public GenesisRecordingOutputDirectorySaveResult ResetToDefault() =>
        ResetToDefaultAsync().GetAwaiter().GetResult();

    public GenesisRecordingOutputDirectorySaveResult SaveTimeshiftPolicy(
        int? retentionHours,
        int? maxTotalGigabytes) =>
        SaveTimeshiftPolicyAsync(retentionHours, maxTotalGigabytes).GetAwaiter().GetResult();

    public GenesisRecordingOutputDirectorySaveResult SaveRecordingSettings(
        string? directoryValue,
        bool updateDirectory,
        int? retentionHours,
        int? maxTotalGigabytes,
        bool? autoRemuxToMp4 = null,
        bool? deleteFlvAfterAutoRemux = null) =>
        SaveRecordingSettingsAsync(
            directoryValue,
            updateDirectory,
            retentionHours,
            maxTotalGigabytes,
            autoRemuxToMp4,
            deleteFlvAfterAutoRemux).GetAwaiter().GetResult();

    public GenesisRecordingOutputDirectorySaveResult ResetRecordingSettings() =>
        ResetRecordingSettingsAsync().GetAwaiter().GetResult();

    public Task<GenesisRecordingOutputDirectorySaveResult> SaveAsync(string? value)
    {
        if (!TryNormalize(value, out var normalized))
        {
            return Task.FromResult(Reject("有効な絶対パスを入力してください。設定は変更されていません。"));
        }

        return PersistDirectoryAsync(normalized);
    }

    public Task<GenesisRecordingOutputDirectorySaveResult> ResetToDefaultAsync() => PersistDirectoryAsync(null);

    public Task<GenesisRecordingOutputDirectorySaveResult> ResetRecordingSettingsAsync() =>
        PersistAsync(
            static _ => new ConfiguredState(
                Directory: null,
                RetentionHours: null,
                MaxTotalGigabytes: null,
                AutoRemux: false,
                DeleteFlv: false),
            static (current, next) => current with
            {
                RecordingOutputDirectory = next.Directory,
                TimeshiftRetentionHours = next.RetentionHours,
                TimeshiftMaxTotalGigabytes = next.MaxTotalGigabytes,
                AutoRemuxRecordingToMp4 = next.AutoRemux,
                DeleteFlvAfterAutoRemux = next.DeleteFlv,
            },
            "設定を保存できませんでした。設定は変更されていません。");

    public Task<GenesisRecordingOutputDirectorySaveResult> SaveTimeshiftPolicyAsync(
        int? retentionHours,
        int? maxTotalGigabytes)
    {
        if (!TryValidateTimeshiftValues(retentionHours, maxTotalGigabytes, out var validationError))
        {
            return Task.FromResult(Reject(validationError!));
        }

        return PersistAsync(
            state => state with { RetentionHours = retentionHours, MaxTotalGigabytes = maxTotalGigabytes },
            static (current, next) => current with
            {
                TimeshiftRetentionHours = next.RetentionHours,
                TimeshiftMaxTotalGigabytes = next.MaxTotalGigabytes,
            },
            "設定を保存できませんでした。タイムシフト設定は変更されていません。");
    }

    public Task<GenesisRecordingOutputDirectorySaveResult> SaveRecordingSettingsAsync(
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
            return Task.FromResult(Reject("有効な絶対パスを入力してください。設定は変更されていません。"));
        }

        if (!TryValidateTimeshiftValues(retentionHours, maxTotalGigabytes, out var validationError))
        {
            return Task.FromResult(Reject(validationError!));
        }

        return PersistAsync(
            state => new ConfiguredState(
                updateDirectory ? normalizedDirectory : state.Directory,
                retentionHours,
                maxTotalGigabytes,
                autoRemuxToMp4 ?? state.AutoRemux,
                deleteFlvAfterAutoRemux ?? state.DeleteFlv),
            static (current, next) => current with
            {
                RecordingOutputDirectory = next.Directory,
                TimeshiftRetentionHours = next.RetentionHours,
                TimeshiftMaxTotalGigabytes = next.MaxTotalGigabytes,
                AutoRemuxRecordingToMp4 = next.AutoRemux,
                DeleteFlvAfterAutoRemux = next.DeleteFlv,
            },
            "設定を保存できませんでした。設定は変更されていません。");
    }

    private GenesisRecordingOutputDirectorySaveResult Reject(string error)
    {
        lock (_gate)
        {
            _error = error;
        }

        return GenesisRecordingOutputDirectorySaveResult.Invalid;
    }

    internal void ReloadFromStore()
    {
        NovaOptions options;
        try
        {
            // ファイル読み込みはロック外で行い、録画スレッドからの参照を待たせない。
            options = _store.Load();
        }
        catch (Exception exception) when (IsSettingsFailure(exception))
        {
            lock (_gate)
            {
                _error = "設定を読み込めませんでした。";
            }

            return;
        }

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

        var (changedDirectory, changedPolicy) = Commit(
            new ConfiguredState(
                nextDirectory,
                nextRetentionHours,
                nextMaxGb,
                options.AutoRemuxRecordingToMp4,
                options.DeleteFlvAfterAutoRemux),
            nextError);
        RaiseChanged(changedDirectory, changedPolicy);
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

    private Task<GenesisRecordingOutputDirectorySaveResult> PersistDirectoryAsync(string? configured) =>
        // 起動時スナップショットで無関係な設定（NAT 等）を上書きしないよう、
        // ストアの現行ドキュメントに対して保存先のみを更新する。
        PersistAsync(
            state => state with { Directory = configured },
            static (current, next) => current with { RecordingOutputDirectory = next.Directory },
            "設定を保存できませんでした。保存先の設定は変更されていません。");

    /// <summary>
    /// 書き込みを <see cref="_pendingSave"/> へ連結して直列化し、ファイル I/O 中は状態ロックを保持せずに永続化する。
    /// 永続化に成功した場合のみメモリ上の状態を更新し、変更イベントはロック外で通知する。
    /// </summary>
    private Task<GenesisRecordingOutputDirectorySaveResult> PersistAsync(
        Func<ConfiguredState, ConfiguredState> project,
        Func<NovaOptions, ConfiguredState, NovaOptions> update,
        string failureMessage)
    {
        lock (_gate)
        {
            var pending = PersistAfterAsync(_pendingSave, project, update, failureMessage);
            _pendingSave = pending;
            return pending;
        }
    }

    private async Task<GenesisRecordingOutputDirectorySaveResult> PersistAfterAsync(
        Task previous,
        Func<ConfiguredState, ConfiguredState> project,
        Func<NovaOptions, ConfiguredState, NovaOptions> update,
        string failureMessage)
    {
        try
        {
            await previous.ConfigureAwait(false);
        }
        catch
        {
            // 先行保存の例外で後続の直列保存を止めない。
        }

        ConfiguredState next;
        lock (_gate)
        {
            next = project(CaptureState());
        }

        try
        {
            await _store.UpdateAsync(current => update(current, next)).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsSettingsFailure(exception))
        {
            lock (_gate)
            {
                _error = failureMessage;
            }

            return GenesisRecordingOutputDirectorySaveResult.Unavailable;
        }

        var (changedDirectory, changedPolicy) = Commit(next, error: null);
        RaiseChanged(changedDirectory, changedPolicy);
        return GenesisRecordingOutputDirectorySaveResult.Saved;
    }

    private ConfiguredState CaptureState() => new(
        _configuredDirectory,
        _configuredTimeshiftRetentionHours,
        _configuredTimeshiftMaxTotalGigabytes,
        _autoRemuxRecordingToMp4,
        _deleteFlvAfterAutoRemux);

    private (string? ChangedDirectory, RecordingTimeshiftPolicy? ChangedPolicy) Commit(ConfiguredState next, string? error)
    {
        lock (_gate)
        {
            var previousEffective = _configuredDirectory ?? _defaultDirectory;
            var previousPolicy = RecordingTimeshiftPolicy.FromConfiguredValues(
                _configuredTimeshiftRetentionHours,
                _configuredTimeshiftMaxTotalGigabytes);
            _configuredDirectory = next.Directory;
            _configuredTimeshiftRetentionHours = next.RetentionHours;
            _configuredTimeshiftMaxTotalGigabytes = next.MaxTotalGigabytes;
            _autoRemuxRecordingToMp4 = next.AutoRemux;
            _deleteFlvAfterAutoRemux = next.DeleteFlv;
            _error = error;

            var nextEffective = _configuredDirectory ?? _defaultDirectory;
            var nextPolicy = RecordingTimeshiftPolicy.FromConfiguredValues(
                _configuredTimeshiftRetentionHours,
                _configuredTimeshiftMaxTotalGigabytes);
            return (
                string.Equals(previousEffective, nextEffective, StringComparison.Ordinal) ? null : nextEffective,
                previousPolicy == nextPolicy ? null : nextPolicy);
        }
    }

    private void RaiseChanged(string? changedDirectory, RecordingTimeshiftPolicy? changedPolicy)
    {
        if (changedDirectory is not null)
        {
            EffectiveDirectoryChanged?.Invoke(changedDirectory);
        }

        if (changedPolicy is not null)
        {
            TimeshiftPolicyChanged?.Invoke(changedPolicy);
        }
    }

    private readonly record struct ConfiguredState(
        string? Directory,
        int? RetentionHours,
        int? MaxTotalGigabytes,
        bool AutoRemux,
        bool DeleteFlv);

    private static bool IsSettingsFailure(Exception exception) =>
        exception is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or
            NotSupportedException or ArgumentException;
}
