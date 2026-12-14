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
    private readonly Func<string, CancellationToken, ValueTask<IPAddress[]>>? _dnsResolver;
    private readonly bool _enforceInitialPublicConnectTarget;

    public static SystemPeerCastIndexTextSource Instance { get; } =
        new((RemoteCertificateValidationCallback?)null);

    internal SystemPeerCastIndexTextSource(
        RemoteCertificateValidationCallback? serverCertificateCustomValidationCallback,
        Func<string, CancellationToken, ValueTask<IPAddress[]>>? dnsResolver = null,
        bool enforceInitialPublicConnectTarget = true)
    {
        _dnsResolver = dnsResolver;
        _enforceInitialPublicConnectTarget = enforceInitialPublicConnectTarget;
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

    internal SystemPeerCastIndexTextSource(HttpMessageHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _httpClient = NovaHttpClientFactory.Create(
            timeout: Timeout.InfiniteTimeSpan,
            handler: handler,
            disposeHandler: false);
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
            var startedFromPublicHost = !IsRestrictedHost(currentUri);
            stageTracker.EnforcePublicConnectTarget = startedFromPublicHost && _enforceInitialPublicConnectTarget;
            cancellationToken.ThrowIfCancellationRequested();

            using var timeoutCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
            timeoutCancellation.CancelAfter(RequestTimeout);

            for (var redirectCount = 0; ; redirectCount++)
            {
                stageTracker.Stage = "Connect";
                using var request = CreateRequestMessage(currentUri);
                HttpResponseMessage response;
                try
                {
                    response = await _httpClient.SendAsync(
                            request,
                            HttpCompletionOption.ResponseHeadersRead,
                            timeoutCancellation.Token)
                        .ConfigureAwait(false);
                }
                catch (HttpRequestException exception) when (exception.InnerException is InvalidDataException inner)
                {
                    throw inner;
                }

                using var responseScope = response;

                statusCode = (int)response.StatusCode;
                if (IsRedirectStatusCode(response.StatusCode))
                {
                    if (redirectCount >= MaximumRedirects)
                    {
                        stageTracker.Stage = "DecodeResponse";
                        throw new InvalidDataException("Too many HTTP redirects.");
                    }

                    currentUri = ResolveRedirectUri(
                        currentUri,
                        response.Headers.Location,
                        startedFromPublicHost,
                        stageTracker);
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

    private async ValueTask<Stream> ConnectWithStageTrackingAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var tracker = CurrentStage.Value;
        if (tracker is not null)
        {
            tracker.Stage = "Connect";
        }

        IPAddress[]? resolvedAddresses = null;
        if (tracker?.EnforcePublicConnectTarget == true || _dnsResolver is not null)
        {
            var host = context.DnsEndPoint.Host;
            if (IPAddress.TryParse(host, out var literalAddress))
            {
                if (tracker?.EnforcePublicConnectTarget == true && IsRestrictedAddress(literalAddress))
                {
                    tracker.Stage = "DecodeResponse";
                    throw new InvalidDataException("The HTTP redirect target resolved to a restricted IP address.");
                }

                resolvedAddresses = [literalAddress];
            }
            else
            {
                resolvedAddresses = _dnsResolver is not null
                    ? await _dnsResolver(host, cancellationToken).ConfigureAwait(false)
                    : await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);

                if (tracker?.EnforcePublicConnectTarget == true &&
                    (resolvedAddresses.Length == 0 || Array.Exists(resolvedAddresses, IsRestrictedAddress)))
                {
                    tracker.Stage = "DecodeResponse";
                    throw new InvalidDataException("The HTTP redirect target resolved to a restricted IP address.");
                }
            }
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
        };
        try
        {
            if (resolvedAddresses is not null)
            {
                await socket.ConnectAsync(
                        resolvedAddresses,
                        context.DnsEndPoint.Port,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await socket.ConnectAsync(
                        context.DnsEndPoint.Host,
                        context.DnsEndPoint.Port,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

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

    private static Uri ResolveRedirectUri(
        Uri baseUri,
        Uri? location,
        bool startedFromPublicHost,
        RequestStageTracker stageTracker)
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

        if (startedFromPublicHost)
        {
            if (baseUri.Scheme == Uri.UriSchemeHttps &&
                nextUri.Scheme == Uri.UriSchemeHttp)
            {
                throw new InvalidDataException("HTTPS to HTTP redirect downgrade is not allowed.");
            }

            if (IsRestrictedHost(nextUri))
            {
                throw new InvalidDataException("Redirecting from a public host to a loopback or private address is not allowed.");
            }

            // 公開ホストからのリダイレクト先では、DNS 解決結果がローカル/プライベート IP にならないことも接続時に検証する。
            stageTracker.EnforcePublicConnectTarget = true;
        }

        return nextUri;
    }

    internal static bool IsRestrictedHost(Uri uri)
    {
        var host = uri.DnsSafeHost.TrimEnd('.');
        if (string.IsNullOrWhiteSpace(host) ||
            host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(host, out var address) && IsRestrictedAddress(address);
    }

    internal static bool IsRestrictedAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            Span<byte> bytes = stackalloc byte[4];
            if (!address.TryWriteBytes(bytes, out _))
            {
                return true;
            }

            return bytes[0] switch
            {
                0 => true,                                      // 0.0.0.0/8
                10 => true,                                     // 10.0.0.0/8
                100 => (bytes[1] & 0xC0) == 64,                 // 100.64.0.0/10 (CGNAT)
                127 => true,                                    // 127.0.0.0/8 (Loopback)
                169 => bytes[1] == 254,                         // 169.254.0.0/16 (Link-local)
                172 => bytes[1] is >= 16 and <= 31,             // 172.16.0.0/12
                192 => bytes[1] == 168,                         // 192.168.0.0/16
                >= 224 => true,                                 // 224.0.0.0/4+ (Multicast / Reserved)
                _ => false,
            };
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (IPAddress.IPv6None.Equals(address) ||
                IPAddress.IsLoopback(address) ||
                address.IsIPv6LinkLocal ||
                address.IsIPv6SiteLocal ||
                address.IsIPv6Multicast)
            {
                return true;
            }

            Span<byte> bytes = stackalloc byte[16];
            if (!address.TryWriteBytes(bytes, out _))
            {
                return true;
            }

            // fc00::/7 (Unique Local Address)
            if ((bytes[0] & 0xFE) == 0xFC)
            {
                return true;
            }

            // 64:ff9b::/96 (NAT64 well-known prefix)
            if (bytes[0] == 0x00 &&
                bytes[1] == 0x64 &&
                bytes[2] == 0xFF &&
                bytes[3] == 0x9B &&
                bytes[4..12].SequenceEqual(stackalloc byte[8]))
            {
                return IsRestrictedAddress(new IPAddress(bytes[12..16]));
            }

            return false;
        }

        return true;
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
        public bool EnforcePublicConnectTarget { get; set; }
    }
}
