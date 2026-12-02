using PeerCast.Nova.Core.Recording;

namespace PeerCast.Nova.App.Tests;

public sealed class GenesisRecordingLibraryExclusionRegistryTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "Nova-library-exclusion-tests",
        Guid.NewGuid().ToString("N"));

    private string StoreFile => Path.Combine(_root, "recording-library-exclusions.json");

    [Fact]
    public void StartupWithoutFile_DoesNotCreateStoreOrDirectory()
    {
        var registry = new GenesisRecordingLibraryExclusionRegistry(StoreFile);
        Assert.Empty(registry.GetSnapshot());
        Assert.False(Directory.Exists(_root));
        Assert.False(File.Exists(StoreFile));
    }

    [Fact]
    public void Exclude_PersistsAcrossReloadHandlesDuplicatesAndRejectsInvalidPaths()
    {
        var target = Path.Combine(_root, "Recordings", "sample.flv");
        var registry = new GenesisRecordingLibraryExclusionRegistry(StoreFile);

        Assert.Equal(GenesisRecordingLibraryExcludeStatus.InvalidPath, registry.Exclude("relative.flv").Status);
        Assert.False(File.Exists(StoreFile));

        var first = registry.Exclude(target);
        Assert.Equal(GenesisRecordingLibraryExcludeStatus.Excluded, first.Status);
        Assert.True(first.Succeeded);
        Assert.True(File.Exists(StoreFile));

        var duplicate = registry.Exclude(target);
        Assert.Equal(GenesisRecordingLibraryExcludeStatus.AlreadyExcluded, duplicate.Status);
        Assert.True(duplicate.Succeeded);

        var reloaded = new GenesisRecordingLibraryExclusionRegistry(StoreFile);
        Assert.True(reloaded.Contains(target));
        Assert.Single(reloaded.GetSnapshot());

        Assert.True(reloaded.Remove(target));
        Assert.False(reloaded.Contains(target));
        Assert.Empty(new GenesisRecordingLibraryExclusionRegistry(StoreFile).GetSnapshot());
    }

    [Fact]
    public void CorruptStoreFile_FallsBackToEmptyWithoutThrowing()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(StoreFile, "{ invalid json");

        var registry = new GenesisRecordingLibraryExclusionRegistry(StoreFile);
        Assert.Empty(registry.GetSnapshot());
    }

    [Fact]
    public async Task Discovery_ExcludesStandardTimeshiftAndMissingHistoryEntriesWithoutDeletingFiles()
    {
        var recordingsRoot = Path.Combine(_root, "Recordings");
        var timeshiftDir = DefaultRecordingFilePathProvider.GetTimeshiftDirectory(recordingsRoot);
        Directory.CreateDirectory(recordingsRoot);
        Directory.CreateDirectory(timeshiftDir);

        var keptFile = Path.Combine(recordingsRoot, "kept.flv");
        var excludedStandard = Path.Combine(recordingsRoot, "excluded-standard.flv");
        var excludedTimeshift = Path.Combine(timeshiftDir, "excluded-timeshift.flv");
        var missingFromHistory = Path.Combine(recordingsRoot, "missing-on-disk.flv");
        await File.WriteAllBytesAsync(keptFile, [1, 2, 3]);
        await File.WriteAllBytesAsync(excludedStandard, [4, 5, 6]);
        await File.WriteAllBytesAsync(excludedTimeshift, [7, 8, 9]);

        var roots = new GenesisRecordingLibraryKnownRootRegistry();
        roots.RegisterExplicit(recordingsRoot);
        var history = new GenesisRecordingHistoryReadModel();
        history.ObserveTerminal(new RecordingSessionTerminalFact(
            RecordingSinkSession.Manual(new(Guid.NewGuid()), new(Guid.NewGuid())),
            "MissingChannel",
            "FLV",
            "flv",
            DateTimeOffset.UtcNow.AddMinutes(-10),
            DateTimeOffset.UtcNow,
            RecordingSinkSessionLifecycleKind.Completed,
            RecordingFileWriteResult.FromFinalizedFacts(missingFromHistory, 100, RecordingFileWriteCompletionKind.EndOfStream)));

        var exclusions = new GenesisRecordingLibraryExclusionRegistry(StoreFile);
        Assert.True(exclusions.Exclude(excludedStandard).Succeeded);
        Assert.True(exclusions.Exclude(excludedTimeshift).Succeeded);
        Assert.True(exclusions.Exclude(missingFromHistory).Succeeded);

        var discovery = new GenesisRecordingLibraryDiscovery(
            roots.GetSnapshot,
            history.GetSnapshot,
            getExcludedPaths: exclusions.GetSnapshot);

        var snapshot = (await discovery.RefreshAsync()).Snapshot;
        var entry = Assert.Single(snapshot.Entries);
        Assert.Equal(keptFile, entry.Path);

        // 実ファイルはディスクに残っていること
        Assert.True(File.Exists(excludedStandard));
        Assert.True(File.Exists(excludedTimeshift));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
