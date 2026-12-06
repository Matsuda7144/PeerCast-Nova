using System.Globalization;
using PeerCast.Nova.Core.Recording;

namespace PeerCast.Nova.App;

internal enum GenesisIntegratedSettingsCategory { General, Playback, Recording, Notifications, Connection, YellowPages, Backup }

// Draft state for the integrated playback and recording settings.
internal sealed class GenesisPathSettingsPage(GenesisGuiNextPlaybackSettings? playback, GenesisRecordingOutputDirectorySettings? recording)
{
    private bool _released;
    private string _recordingBaseline = string.Empty;
    private string _recordingDraft = string.Empty;
    private string _timeshiftRetentionHoursBaseline = string.Empty;
    private string _timeshiftRetentionHoursDraft = string.Empty;
    private string _timeshiftMaxGigabytesBaseline = string.Empty;
    private string _timeshiftMaxGigabytesDraft = string.Empty;
    private bool _autoRemuxBaseline;
    private bool _autoRemuxDraft;
    private bool _deleteFlvAfterAutoRemuxBaseline;
    private bool _deleteFlvAfterAutoRemuxDraft;
    private GenesisGuiNextPlaybackPreferences _playbackBaseline = GenesisGuiNextPlaybackPreferences.Default;
    private GenesisGuiNextPlaybackPreferences _playbackDraft = GenesisGuiNextPlaybackPreferences.Default;
    private Task<GenesisRecordingOutputDirectorySaveResult>? _recordingSave;

    internal GenesisIntegratedSettingsCategory? Category { get; private set; }
    internal bool IsSaving => Category == GenesisIntegratedSettingsCategory.Recording && _recordingSave is not null;
    internal string Message { get; private set; } = string.Empty;
    internal bool IsError { get; private set; }
    internal bool Conflict { get; private set; }
    internal bool IsDirty => IsPlayback
        ? _playbackDraft != _playbackBaseline
        : _recordingDraft != _recordingBaseline ||
          _timeshiftRetentionHoursDraft != _timeshiftRetentionHoursBaseline ||
          _timeshiftMaxGigabytesDraft != _timeshiftMaxGigabytesBaseline ||
          _autoRemuxDraft != _autoRemuxBaseline ||
          _deleteFlvAfterAutoRemuxDraft != _deleteFlvAfterAutoRemuxBaseline;
    internal GenesisPlaybackPlayerMode PlayerMode => _playbackDraft.PlayerMode;
    internal bool LowLatencyInternalPlayback => _playbackDraft.LowLatencyInternalPlayback;
    internal bool CanEditLowLatency => IsPlayback && PlayerMode == GenesisPlaybackPlayerMode.Internal;
    internal string ExternalPlayerArguments => _playbackDraft.ExternalPlayerArguments ?? string.Empty;
    internal bool CanEditExternalPlayerArguments => IsPlayback && PlayerMode == GenesisPlaybackPlayerMode.External;
    internal bool CanSetupLibMpv => IsPlayback && PlayerMode == GenesisPlaybackPlayerMode.Internal;
    internal GenesisPlaybackPlayerMode SavedPlayerMode => playback?.Preferences.PlayerMode ?? GenesisPlaybackPlayerMode.External;
    internal string Draft => IsPlayback ? PathForMode(_playbackDraft) : _recordingDraft;
    internal string Saved => IsPlayback ? PathForMode(playback!.Preferences) : recording?.Presentation.ConfiguredDirectory ?? string.Empty;
    internal bool CanReset => Category == GenesisIntegratedSettingsCategory.Recording ||
        IsPlayback && PlayerMode == GenesisPlaybackPlayerMode.External;
    internal string? RuntimeDirectory => recording?.CurrentRuntimeDirectory;
    internal string? EffectiveDirectory => recording?.Presentation.EffectiveDirectory;
    internal string TimeshiftRetentionHoursDraft => _timeshiftRetentionHoursDraft;
    internal string TimeshiftMaxGigabytesDraft => _timeshiftMaxGigabytesDraft;
    internal bool AutoRemuxToMp4Draft => _autoRemuxDraft;
    internal bool DeleteFlvAfterAutoRemuxDraft => _deleteFlvAfterAutoRemuxDraft;
    internal bool CanEditDeleteFlvAfterAutoRemux =>
        Category == GenesisIntegratedSettingsCategory.Recording && _autoRemuxDraft;
    internal string TimeshiftSummaryText => recording is null
        ? string.Empty
        : GenesisRecordingOutputDirectorySettings.FormatTimeshiftRetentionSummary(
            recording.CurrentTimeshiftRetentionHours,
            recording.CurrentTimeshiftMaxTotalGigabytes);

    private bool IsPlayback => Category == GenesisIntegratedSettingsCategory.Playback;

    internal static string PlayerLabel(GenesisPlaybackPlayerMode mode) =>
        mode == GenesisPlaybackPlayerMode.Internal ? "内蔵プレイヤー" : "外部プレイヤー";

    internal bool Available(GenesisIntegratedSettingsCategory category) => category switch
    {
        GenesisIntegratedSettingsCategory.Playback => playback is not null,
        GenesisIntegratedSettingsCategory.Recording => recording is not null,
        _ => false,
    };

    internal bool Open(GenesisIntegratedSettingsCategory category)
    {
        if (_released || !Available(category)) return false;
        Category = category;
        Reload();
        if (IsSaving)
        {
            IsError = false;
            Message = "保存中…";
            return true;
        }
        var error = category == GenesisIntegratedSettingsCategory.Recording ? recording?.Presentation.Error : null;
        IsError = error is not null;
        Message = error ?? "未保存の入力は、キャンセルやカテゴリ移動で破棄します。";
        return true;
    }

    private string PathForMode(GenesisGuiNextPlaybackPreferences preferences) =>
        (PlayerMode == GenesisPlaybackPlayerMode.Internal
            ? preferences.LibMpvLibraryPath : preferences.PcrPlayerExecutablePath) ?? string.Empty;

    private void Reload()
    {
        if (IsPlayback)
        {
            _playbackDraft = _playbackBaseline = playback!.Preferences;
        }
        else
        {
            _recordingDraft = _recordingBaseline = Saved;
            _timeshiftRetentionHoursDraft = _timeshiftRetentionHoursBaseline =
                (recording?.CurrentTimeshiftRetentionHours ?? RecordingTimeshiftPolicy.DefaultRetentionHours)
                .ToString(CultureInfo.InvariantCulture);
            _timeshiftMaxGigabytesDraft = _timeshiftMaxGigabytesBaseline =
                (recording?.CurrentTimeshiftMaxTotalGigabytes ?? RecordingTimeshiftPolicy.DefaultMaxTotalGigabytes)
                .ToString(CultureInfo.InvariantCulture);
            _autoRemuxDraft = _autoRemuxBaseline = recording?.AutoRemuxRecordingToMp4 == true;
            _deleteFlvAfterAutoRemuxDraft = _deleteFlvAfterAutoRemuxBaseline = recording?.DeleteFlvAfterAutoRemux == true;
        }
        Conflict = IsError = false;
    }

    internal void Refresh()
    {
        if (_released || Category is null || IsSaving) return;
        if (IsPlayback)
        {
            if (playback!.Preferences == _playbackBaseline) return;
        }
        else
        {
            var currentHours = (recording?.CurrentTimeshiftRetentionHours ?? RecordingTimeshiftPolicy.DefaultRetentionHours)
                .ToString(CultureInfo.InvariantCulture);
            var currentMaxGb = (recording?.CurrentTimeshiftMaxTotalGigabytes ?? RecordingTimeshiftPolicy.DefaultMaxTotalGigabytes)
                .ToString(CultureInfo.InvariantCulture);
            var currentAutoRemux = recording?.AutoRemuxRecordingToMp4 == true;
            var currentDeleteFlv = recording?.DeleteFlvAfterAutoRemux == true;
            if (Saved == _recordingBaseline &&
                currentHours == _timeshiftRetentionHoursBaseline &&
                currentMaxGb == _timeshiftMaxGigabytesBaseline &&
                currentAutoRemux == _autoRemuxBaseline &&
                currentDeleteFlv == _deleteFlvAfterAutoRemuxBaseline)
            {
                return;
            }
        }
        if (IsDirty)
        {
            ReportConflict();
        }
        else { Reload(); Message = "保存済みの値を読み直しました。"; }
    }

    internal void SelectPlayer(GenesisPlaybackPlayerMode mode)
    {
        if (_released || !IsPlayback) return;
        Refresh();
        if (PlayerMode == mode) return;
        _playbackDraft = _playbackDraft with { PlayerMode = mode };
        UpdateEditMessage();
    }

    internal void SetLowLatencyInternalPlayback(bool enabled)
    {
        if (_released || !CanEditLowLatency) return;
        Refresh();
        if (!CanEditLowLatency || LowLatencyInternalPlayback == enabled) return;
        _playbackDraft = _playbackDraft with { LowLatencyInternalPlayback = enabled };
        UpdateEditMessage();
    }

    internal void EditExternalPlayerArguments(string value)
    {
        if (_released || !CanEditExternalPlayerArguments) return;
        Refresh();
        if (!CanEditExternalPlayerArguments) return;
        var args = value.Length == 0 ? null : value;
        if (_playbackDraft.ExternalPlayerArguments == args) return;
        _playbackDraft = _playbackDraft with { ExternalPlayerArguments = args };
        UpdateEditMessage();
    }

    internal void Edit(string value)
    {
        if (_released || Category is null || IsSaving) return;
        Refresh();
        if (IsPlayback)
        {
            var path = value.Length == 0 ? null : value;
            _playbackDraft = PlayerMode == GenesisPlaybackPlayerMode.Internal
                ? _playbackDraft with { LibMpvLibraryPath = path }
                : _playbackDraft with { PcrPlayerExecutablePath = path };
        }
        else _recordingDraft = value;
        UpdateEditMessage();
    }

    internal void EditTimeshiftRetentionHours(string value)
    {
        if (_released || Category != GenesisIntegratedSettingsCategory.Recording || IsSaving) return;
        Refresh();
        if (Conflict) return;
        _timeshiftRetentionHoursDraft = value ?? string.Empty;
        UpdateEditMessage();
    }

    internal void EditTimeshiftMaxGigabytes(string value)
    {
        if (_released || Category != GenesisIntegratedSettingsCategory.Recording || IsSaving) return;
        Refresh();
        if (Conflict) return;
        _timeshiftMaxGigabytesDraft = value ?? string.Empty;
        UpdateEditMessage();
    }

    internal void SetAutoRemuxToMp4(bool enabled)
    {
        if (_released || Category != GenesisIntegratedSettingsCategory.Recording || IsSaving) return;
        Refresh();
        if (Conflict || _autoRemuxDraft == enabled) return;
        _autoRemuxDraft = enabled;
        UpdateEditMessage();
    }

    internal void SetDeleteFlvAfterAutoRemux(bool enabled)
    {
        if (_released || !CanEditDeleteFlvAfterAutoRemux || IsSaving) return;
        Refresh();
        if (Conflict || !CanEditDeleteFlvAfterAutoRemux || _deleteFlvAfterAutoRemuxDraft == enabled) return;
        _deleteFlvAfterAutoRemuxDraft = enabled;
        UpdateEditMessage();
    }

    private void UpdateEditMessage()
    {
        if (!Conflict)
        {
            IsError = false;
            Message = IsDirty ? "未保存の変更があります。カテゴリ移動では保存されません。" : "保存済みの値を表示しています。";
        }
    }

    internal bool Save(bool reset = false)
    {
        if (_released || Category is null || IsSaving) return false;
        Refresh();
        if (Conflict || reset && !CanReset) return false;
        if (IsPlayback) return SavePlayback(reset);

        if (reset)
        {
            var resetResult = recording!.ResetRecordingSettings();
            var resetSaved = resetResult == GenesisRecordingOutputDirectorySaveResult.Saved;
            Message = resetSaved
                ? "保存しました。" + GenesisRecordingOutputDirectorySettings.NextStartNotice
                : recording.Presentation.Error!;
            if (resetSaved) Reload();
            IsError = !resetSaved;
            return resetSaved;
        }

        if (!TryParseTimeshiftDraft(out var retentionHours, out var maxGigabytes, out var parseError))
        {
            Message = parseError!;
            IsError = true;
            return false;
        }

        var directoryChanged = _recordingDraft != _recordingBaseline;
        var result = recording!.SaveRecordingSettings(
            Draft,
            updateDirectory: directoryChanged,
            retentionHours,
            maxGigabytes,
            _autoRemuxDraft,
            _deleteFlvAfterAutoRemuxDraft);
        var saved = result == GenesisRecordingOutputDirectorySaveResult.Saved;
        Message = saved ? "保存しました。" + GenesisRecordingOutputDirectorySettings.NextStartNotice : recording.Presentation.Error!;
        if (saved) Reload();
        IsError = !saved;
        return saved;
    }

    internal Task<GenesisRecordingOutputDirectorySaveResult>? BeginRecordingSave(bool reset = false)
    {
        if (_released || Category != GenesisIntegratedSettingsCategory.Recording || _recordingSave is not null)
        {
            return null;
        }

        Refresh();
        if (Conflict || (reset && !CanReset))
        {
            return null;
        }

        if (reset)
        {
            IsError = false;
            Message = "保存中…";
            // NovaSettingsStore.UpdateAsync は最初の await 前に同期的なファイル読み込みを行うため ThreadPool で開始する。
            return _recordingSave = Task.Run(() => recording!.ResetRecordingSettingsAsync());
        }

        if (!TryParseTimeshiftDraft(out var retentionHours, out var maxGigabytes, out var parseError))
        {
            Message = parseError!;
            IsError = true;
            return null;
        }

        var draftPath = Draft;
        var directoryChanged = _recordingDraft != _recordingBaseline;
        var autoRemux = _autoRemuxDraft;
        var deleteFlv = _deleteFlvAfterAutoRemuxDraft;
        IsError = false;
        Message = "保存中…";
        return _recordingSave = Task.Run(() => recording!.SaveRecordingSettingsAsync(
            draftPath,
            updateDirectory: directoryChanged,
            retentionHours,
            maxGigabytes,
            autoRemux,
            deleteFlv));
    }

    internal bool CompleteRecordingSave(Task<GenesisRecordingOutputDirectorySaveResult> operation)
    {
        if (!ReferenceEquals(_recordingSave, operation) || !operation.IsCompleted)
        {
            return false;
        }

        _recordingSave = null;
        if (_released || Category != GenesisIntegratedSettingsCategory.Recording)
        {
            return false;
        }

        if (!operation.IsCompletedSuccessfully)
        {
            IsError = true;
            Message = "設定を保存できませんでした。設定は変更されていません。";
            return false;
        }

        var result = operation.Result;
        var saved = result == GenesisRecordingOutputDirectorySaveResult.Saved;
        Message = saved
            ? "保存しました。" + GenesisRecordingOutputDirectorySettings.NextStartNotice
            : recording!.Presentation.Error ?? "設定を保存できませんでした。設定は変更されていません。";
        if (saved) Reload();
        IsError = !saved;
        return saved;
    }

    private bool TryParseTimeshiftDraft(out int? retentionHours, out int? maxGigabytes, out string? error)
    {
        retentionHours = null;
        maxGigabytes = null;

        var hoursText = _timeshiftRetentionHoursDraft.Trim();
        if (hoursText.Length == 0)
        {
            retentionHours = null;
        }
        else if (!int.TryParse(hoursText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedHours) ||
                 parsedHours < 0 || parsedHours > RecordingTimeshiftPolicy.MaxRetentionHours)
        {
            error = $"タイムシフト保持時間は 0〜{RecordingTimeshiftPolicy.MaxRetentionHours} の整数で入力してください（0=無期限）。";
            return false;
        }
        else
        {
            retentionHours = parsedHours;
        }

        var gbText = _timeshiftMaxGigabytesDraft.Trim();
        if (gbText.Length == 0)
        {
            maxGigabytes = null;
        }
        else if (!int.TryParse(gbText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedGb) ||
                 parsedGb < 0 || parsedGb > RecordingTimeshiftPolicy.MaxTotalGigabytes)
        {
            error = $"タイムシフト最大容量は 0〜{RecordingTimeshiftPolicy.MaxTotalGigabytes} GB の整数で入力してください（0=無制限）。";
            return false;
        }
        else
        {
            maxGigabytes = parsedGb;
        }

        error = null;
        return true;
    }

    private bool SavePlayback(bool reset)
    {
        var (result, invalidPathMode) = reset
            ? (playback!.SetPcrPlayerExecutablePath(null, _playbackBaseline), (GenesisPlaybackPlayerMode?)null)
            : playback!.Save(_playbackBaseline, _playbackDraft);
        if (result == GenesisGuiNextPlaybackSettingsUpdateResult.Conflict)
        {
            ReportConflict();
            return false;
        }

        var saved = result is GenesisGuiNextPlaybackSettingsUpdateResult.Saved or GenesisGuiNextPlaybackSettingsUpdateResult.Unchanged;
        if (saved)
        {
            Reload();
            Message = reset ? "外部プレイヤーの実行ファイルを未設定に戻しました。" :
                "再生設定を保存しました。次の再生から使用します。";
        }
        else
        {
            Message = GenesisGuiNextPlaybackSettingsWindow.GetPlayerPathSaveFeedback(
                result, Draft, library: invalidPathMode == GenesisPlaybackPlayerMode.Internal);
            if (invalidPathMode is { } mode && mode != PlayerMode)
            {
                Message = $"{PlayerLabel(mode)}の設定を確認してください。{Message}";
            }
        }
        IsError = !saved;
        return saved;
    }

    private void ReportConflict()
    {
        Conflict = IsError = true;
        Message = "保存値が変わりました。キャンセルして最新値を読み込んでください。";
    }

    internal void ReportInputError(string message) { if (!_released && Category is not null) { Message = message; IsError = true; } }
    internal void ReportStatus(string message, bool isError) { if (!_released && Category is not null) { Message = message; IsError = isError; } }
    internal void Cancel() { if (!_released && Category is not null && !IsSaving) { Reload(); Message = "未保存の入力を破棄しました。"; } }
    internal void Close()
    {
        Category = null;
        _recordingDraft = _recordingBaseline = string.Empty;
        _timeshiftRetentionHoursDraft = _timeshiftRetentionHoursBaseline = string.Empty;
        _timeshiftMaxGigabytesDraft = _timeshiftMaxGigabytesBaseline = string.Empty;
        _autoRemuxDraft = _autoRemuxBaseline = false;
        _deleteFlvAfterAutoRemuxDraft = _deleteFlvAfterAutoRemuxBaseline = false;
        _playbackDraft = _playbackBaseline = GenesisGuiNextPlaybackPreferences.Default;
        Conflict = IsError = false;
    }
    internal void Release() { Close(); _released = true; }
}
