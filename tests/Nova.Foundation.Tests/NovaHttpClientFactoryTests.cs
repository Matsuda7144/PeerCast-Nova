using System.Net;
using PeerCast.Nova.Foundation.Net;

namespace PeerCast.Nova.Foundation.Tests;

public sealed class NovaHttpClientFactoryTests
{
    [Fact]
    public void CreateDefaultHandler_UsesExpectedConnectionLifetimeAndAppliesConfigure()
    {
        using var handler = NovaHttpClientFactory.CreateDefaultHandler(h =>
        {
            h.AllowAutoRedirect = false;
            h.UseCookies = false;
        });

        Assert.Equal(NovaHttpClientFactory.DefaultPooledConnectionLifetime, handler.PooledConnectionLifetime);
        Assert.Equal(TimeSpan.FromMinutes(2), handler.PooledConnectionLifetime);
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
    }

    [Fact]
    public void Create_AppliesDefaultTimeoutAndOptionalUserAgent()
    {
        using var defaultClient = NovaHttpClientFactory.Create();
        Assert.Equal(NovaHttpClientFactory.DefaultTimeout, defaultClient.Timeout);
        Assert.Empty(defaultClient.DefaultRequestHeaders.UserAgent);

        using var customClient = NovaHttpClientFactory.Create(
            timeout: TimeSpan.FromSeconds(12),
            userAgent: "PeerCastNova-Test/1.0");
        Assert.Equal(TimeSpan.FromSeconds(12), customClient.Timeout);
        Assert.Equal("PeerCastNova-Test/1.0", customClient.DefaultRequestHeaders.UserAgent.ToString());
    }

    [Fact]
    public async Task Create_WithCustomHandler_DoesNotDisposeHandlerByDefault()
    {
        using var stub = new StubHandler();
        using (var client = NovaHttpClientFactory.Create(handler: stub))
        {
            using var response = await client.GetAsync("http://localhost/test");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.False(stub.Disposed);
    }

    [Fact]
    public void Create_WhenHandlerAndConfigureBothSpecified_ThrowsArgumentException()
    {
        using var stub = new StubHandler();
        _ = Assert.Throws<ArgumentException>(() =>
            NovaHttpClientFactory.Create(handler: stub, configureHandler: _ => { }));
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public bool Disposed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
