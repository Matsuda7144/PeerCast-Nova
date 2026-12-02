using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Core.Recording;

namespace PeerCast.Nova.App.Tests;

public sealed class GenesisRecordingTimeshiftManagerTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "Nova-timeshift-manager-tests",
        Guid.NewGuid().ToString("N"));
    private readonly GenesisRecordingLibraryKnownRootRegistry _roots = new();
    private readonly List<RecordingLiveFileHandle> _liveHandles = [];
    private readonly HashSet<string> _protectedPlaybackPaths = new(GenesisRecordingLibraryKnownRootRegistry.PathComparer);
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
    private RecordingTimeshiftPolicy _policy = new(TimeSpan.FromHours(24), maxTotalBytes: null);

    private string RecordingDir => Path.Combine(_root, "Recordings");
    private string TimeshiftDir => DefaultRecordingFilePathProvider.GetTimeshiftDirectory(RecordingDir);

    public GenesisRecordingTimeshiftManagerTests()
    {
        _roots.RegisterExplicit(RecordingDir);
    }

    [Fact]
    public async Task Cleanup_NonExistentDirectories_DoesNotCreateDirectories()
    {
        await using var manager = CreateManager();
        var result = await manager.RunCleanupAsync();

        Assert.Equal(0, result.ScannedFileCount);
        Assert.Equal(0, result.DeletedFileCount);
        Assert.False(Directory.Exists(RecordingDir));
        Assert.False(Directory.Exists(TimeshiftDir));
    }

    [Fact]
    public async Task Cleanup_DeletesOnlyExpiredTimeshiftMediaAndPreservesStandardPartialAndProtected()
    {
        Directory.CreateDirectory(RecordingDir);
        Directory.CreateDirectory(TimeshiftDir);

        var standardOld = CreateSizedFile(RecordingDir, "standard-old.flv", 1024, _time.GetUtcNow().AddDays(-30));
        var timeshiftExpired = CreateSizedFile(TimeshiftDir, "expired.flv", 2048, _time.GetUtcNow().AddHours(-48));
        var timeshiftFresh = CreateSizedFile(TimeshiftDir, "fresh.flv", 1024, _time.GetUtcNow().AddHours(-2));
        var timeshiftPartial = CreateSizedFile(TimeshiftDir, "active.flv.partial", 4096, _time.GetUtcNow().AddDays(-10));
        var timeshiftMetadata = CreateSizedFile(TimeshiftDir, "notes.json", 512, _time.GetUtcNow().AddDays(-10));
        var liveRecording = CreateSizedFile(TimeshiftDir, "live-recording.flv", 4096, _time.GetUtcNow().AddDays(-10));
        var activePlayback = CreateSizedFile(TimeshiftDir, "playing-now.flv", 4096, _time.GetUtcNow().AddDays(-10));

        var liveHandle = new RecordingLiveFileHandle(
            new RecordingSessionId(Guid.NewGuid()),
            new ChannelId(Guid.NewGuid()),
            liveRecording);
        _liveHandles.Add(liveHandle);
        _protectedPlaybackPaths.Add(activePlayback);

        await using var manager = CreateManager();
        var result = await manager.RunCleanupAsync();

        Assert.Equal(1, result.DeletedFileCount);
        Assert.Equal(2048, result.ReclaimedBytes);
        Assert.False(File.Exists(timeshiftExpired));
        Assert.True(File.Exists(standardOld));
        Assert.True(File.Exists(timeshiftFresh));
        Assert.True(File.Exists(timeshiftPartial));
        Assert.True(File.Exists(timeshiftMetadata));
        Assert.True(File.Exists(liveRecording));
        Assert.True(File.Exists(activePlayback));
    }

    [Fact]
    public async Task Cleanup_CapacityExceeded_DeletesOldestUnprotectedFiles()
    {
        Directory.CreateDirectory(TimeshiftDir);
        _policy = new(retentionPeriod: null, maxTotalBytes: 2500);

        var oldest = CreateSizedFile(TimeshiftDir, "01-oldest.flv", 1000, _time.GetUtcNow().AddHours(-3));
        var middle = CreateSizedFile(TimeshiftDir, "02-middle.flv", 1000, _time.GetUtcNow().AddHours(-2));
        var newest = CreateSizedFile(TimeshiftDir, "03-newest.flv", 1000, _time.GetUtcNow().AddHours(-1));

        await using var manager = CreateManager();
        var result = await manager.RunCleanupAsync();

        Assert.Equal(1, result.DeletedFileCount);
        Assert.Equal(1000, result.ReclaimedBytes);
        Assert.False(File.Exists(oldest));
        Assert.True(File.Exists(middle));
        Assert.True(File.Exists(newest));
    }

    [Fact]
    public async Task PromoteToPermanent_MovesFileToParentAndProtectsFromFutureCleanup()
    {
        Directory.CreateDirectory(RecordingDir);
        Directory.CreateDirectory(TimeshiftDir);
        var tsFile = CreateSizedFile(TimeshiftDir, "show.flv", 1024, _time.GetUtcNow().AddDays(-10));

        await using var manager = CreateManager();
        var promote = await manager.PromoteToPermanentAsync(tsFile);

        Assert.True(promote.Succeeded);
        Assert.Equal(Path.Combine(RecordingDir, "show.flv"), promote.DestinationPath);
        Assert.False(File.Exists(tsFile));
        Assert.True(File.Exists(promote.DestinationPath));

        // 昇格後は期限切れクリーンアップでも削除されない
        var cleanup = await manager.RunCleanupAsync();
        Assert.Equal(0, cleanup.DeletedFileCount);
        Assert.True(File.Exists(promote.DestinationPath));
    }

    [Fact]
    public async Task PromoteToPermanent_HandlesNameCollisionAndRejectsInUseOrNonTimeshift()
    {
        Directory.CreateDirectory(RecordingDir);
        Directory.CreateDirectory(TimeshiftDir);

        var existing = CreateSizedFile(RecordingDir, "dup.flv", 512, _time.GetUtcNow());
        var tsDup = CreateSizedFile(TimeshiftDir, "dup.flv", 1024, _time.GetUtcNow());
        var tsPlaying = CreateSizedFile(TimeshiftDir, "playing.flv", 1024, _time.GetUtcNow());
        _protectedPlaybackPaths.Add(tsPlaying);

        await using var manager = CreateManager();

        var inUse = await manager.PromoteToPermanentAsync(tsPlaying);
        Assert.Equal(GenesisRecordingPromoteStatus.InUse, inUse.Status);
        Assert.True(File.Exists(tsPlaying));

        var notTs = await manager.PromoteToPermanentAsync(existing);
        Assert.Equal(GenesisRecordingPromoteStatus.NotTimeshiftFile, notTs.Status);

        var promoted = await manager.PromoteToPermanentAsync(tsDup);
        Assert.True(promoted.Succeeded);
        Assert.Equal(Path.Combine(RecordingDir, "dup_saved_1.flv"), promoted.DestinationPath);
        Assert.True(File.Exists(existing));
        Assert.True(File.Exists(promoted.DestinationPath));
        Assert.False(File.Exists(tsDup));
    }

    private GenesisRecordingTimeshiftManager CreateManager() => new(
        () => _policy,
        _roots.GetSnapshot,
        () => RecordingDir,
        () => _liveHandles,
        () => _protectedPlaybackPaths,
        _time);

    private static string CreateSizedFile(string directory, string name, int size, DateTimeOffset lastWriteUtc)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, new byte[size]);
        File.SetLastWriteTimeUtc(path, lastWriteUtc.UtcDateTime);
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class FakeTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
