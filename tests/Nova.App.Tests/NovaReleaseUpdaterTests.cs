using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace PeerCast.Nova.App.Tests;

public sealed class NovaReleaseUpdaterTests
{
    [Fact]
    public async Task ReleaseChecker_PopulatesCanSelfUpdateOnlyWhenPackageAndChecksumsPresent()
    {
        const string validJson = """
            {
              "tag_name": "v0.7.0",
              "html_url": "https://github.com/Matsuda7144/PeerCast-Nova/releases/tag/v0.7.0",
              "draft": false,
              "prerelease": false,
              "assets": [
                {
                  "name": "PeerCast-Nova-0.7.0-win-x64-setup.exe",
                  "browser_download_url": "https://github.com/Matsuda7144/PeerCast-Nova/releases/download/v0.7.0/PeerCast-Nova-0.7.0-win-x64-setup.exe"
                },
                {
                  "name": "SHA256SUMS.txt",
                  "browser_download_url": "https://github.com/Matsuda7144/PeerCast-Nova/releases/download/v0.7.0/SHA256SUMS.txt"
                }
              ]
            }
            """;

        using var validHandler = new StubHttpMessageHandler(_ => JsonResponse(validJson));
        using var validChecker = new NovaReleaseUpdateChecker(validHandler, currentVersion: new NovaSemanticVersion(0, 6, 0));
        var validResult = await validChecker.CheckForUpdatesAsync();

        Assert.True(validResult.CanSelfUpdate);
        Assert.Equal("PeerCast-Nova-0.7.0-win-x64-setup.exe", validResult.InstallerAssetName);
        Assert.Equal(
            "https://github.com/Matsuda7144/PeerCast-Nova/releases/download/v0.7.0/SHA256SUMS.txt",
            validResult.ChecksumsDownloadUrl);

        const string missingChecksumsJson = """
            {
              "tag_name": "v0.7.0",
              "html_url": "https://github.com/Matsuda7144/PeerCast-Nova/releases/tag/v0.7.0",
              "draft": false,
              "prerelease": false,
              "assets": [
                {
                  "name": "PeerCast-Nova-0.7.0-win-x64-setup.exe",
                  "browser_download_url": "https://github.com/Matsuda7144/PeerCast-Nova/releases/download/v0.7.0/PeerCast-Nova-0.7.0-win-x64-setup.exe"
                }
              ]
            }
            """;

        using var missingHandler = new StubHttpMessageHandler(_ => JsonResponse(missingChecksumsJson));
        using var missingChecker = new NovaReleaseUpdateChecker(missingHandler, currentVersion: new NovaSemanticVersion(0, 6, 0));
        var missingResult = await missingChecker.CheckForUpdatesAsync();

        Assert.Equal(NovaUpdateCheckStatus.UpdateAvailable, missingResult.Status);
        Assert.False(missingResult.CanSelfUpdate);
    }

    [Theory]
    [InlineData("../evil.exe", false)]
    [InlineData("sub/setup.exe", false)]
    [InlineData("setup.bat", false)]
    [InlineData("PeerCast-Nova-0.7.0-win-x64-setup.exe", true)]
    [InlineData("PeerCast-Nova-0.7.0-win-x64-self-contained.zip", true)]
    public void IsSafePackageAssetFileName_ValidatesFileNamesStrictly(string fileName, bool expected) =>
        Assert.Equal(expected, NovaReleaseUpdateChecker.IsSafePackageAssetFileName(fileName));

    [Fact]
    public void TryParseSha256Sums_HandlesStandardBinaryMarkerBomAndRejectsInvalidEntries()
    {
        var hash = new string('A', 64);
        var content = "\uFEFF" +
            "# comment line\n" +
            $"{new string('0', 64)}  other-file.zip\n" +
            $"{hash} *PeerCast-Nova-0.7.0-win-x64-setup.exe\n";

        Assert.True(NovaReleaseUpdater.TryParseSha256Sums(content, "PeerCast-Nova-0.7.0-win-x64-setup.exe", out var parsed));
        Assert.Equal(new string('a', 64), parsed);

        Assert.False(NovaReleaseUpdater.TryParseSha256Sums(content, "missing.exe", out _));
        Assert.False(NovaReleaseUpdater.TryParseSha256Sums("zzzz  PeerCast-Nova-0.7.0-win-x64-setup.exe", "PeerCast-Nova-0.7.0-win-x64-setup.exe", out _));
    }

    [Theory]
    [InlineData("https://github.com/Matsuda7144/PeerCast-Nova/releases/download/v0.7.0/setup.exe", true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset-2e65be/123", true)]
    [InlineData("https://release-assets.githubusercontent.com/asset/123", true)]
    [InlineData("http://objects.githubusercontent.com/asset/123", false)]
    [InlineData("https://evil.example/setup.exe", false)]
    [InlineData("https://127.0.0.1/setup.exe", false)]
    [InlineData("https://localhost/setup.exe", false)]
    [InlineData("https://user:pass@github.com/setup.exe", false)]
    public void IsApprovedRedirectUri_EnforcesHttpsAndApprovedHosts(string url, bool expected)
    {
        Assert.True(Uri.TryCreate(url, UriKind.Absolute, out var uri));
        Assert.Equal(expected, NovaReleaseUpdater.IsApprovedRedirectUri(uri));
    }

    [Fact]
    public async Task DownloadAndVerifyAsync_FollowsApprovedRedirectVerifiesSha256AndFinalizesInstaller()
    {
        var payloadBytes = Encoding.UTF8.GetBytes("FAKE-PE-INSTALLER-PAYLOAD-FOR-TEST");
        var expectedHash = Convert.ToHexString(SHA256.HashData(payloadBytes)).ToLowerInvariant();
        var tempDir = Path.Combine(Path.GetTempPath(), $"peercast-nova-updater-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            const string assetName = "PeerCast-Nova-0.7.0-win-x64-setup.exe";
            var setupUrl = $"https://github.com/Matsuda7144/PeerCast-Nova/releases/download/v0.7.0/{assetName}";
            var sumsUrl = "https://github.com/Matsuda7144/PeerCast-Nova/releases/download/v0.7.0/SHA256SUMS.txt";
            const string cdnUrl = "https://objects.githubusercontent.com/github-production-release-asset/070/setup.exe";

            using var handler = new StubHttpMessageHandler(request =>
            {
                var uri = request.RequestUri?.AbsoluteUri;
                if (uri == sumsUrl)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent($"{expectedHash}  {assetName}\n", Encoding.UTF8),
                    };
                }

                if (uri == setupUrl)
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                    redirect.Headers.Location = new Uri(cdnUrl, UriKind.Absolute);
                    return redirect;
                }

                if (uri == cdnUrl)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(payloadBytes),
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var checkResult = new NovaUpdateCheckResult(
                NovaUpdateCheckStatus.UpdateAvailable,
                new NovaSemanticVersion(0, 6, 0),
                new NovaSemanticVersion(0, 7, 0),
                "https://github.com/Matsuda7144/PeerCast-Nova/releases/tag/v0.7.0",
                setupUrl,
                DateTimeOffset.UtcNow,
                "Update available",
                assetName,
                sumsUrl);

            using var updater = new NovaReleaseUpdater(handler);
            var result = await updater.DownloadAndVerifyAsync(checkResult, tempDir);

            Assert.True(result.Succeeded);
            Assert.True(result.IsInstallerExecutable);
            Assert.Equal(expectedHash, result.ExpectedSha256);
            Assert.NotNull(result.VerifiedFilePath);
            Assert.True(File.Exists(result.VerifiedFilePath));
            Assert.False(File.Exists(result.VerifiedFilePath + ".partial"));
            Assert.Equal(payloadBytes, await File.ReadAllBytesAsync(result.VerifiedFilePath!));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadAndVerifyAsync_RejectsHashMismatchAndDeletesPartialFile()
    {
        var payloadBytes = Encoding.UTF8.GetBytes("TAMPERED-PAYLOAD");
        var wrongHash = new string('f', 64);
        var tempDir = Path.Combine(Path.GetTempPath(), $"peercast-nova-updater-bad-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            const string assetName = "PeerCast-Nova-0.7.0-win-x64-setup.exe";
            var setupUrl = $"https://github.com/Matsuda7144/PeerCast-Nova/releases/download/v0.7.0/{assetName}";
            var sumsUrl = "https://github.com/Matsuda7144/PeerCast-Nova/releases/download/v0.7.0/SHA256SUMS.txt";

            using var handler = new StubHttpMessageHandler(request =>
            {
                var uri = request.RequestUri?.AbsoluteUri;
                if (uri == sumsUrl)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent($"{wrongHash}  {assetName}\n", Encoding.UTF8),
                    };
                }

                if (uri == setupUrl)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(payloadBytes),
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var checkResult = new NovaUpdateCheckResult(
                NovaUpdateCheckStatus.UpdateAvailable,
                new NovaSemanticVersion(0, 6, 0),
                new NovaSemanticVersion(0, 7, 0),
                "https://github.com/Matsuda7144/PeerCast-Nova/releases/tag/v0.7.0",
                setupUrl,
                DateTimeOffset.UtcNow,
                "Update available",
                assetName,
                sumsUrl);

            using var updater = new NovaReleaseUpdater(handler);
            var result = await updater.DownloadAndVerifyAsync(checkResult, tempDir);

            Assert.False(result.Succeeded);
            Assert.Contains("SHA-256", result.Message, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFiles(tempDir, "*", SearchOption.AllDirectories));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadAndVerifyAsync_RejectsUnapprovedRedirectHost()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"peercast-nova-updater-redir-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            const string assetName = "PeerCast-Nova-0.7.0-win-x64-self-contained.zip";
            var zipUrl = $"https://github.com/Matsuda7144/PeerCast-Nova/releases/download/v0.7.0/{assetName}";
            var sumsUrl = "https://github.com/Matsuda7144/PeerCast-Nova/releases/download/v0.7.0/SHA256SUMS.txt";

            using var handler = new StubHttpMessageHandler(request =>
            {
                var uri = request.RequestUri?.AbsoluteUri;
                if (uri == sumsUrl)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent($"{new string('a', 64)}  {assetName}\n", Encoding.UTF8),
                    };
                }

                if (uri == zipUrl)
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                    redirect.Headers.Location = new Uri("https://evil.example/malicious.zip");
                    return redirect;
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var checkResult = new NovaUpdateCheckResult(
                NovaUpdateCheckStatus.UpdateAvailable,
                new NovaSemanticVersion(0, 6, 0),
                new NovaSemanticVersion(0, 7, 0),
                "https://github.com/Matsuda7144/PeerCast-Nova/releases/tag/v0.7.0",
                zipUrl,
                DateTimeOffset.UtcNow,
                "Update available",
                assetName,
                sumsUrl);

            using var updater = new NovaReleaseUpdater(handler);
            var result = await updater.DownloadAndVerifyAsync(checkResult, tempDir);

            Assert.False(result.Succeeded);
            Assert.Empty(Directory.GetFiles(tempDir, "*", SearchOption.AllDirectories));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void VerifyVerifiedFileBeforeLaunch_DetectsPostDownloadTamperingAndMissingHash()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"peercast-nova-updater-toctou-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var filePath = Path.Combine(tempDir, "PeerCast-Nova-0.8.2-win-x64-setup.exe");
            var originalBytes = Encoding.UTF8.GetBytes("ORIGINAL-VERIFIED-INSTALLER");
            var expectedHash = Convert.ToHexString(SHA256.HashData(originalBytes)).ToLowerInvariant();
            File.WriteAllBytes(filePath, originalBytes);

            var validResult = new NovaUpdateDownloadResult(true, filePath, expectedHash, true, "ok");
            Assert.True(NovaReleaseUpdater.VerifyVerifiedFileBeforeLaunch(validResult, out var okError));
            Assert.Null(okError);

            var missingHashResult = validResult with { ExpectedSha256 = null };
            Assert.False(NovaReleaseUpdater.VerifyVerifiedFileBeforeLaunch(missingHashResult, out var missingHashError));
            Assert.NotNull(missingHashError);

            var tamperedBytes = originalBytes.ToArray();
            tamperedBytes[0] ^= 0x01;
            File.WriteAllBytes(filePath, tamperedBytes);
            Assert.False(NovaReleaseUpdater.VerifyVerifiedFileBeforeLaunch(validResult, out var tamperedError));
            Assert.Contains("SHA-256", tamperedError, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
