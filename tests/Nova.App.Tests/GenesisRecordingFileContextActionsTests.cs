using PeerCast.Nova.Core.Recording;

namespace PeerCast.Nova.App.Tests;

public sealed class GenesisRecordingFileContextActionsTests
{
    private static readonly DateTimeOffset Time = new(2026, 11, 26, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid ChannelGuid = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly Guid SessionGuid = Guid.Parse("88888888-8888-8888-8888-888888888888");
    private static readonly string SampleRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "nova-rec-menu-tests"));

    [Fact]
    public void TryCaptureResolvesLibraryAndHistoryRowsAndRejectsOthers()
    {
        var libraryFile = Path.Combine(SampleRoot, "sample-lib.flv");
        var libraryEntry = new GenesisRecordingLibraryEntry(
            libraryFile,
            GenesisRecordingLibraryAvailability.Available,
            GenesisRecordingLibraryFailure.None,
            GenesisRecordingLibraryContainer.FlvCandidate,
            new(FileAttributes.Normal, 1024, Time, Time),
            SampleRoot,
            [],
            null);
        var libraryRow = new GenesisGuiNextNativeTabRow(
            new(string.Empty, string.Empty),
            null,
            RecordingLibrary: GenesisGuiNextRecordingLibraryProjection.CreateRow(libraryEntry));

        Assert.True(GenesisRecordingFileContextActions.TryCapture(libraryRow, out var libraryTarget));
        Assert.NotNull(libraryTarget);
        Assert.Equal(libraryFile, libraryTarget.FilePath);
        Assert.Equal("sample-lib.flv", libraryTarget.DisplayName);
        Assert.True(libraryTarget.IsLibraryRow);

        var historyFile = Path.Combine(SampleRoot, "sample-hist.flv");
        var historyFact = new RecordingSessionTerminalFact(
            RecordingSinkSession.Manual(new(SessionGuid), new(ChannelGuid)),
            "テストチャンネル",
            "FLV",
            "flv",
            Time,
            Time.AddMinutes(5),
            RecordingSinkSessionLifecycleKind.Completed,
            RecordingFileWriteResult.FromFinalizedFacts(historyFile, 2048, RecordingFileWriteCompletionKind.EndOfStream));
        var historySnapshot = new GenesisRecordingHistorySnapshot(1, [historyFact], 0, 0);
        var emptyLibrary = new GenesisRecordingLibrarySnapshot(0, GenesisRecordingLibraryObservationState.NotObservedYet, [], [], 0, false, 0, false);
        var historyProjectionRow = GenesisGuiNextRecordingHistoryProjection.CreateRows(historySnapshot, emptyLibrary).Single();
        var historyRow = new GenesisGuiNextNativeTabRow(
            new(string.Empty, string.Empty),
            null,
            RecordingHistory: historyProjectionRow);

        Assert.True(GenesisRecordingFileContextActions.TryCapture(historyRow, out var historyTarget));
        Assert.NotNull(historyTarget);
        Assert.Equal(historyFile, historyTarget.FilePath);
        Assert.Equal("sample-hist.flv", historyTarget.DisplayName);
        Assert.False(historyTarget.IsLibraryRow);

        var factWithoutPath = new RecordingSessionTerminalFact(
            RecordingSinkSession.Manual(new(SessionGuid), new(ChannelGuid)),
            "テストチャンネル",
            "FLV",
            "flv",
            Time,
            Time.AddMinutes(5),
            RecordingSinkSessionLifecycleKind.NoDecodableVideoStart,
            null);
        var noPathRow = new GenesisGuiNextNativeTabRow(
            new(string.Empty, string.Empty),
            null,
            RecordingHistory: GenesisGuiNextRecordingHistoryProjection.CreateRows(
                new GenesisRecordingHistorySnapshot(1, [factWithoutPath], 0, 0),
                emptyLibrary).Single());

        Assert.False(GenesisRecordingFileContextActions.TryCapture(noPathRow, out _));
        Assert.False(GenesisRecordingFileContextActions.TryCapture(
            new GenesisGuiNextNativeTabRow(new("Channel", "pcp://example/ch"), null),
            out _));
        Assert.False(GenesisRecordingFileContextActions.TryCapture(null, out _));
    }

    [Fact]
    public async Task ExecuteAsyncDispatchesPlayRevealCopyAndDeleteWithRefresh()
    {
        var path = Path.Combine(SampleRoot, "video.flv");
        var target = new GenesisRecordingFileContextTarget(path, "video.flv", IsLibraryRow: true);
        var effects = new FakeEffects { Exists = true, ConfirmDeleteResult = true };
        var refreshes = 0;

        Assert.True(await GenesisRecordingFileContextActions.ExecuteAsync(
            target,
            GenesisRecordingFileContextCommand.PlayFile,
            effects,
            Refresh));
        Assert.Equal([path], effects.Played);

        Assert.True(await GenesisRecordingFileContextActions.ExecuteAsync(
            target,
            GenesisRecordingFileContextCommand.RevealInExplorer,
            effects,
            Refresh));
        Assert.Equal([path], effects.Revealed);

        Assert.True(await GenesisRecordingFileContextActions.ExecuteAsync(
            target,
            GenesisRecordingFileContextCommand.CopyPath,
            effects,
            Refresh));
        Assert.Equal([path], effects.Copied);
        Assert.Equal(0, refreshes);

        Assert.True(await GenesisRecordingFileContextActions.ExecuteAsync(
            target,
            GenesisRecordingFileContextCommand.DeleteFile,
            effects,
            Refresh));
        Assert.Equal([path], effects.Deleted);
        Assert.Equal(1, refreshes);

        Task Refresh()
        {
            refreshes++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ExecuteAsyncSkipsDeletionWhenCancelledAndReportsMissingFile()
    {
        var path = Path.Combine(SampleRoot, "missing.flv");
        var target = new GenesisRecordingFileContextTarget(path, "missing.flv", IsLibraryRow: false);
        var refreshes = 0;

        var cancelledEffects = new FakeEffects { Exists = true, ConfirmDeleteResult = false };
        Assert.False(await GenesisRecordingFileContextActions.ExecuteAsync(
            target,
            GenesisRecordingFileContextCommand.DeleteFile,
            cancelledEffects,
            () =>
            {
                refreshes++;
                return Task.CompletedTask;
            }));
        Assert.Empty(cancelledEffects.Deleted);
        Assert.Equal(0, refreshes);
        Assert.Empty(cancelledEffects.Errors);

        var missingEffects = new FakeEffects { Exists = false, ConfirmDeleteResult = true };
        Assert.False(await GenesisRecordingFileContextActions.ExecuteAsync(
            target,
            GenesisRecordingFileContextCommand.PlayFile,
            missingEffects));
        Assert.False(await GenesisRecordingFileContextActions.ExecuteAsync(
            target,
            GenesisRecordingFileContextCommand.RevealInExplorer,
            missingEffects));
        Assert.False(await GenesisRecordingFileContextActions.ExecuteAsync(
            target,
            GenesisRecordingFileContextCommand.DeleteFile,
            missingEffects));

        Assert.Empty(missingEffects.Played);
        Assert.Empty(missingEffects.Revealed);
        Assert.Empty(missingEffects.Deleted);
        Assert.Equal(3, missingEffects.Errors.Count);
    }

    [Fact]
    public async Task ExecuteAsyncDispatchesInternalPlayAndPromoteToPermanent()
    {
        var path = Path.Combine(SampleRoot, "Timeshift", "video.flv");
        var target = new GenesisRecordingFileContextTarget(path, "video.flv", IsLibraryRow: true, ChannelTitle: "ch1", IsTimeshift: true);
        var effects = new FakeEffects
        {
            Exists = true,
            InternalPlayOutcome = new(GenesisTimeshiftPlaybackCommandKind.Started),
            PromoteResult = new(GenesisRecordingPromoteStatus.Promoted, Path.Combine(SampleRoot, "video.flv")),
        };
        var refreshes = 0;

        Assert.True(await GenesisRecordingFileContextActions.ExecuteAsync(
            target,
            GenesisRecordingFileContextCommand.PlayInInternalPlayer,
            effects,
            Refresh));
        Assert.Equal([(path, "ch1")], effects.InternalPlayed);

        Assert.True(await GenesisRecordingFileContextActions.ExecuteAsync(
            target,
            GenesisRecordingFileContextCommand.PromoteToPermanent,
            effects,
            Refresh));
        Assert.Equal([path], effects.Promoted);
        Assert.Equal(1, refreshes);

        var nonTimeshiftTarget = target with { IsTimeshift = false };
        Assert.False(await GenesisRecordingFileContextActions.ExecuteAsync(
            nonTimeshiftTarget,
            GenesisRecordingFileContextCommand.PromoteToPermanent,
            effects,
            Refresh));
        Assert.Single(effects.Errors);

        Task Refresh()
        {
            refreshes++;
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsyncDispatchesRemoveFromLibraryEvenWhenFileIsMissingWithoutDeletingFile(bool fileExists)
    {
        var path = Path.Combine(SampleRoot, "missing-or-present.flv");
        var target = new GenesisRecordingFileContextTarget(path, "missing-or-present.flv", IsLibraryRow: true);
        var effects = new FakeEffects
        {
            Exists = fileExists,
            RemoveFromLibraryResult = new(GenesisRecordingLibraryExcludeStatus.Excluded),
        };
        var refreshes = 0;

        Assert.True(await GenesisRecordingFileContextActions.ExecuteAsync(
            target,
            GenesisRecordingFileContextCommand.RemoveFromLibrary,
            effects,
            () =>
            {
                refreshes++;
                return Task.CompletedTask;
            }));
        Assert.Equal([path], effects.RemovedFromLibrary);
        Assert.Empty(effects.Deleted);
        Assert.Empty(effects.Errors);
        Assert.Equal(1, refreshes);
    }

    [Fact]
    public async Task ExecuteAsyncDispatchesRemuxToMp4AndValidatesConstraints()
    {
        var flvPath = Path.Combine(SampleRoot, "record.flv");
        var mp4Path = Path.Combine(SampleRoot, "record.mp4");
        var flvTarget = new GenesisRecordingFileContextTarget(flvPath, "record.flv", IsLibraryRow: true);
        Assert.True(flvTarget.CanRemuxToMp4);

        var successEffects = new FakeEffects
        {
            Exists = true,
            RemuxResult = new(GenesisRecordingRemuxStatus.Succeeded, mp4Path, TimeSpan.FromSeconds(10), 4096, "完了"),
        };
        var refreshes = 0;
        Assert.True(await GenesisRecordingFileContextActions.ExecuteAsync(
            flvTarget,
            GenesisRecordingFileContextCommand.RemuxToMp4,
            successEffects,
            () =>
            {
                refreshes++;
                return Task.CompletedTask;
            }));
        Assert.Equal([flvPath], successEffects.Remuxed);
        Assert.Single(successEffects.Infos);
        Assert.Empty(successEffects.Errors);
        Assert.Equal(1, refreshes);

        var mp4Target = new GenesisRecordingFileContextTarget(mp4Path, "record.mp4", IsLibraryRow: true);
        Assert.False(mp4Target.CanRemuxToMp4);
        Assert.False(await GenesisRecordingFileContextActions.ExecuteAsync(
            mp4Target,
            GenesisRecordingFileContextCommand.RemuxToMp4,
            successEffects));
        Assert.Single(successEffects.Errors);

        var missingEffects = new FakeEffects { Exists = false };
        Assert.False(await GenesisRecordingFileContextActions.ExecuteAsync(
            flvTarget,
            GenesisRecordingFileContextCommand.RemuxToMp4,
            missingEffects));
        Assert.Single(missingEffects.Errors);

        var failEffects = new FakeEffects
        {
            Exists = true,
            RemuxResult = new(GenesisRecordingRemuxStatus.UnsupportedCodec, Message: "非対応コーデック"),
        };
        Assert.False(await GenesisRecordingFileContextActions.ExecuteAsync(
            flvTarget,
            GenesisRecordingFileContextCommand.RemuxToMp4,
            failEffects));
        Assert.Single(failEffects.Errors);
    }

    [Theory]
    [InlineData("malware.exe")]
    [InlineData("script.bat")]
    [InlineData("shortcut.lnk")]
    [InlineData("batch.cmd")]
    [InlineData("noextension")]
    [InlineData("video.mp4:evil.exe")]
    public async Task ExecuteAsync_RejectsDisallowedExtensionOrAdsForPlayFileWithoutCallingEffects(string fileName)
    {
        var path = Path.Combine(SampleRoot, fileName);
        var target = new GenesisRecordingFileContextTarget(path, fileName, IsLibraryRow: true);
        var effects = new FakeEffects { Exists = true };

        var executed = await GenesisRecordingFileContextActions.ExecuteAsync(
            target,
            GenesisRecordingFileContextCommand.PlayFile,
            effects);

        Assert.False(executed);
        Assert.Empty(effects.Played);
        Assert.Equal(0, effects.FileExistsCallCount);
        Assert.Single(effects.Errors);
    }

    [Theory]
    [InlineData(@"\\server\share\video.mp4")]
    [InlineData("//server/share/video.mp4")]
    [InlineData(@"\\?\C:\video.mp4")]
    [InlineData("video.mp4")]
    [InlineData(@"..\video.mp4")]
    public async Task ExecuteAsync_RejectsUncDeviceAndRelativePathsForPlayFileWithoutCheckingExistence(string invalidPath)
    {
        var target = new GenesisRecordingFileContextTarget(invalidPath, "video.mp4", IsLibraryRow: true);
        var effects = new FakeEffects { Exists = true };

        var executed = await GenesisRecordingFileContextActions.ExecuteAsync(
            target,
            GenesisRecordingFileContextCommand.PlayFile,
            effects);

        Assert.False(executed);
        Assert.Empty(effects.Played);
        Assert.Equal(0, effects.FileExistsCallCount);
        Assert.Single(effects.Errors);
    }

    [Theory]
    [InlineData("video.flv")]
    [InlineData("video.mp4")]
    [InlineData("VIDEO.MP4")]
    [InlineData("video.mkv")]
    [InlineData("video.ts")]
    [InlineData("video.wmv")]
    public async Task ExecuteAsync_AllowsWhitelistedLocalVideoExtensionsForPlayFile(string fileName)
    {
        var path = Path.Combine(SampleRoot, fileName);
        var target = new GenesisRecordingFileContextTarget(path, fileName, IsLibraryRow: true);
        var effects = new FakeEffects { Exists = true };

        var executed = await GenesisRecordingFileContextActions.ExecuteAsync(
            target,
            GenesisRecordingFileContextCommand.PlayFile,
            effects);

        Assert.True(executed);
        Assert.Equal([path], effects.Played);
        Assert.Empty(effects.Errors);
    }

    [Theory]
    [InlineData(@"C:\recordings\malware.exe")]
    [InlineData(@"\\server\share\video.mp4")]
    [InlineData("relative.mp4")]
    public void SystemEffectsPlayFile_ThrowsOnInvalidPathAsDefenseInDepth(string invalidPath)
    {
        var effects = new SystemGenesisRecordingFileContextEffects(0);
        Assert.Throws<InvalidOperationException>(() => effects.PlayFile(invalidPath));
    }

    [Theory]
    [InlineData(@"\\server\share\video.flv")]
    [InlineData(@"\/server/share/video.flv")]
    [InlineData(@"\\.\C:\video.flv")]
    [InlineData(@"C:\rec\video.flv:stream")]
    [InlineData("relative.flv")]
    public async Task ExecuteAsync_RejectsUnsafePathsForRevealAndDeleteWithoutCallingEffects(string invalidPath)
    {
        var target = new GenesisRecordingFileContextTarget(invalidPath, "video.flv", IsLibraryRow: true);
        var effects = new FakeEffects { Exists = true, ConfirmDeleteResult = true };

        Assert.False(await GenesisRecordingFileContextActions.ExecuteAsync(
            target,
            GenesisRecordingFileContextCommand.RevealInExplorer,
            effects));
        Assert.False(await GenesisRecordingFileContextActions.ExecuteAsync(
            target,
            GenesisRecordingFileContextCommand.DeleteFile,
            effects));

        Assert.Empty(effects.Revealed);
        Assert.Empty(effects.Deleted);
        Assert.Equal(0, effects.FileExistsCallCount);
        Assert.Equal(2, effects.Errors.Count);

        var systemEffects = new SystemGenesisRecordingFileContextEffects(0);
        Assert.Throws<InvalidOperationException>(() => systemEffects.RevealInExplorer(invalidPath));
        Assert.Throws<InvalidOperationException>(() => systemEffects.DeleteFile(invalidPath));
    }

    private sealed class FakeEffects : IGenesisRecordingFileContextEffects
    {
        public bool Exists { get; init; }
        public bool ConfirmDeleteResult { get; init; }
        public GenesisTimeshiftPlaybackCommandOutcome InternalPlayOutcome { get; init; } =
            new(GenesisTimeshiftPlaybackCommandKind.Unavailable, "unavailable");
        public GenesisRecordingPromoteResult PromoteResult { get; init; } =
            new(GenesisRecordingPromoteStatus.Failed, Message: "failed");
        public GenesisRecordingLibraryExcludeResult RemoveFromLibraryResult { get; init; } =
            new(GenesisRecordingLibraryExcludeStatus.Failed, "failed");
        public GenesisRecordingRemuxResult RemuxResult { get; init; } =
            new(GenesisRecordingRemuxStatus.Failed, Message: "failed");
        public List<string> Played { get; } = [];
        public List<(string Path, string? Title)> InternalPlayed { get; } = [];
        public List<string> Promoted { get; } = [];
        public List<string> RemovedFromLibrary { get; } = [];
        public List<string> Remuxed { get; } = [];
        public List<string> Revealed { get; } = [];
        public List<string> Copied { get; } = [];
        public List<string> Deleted { get; } = [];
        public List<(string Title, string Message)> Errors { get; } = [];
        public List<(string Title, string Message)> Infos { get; } = [];

        public int FileExistsCallCount { get; private set; }
        public bool FileExists(string filePath)
        {
            FileExistsCallCount++;
            return Exists;
        }
        public void PlayFile(string filePath) => Played.Add(filePath);
        public void RevealInExplorer(string filePath) => Revealed.Add(filePath);
        public void CopyPath(string filePath) => Copied.Add(filePath);
        public bool ConfirmDelete(string displayName, string filePath) => ConfirmDeleteResult;
        public void DeleteFile(string filePath) => Deleted.Add(filePath);
        public void ReportError(string title, string message) => Errors.Add((title, message));
        public void ReportInfo(string title, string message) => Infos.Add((title, message));
        public ValueTask<GenesisTimeshiftPlaybackCommandOutcome> PlayInInternalPlayerAsync(string filePath, string? displayTitle)
        {
            InternalPlayed.Add((filePath, displayTitle));
            return ValueTask.FromResult(InternalPlayOutcome);
        }
        public ValueTask<GenesisRecordingPromoteResult> PromoteToPermanentAsync(string filePath)
        {
            Promoted.Add(filePath);
            return ValueTask.FromResult(PromoteResult);
        }
        public ValueTask<GenesisRecordingLibraryExcludeResult> RemoveFromLibraryAsync(string filePath)
        {
            RemovedFromLibrary.Add(filePath);
            return ValueTask.FromResult(RemoveFromLibraryResult);
        }
        public ValueTask<GenesisRecordingRemuxResult> RemuxToMp4Async(string filePath)
        {
            Remuxed.Add(filePath);
            return ValueTask.FromResult(RemuxResult);
        }
    }
}
