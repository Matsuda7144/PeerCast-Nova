namespace PeerCast.Nova.App.Tests;

public sealed class GenesisPathSettingsPageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "NovaSettingsCategories-" + Guid.NewGuid().ToString("N"));
    private string SettingsFile => Path.Combine(_root, "settings.json");
    private string Executable(string name, string fileName = "PCRPlayer64.exe")
    {
        var directory = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        var path = Path.Combine(directory, fileName);
        File.WriteAllBytes(path, []); // Validation fixture, never executed.
        return path;
    }

    [Fact]
    public void PlaybackCancelAndSaveReuseValidationPersistenceAndNextPlaySource()
    {
        var first = Executable("first"); var next = Executable("next", "OtherPlayer.exe");
        var source = new GenesisGuiNextPlaybackPreferencesSource();
        var settings = new GenesisGuiNextPlaybackSettings(new(first), source);
        string? saved = null;
        settings.BindPersistence(value => { saved = value.PcrPlayerExecutablePath; return true; });
        var page = new GenesisPathSettingsPage(settings, null);
        Assert.True(page.Open(GenesisIntegratedSettingsCategory.Playback));
        page.Edit(next); page.Cancel();
        Assert.Equal(first, page.Draft);
        Assert.Null(saved);
        page.Edit(" \"" + next + "\" ");
        Assert.True(page.Save());
        Assert.Equal(next, settings.PcrPlayerExecutablePath);
        Assert.Equal(next, source.Current.PcrPlayerExecutablePath);
        Assert.Equal(next, saved);
        Assert.Equal(next, page.Draft);
        Assert.False(page.IsDirty);
        Assert.True(page.Save(reset: true));
        Assert.Null(settings.PcrPlayerExecutablePath);
        Assert.Null(source.Current.PcrPlayerExecutablePath);
    }

    [Fact]
    public void PlayerChoiceKeepsEachFilesDraftAndTakesEffectOnlyOnSave()
    {
        var originalExe = Executable("original");
        var chosenExe = Executable("chosen", "OtherPlayer.exe");
        var library = Executable("libmpv", "libmpv-2.dll");
        var source = new GenesisGuiNextPlaybackPreferencesSource();
        var original = new GenesisGuiNextPlaybackPreferences(originalExe);
        var settings = new GenesisGuiNextPlaybackSettings(original, source);
        var page = new GenesisPathSettingsPage(settings, null);
        Assert.True(page.Open(GenesisIntegratedSettingsCategory.Playback));

        page.Edit(chosenExe);
        page.SelectPlayer(GenesisPlaybackPlayerMode.Internal);
        Assert.False(page.CanReset);
        Assert.Empty(page.Draft);
        page.Edit(library);
        page.SelectPlayer(GenesisPlaybackPlayerMode.External);
        Assert.Equal(chosenExe, page.Draft);
        page.SelectPlayer(GenesisPlaybackPlayerMode.Internal);
        Assert.True(page.IsDirty);
        Assert.Equal(library, page.Draft);
        Assert.Equal(original, source.Current);

        Assert.True(page.Save());
        Assert.Equal(new(chosenExe, GenesisPlaybackPlayerMode.Internal, library), source.Current);
        Assert.False(page.IsDirty);

        page.SelectPlayer(GenesisPlaybackPlayerMode.External);
        Assert.Equal(chosenExe, page.Draft);
        page.Cancel();
        Assert.Equal(GenesisPlaybackPlayerMode.Internal, page.PlayerMode);
        Assert.Equal(library, page.Draft);
        page.SelectPlayer(GenesisPlaybackPlayerMode.External);
        Assert.True(page.Save());
        Assert.Equal(new(chosenExe, GenesisPlaybackPlayerMode.External, library), source.Current);
    }

    [Fact]
    public void LowLatencyIsAnInternalPlayerDraftAndSurvivesPlayerSwitches()
    {
        var library = Executable("libmpv", "libmpv-2.dll");
        var source = new GenesisGuiNextPlaybackPreferencesSource();
        var settings = new GenesisGuiNextPlaybackSettings(new(null, GenesisPlaybackPlayerMode.Internal, library), source);
        var page = new GenesisPathSettingsPage(settings, null);
        Assert.True(page.Open(GenesisIntegratedSettingsCategory.Playback));
        Assert.True(page.CanEditLowLatency);
        Assert.False(page.LowLatencyInternalPlayback);

        page.SetLowLatencyInternalPlayback(true);
        Assert.True(page.IsDirty);
        Assert.False(source.Current.LowLatencyInternalPlayback);
        page.Cancel();
        Assert.False(page.LowLatencyInternalPlayback);
        Assert.False(page.IsDirty);

        page.SetLowLatencyInternalPlayback(true);
        Assert.True(page.Save());
        Assert.True(source.Current.LowLatencyInternalPlayback);

        page.SelectPlayer(GenesisPlaybackPlayerMode.External);
        Assert.False(page.CanEditLowLatency);
        page.SetLowLatencyInternalPlayback(false);
        Assert.True(page.Save());
        Assert.Equal(GenesisPlaybackPlayerMode.External, source.Current.PlayerMode);
        Assert.True(source.Current.LowLatencyInternalPlayback);

        page.SelectPlayer(GenesisPlaybackPlayerMode.Internal);
        Assert.True(page.CanEditLowLatency);
        Assert.True(page.LowLatencyInternalPlayback);
        page.SetLowLatencyInternalPlayback(false);
        Assert.True(page.Save());
        Assert.False(source.Current.LowLatencyInternalPlayback);
    }

    [Fact]
    public void InternalPlayerRequiresAnExistingDll()
    {
        var executable = Executable("external");
        var settings = new GenesisGuiNextPlaybackSettings(new(executable));
        var page = new GenesisPathSettingsPage(settings, null);
        Assert.True(page.Open(GenesisIntegratedSettingsCategory.Playback));
        page.SelectPlayer(GenesisPlaybackPlayerMode.Internal);

        Assert.False(page.Save());
        Assert.Contains("libmpv DLL", page.Message, StringComparison.Ordinal);
        page.Edit(executable);
        Assert.False(page.Save());
        Assert.Contains(".dll", page.Message, StringComparison.Ordinal);
        page.Edit(Path.Combine(_root, "missing.dll"));
        Assert.False(page.Save());
        Assert.Contains("見つかりません", page.Message, StringComparison.Ordinal);
        Assert.Equal(GenesisPlaybackPlayerMode.External, settings.Preferences.PlayerMode);
        Assert.Equal(executable, settings.PcrPlayerExecutablePath);
        Assert.Null(settings.Preferences.LibMpvLibraryPath);
    }

    [Theory]
    [InlineData("relative.exe")]
    [InlineData("other.exe")]
    [InlineData("PCRPlayer64.exe")]
    public void InvalidMissingAndUnsupportedPathsDoNotReplaceSavedValue(string name)
    {
        var first = Executable("first");
        var settings = new GenesisGuiNextPlaybackSettings(new(first));
        var page = new GenesisPathSettingsPage(settings, null);
        page.Open(GenesisIntegratedSettingsCategory.Playback);
        page.Edit(name == "relative.exe" ? name : Path.Combine(_root, name));
        Assert.False(page.Save());
        Assert.True(page.IsError);
        Assert.NotEmpty(page.Message);
        Assert.Equal(first, settings.PcrPlayerExecutablePath);
        page.Cancel();
        Assert.Equal(first, page.Draft);
    }

    [Fact]
    public void PersistenceFailureRetainsValueAndLongPathsAreNeverTruncated()
    {
        var settings = new GenesisGuiNextPlaybackSettings(new("initial"), validateExecutablePath: _ => null);
        var allowSave = false;
        string? persisted = null;
        settings.BindPersistence(value => { if (!allowSave) return false; persisted = value.PcrPlayerExecutablePath; return true; });
        var page = new GenesisPathSettingsPage(settings, null);
        page.Open(GenesisIntegratedSettingsCategory.Playback);
        var longPath = "C:\\" + new string('長', 10000) + "\\PCRPlayer64.exe";
        page.Edit(longPath);
        Assert.False(page.Save());
        Assert.Equal("initial", page.Saved);
        Assert.Equal(longPath, page.Draft);
        allowSave = true;
        Assert.True(page.Save());
        Assert.Equal(longPath, persisted);
        Assert.Equal(longPath, page.Saved);
    }

    [Fact]
    public void LegacyChangeWithDraftBlocksBothSaveAndResetUntilCancel()
    {
        var settings = new GenesisGuiNextPlaybackSettings(new("first"), validateExecutablePath: _ => null);
        var writes = 0;
        settings.BindPersistence(_ => { writes++; return true; });
        var page = new GenesisPathSettingsPage(settings, null);
        page.Open(GenesisIntegratedSettingsCategory.Playback);
        page.Edit("draft");
        Assert.Equal(GenesisGuiNextPlaybackSettingsUpdateResult.Saved, settings.SetPcrPlayerExecutablePath("legacy"));
        Assert.False(page.Save());
        Assert.False(page.Save(reset: true));
        Assert.True(page.Conflict);
        Assert.Equal("draft", page.Draft);
        Assert.Equal("legacy", page.Saved);
        Assert.Equal(1, writes);
        page.Cancel();
        Assert.False(page.Conflict);
        Assert.Equal("legacy", page.Draft);
        settings.SetPcrPlayerExecutablePath("newer");
        page.Refresh();
        Assert.Equal("newer", page.Draft);
    }

    [Fact]
    public void RecordingSaveCancelAndResetKeepRuntimeAndNeverCreateTheDestination()
    {
        var initial = Path.Combine(_root, "initial"); var next = Path.Combine(_root, "next");
        var recording = new GenesisRecordingOutputDirectorySettings(new(SettingsFile), initial);
        var page = new GenesisPathSettingsPage(null, recording);
        page.Open(GenesisIntegratedSettingsCategory.Recording);
        page.Edit(next); page.Cancel();
        Assert.False(File.Exists(SettingsFile));
        page.Edit(next);
        Assert.True(page.Save());
        Assert.Equal(next, page.EffectiveDirectory);
        Assert.Equal(next, page.RuntimeDirectory);
        Assert.False(Directory.Exists(next));
        Assert.Equal(next, new NovaSettingsStore(SettingsFile).Load().RecordingOutputDirectory);
        Assert.True(page.Save(reset: true));
        Assert.Equal(initial, page.EffectiveDirectory);
        Assert.Equal(initial, page.RuntimeDirectory);
        Assert.Null(new NovaSettingsStore(SettingsFile).Load().RecordingOutputDirectory);
    }

    [Fact]
    public void RecordingFailureAndCategorySwitchDoNotSaveDraftsOrOtherCategories()
    {
        var fail = false;
        var store = new NovaSettingsStore(SettingsFile, () => { if (fail) throw new IOException("test"); });
        var recording = new GenesisRecordingOutputDirectorySettings(store, _root);
        var playback = new GenesisGuiNextPlaybackSettings(new("initial"), validateExecutablePath: _ => null);
        var page = new GenesisPathSettingsPage(playback, recording);
        page.Open(GenesisIntegratedSettingsCategory.Playback);
        page.Edit("not-saved");
        page.Open(GenesisIntegratedSettingsCategory.Recording);
        Assert.Equal("initial", playback.PcrPlayerExecutablePath);
        page.Edit(Path.Combine(_root, "next"));
        fail = true;
        Assert.False(page.Save());
        Assert.Equal(_root, page.EffectiveDirectory);
        page.Close();
        page.Open(GenesisIntegratedSettingsCategory.Playback);
        Assert.Equal("initial", page.Draft);
        page.Release();
        page.Edit("late");
        Assert.False(page.Save());
        Assert.False(page.Save(reset: true));
        Assert.False(page.Open(GenesisIntegratedSettingsCategory.Recording));
        Assert.False(File.Exists(SettingsFile));
    }

    [Fact]
    public async Task IntegratedTestSoundUsesExistingModelEvenWhenAutomaticSoundIsOff()
    {
        var sound = new TestSound();
        var settings = new GenesisChannelNotificationSettings(new(false, false, false), sound);
        await GenesisGuiNextAppShellBridge.RequestSettingsSoundAsync(settings);
        Assert.Equal(1, sound.Calls);
        Assert.False(settings.Current.PlaySound);
    }

    [Fact]
    public async Task RecordingLoadWarningRemainsVisibleUntilExplicitReset()
    {
        var store = new NovaSettingsStore(SettingsFile);
        await store.SaveAsync(new() { RecordingOutputDirectory = "relative" });
        var recording = new GenesisRecordingOutputDirectorySettings(store, _root);
        var page = new GenesisPathSettingsPage(null, recording);
        Assert.True(page.Open(GenesisIntegratedSettingsCategory.Recording));
        Assert.True(page.IsError);
        Assert.Contains("無効", page.Message);
        Assert.Equal(_root, page.RuntimeDirectory);
        Assert.True(page.Save(reset: true));
        Assert.False(page.IsError);
        Assert.Null(store.Load().RecordingOutputDirectory);
    }

    [Fact]
    public void LegacyRecordingChangeDoesNotGetOverwrittenByDraftOrReset()
    {
        var recording = new GenesisRecordingOutputDirectorySettings(new(SettingsFile), _root);
        var page = new GenesisPathSettingsPage(null, recording);
        page.Open(GenesisIntegratedSettingsCategory.Recording);
        page.Edit(Path.Combine(_root, "draft"));
        var legacy = Path.Combine(_root, "legacy");
        Assert.Equal(GenesisRecordingOutputDirectorySaveResult.Saved, recording.Save(legacy));
        Assert.False(page.Save());
        Assert.False(page.Save(reset: true));
        Assert.Equal(legacy, page.EffectiveDirectory);
        Assert.Equal(legacy, page.RuntimeDirectory);
        page.Cancel();
        Assert.Equal(legacy, page.Draft);
        Assert.False(page.Conflict);
    }

    [Fact]
    public void RecordingTimeshiftSettingsEditSaveValidationAndReset()
    {
        var recording = new GenesisRecordingOutputDirectorySettings(new(SettingsFile), _root);
        var page = new GenesisPathSettingsPage(null, recording);
        Assert.True(page.Open(GenesisIntegratedSettingsCategory.Recording));
        Assert.Equal("168", page.TimeshiftRetentionHoursDraft);
        Assert.Equal("20", page.TimeshiftMaxGigabytesDraft);
        Assert.False(page.IsDirty);

        page.EditTimeshiftRetentionHours("48");
        page.EditTimeshiftMaxGigabytes("50");
        Assert.True(page.IsDirty);
        Assert.True(page.Save());
        Assert.False(page.IsDirty);
        Assert.Equal(48, recording.CurrentTimeshiftRetentionHours);
        Assert.Equal(50, recording.CurrentTimeshiftMaxTotalGigabytes);

        page.EditTimeshiftRetentionHours("-1");
        Assert.False(page.Save());
        Assert.True(page.IsError);

        page.Cancel();
        Assert.Equal("48", page.TimeshiftRetentionHoursDraft);

        Assert.True(page.Save(reset: true));
        Assert.Equal(168, recording.CurrentTimeshiftRetentionHours);
        Assert.Equal(20, recording.CurrentTimeshiftMaxTotalGigabytes);
    }

    [Fact]
    public void RecordingAutoRemuxSettingsEditSaveCancelAndReset()
    {
        var store = new NovaSettingsStore(SettingsFile);
        var recording = new GenesisRecordingOutputDirectorySettings(store, _root);
        var page = new GenesisPathSettingsPage(null, recording);
        Assert.True(page.Open(GenesisIntegratedSettingsCategory.Recording));
        Assert.False(page.AutoRemuxToMp4Draft);
        Assert.False(page.DeleteFlvAfterAutoRemuxDraft);
        Assert.False(page.CanEditDeleteFlvAfterAutoRemux);
        Assert.False(page.IsDirty);

        // 自動 MP4 変換がオフの間は元 FLV 削除は編集不可
        page.SetDeleteFlvAfterAutoRemux(true);
        Assert.False(page.DeleteFlvAfterAutoRemuxDraft);
        Assert.False(page.IsDirty);

        page.SetAutoRemuxToMp4(true);
        Assert.True(page.CanEditDeleteFlvAfterAutoRemux);
        page.SetDeleteFlvAfterAutoRemux(true);
        Assert.True(page.IsDirty);
        page.Cancel();
        Assert.False(page.AutoRemuxToMp4Draft);
        Assert.False(page.DeleteFlvAfterAutoRemuxDraft);
        Assert.False(page.IsDirty);

        page.SetAutoRemuxToMp4(true);
        page.SetDeleteFlvAfterAutoRemux(true);
        Assert.True(page.Save());
        Assert.False(page.IsDirty);
        Assert.True(recording.AutoRemuxRecordingToMp4);
        Assert.True(recording.DeleteFlvAfterAutoRemux);

        // 再読み込みしても設定が保持されること
        var reloaded = new GenesisRecordingOutputDirectorySettings(store, _root);
        Assert.True(reloaded.AutoRemuxRecordingToMp4);
        Assert.True(reloaded.DeleteFlvAfterAutoRemux);

        Assert.True(page.Save(reset: true));
        Assert.False(recording.AutoRemuxRecordingToMp4);
        Assert.False(recording.DeleteFlvAfterAutoRemux);
    }

    [Fact]
    public async Task BeginRecordingSaveAndCompleteRecordingSaveHandleNormalValidationResetAndFailure()
    {
        var fail = false;
        var store = new NovaSettingsStore(SettingsFile, () => { if (fail) throw new IOException("test"); });
        var recording = new GenesisRecordingOutputDirectorySettings(store, _root);
        var page = new GenesisPathSettingsPage(null, recording);
        Assert.True(page.Open(GenesisIntegratedSettingsCategory.Recording));

        // 検証エラー時は Task を開始せず即時エラー表示になる
        page.EditTimeshiftRetentionHours("-1");
        Assert.Null(page.BeginRecordingSave());
        Assert.False(page.IsSaving);
        Assert.True(page.IsError);

        // 正常保存フローと保存中ガード
        page.Cancel();
        var nextDir = Path.Combine(_root, "async-rec");
        page.Edit(nextDir);
        page.EditTimeshiftRetentionHours("48");
        page.SetAutoRemuxToMp4(true);
        var save = page.BeginRecordingSave();
        Assert.NotNull(save);
        Assert.True(page.IsSaving);
        page.Edit(Path.Combine(_root, "ignored-during-save"));
        Assert.Equal(nextDir, page.Draft);
        Assert.Null(page.BeginRecordingSave());

        _ = await save!;
        Assert.True(page.CompleteRecordingSave(save));
        Assert.False(page.IsSaving);
        Assert.False(page.IsDirty);
        Assert.Equal(nextDir, recording.CurrentRuntimeDirectory);
        Assert.Equal(48, recording.CurrentTimeshiftRetentionHours);
        Assert.True(recording.AutoRemuxRecordingToMp4);

        // 失敗時はエラー復帰し、下書きを保持してリトライ可能
        fail = true;
        page.Edit(Path.Combine(_root, "fail-rec"));
        var failedSave = page.BeginRecordingSave()!;
        _ = await failedSave;
        Assert.False(page.CompleteRecordingSave(failedSave));
        Assert.False(page.IsSaving);
        Assert.True(page.IsError);
        Assert.Equal(nextDir, recording.CurrentRuntimeDirectory);

        // リセット保存で一括既定復帰
        fail = false;
        var resetSave = page.BeginRecordingSave(reset: true)!;
        _ = await resetSave;
        Assert.True(page.CompleteRecordingSave(resetSave));
        Assert.Equal(_root, recording.CurrentRuntimeDirectory);
        Assert.Equal(168, recording.CurrentTimeshiftRetentionHours);
        Assert.False(recording.AutoRemuxRecordingToMp4);
    }

    private sealed class TestSound : IGenesisSystemNotificationSoundPlayer
    {
        internal int Calls;
        public ValueTask PlayAsync(CancellationToken cancellationToken = default) { Calls++; return ValueTask.CompletedTask; }
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
}
