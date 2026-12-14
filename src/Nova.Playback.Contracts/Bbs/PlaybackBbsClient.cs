using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace PeerCast.Nova.Playback.Bbs;

public interface IPlaybackBbsClient : IDisposable
{
    Task<IReadOnlyList<BbsThreadSummary>> GetThreadsAsync(BbsTarget target, CancellationToken cancellationToken);
    Task<BbsFetchResult> FetchPostsAsync(BbsTarget target, BbsFetchState state, CancellationToken cancellationToken);
    Task<BbsPostResult> PostAsync(BbsTarget target, BbsPostRequest request, CancellationToken cancellationToken);
}

public sealed partial class PlaybackBbsClient : IPlaybackBbsClient
{
    public const int MaximumResponseBytes = 4 * 1024 * 1024;
    public const int MaximumRedirects = 5;

    private static readonly HashSet<string> AllowedBbsHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "jbbs.shitaraba.net",
        "jbbs.livedoor.jp",
        "bbs.jpnkn.com",
    };

    private const string FallbackVersion = "0.7.0";
    private static readonly string DefaultUserAgent = $"Monazilla/1.00 (PeerCastNova/{ResolveProductVersion()})";

    private static string ResolveProductVersion()
    {
        var target = typeof(PlaybackBbsClient).Assembly;
        var informational = target
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plusIndex = informational.IndexOf('+');
            var trimmed = (plusIndex >= 0 ? informational[..plusIndex] : informational).Trim();
            if (!string.IsNullOrWhiteSpace(trimmed))
            {
                return trimmed;
            }
        }

        var version = target.GetName().Version;
        if (version is not null)
        {
            return $"{Math.Max(0, version.Major)}.{Math.Max(0, version.Minor)}.{Math.Max(0, version.Build)}";
        }

        return FallbackVersion;
    }
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    public PlaybackBbsClient(HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    {
        if (handler is null)
        {
            var socketsHandler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                CookieContainer = new CookieContainer(),
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                UseCookies = true,
            };
            _httpClient = new HttpClient(socketsHandler, disposeHandler: true);
        }
        else
        {
            _httpClient = new HttpClient(handler, disposeHandler: false);
        }

        _ownsHttpClient = true;
        _httpClient.Timeout = timeout ?? TimeSpan.FromSeconds(15);
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
    }

    public async Task<IReadOnlyList<BbsThreadSummary>> GetThreadsAsync(BbsTarget target, CancellationToken cancellationToken)
    {
        using var response = await SendWithRedirectValidationAsync(
            HttpMethod.Get,
            new Uri(target.SubjectUrl),
            configureRequest: null,
            createContent: null,
            cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var bytes = await ReadBoundedBytesAsync(response.Content, cancellationToken).ConfigureAwait(false);
        var text = BbsTextCodec.Decode(bytes, target.Kind, response.Content.Headers.ContentType?.CharSet);
        return BbsParsers.ParseSubject(text, target.Kind);
    }

    public Task<BbsFetchResult> FetchPostsAsync(BbsTarget target, BbsFetchState state, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(target.ThreadKey))
        {
            throw new InvalidOperationException("A thread key is required to fetch posts.");
        }

        return target.Kind switch
        {
            BbsBoardKind.Shitaraba => FetchShitarabaPostsAsync(target, state, cancellationToken),
            BbsBoardKind.Jpnkn => FetchJpnknPostsAsync(target, state, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(target)),
        };
    }

    public Task<BbsPostResult> PostAsync(BbsTarget target, BbsPostRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(target.ThreadKey))
        {
            return Task.FromResult(new BbsPostResult(false, "スレッドが選択されていません。"));
        }

        if (string.IsNullOrWhiteSpace(request.Message))
        {
            return Task.FromResult(new BbsPostResult(false, "本文を入力してください。"));
        }

        return target.Kind switch
        {
            BbsBoardKind.Shitaraba => PostShitarabaAsync(target, request, cancellationToken),
            BbsBoardKind.Jpnkn => PostJpnknAsync(target, request, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(target)),
        };
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private async Task<BbsFetchResult> FetchShitarabaPostsAsync(
        BbsTarget target, BbsFetchState state, CancellationToken cancellationToken)
    {
        var fromNumber = state.ExistingPostCount + 1;
        var url = target.GetRawModeUrl(fromNumber)!;
        using var response = await SendWithRedirectValidationAsync(
            HttpMethod.Get,
            new Uri(url),
            configureRequest: null,
            createContent: null,
            cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            return new BbsFetchResult([], ResetExisting: false, NotModified: true, ThreadTitle: null, state);
        }

        response.EnsureSuccessStatusCode();
        var bytes = await ReadBoundedBytesAsync(response.Content, cancellationToken).ConfigureAwait(false);
        var text = BbsTextCodec.Decode(bytes, BbsBoardKind.Shitaraba, response.Content.Headers.ContentType?.CharSet);
        var posts = BbsParsers.ParseShitarabaRawMode(text);

        var maxNumber = posts.Count > 0 ? posts[^1].Number : state.ExistingPostCount;
        var threadTitle = posts.FirstOrDefault(static p => !string.IsNullOrWhiteSpace(p.ThreadTitle))?.ThreadTitle;
        var nextState = state with { ExistingPostCount = Math.Max(state.ExistingPostCount, maxNumber) };
        return new BbsFetchResult(posts, ResetExisting: false, NotModified: posts.Count == 0, threadTitle, nextState);
    }

    private async Task<BbsFetchResult> FetchJpnknPostsAsync(
        BbsTarget target, BbsFetchState state, CancellationToken cancellationToken)
    {
        var url = target.GetDatUrl()!;
        var attemptPartial = state.ExistingDatByteLength > 0;
        var response = await SendJpnknDatRequestAsync(url, state, attemptPartial, cancellationToken).ConfigureAwait(false);
        try
        {
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && attemptPartial)
            {
                response.Dispose();
                response = await SendJpnknDatRequestAsync(url, BbsFetchState.Initial, usePartial: false, cancellationToken)
                    .ConfigureAwait(false);
                attemptPartial = false;
            }

            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                return new BbsFetchResult([], ResetExisting: false, NotModified: true, ThreadTitle: null, state);
            }

            response.EnsureSuccessStatusCode();
            var bytes = await ReadBoundedBytesAsync(response.Content, cancellationToken).ConfigureAwait(false);
            var isPartial = attemptPartial && response.StatusCode == HttpStatusCode.PartialContent;
            var text = BbsTextCodec.Decode(bytes, BbsBoardKind.Jpnkn, response.Content.Headers.ContentType?.CharSet);
            var startNumber = isPartial ? state.ExistingPostCount + 1 : 1;
            var posts = BbsParsers.ParseJpnknDat(text, startNumber);

            var lastModified = response.Content.Headers.LastModified?.ToString("R", CultureInfo.InvariantCulture)
                ?? state.LastModified;
            var nextByteLength = isPartial ? state.ExistingDatByteLength + bytes.Length : bytes.Length;
            var nextCount = isPartial ? state.ExistingPostCount + posts.Count : posts.Count;
            var threadTitle = posts.FirstOrDefault(static p => !string.IsNullOrWhiteSpace(p.ThreadTitle))?.ThreadTitle;
            var nextState = new BbsFetchState(nextCount, lastModified, nextByteLength);
            return new BbsFetchResult(
                posts,
                ResetExisting: !isPartial,
                NotModified: isPartial && posts.Count == 0,
                threadTitle,
                nextState);
        }
        finally
        {
            response.Dispose();
        }
    }

    private Task<HttpResponseMessage> SendJpnknDatRequestAsync(
        string url, BbsFetchState state, bool usePartial, CancellationToken cancellationToken) =>
        SendWithRedirectValidationAsync(
            HttpMethod.Get,
            new Uri(url),
            request =>
            {
                if (usePartial && state.ExistingDatByteLength > 0)
                {
                    request.Headers.Range = new RangeHeaderValue(state.ExistingDatByteLength, null);
                }

                if (!string.IsNullOrEmpty(state.LastModified))
                {
                    request.Headers.TryAddWithoutValidation("If-Modified-Since", state.LastModified);
                }
            },
            createContent: null,
            cancellationToken);

    private async Task<BbsPostResult> PostShitarabaAsync(
        BbsTarget target, BbsPostRequest postRequest, CancellationToken cancellationToken)
    {
        var writeUrl = target.GetWriteUrl()!;
        KeyValuePair<string, string>[] fields =
        [
            new("DIR", target.Category ?? string.Empty),
            new("BBS", target.Board),
            new("KEY", target.ThreadKey!),
            new("NAME", postRequest.Name),
            new("MAIL", postRequest.Mail),
            new("MESSAGE", postRequest.Message),
            new("submit", "書き込む"),
        ];

        var encodedBody = BbsTextCodec.EncodeFormBody(fields, BbsTextCodec.EucJp);
        var encodedBytes = Encoding.ASCII.GetBytes(encodedBody);
        var referrer = target.ThreadUrl is { } referer ? new Uri(referer) : null;

        using var response = await SendWithRedirectValidationAsync(
            HttpMethod.Post,
            new Uri(writeUrl),
            request =>
            {
                if (referrer is not null)
                {
                    request.Headers.Referrer = referrer;
                }
            },
            () =>
            {
                var content = new ByteArrayContent(encodedBytes);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded");
                return content;
            },
            cancellationToken).ConfigureAwait(false);
        var bytes = await ReadBoundedBytesAsync(response.Content, cancellationToken).ConfigureAwait(false);
        var html = BbsTextCodec.Decode(bytes, BbsBoardKind.Shitaraba, response.Content.Headers.ContentType?.CharSet);
        return EvaluatePostResponse(response.IsSuccessStatusCode, html);
    }

    private async Task<BbsPostResult> PostJpnknAsync(
        BbsTarget target, BbsPostRequest postRequest, CancellationToken cancellationToken)
    {
        var writeUrl = target.GetWriteUrl()!;
        var unixTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var baseFields = new List<KeyValuePair<string, string>>
        {
            new("bbs", target.Board),
            new("key", target.ThreadKey!),
            new("time", unixTime),
            new("FROM", postRequest.Name),
            new("mail", postRequest.Mail),
            new("MESSAGE", postRequest.Message),
            new("submit", "書き込む"),
        };

        var (ok, html) = await SendJpnknPostAsync(writeUrl, target.ThreadUrl, baseFields, cancellationToken)
            .ConfigureAwait(false);
        var firstEvaluation = EvaluatePostResponse(ok, html);
        if (firstEvaluation.Succeeded || !LooksLikeConfirmationPage(html))
        {
            return firstEvaluation;
        }

        // Standard 2ch/jpnkn confirmation flow: resubmit once with confirmation hidden inputs and received cookies.
        var confirmFields = new List<KeyValuePair<string, string>>(baseFields);
        try
        {
            foreach (Match match in HiddenInputRegex().Matches(html))
            {
                var name = match.Groups["name"].Value;
                var value = WebUtility.HtmlDecode(match.Groups["value"].Value);
                if (!string.IsNullOrEmpty(name) &&
                    !confirmFields.Any(kv => kv.Key.Equals(name, StringComparison.OrdinalIgnoreCase)))
                {
                    confirmFields.Add(new(name, value));
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }

        var (confirmOk, confirmHtml) = await SendJpnknPostAsync(writeUrl, target.ThreadUrl, confirmFields, cancellationToken)
            .ConfigureAwait(false);
        return EvaluatePostResponse(confirmOk, confirmHtml);
    }

    private async Task<(bool Ok, string Html)> SendJpnknPostAsync(
        string writeUrl,
        string? refererUrl,
        IReadOnlyList<KeyValuePair<string, string>> fields,
        CancellationToken cancellationToken)
    {
        var encodedBody = BbsTextCodec.EncodeFormBody(fields, BbsTextCodec.ShiftJis);
        var encodedBytes = Encoding.ASCII.GetBytes(encodedBody);
        var referrer = refererUrl is not null ? new Uri(refererUrl) : null;

        using var response = await SendWithRedirectValidationAsync(
            HttpMethod.Post,
            new Uri(writeUrl),
            request =>
            {
                if (referrer is not null)
                {
                    request.Headers.Referrer = referrer;
                }
            },
            () =>
            {
                var content = new ByteArrayContent(encodedBytes);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded");
                return content;
            },
            cancellationToken).ConfigureAwait(false);
        var bytes = await ReadBoundedBytesAsync(response.Content, cancellationToken).ConfigureAwait(false);
        var html = BbsTextCodec.Decode(bytes, BbsBoardKind.Jpnkn, response.Content.Headers.ContentType?.CharSet);
        return (response.IsSuccessStatusCode, html);
    }

    private async Task<HttpResponseMessage> SendWithRedirectValidationAsync(
        HttpMethod initialMethod,
        Uri initialUri,
        Action<HttpRequestMessage>? configureRequest,
        Func<HttpContent>? createContent,
        CancellationToken cancellationToken)
    {
        ValidateBbsUri(initialUri, previousUri: null);

        var currentMethod = initialMethod;
        var currentUri = initialUri;

        for (var redirectCount = 0; ; redirectCount++)
        {
            using var request = new HttpRequestMessage(currentMethod, currentUri);
            if (currentMethod == HttpMethod.Post && createContent is not null)
            {
                request.Content = createContent();
            }

            configureRequest?.Invoke(request);

            var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!IsRedirectStatusCode(response.StatusCode))
            {
                return response;
            }

            Uri? location;
            HttpStatusCode statusCode;
            try
            {
                location = response.Headers.Location;
                statusCode = response.StatusCode;
            }
            finally
            {
                response.Dispose();
            }

            if (redirectCount >= MaximumRedirects)
            {
                throw new InvalidDataException("Too many HTTP redirects.");
            }

            if (location is null)
            {
                throw new InvalidDataException("The HTTP redirect response is missing a Location header.");
            }

            var nextUri = location.IsAbsoluteUri
                ? location
                : new Uri(currentUri, location);
            ValidateBbsUri(nextUri, currentUri);

            if (currentMethod == HttpMethod.Post &&
                statusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther)
            {
                currentMethod = HttpMethod.Get;
            }

            currentUri = nextUri;
        }
    }

    private static async Task<byte[]> ReadBoundedBytesAsync(
        HttpContent content,
        CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is > MaximumResponseBytes)
        {
            throw new InvalidDataException("The BBS response is too large.");
        }

        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (output.Length + read > MaximumResponseBytes)
            {
                throw new InvalidDataException("The BBS response is too large.");
            }

            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    private static void ValidateBbsUri(Uri uri, Uri? previousUri)
    {
        if (!uri.IsAbsoluteUri ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new InvalidDataException("The BBS URI is not supported.");
        }

        if (!AllowedBbsHosts.Contains(uri.Host))
        {
            throw new InvalidDataException($"The BBS host '{uri.Host}' is not allowed.");
        }

        if (previousUri is not null &&
            previousUri.Scheme == Uri.UriSchemeHttps &&
            uri.Scheme == Uri.UriSchemeHttp)
        {
            throw new InvalidDataException("HTTPS to HTTP redirect downgrade is not allowed.");
        }
    }

    private static bool IsRedirectStatusCode(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    internal static BbsPostResult EvaluatePostResponse(bool isSuccessStatusCode, string html)
    {
        if (html.Contains("書きこみました", StringComparison.Ordinal) ||
            html.Contains("書き込みました", StringComparison.Ordinal) ||
            html.Contains("2ch_X:true", StringComparison.OrdinalIgnoreCase))
        {
            return new BbsPostResult(true);
        }

        string title;
        try
        {
            var titleMatch = HtmlTitleRegex().Match(html);
            title = titleMatch.Success ? BbsTextCodec.ConvertHtmlToPlainText(titleMatch.Groups["title"].Value) : string.Empty;
        }
        catch (RegexMatchTimeoutException)
        {
            title = string.Empty;
        }
        if (title.Contains("書きこみました", StringComparison.Ordinal) ||
            title.Contains("書き込みました", StringComparison.Ordinal))
        {
            return new BbsPostResult(true);
        }

        if (!isSuccessStatusCode)
        {
            return new BbsPostResult(false, string.IsNullOrEmpty(title) ? "書き込みに失敗しました。" : title);
        }

        var plain = BbsTextCodec.ConvertHtmlToPlainText(html);
        var summary = !string.IsNullOrWhiteSpace(title)
            ? title
            : plain.Length > 120
                ? plain[..120]
                : plain;
        return new BbsPostResult(false, string.IsNullOrWhiteSpace(summary) ? "書き込みに失敗しました。" : summary);
    }

    private static bool LooksLikeConfirmationPage(string html) =>
        html.Contains("書きこみ確認", StringComparison.Ordinal) ||
        html.Contains("書き込み確認", StringComparison.Ordinal) ||
        html.Contains("2ch_X:cookie", StringComparison.OrdinalIgnoreCase) ||
        html.Contains("承諾して書き込む", StringComparison.Ordinal);

    [GeneratedRegex(@"<title[^>]*>(?<title>.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HtmlTitleRegex();

    [GeneratedRegex(@"<input[^>]*type\s*=\s*[""']?hidden[""']?[^>]*name\s*=\s*[""'](?<name>[^""']+)[""'][^>]*value\s*=\s*[""'](?<value>[^""']*)[""']", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HiddenInputRegex();
}
