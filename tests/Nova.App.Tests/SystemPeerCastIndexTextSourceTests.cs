using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace PeerCast.Nova.App.Tests;

public sealed class SystemPeerCastIndexTextSourceTests
{
    [Fact]
    public async Task ReadsUtf8IndexThroughBoundedHttpTransport()
    {
        var body = "配信テスト<>0123456789ABCDEF0123456789ABCDEF<>127.0.0.1:7144\n";
        using var serverCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var endpoint = Assert.IsType<IPEndPoint>(listener.LocalEndpoint);
            var server = ServeOnceAsync(listener, body, serverCancellation.Token);
            var source = SystemPeerCastIndexTextSource.Instance;
            var uri = new Uri(
                $"http://127.0.0.1:{endpoint.Port}/sp/index.txt?source=test");

            var text = await source.ReadAsync(uri, serverCancellation.Token);
            var request = await server;

            Assert.Equal(body, text);
            Assert.Contains(
                "GET /sp/index.txt?source=test HTTP/1.1\r\n",
                request,
                StringComparison.Ordinal);
            Assert.Contains(
                $"Host: 127.0.0.1:{endpoint.Port}\r\n",
                request,
                StringComparison.Ordinal);
            Assert.Contains(
                "Connection: close\r\n",
                request,
                StringComparison.Ordinal);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task ContentLengthCompletesBeforeServerClosesConnection()
    {
        var body = "配信テスト<>0123456789ABCDEF0123456789ABCDEF<>127.0.0.1:7144\n";
        using var serverCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var readCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var responseSent = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseConnection = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Task<string>? server = null;
        try
        {
            var endpoint = Assert.IsType<IPEndPoint>(listener.LocalEndpoint);
            server = ServeOnceKeepingConnectionOpenAsync(
                listener,
                body,
                responseSent,
                releaseConnection.Task,
                serverCancellation.Token);
            var source = SystemPeerCastIndexTextSource.Instance;
            var uri = new Uri($"http://127.0.0.1:{endpoint.Port}/sp/index.txt");

            var read = source.ReadAsync(uri, readCancellation.Token).AsTask();
            await responseSent.Task.WaitAsync(serverCancellation.Token);
            var text = await read;

            Assert.Equal(body, text);
            Assert.False(server.IsCompleted);

            releaseConnection.TrySetResult(true);
            _ = await server;
        }
        finally
        {
            releaseConnection.TrySetResult(true);
            listener.Stop();
        }
    }

    [Fact]
    public async Task NonSuccessfulResponseIsRejected()
    {
        using var serverCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var endpoint = Assert.IsType<IPEndPoint>(listener.LocalEndpoint);
            var server = ServeStatusOnceAsync(
                listener,
                "HTTP/1.1 503 Service Unavailable",
                serverCancellation.Token);
            var source = SystemPeerCastIndexTextSource.Instance;
            var uri = new Uri($"http://127.0.0.1:{endpoint.Port}/sp/index.txt");

            await Assert.ThrowsAsync<InvalidDataException>(async () =>
                await source.ReadAsync(uri, serverCancellation.Token));
            _ = await server;
        }
        finally
        {
            listener.Stop();
        }
    }

    [Theory]
    [InlineData("ftp://example.invalid/index.txt")]
    [InlineData("https://user:pass@example.invalid/index.txt")]
    public async Task UnsupportedSchemeOrAuthenticatedUriIsRejectedBeforeConnecting(string uriText)
    {
        var source = SystemPeerCastIndexTextSource.Instance;

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await source.ReadAsync(new Uri(uriText)));
    }

    [Theory]
    [InlineData("https://p-at.net/", "https://p-at.net/index.txt")]
    [InlineData("http://bayonet.ddo.jp/sp/?host=localhost:7144", "http://bayonet.ddo.jp/sp/index.txt?host=localhost:7144")]
    [InlineData("https://p-at.net/index.txt", "https://p-at.net/index.txt")]
    public void ResolveIndexRequestUriAppendsIndexTxtOnlyForTrailingSlash(string input, string expected)
    {
        var resolved = SystemPeerCastIndexTextSource.ResolveIndexRequestUri(new Uri(input));

        Assert.Equal(expected, resolved.AbsoluteUri);
    }

    [Fact]
    public async Task FollowsPermanentRedirectWithinBoundedHops()
    {
        var body = "テスト<>0123456789ABCDEF0123456789ABCDEF<>127.0.0.1:7144\n";
        using var serverCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var endpoint = Assert.IsType<IPEndPoint>(listener.LocalEndpoint);
            var server = Task.Run(async () =>
            {
                using (var first = await listener.AcceptTcpClientAsync(serverCancellation.Token))
                await using (var stream = first.GetStream())
                {
                    _ = await ReadRequestAsync(stream, serverCancellation.Token);
                    var redirect = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 308 Permanent Redirect\r\nLocation: http://127.0.0.1:{endpoint.Port}/final/index.txt\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(redirect.AsMemory(), serverCancellation.Token);
                    await stream.FlushAsync(serverCancellation.Token);
                }

                return await ServeOnceAsync(listener, body, serverCancellation.Token);
            }, serverCancellation.Token);

            var text = await SystemPeerCastIndexTextSource.Instance.ReadAsync(
                new Uri($"http://127.0.0.1:{endpoint.Port}/"),
                serverCancellation.Token);
            var finalRequest = await server;

            Assert.Equal(body, text);
            Assert.StartsWith("GET /final/index.txt HTTP/1.1\r\n", finalRequest, StringComparison.Ordinal);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task ExceedingMaximumRedirectsIsRejected()
    {
        using var serverCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var endpoint = Assert.IsType<IPEndPoint>(listener.LocalEndpoint);
            var server = Task.Run(async () =>
            {
                for (var count = 0; count < 6; count++)
                {
                    using var client = await listener.AcceptTcpClientAsync(serverCancellation.Token);
                    await using var stream = client.GetStream();
                    _ = await ReadRequestAsync(stream, serverCancellation.Token);
                    var redirect = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:{endpoint.Port}/hop/{count + 1}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(redirect.AsMemory(), serverCancellation.Token);
                    await stream.FlushAsync(serverCancellation.Token);
                }
            }, serverCancellation.Token);

            await Assert.ThrowsAsync<InvalidDataException>(async () =>
                await SystemPeerCastIndexTextSource.Instance.ReadAsync(
                    new Uri($"http://127.0.0.1:{endpoint.Port}/index.txt"),
                    serverCancellation.Token));
            await server;
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task ReadsChunkedGzipUtf8Response()
    {
        var body = "圧縮テスト<>0123456789ABCDEF0123456789ABCDEF<>127.0.0.1:7144\n";
        using var serverCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var endpoint = Assert.IsType<IPEndPoint>(listener.LocalEndpoint);
            var server = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync(serverCancellation.Token);
                await using var stream = client.GetStream();
                _ = await ReadRequestAsync(stream, serverCancellation.Token);

                byte[] compressed;
                using (var compressedStream = new MemoryStream())
                {
                    await using (var gzip = new GZipStream(compressedStream, CompressionLevel.SmallestSize, leaveOpen: true))
                    {
                        var utf8 = Encoding.UTF8.GetBytes(body);
                        await gzip.WriteAsync(utf8.AsMemory(), serverCancellation.Token);
                    }

                    compressed = compressedStream.ToArray();
                }

                var header = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Encoding: gzip\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n");
                var chunkHeader = Encoding.ASCII.GetBytes($"{compressed.Length:X}\r\n");
                var chunkTrailer = Encoding.ASCII.GetBytes("\r\n0\r\n\r\n");
                await stream.WriteAsync(header.AsMemory(), serverCancellation.Token);
                await stream.WriteAsync(chunkHeader.AsMemory(), serverCancellation.Token);
                await stream.WriteAsync(compressed.AsMemory(), serverCancellation.Token);
                await stream.WriteAsync(chunkTrailer.AsMemory(), serverCancellation.Token);
                await stream.FlushAsync(serverCancellation.Token);
            }, serverCancellation.Token);

            var text = await SystemPeerCastIndexTextSource.Instance.ReadAsync(
                new Uri($"http://127.0.0.1:{endpoint.Port}/index.txt"),
                serverCancellation.Token);
            await server;

            Assert.Equal(body, text);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task ReadsHttpsIndexOverLoopbackTls()
    {
        var body = "HTTPSテスト<>0123456789ABCDEF0123456789ABCDEF<>127.0.0.1:7144\n";
        using var serverCert = CreateLoopbackCertificate();
        using var serverCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var endpoint = Assert.IsType<IPEndPoint>(listener.LocalEndpoint);
            var server = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync(serverCancellation.Token);
                await using var sslStream = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
                await sslStream.AuthenticateAsServerAsync(
                    new SslServerAuthenticationOptions
                    {
                        ServerCertificate = serverCert,
                    },
                    serverCancellation.Token);

                var request = await ReadRequestAsync(sslStream, serverCancellation.Token);
                var bodyBytes = Encoding.UTF8.GetBytes(body);
                var header = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n");
                await sslStream.WriteAsync(header.AsMemory(), serverCancellation.Token);
                await sslStream.WriteAsync(bodyBytes.AsMemory(), serverCancellation.Token);
                await sslStream.FlushAsync(serverCancellation.Token);
                return request;
            }, serverCancellation.Token);

            using var source = new SystemPeerCastIndexTextSource((_, cert, _, _) =>
                cert is not null && string.Equals(cert.GetCertHashString(), serverCert.GetCertHashString(), StringComparison.OrdinalIgnoreCase));
            var text = await source.ReadAsync(
                new Uri($"https://127.0.0.1:{endpoint.Port}/index.txt"),
                serverCancellation.Token);
            var request = await server;

            Assert.Equal(body, text);
            Assert.Contains("GET /index.txt HTTP/1.1\r\n", request, StringComparison.Ordinal);
        }
        finally
        {
            listener.Stop();
        }
    }

    private static X509Certificate2 CreateLoopbackCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=127.0.0.1",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        using var ephemeral = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddHours(1));
        return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), password: null);
    }

    private static async Task<string> ServeOnceAsync(
        TcpListener listener,
        string body,
        CancellationToken cancellationToken)
    {
        using var client = await listener.AcceptTcpClientAsync(cancellationToken);
        await using var stream = client.GetStream();
        var request = await ReadRequestAsync(stream, cancellationToken);
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(header.AsMemory(), cancellationToken);
        await stream.WriteAsync(bodyBytes.AsMemory(), cancellationToken);
        await stream.FlushAsync(cancellationToken);
        return request;
    }

    private static async Task<string> ServeOnceKeepingConnectionOpenAsync(
        TcpListener listener,
        string body,
        TaskCompletionSource<bool> responseSent,
        Task releaseConnection,
        CancellationToken cancellationToken)
    {
        using var client = await listener.AcceptTcpClientAsync(cancellationToken);
        await using var stream = client.GetStream();
        var request = await ReadRequestAsync(stream, cancellationToken);
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {bodyBytes.Length}\r\n\r\n");
        await stream.WriteAsync(header.AsMemory(), cancellationToken);
        await stream.WriteAsync(bodyBytes.AsMemory(), cancellationToken);
        await stream.FlushAsync(cancellationToken);
        responseSent.TrySetResult(true);
        await releaseConnection.WaitAsync(cancellationToken);
        return request;
    }

    private static async Task<string> ServeStatusOnceAsync(
        TcpListener listener,
        string statusLine,
        CancellationToken cancellationToken)
    {
        using var client = await listener.AcceptTcpClientAsync(cancellationToken);
        await using var stream = client.GetStream();
        var request = await ReadRequestAsync(stream, cancellationToken);
        var response = Encoding.ASCII.GetBytes(
            $"{statusLine}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(response.AsMemory(), cancellationToken);
        await stream.FlushAsync(cancellationToken);
        return request;
    }

    private static async Task<string> ReadRequestAsync(
        Stream stream,
        CancellationToken cancellationToken)
    {
        using var output = new MemoryStream();
        var buffer = new byte[1024];
        while (output.Length < 16 * 1024)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (read == 0)
            {
                break;
            }

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            var text = Encoding.ASCII.GetString(output.ToArray());
            if (text.Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                return text;
            }
        }

        throw new InvalidDataException("The test HTTP request was incomplete.");
    }
}
