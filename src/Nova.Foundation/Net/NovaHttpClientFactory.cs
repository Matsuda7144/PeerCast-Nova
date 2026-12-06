namespace PeerCast.Nova.Foundation.Net;

/// <summary>
/// アプリケーション全体で共通の接続寿命・タイムアウト・User-Agent 方針を適用した
/// <see cref="HttpClient"/> および <see cref="SocketsHttpHandler"/> を生成するファクトリ。
/// </summary>
public static class NovaHttpClientFactory
{
    public static TimeSpan DefaultPooledConnectionLifetime { get; } = TimeSpan.FromMinutes(2);

    public static TimeSpan DefaultTimeout { get; } = TimeSpan.FromSeconds(30);

    public static SocketsHttpHandler CreateDefaultHandler(Action<SocketsHttpHandler>? configure = null)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = DefaultPooledConnectionLifetime,
        };
        try
        {
            configure?.Invoke(handler);
            return handler;
        }
        catch
        {
            handler.Dispose();
            throw;
        }
    }

    public static HttpClient Create(
        TimeSpan? timeout = null,
        string? userAgent = null,
        HttpMessageHandler? handler = null,
        bool? disposeHandler = null,
        Action<SocketsHttpHandler>? configureHandler = null)
    {
        if (handler is not null && configureHandler is not null)
        {
            throw new ArgumentException(
                "Custom handler and configureHandler cannot be specified at the same time.",
                nameof(configureHandler));
        }

        var ownedDefaultHandler = handler is null ? CreateDefaultHandler(configureHandler) : null;
        var effectiveHandler = handler ?? ownedDefaultHandler!;
        var shouldDisposeHandler = ownedDefaultHandler is not null || (disposeHandler ?? false);

        HttpClient? client = null;
        try
        {
            client = new HttpClient(effectiveHandler, shouldDisposeHandler)
            {
                Timeout = timeout ?? DefaultTimeout,
            };
            if (!string.IsNullOrWhiteSpace(userAgent))
            {
                client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", userAgent);
            }

            return client;
        }
        catch
        {
            client?.Dispose();
            if (client is null)
            {
                ownedDefaultHandler?.Dispose();
            }

            throw;
        }
    }
}
