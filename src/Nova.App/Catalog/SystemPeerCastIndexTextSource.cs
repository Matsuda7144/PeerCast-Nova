using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using PeerCast.Nova.Foundation.Net;

namespace PeerCast.Nova.App;

internal sealed class SystemPeerCastIndexTextSource : IPeerCastIndexDiagnosticTextSource, IDisposable
{
    private const int MaximumResponseBytes = 4 * 1024 * 1024;
    private const int MaximumRedirects = 5;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(12);
    private static readonly AsyncLocal<RequestStageTracker?> CurrentStage = new();

    private readonly HttpClient _httpClient;

    public static SystemPeerCastIndexTextSource Instance { get; } = new(null);

    internal SystemPeerCastIndexTextSource(
        RemoteCertificateValidationCallback? serverCertificateCustomValidationCallback)
    {
        _httpClient = NovaHttpClientFactory.Create(
            timeout: Timeout.InfiniteTimeSpan,
            configureHandler: handler =>
            {
                handler.AllowAutoRedirect = false;
                handler.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli;
                handler.ConnectTimeout = RequestTimeout;
                handler.ConnectCallback = ConnectWithStageTrackingAsync;
                if (serverCertificateCustomValidationCallback is not null)
                {
                    handler.SslOptions.RemoteCertificateValidationCallback = serverCertificateCustomValidationCallback;
                }
            });
    }

    public void Dispose() => _httpClient.Dispose();

    public async ValueTask<string> ReadAsync(
        Uri indexUri,
        CancellationToken cancellationToken = default)
    {
        var result = await ReadCoreAsync(
                indexUri,
                collectDiagnostics: false,
                cancellationToken)
            .ConfigureAwait(false);
        return result.Text;
    }

    public ValueTask<PeerCastIndexTextReadResult> ReadWithDiagnosticsAsync(
        Uri indexUri,
        CancellationToken cancellationToken = default) =>
        ReadCoreAsync(indexUri, collectDiagnostics: true, cancellationToken);

    internal static Uri ResolveIndexRequestUri(Uri indexUri)
    {
        ArgumentNullException.ThrowIfNull(indexUri);
        ValidateIndexUri(indexUri);

        if (!indexUri.AbsolutePath.EndsWith('/'))
        {
            return indexUri;
        }

        var builder = new UriBuilder(indexUri)
        {
            Path = string.Concat(indexUri.AbsolutePath, "index.txt"),
        };
        return builder.Uri;
    }

    private async ValueTask<PeerCastIndexTextReadResult> ReadCoreAsync(
        Uri indexUri,
        bool collectDiagnostics,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(indexUri);
        var stageTracker = new RequestStageTracker("ValidateUri");
        int? statusCode = null;
        int? responseByteCount = null;
        var previousTracker = CurrentStage.Value;
        CurrentStage.Value = stageTracker;
        try
        {
            var currentUri = ResolveIndexRequestUri(indexUri);
            cancellationToken.ThrowIfCancellationRequested();

            using var timeoutCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
            timeoutCancellation.CancelAfter(RequestTimeout);

            for (var redirectCount = 0; ; redirectCount++)
            {
                stageTracker.Stage = "Connect";
                using var request = CreateRequestMessage(currentUri);
                using var response = await _httpClient.SendAsync(
                        request,
                        HttpCompletionOption.ResponseHeadersRead,
                        timeoutCancellation.Token)
                    .ConfigureAwait(false);

                statusCode = (int)response.StatusCode;
                if (IsRedirectStatusCode(response.StatusCode))
                {
                    if (redirectCount >= MaximumRedirects)
                    {
                        stageTracker.Stage = "DecodeResponse";
                        throw new InvalidDataException("Too many HTTP redirects.");
                    }

                    currentUri = ResolveRedirectUri(currentUri, response.Headers.Location, stageTracker);
                    continue;
                }

                if (response.StatusCode != HttpStatusCode.OK)
                {
                    stageTracker.Stage = "DecodeResponse";
                    throw new InvalidDataException("The HTTP response status is not successful.");
                }

                stageTracker.Stage = "ReadResponse";
                await using var responseStream = await response.Content
                    .ReadAsStreamAsync(timeoutCancellation.Token)
                    .ConfigureAwait(false);
                var bodyBytes = await ReadBodyBytesAsync(responseStream, timeoutCancellation.Token)
                    .ConfigureAwait(false);
                responseByteCount = bodyBytes.Length;

                stageTracker.Stage = "DecodeResponse";
                var text = PeerCastIndexTextEncoding.Decode(
                    bodyBytes,
                    response.Content.Headers.ContentType?.CharSet);

                return new PeerCastIndexTextReadResult(
                    text,
                    statusCode,
                    responseByteCount);
            }
        }
        catch (Exception exception) when (collectDiagnostics)
        {
            GenesisYellowPageRefreshDiagnosticAmbient.Current?.Trace.TryRecord(
                "HttpReadFailed",
                stage: "Http",
                outcome: exception is not OperationCanceledException
                    ? "Failed"
                    : cancellationToken.IsCancellationRequested ? "Cancelled" : "Timeout",
                httpStatusCode: statusCode,
                responseByteCount: responseByteCount,
                exceptionType: exception.GetType().Name,
                failureStage: stageTracker.Stage);
            throw;
        }
        finally
        {
            CurrentStage.Value = previousTracker;
        }
    }

    private static async ValueTask<Stream> ConnectWithStageTrackingAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var tracker = CurrentStage.Value;
        if (tracker is not null)
        {
            tracker.Stage = "Connect";
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
        };
        try
        {
            await socket.ConnectAsync(
                    context.DnsEndPoint.Host,
                    context.DnsEndPoint.Port,
                    cancellationToken)
                .ConfigureAwait(false);
            if (tracker is not null)
            {
                tracker.Stage = "ReadResponse";
            }

            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static HttpRequestMessage CreateRequestMessage(Uri uri)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };
        request.Headers.ConnectionClose = true;
        request.Headers.TryAddWithoutValidation("User-Agent", "PeerCast-Nova/Genesis");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*", 0.1));
        return request;
    }

    private static Uri ResolveRedirectUri(Uri baseUri, Uri? location, RequestStageTracker stageTracker)
    {
        stageTracker.Stage = "DecodeResponse";
        if (location is null)
        {
            throw new InvalidDataException("The HTTP redirect response is missing a Location header.");
        }

        var nextUri = location.IsAbsoluteUri
            ? location
            : new Uri(baseUri, location);
        if (!IsSupportedIndexUri(nextUri))
        {
            throw new InvalidDataException("The HTTP redirect target URI is not supported.");
        }

        return nextUri;
    }

    private static async Task<byte[]> ReadBodyBytesAsync(
        Stream stream,
        CancellationToken cancellationToken)
    {
        using var output = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (output.Length + read > MaximumResponseBytes)
            {
                throw new InvalidDataException("The SP index response is too large.");
            }

            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    private static bool IsRedirectStatusCode(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static void ValidateIndexUri(Uri indexUri)
    {
        if (!IsSupportedIndexUri(indexUri))
        {
            throw new ArgumentException(
                "Only absolute unauthenticated HTTP or HTTPS index URIs are supported.",
                nameof(indexUri));
        }
    }

    private static bool IsSupportedIndexUri(Uri indexUri) =>
        indexUri.IsAbsoluteUri &&
        (indexUri.Scheme == Uri.UriSchemeHttp || indexUri.Scheme == Uri.UriSchemeHttps) &&
        !string.IsNullOrWhiteSpace(indexUri.Host) &&
        string.IsNullOrEmpty(indexUri.UserInfo);

    private sealed class RequestStageTracker(string initialStage)
    {
        public string Stage { get; set; } = initialStage;
    }
}
