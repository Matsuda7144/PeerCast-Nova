using System.Text;
using PeerCast.Nova.Foundation.Storage;

namespace PeerCast.Nova.Foundation.Tests;

public sealed class AtomicFileWriterTests
{
    [Fact]
    public async Task WriteTextAsync_CreatesAndOverwritesAtomicallyWithoutLeavingTempFiles()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "nested", "settings.json");

            await AtomicFileWriter.WriteTextAsync(path, "{\"v\":1}");
            Assert.Equal("{\"v\":1}", await File.ReadAllTextAsync(path));

            string[]? tempFilesDuringHook = null;
            string? existingContentDuringHook = null;
            await AtomicFileWriter.WriteTextAsync(
                path,
                "{\"v\":2}",
                beforeReplace: () =>
                {
                    tempFilesDuringHook = Directory.GetFiles(Path.GetDirectoryName(path)!, ".settings.json.*.tmp");
                    existingContentDuringHook = File.ReadAllText(path);
                });

            Assert.NotNull(tempFilesDuringHook);
            Assert.Single(tempFilesDuringHook);
            Assert.Equal("{\"v\":1}", existingContentDuringHook);
            Assert.Equal("{\"v\":2}", await File.ReadAllTextAsync(path));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public void WriteTextAndWriteBytes_SyncOverloadsPersistAndCleanUpTempFiles()
    {
        var directory = CreateTempDirectory();
        try
        {
            var textPath = Path.Combine(directory, "placement.json");
            AtomicFileWriter.WriteText(textPath, "hello");
            Assert.Equal("hello", File.ReadAllText(textPath, Encoding.UTF8));

            var binPath = Path.Combine(directory, "data.bin");
            AtomicFileWriter.WriteBytes(binPath, new byte[] { 1, 2, 3, 4 });
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(binPath));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task WriteAsync_WhenWriteFails_PreservesOriginalFileAndDeletesTemporaryFile()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "rules.json");
            await AtomicFileWriter.WriteTextAsync(path, "original");

            await Assert.ThrowsAsync<IOException>(async () =>
                await AtomicFileWriter.WriteAsync(
                    path,
                    async (stream, token) =>
                    {
                        await stream.WriteAsync("partial"u8.ToArray(), token);
                        throw new IOException("disk full");
                    }));

            Assert.Equal("original", await File.ReadAllTextAsync(path));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task WriteBytesAsync_WhenBeforeReplaceFails_PreservesOriginalFileAndDeletesTemporaryFile()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "prefs.json");
            await AtomicFileWriter.WriteTextAsync(path, "original");

            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await AtomicFileWriter.WriteBytesAsync(
                    path,
                    "updated"u8.ToArray(),
                    beforeReplace: () => throw new InvalidOperationException("aborted")));

            Assert.Equal("original", await File.ReadAllTextAsync(path));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task WriteTextAsync_WhenCanceled_ThrowsOperationCanceledAndPreservesTarget()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "canceled.json");
            await AtomicFileWriter.WriteTextAsync(path, "original");

            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAsync<OperationCanceledException>(async () =>
                await AtomicFileWriter.WriteTextAsync(path, "new", cancellationToken: cts.Token));

            Assert.Equal("original", await File.ReadAllTextAsync(path));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    private static string CreateTempDirectory() =>
        Path.Combine(Path.GetTempPath(), $"PeerCastNova-AtomicFileWriter-{Guid.NewGuid():N}");

    private static void DeleteTempDirectory(string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
