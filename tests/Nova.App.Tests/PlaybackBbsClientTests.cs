using System.Net;
using System.Net.Http.Headers;
using PeerCast.Nova.Playback.Bbs;

namespace PeerCast.Nova.App.Tests;

public sealed class PlaybackBbsClientTests
{
    private static readonly BbsTarget ShitarabaTarget = new(
        BbsBoardKind.Shitaraba,
        "https://jbbs.shitaraba.net",
        "game",
        "12345",
        "1700000000");

    [Fact]
    public async Task GetThreadsAsync_RejectsResponseExceedingContentLengthBound()
    {
        using var handler = new StubHttpMessageHandler(_ =>
        {
            var content = new ByteArrayContent(new byte[16]);
            content.Headers.ContentLength = PlaybackBbsClient.MaximumResponseBytes + 1L;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        using var client = new PlaybackBbsClient(handler);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.GetThreadsAsync(ShitarabaTarget, CancellationToken.None));
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task GetThreadsAsync_AndPostAsync_RejectStreamingResponseExceedingMaximumBytes()
    {
        using var streamHandler = new StubHttpMessageHandler(_ =>
        {
            var oversizedStream = new ChunkedOversizedStream(PlaybackBbsClient.MaximumResponseBytes + 1);
            var content = new StreamContent(oversizedStream);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        using var client = new PlaybackBbsClient(streamHandler);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.GetThreadsAsync(ShitarabaTarget, CancellationToken.None));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.PostAsync(ShitarabaTarget, new BbsPostRequest("名", "sage", "テスト本文"), CancellationToken.None));
    }

    [Theory]
    [InlineData("https://evil.example/subject.txt")]
    [InlineData("http://127.0.0.1:7144/admin?cmd=stop")]
    [InlineData("http://localhost:7144/subject.txt")]
    [InlineData("http://jbbs.shitaraba.net/game/12345/subject.txt")]
    public async Task RedirectToDisallowedHostLoopbackOrDowngradeIsRejectedWithoutFollowing(string location)
    {
        using var handler = new StubHttpMessageHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri(location, UriKind.Absolute);
            return response;
        });
        using var client = new PlaybackBbsClient(handler);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.GetThreadsAsync(ShitarabaTarget, CancellationToken.None));
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task RedirectBetweenAllowedHostsIsFollowedAndParsed()
    {
        var sourceTarget = new BbsTarget(
            BbsBoardKind.Shitaraba,
            "https://jbbs.livedoor.jp",
            "game",
            "12345",
            null);
        var callIndex = 0;
        using var handler = new StubHttpMessageHandler(request =>
        {
            callIndex++;
            if (callIndex == 1)
            {
                Assert.Equal("https://jbbs.livedoor.jp/game/12345/subject.txt", request.RequestUri?.AbsoluteUri);
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://jbbs.shitaraba.net/game/12345/subject.txt");
                return redirect;
            }

            Assert.Equal("https://jbbs.shitaraba.net/game/12345/subject.txt", request.RequestUri?.AbsoluteUri);
            var body = BbsTextCodec.EucJp.GetBytes("1700000000.cgi,テストスレッド(12)\n");
            var content = new ByteArrayContent(body);
            content.Headers.ContentType = new MediaTypeHeaderValue("text/plain") { CharSet = "EUC-JP" };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        using var client = new PlaybackBbsClient(handler);

        var threads = await client.GetThreadsAsync(sourceTarget, CancellationToken.None);

        Assert.Equal(2, handler.RequestCount);
        var thread = Assert.Single(threads);
        Assert.Equal("1700000000", thread.Key);
        Assert.Equal("テストスレッド", thread.Title);
        Assert.Equal(12, thread.PostCount);
    }

    [Fact]
    public async Task ExceedingMaximumRedirectsIsRejected()
    {
        using var handler = new StubHttpMessageHandler(request =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://jbbs.shitaraba.net/game/12345/subject.txt");
            return response;
        });
        using var client = new PlaybackBbsClient(handler);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.GetThreadsAsync(ShitarabaTarget, CancellationToken.None));
        Assert.Equal(PlaybackBbsClient.MaximumRedirects + 1, handler.RequestCount);
    }

    [Fact]
    public async Task PlaybackBbsSessionHandlesInvalidDataExceptionGracefully()
    {
        using var handler = new StubHttpMessageHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://evil.example/blocked");
            return response;
        });
        using var client = new PlaybackBbsClient(handler);
        await using var session = new PlaybackBbsSession(ShitarabaTarget, client);

        await session.RefreshAsync(CancellationToken.None);
        Assert.Equal("掲示板の取得に失敗しました", session.Snapshot.StatusMessage);

        var postResult = await session.PostAsync("名", "sage", "本文", CancellationToken.None);
        Assert.False(postResult.Succeeded);
        Assert.Equal("掲示板への接続に失敗しました。", postResult.ErrorMessage);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(responder(request));
        }
    }

    private sealed class ChunkedOversizedStream(int totalBytes) : Stream
    {
        private int _remaining = totalBytes;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_remaining <= 0)
            {
                return 0;
            }

            var toCopy = Math.Min(buffer.Length, Math.Min(_remaining, 8192));
            buffer[..toCopy].Fill((byte)'A');
            _remaining -= toCopy;
            return toCopy;
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Read(buffer.Span));

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
