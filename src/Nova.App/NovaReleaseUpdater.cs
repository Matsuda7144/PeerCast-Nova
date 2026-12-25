using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using PeerCast.Nova.Foundation.Configuration;

namespace PeerCast.Nova.App;

internal enum NovaUpdateInstallStage
{
    DownloadingChecksums,
    DownloadingPackage,
    VerifyingHash,
    ReadyToLaunch,
    Failed,
}

internal sealed record NovaUpdateInstallProgress(
    NovaUpdateInstallStage Stage,
    long BytesDownloaded,
    long? TotalBytes,
    string StatusText)
{
    internal string FormatStatus()
    {
        if (Stage == NovaUpdateInstallStage.DownloadingPackage && TotalBytes is > 0 and var total)
        {
            var percent = (int)Math.Clamp((BytesDownloaded * 100L) / total, 0, 100);
            var downloadedMb = BytesDownloaded / (1024.0 * 1024.0);
            var totalMb = total / (1024.0 * 1024.0);
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{StatusText} ({percent}% · {downloadedMb:F1} / {totalMb:F1} MB)");
        }

        if (Stage == NovaUpdateInstallStage.DownloadingPackage && BytesDownloaded > 0)
        {
            var downloadedMb = BytesDownloaded / (1024.0 * 1024.0);
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{StatusText} ({downloadedMb:F1} MB)");
        }

        return StatusText;
    }
}

internal sealed record NovaUpdateDownloadResult(
    bool Succeeded,
    string? VerifiedFilePath,
    string? ExpectedSha256,
    bool IsInstallerExecutable,
    string Message);

/// <summary>
/// GitHub Releases から更新パッケージと SHA256SUMS.txt を取得し、
/// 承認済みリダイレクト検証と必須 SHA-256 整合性検証を行ったうえで起動準備を行うアップデータ。
/// </summary>
internal sealed class NovaReleaseUpdater : IDisposable
{
    internal const int MaxChecksumsBytes = 64 * 1024;
    internal const long MaxPackageBytes = 256L * 1024 * 1024;
    internal const int MaxRedirects = 5;
    private const long ProgressReportStepBytes = 256 * 1024;
    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromMinutes(3);

    private static readonly HashSet<string> ApprovedRedirectHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com",
    };

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHandler;

    public NovaReleaseUpdater(
        HttpMessageHandler? httpMessageHandler = null,
        TimeSpan? requestTimeout = null)
    {
        if (httpMessageHandler is null)
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            };
            _httpClient = new HttpClient(handler, disposeHandler: true);
            _ownsHandler = true;
        }
        else
        {
            _httpClient = new HttpClient(httpMessageHandler, disposeHandler: false);
            _ownsHandler = false;
        }

        _httpClient.Timeout = requestTimeout ?? DefaultRequestTimeout;
    }

    internal static string ResolveDefaultUpdatesDirectory()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrWhiteSpace(localAppData)
            ? Path.Combine(Path.GetTempPath(), NovaAppDataPaths.PrimaryDirectoryName, "updates")
            : Path.Combine(localAppData, NovaAppDataPaths.PrimaryDirectoryName, "updates");
    }

    internal static bool IsApprovedRedirectUri(Uri? uri)
    {
        if (uri is null ||
            !uri.IsAbsoluteUri ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.IsLoopback)
        {
            return false;
        }

        if (!uri.IsDefaultPort && uri.Port != 443)
        {
            return false;
        }

        return ApprovedRedirectHosts.Contains(uri.Host);
    }

    internal static bool TryParseSha256Sums(string? content, string targetFileName, out string sha256Hex)
    {
        sha256Hex = string.Empty;
        if (string.IsNullOrWhiteSpace(content) || !NovaReleaseUpdateChecker.IsSafePackageAssetFileName(targetFileName))
        {
            return false;
        }

        var lines = content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimStart('\uFEFF').Trim();
            if (line.Length < 66 || line.StartsWith('#'))
            {
                continue;
            }

            var separatorIndex = line.IndexOfAny([' ', '\t']);
            if (separatorIndex != 64)
            {
                continue;
            }

            var hashCandidate = line[..64];
            if (!IsHex64(hashCandidate))
            {
                continue;
            }

            var filePart = line[(separatorIndex + 1)..].TrimStart();
            if (filePart.StartsWith('*'))
            {
                filePart = filePart[1..];
            }

            if (string.Equals(filePart.Trim(), targetFileName, StringComparison.OrdinalIgnoreCase))
            {
                sha256Hex = hashCandidate.ToLowerInvariant();
                return true;
            }
        }

        return false;
    }

    internal static bool VerifySha256Hex(ReadOnlySpan<byte> actualHashBytes, string expectedSha256Hex)
    {
        if (actualHashBytes.Length != 32 || !IsHex64(expectedSha256Hex))
        {
            return false;
        }

        var expectedBytes = Convert.FromHexString(expectedSha256Hex);
        return expectedBytes.Length == 32 &&
               CryptographicOperations.FixedTimeEquals(actualHashBytes, expectedBytes);
    }

    internal static bool VerifyVerifiedFileBeforeLaunch(NovaUpdateDownloadResult result, out string? errorMessage)
    {
        if (!result.Succeeded ||
            string.IsNullOrWhiteSpace(result.VerifiedFilePath) ||
            !File.Exists(result.VerifiedFilePath))
        {
            errorMessage = "検証済みの更新ファイルが見つかりません。";
            return false;
        }

        if (string.IsNullOrWhiteSpace(result.ExpectedSha256) || !IsHex64(result.ExpectedSha256))
        {
            errorMessage = "更新ファイルの期待 SHA-256 ハッシュが不正なため起動を中止しました。";
            return false;
        }

        try
        {
            using var stream = new FileStream(
                result.VerifiedFilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            var actualHash = SHA256.HashData(stream);
            if (!VerifySha256Hex(actualHash, result.ExpectedSha256))
            {
                errorMessage = "更新ファイルの起動前 SHA-256 再検証に失敗しました（ファイルが変更された可能性があります）。";
                return false;
            }
        }
        catch
        {
            errorMessage = "更新ファイルの起動前 SHA-256 再検証に失敗しました。";
            return false;
        }

        errorMessage = null;
        return true;
    }

    internal static bool TryLaunchVerifiedUpdate(NovaUpdateDownloadResult result, out string? errorMessage)
    {
        if (!VerifyVerifiedFileBeforeLaunch(result, out errorMessage))
        {
            return false;
        }

        var verifiedFilePath = result.VerifiedFilePath!;
        try
        {
            if (result.IsInstallerExecutable)
            {
                _ = Process.Start(new ProcessStartInfo(verifiedFilePath)
                {
                    UseShellExecute = true,
                    Arguments = "/CLOSEAPPLICATIONS",
                });
            }
            else if (!verifiedFilePath.Contains('"', StringComparison.Ordinal))
            {
                _ = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{verifiedFilePath}\"")
                {
                    UseShellExecute = true,
                });
            }
            else
            {
                var parentDirectory = Path.GetDirectoryName(verifiedFilePath);
                if (string.IsNullOrEmpty(parentDirectory))
                {
                    errorMessage = "更新ファイルのフォルダーを特定できませんでした。";
                    return false;
                }

                var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
                start.ArgumentList.Add(parentDirectory);
                _ = Process.Start(start);
            }

            errorMessage = null;
            return true;
        }
        catch
        {
            errorMessage = "更新ファイルの起動に失敗しました。";
            return false;
        }
    }

    public async Task<NovaUpdateDownloadResult> DownloadAndVerifyAsync(
        NovaUpdateCheckResult checkResult,
        string? targetDirectory = null,
        IProgress<NovaUpdateInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(checkResult);

        if (!checkResult.CanSelfUpdate ||
            checkResult.LatestVersion is not { } latestVersion ||
            string.IsNullOrWhiteSpace(checkResult.InstallerAssetName) ||
            string.IsNullOrWhiteSpace(checkResult.InstallerDownloadUrl) ||
            string.IsNullOrWhiteSpace(checkResult.ChecksumsDownloadUrl))
        {
            return Failed("自動更新に必要な公開アセットまたは検証情報（SHA256SUMS.txt）が揃っていません。");
        }

        var assetName = checkResult.InstallerAssetName;
        var checksumsUri = new Uri(checkResult.ChecksumsDownloadUrl, UriKind.Absolute);
        var packageUri = new Uri(checkResult.InstallerDownloadUrl, UriKind.Absolute);
        var baseDir = string.IsNullOrWhiteSpace(targetDirectory)
            ? ResolveDefaultUpdatesDirectory()
            : targetDirectory;
        var versionDir = Path.Combine(baseDir, latestVersion.ToTagString());
        var finalPath = Path.Combine(versionDir, assetName);
        var partialPath = finalPath + ".partial";

        try
        {
            progress?.Report(new NovaUpdateInstallProgress(
                NovaUpdateInstallStage.DownloadingChecksums,
                0,
                null,
                $"{latestVersion.ToTagString()} の検証用ハッシュを取得しています…"));

            var checksumsText = await DownloadBoundedTextAsync(checksumsUri, MaxChecksumsBytes, cancellationToken)
                .ConfigureAwait(false);
            if (!TryParseSha256Sums(checksumsText, assetName, out var expectedSha256))
            {
                return Failed("SHA256SUMS.txt に対象ファイルのハッシュが見つからないため更新を中止しました。");
            }

            Directory.CreateDirectory(versionDir);

            using var response = await SendWithApprovedRedirectsAsync(packageUri, cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return Failed($"更新パッケージのダウンロードに失敗しました（HTTP {(int)response.StatusCode}）。");
            }

            var contentLength = response.Content.Headers.ContentLength;
            if (contentLength is > MaxPackageBytes)
            {
                return Failed("更新パッケージのサイズが上限（256 MB）を超えているため中止しました。");
            }

            progress?.Report(new NovaUpdateInstallProgress(
                NovaUpdateInstallStage.DownloadingPackage,
                0,
                contentLength,
                $"{assetName} をダウンロードしています…"));

            byte[] actualHash;
            await using (var remoteStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var fileStream = new FileStream(
                partialPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 64 * 1024,
                useAsync: true))
            using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
                try
                {
                    long totalRead = 0;
                    long nextReportAt = ProgressReportStepBytes;
                    while (true)
                    {
                        var read = await remoteStream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                        if (read == 0)
                        {
                            break;
                        }

                        totalRead += read;
                        if (totalRead > MaxPackageBytes)
                        {
                            throw new InvalidDataException("更新パッケージのサイズが上限（256 MB）を超えました。");
                        }

                        hasher.AppendData(buffer, 0, read);
                        await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);

                        if (totalRead >= nextReportAt)
                        {
                            progress?.Report(new NovaUpdateInstallProgress(
                                NovaUpdateInstallStage.DownloadingPackage,
                                totalRead,
                                contentLength,
                                $"{assetName} をダウンロードしています…"));
                            nextReportAt = totalRead + ProgressReportStepBytes;
                        }
                    }

                    await fileStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }

                actualHash = hasher.GetHashAndReset();
            }

            progress?.Report(new NovaUpdateInstallProgress(
                NovaUpdateInstallStage.VerifyingHash,
                contentLength ?? 0,
                contentLength,
                "SHA-256 ハッシュを検証しています…"));

            if (!VerifySha256Hex(actualHash, expectedSha256))
            {
                DeleteFileQuietly(partialPath);
                return Failed("ダウンロードした更新ファイルの SHA-256 検証に失敗しました（破損または改ざんの可能性）。");
            }

            File.Move(partialPath, finalPath, overwrite: true);
            var isInstallerExe = assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

            progress?.Report(new NovaUpdateInstallProgress(
                NovaUpdateInstallStage.ReadyToLaunch,
                contentLength ?? 0,
                contentLength,
                $"{latestVersion.ToTagString()} のダウンロードと SHA-256 検証が完了しました。"));

            return new NovaUpdateDownloadResult(
                Succeeded: true,
                VerifiedFilePath: finalPath,
                ExpectedSha256: expectedSha256,
                IsInstallerExecutable: isInstallerExe,
                Message: $"{latestVersion.ToTagString()} のダウンロードと SHA-256 検証が完了しました。");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            DeleteFileQuietly(partialPath);
            throw;
        }
        catch (InvalidDataException exception)
        {
            DeleteFileQuietly(partialPath);
            return Failed(exception.Message);
        }
        catch (TaskCanceledException)
        {
            DeleteFileQuietly(partialPath);
            return Failed("更新ファイルのダウンロードがタイムアウトしました。");
        }
        catch (HttpRequestException)
        {
            DeleteFileQuietly(partialPath);
            return Failed("更新ファイルのダウンロード中にネットワークエラーが発生しました。");
        }
        catch (Exception)
        {
            DeleteFileQuietly(partialPath);
            return Failed("更新ファイルのダウンロードまたは検証中にエラーが発生しました。");
        }
    }

    public void Dispose()
    {
        _httpClient.Dispose();
        _ = _ownsHandler;
    }

    private async Task<string> DownloadBoundedTextAsync(
        Uri initialUri,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        using var response = await SendWithApprovedRedirectsAsync(initialUri, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidDataException($"SHA256SUMS.txt の取得に失敗しました（HTTP {(int)response.StatusCode}）。");
        }

        if (response.Content.Headers.ContentLength is > MaxChecksumsBytes)
        {
            throw new InvalidDataException("SHA256SUMS.txt のサイズが上限を超えています。");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[4096];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (memory.Length + read > maxBytes)
            {
                throw new InvalidDataException("SHA256SUMS.txt のサイズが上限を超えています。");
            }

            memory.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(memory.ToArray());
    }

    private async Task<HttpResponseMessage> SendWithApprovedRedirectsAsync(
        Uri initialUri,
        CancellationToken cancellationToken)
    {
        if (!NovaReleaseUpdateChecker.IsApprovedDownloadUrl(initialUri.AbsoluteUri))
        {
            throw new InvalidDataException("承認されていないダウンロード URL が指定されました。");
        }

        var currentUri = initialUri;
        for (var redirectCount = 0; redirectCount <= MaxRedirects; redirectCount++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            request.Headers.UserAgent.Clear();
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("PeerCast-Nova", "1.0"));

            var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if ((int)response.StatusCode is >= 300 and < 400)
            {
                var location = response.Headers.Location;
                response.Dispose();

                if (location is null)
                {
                    throw new InvalidDataException("リダイレクト先が指定されていません。");
                }

                var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                if (!IsApprovedRedirectUri(nextUri))
                {
                    throw new InvalidDataException("承認されていないホストまたは非 HTTPS へのリダイレクトを拒否しました。");
                }

                currentUri = nextUri;
                continue;
            }

            return response;
        }

        throw new InvalidDataException("リダイレクト回数が上限を超えました。");
    }

    private static NovaUpdateDownloadResult Failed(string message) =>
        new(false, null, null, false, message);

    private static bool IsHex64(string text)
    {
        if (text.Length != 64)
        {
            return false;
        }

        for (var i = 0; i < text.Length; i++)
        {
            if (!Uri.IsHexDigit(text[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static void DeleteFileQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }
}
