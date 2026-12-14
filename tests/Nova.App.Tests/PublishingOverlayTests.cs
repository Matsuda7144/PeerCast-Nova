using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Network.Publishing;
using PeerCast.Nova.Playback.Bbs;

namespace PeerCast.Nova.App.Tests;

public sealed class PublishingOverlayTests
{
    [Fact]
    public void Preferences_NormalizedClampsOutOfRangeValuesAndBuildsExpectedUrls()
    {
        var invalid = new PublishingOverlayPreferences(
            Enabled: true,
            Port: 80,
            Theme: (PublishingOverlayTheme)999,
            MaxComments: 100,
            FontSizePx: 2,
            HideName: true,
            HideMeta: true);

        var normalized = invalid.Normalized();
        Assert.Equal(PublishingOverlayPreferences.DefaultPort, normalized.Port);
        Assert.Equal(PublishingOverlayTheme.Dark, normalized.Theme);
        Assert.Equal(PublishingOverlayPreferences.MaxMaxComments, normalized.MaxComments);
        Assert.Equal(PublishingOverlayPreferences.MinFontSizePx, normalized.FontSizePx);

        Assert.Equal(
            "http://127.0.0.1:7149/overlay/combined",
            PublishingOverlayPreferences.Default.BuildOverlayUrl(7149, PublishingOverlayKind.Combined));
        Assert.Equal(
            "http://127.0.0.1:18080/overlay/comments?theme=compact&maxComments=12&fontSize=20&hideName=1&hideMeta=1",
            (PublishingOverlayPreferences.Default with
            {
                Theme = PublishingOverlayTheme.Compact,
                MaxComments = 12,
                FontSizePx = 20,
                HideName = true,
                HideMeta = true,
            }).BuildOverlayUrl(18080, PublishingOverlayKind.Comments));
    }

    [Fact]
    public void PreferencesStore_PersistsRoundTripAndFallsBackOnCorruptJson()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"peercast-nova-overlay-prefs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var path = Path.Combine(tempDir, "publishing-overlay.json");
            var store = new PublishingOverlayPreferencesStore(path);
            Assert.False(store.Current.Enabled);

            store.Update(p => p with
            {
                Enabled = true,
                Port = 17149,
                Theme = PublishingOverlayTheme.Light,
                MaxComments = 15,
            });

            var reloaded = new PublishingOverlayPreferencesStore(path);
            Assert.True(reloaded.Current.Enabled);
            Assert.Equal(17149, reloaded.Current.Port);
            Assert.Equal(PublishingOverlayTheme.Light, reloaded.Current.Theme);
            Assert.Equal(15, reloaded.Current.MaxComments);

            var corruptPath = Path.Combine(tempDir, "corrupt.json");
            File.WriteAllText(corruptPath, "{ invalid json");
            var corruptStore = new PublishingOverlayPreferencesStore(corruptPath);
            Assert.Equal(PublishingOverlayPreferences.Default, corruptStore.Current);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("Combined", "combined")]
    [InlineData("Status", "status")]
    [InlineData("Comments", "comments")]
    public void HtmlTemplates_RenderSelfContainedTransparentPagesWithoutInnerHtmlOrExternalUrls(
        string kindName,
        string expectedToken)
    {
        var kind = Enum.Parse<PublishingOverlayKind>(kindName);
        var html = PublishingOverlayHtmlTemplates.RenderPage(kind);

        Assert.Contains($"data-overlay-kind=\"{expectedToken}\"", html, StringComparison.Ordinal);
        Assert.Contains("background: transparent;", html, StringComparison.Ordinal);
        Assert.Contains("EventSource(\"/api/overlay/events\")", html, StringComparison.Ordinal);
        Assert.Contains(".textContent", html, StringComparison.Ordinal);
        Assert.DoesNotContain("innerHTML", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("http://", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task HttpServer_ServesHtmlSnapshotJsonSseAndHandlesErrors()
    {
        var listeners = 5L;
        var currentTitle = "テスト配信";
        PublishingOverlaySnapshot ProvideSnapshot() => new(
            Live: true,
            State: "配信中",
            ChannelName: currentTitle,
            Genre: "雑談",
            Description: "テスト概要",
            Comment: "コメント",
            BitrateKbps: 3500,
            MeasuredBitrateKbps: 3420,
            Listeners: listeners,
            Relays: 2,
            LocalRelays: 1,
            Hosts: 1,
            UptimeSeconds: 125,
            Bbs: new PublishingOverlayBbsSnapshot(
                true,
                "雑談スレ",
                1,
                [new PublishingOverlayBbsPost(1, "名無し", "2026/12/13", "id1", "こんにちは")]),
            UpdatedAtUtc: DateTimeOffset.UtcNow);

        await using var server = new PublishingOverlayHttpServer(ProvideSnapshot, port: 0, allowDynamicFallback: true);
        server.Start();

        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}") };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var htmlRes = await http.GetAsync("/overlay/combined", cts.Token);
        Assert.Equal(HttpStatusCode.OK, htmlRes.StatusCode);
        Assert.Equal("text/html", htmlRes.Content.Headers.ContentType?.MediaType);
        Assert.True(htmlRes.Headers.Contains("X-Content-Type-Options"));
        Assert.True(htmlRes.Headers.Contains("Content-Security-Policy"));
        var html = await htmlRes.Content.ReadAsStringAsync(cts.Token);
        Assert.Contains("PeerCast-Nova OBS Overlay", html, StringComparison.Ordinal);

        var statusRes = await http.GetAsync("/overlay/status", cts.Token);
        Assert.Equal(HttpStatusCode.OK, statusRes.StatusCode);
        Assert.Contains("data-overlay-kind=\"status\"", await statusRes.Content.ReadAsStringAsync(cts.Token), StringComparison.Ordinal);

        var commentsRes = await http.GetAsync("/overlay/comments", cts.Token);
        Assert.Equal(HttpStatusCode.OK, commentsRes.StatusCode);
        Assert.Contains("data-overlay-kind=\"comments\"", await commentsRes.Content.ReadAsStringAsync(cts.Token), StringComparison.Ordinal);

        var snapRes = await http.GetAsync("/api/overlay/snapshot", cts.Token);
        Assert.Equal(HttpStatusCode.OK, snapRes.StatusCode);
        var snapJson = await snapRes.Content.ReadAsStringAsync(cts.Token);
        using var doc = JsonDocument.Parse(snapJson);
        Assert.True(doc.RootElement.GetProperty("live").GetBoolean());
        Assert.Equal("テスト配信", doc.RootElement.GetProperty("channelName").GetString());
        Assert.Equal(5, doc.RootElement.GetProperty("listeners").GetInt64());
        Assert.Equal(3420, doc.RootElement.GetProperty("measuredBitrateKbps").GetInt32());
        Assert.DoesNotContain("streamKey", snapJson, StringComparison.OrdinalIgnoreCase);

        var notFound = await http.GetAsync("/unknown", cts.Token);
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);

        using var postReq = new HttpRequestMessage(HttpMethod.Post, "/api/overlay/snapshot");
        var methodNotAllowed = await http.SendAsync(postReq, cts.Token);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, methodNotAllowed.StatusCode);

        using var sseResponse = await http.GetAsync(
            "/api/overlay/events",
            HttpCompletionOption.ResponseHeadersRead,
            cts.Token);
        Assert.Equal(HttpStatusCode.OK, sseResponse.StatusCode);
        Assert.Equal("text/event-stream", sseResponse.Content.Headers.ContentType?.MediaType);

        await using var sseStream = await sseResponse.Content.ReadAsStreamAsync(cts.Token);
        using var reader = new StreamReader(sseStream, Encoding.UTF8);

        var eventLine1 = await reader.ReadLineAsync(cts.Token);
        var dataLine1 = await reader.ReadLineAsync(cts.Token);
        var emptyLine1 = await reader.ReadLineAsync(cts.Token);
        Assert.Equal("event: snapshot", eventLine1);
        Assert.StartsWith("data: ", dataLine1, StringComparison.Ordinal);
        Assert.Equal(string.Empty, emptyLine1);
        Assert.Contains("\"listeners\":5", dataLine1, StringComparison.Ordinal);

        listeners = 9;
        currentTitle = "更新後配信";
        server.NotifyStateChanged();

        var eventLine2 = await reader.ReadLineAsync(cts.Token);
        var dataLine2 = await reader.ReadLineAsync(cts.Token);
        Assert.Equal("event: snapshot", eventLine2);
        Assert.NotNull(dataLine2);
        Assert.StartsWith("data: ", dataLine2, StringComparison.Ordinal);
        using var sseDoc2 = JsonDocument.Parse(dataLine2["data: ".Length..]);
        Assert.Equal(9, sseDoc2.RootElement.GetProperty("listeners").GetInt64());
        Assert.Equal("更新後配信", sseDoc2.RootElement.GetProperty("channelName").GetString());
    }

    [Fact]
    public async Task HttpServer_FallsBackToDynamicPortWhenRequestedPortIsBusy()
    {
        using var occupied = new TcpListener(IPAddress.Loopback, 0);
        occupied.Start();
        var busyPort = ((IPEndPoint)occupied.LocalEndpoint).Port;

        PublishingOverlaySnapshot DummySnapshot() => new(
            false,
            "待機中",
            "Test",
            string.Empty,
            string.Empty,
            string.Empty,
            null,
            null,
            null,
            null,
            0,
            0,
            0,
            new PublishingOverlayBbsSnapshot(false, string.Empty, 0, []),
            DateTimeOffset.UtcNow);

        await using var server = new PublishingOverlayHttpServer(DummySnapshot, busyPort, allowDynamicFallback: true);
        server.Start();
        Assert.NotEqual(busyPort, server.Port);
        Assert.True(server.Port > 0);
    }

    [Fact]
    public async Task HttpServer_RejectsCrossOriginInvalidHostAndCrossSiteHeadersWithForbidden()
    {
        PublishingOverlaySnapshot DummySnapshot() => new(
            false,
            "待機中",
            "Test",
            string.Empty,
            string.Empty,
            string.Empty,
            null,
            null,
            null,
            null,
            0,
            0,
            0,
            new PublishingOverlayBbsSnapshot(false, string.Empty, 0, []),
            DateTimeOffset.UtcNow);

        await using var server = new PublishingOverlayHttpServer(DummySnapshot, port: 0, allowDynamicFallback: true);
        server.Start();

        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}") };

        using (var originReq = new HttpRequestMessage(HttpMethod.Get, "/api/overlay/snapshot"))
        {
            originReq.Headers.Add("Origin", "https://evil.example");
            var res = await http.SendAsync(originReq);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        using (var crossSiteReq = new HttpRequestMessage(HttpMethod.Get, "/api/overlay/snapshot"))
        {
            crossSiteReq.Headers.Add("Sec-Fetch-Site", "cross-site");
            var res = await http.SendAsync(crossSiteReq);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        using (var badHostReq = new HttpRequestMessage(HttpMethod.Get, "/api/overlay/snapshot"))
        {
            badHostReq.Headers.Host = $"evil.example:{server.Port}";
            var res = await http.SendAsync(badHostReq);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        using (var badPortReq = new HttpRequestMessage(HttpMethod.Get, "/api/overlay/snapshot"))
        {
            badPortReq.Headers.Host = "127.0.0.1:9999";
            var res = await http.SendAsync(badPortReq);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        using (var localhostReq = new HttpRequestMessage(HttpMethod.Get, "/api/overlay/snapshot"))
        {
            localhostReq.Headers.Host = $"localhost:{server.Port}";
            localhostReq.Headers.Add("Sec-Fetch-Site", "same-origin");
            var res = await http.SendAsync(localhostReq);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        using (var ipv6Req = new HttpRequestMessage(HttpMethod.Get, "/api/overlay/snapshot"))
        {
            ipv6Req.Headers.Host = $"[::1]:{server.Port}";
            ipv6Req.Headers.Add("Sec-Fetch-Site", "none");
            var res = await http.SendAsync(ipv6Req);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }
    }

    [Fact]
    public async Task OverlayController_TracksLifecycleBbsCommentsAndAppliesNgFilter()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"peercast-nova-overlay-ctrl-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new PublishingOverlayPreferencesStore(Path.Combine(tempDir, "publishing-overlay.json"));
            store.Update(p => p with { Port = 0 });

            var savedPrefs = new PublishingChannelPreferences(
                "保存チャンネル",
                "ゲーム",
                "概要テキスト",
                "配信コメント",
                "https://jbbs.shitaraba.net/bbs/read.cgi/game/12345/100/",
                2500);
            ObsPublishOverlaySnapshot? liveSnapshot = null;
            var ngFilter = BbsNgFilter.Create(["NGワード"], ["ngId"]);

            using var bbsHttpHandler = new StubHttpMessageHandler(request =>
            {
                var uri = request.RequestUri?.AbsoluteUri ?? string.Empty;
                if (uri.EndsWith("/subject.txt", StringComparison.Ordinal))
                {
                    var content = new ByteArrayContent(BbsTextCodec.EucJp.GetBytes("100.cgi,テストスレ(3)\n"));
                    content.Headers.ContentType = new MediaTypeHeaderValue("text/plain") { CharSet = "EUC-JP" };
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
                }

                if (uri.Contains("/rawmode.cgi/", StringComparison.Ordinal))
                {
                    var lines =
                        "1<>名1<>sage<>2026/12/13<>通常コメント1<>テストスレ<>id1\n" +
                        "2<>名2<>sage<>2026/12/13<>NGワード含むレス<>テストスレ<>id2\n" +
                        "3<>名3<>sage<>2026/12/13<>IDでNGされるレス<>テストスレ<>ngId\n" +
                        "4<>名4<>sage<>2026/12/13<>通常コメント2<>テストスレ<>id4\n";
                    var content = new ByteArrayContent(BbsTextCodec.EucJp.GetBytes(lines));
                    content.Headers.ContentType = new MediaTypeHeaderValue("text/plain") { CharSet = "EUC-JP" };
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });
            using var bbsClient = new PlaybackBbsClient(bbsHttpHandler);

            await using var controller = new PublishingOverlayController(
                store,
                () => liveSnapshot,
                () => savedPrefs,
                () => ngFilter,
                target => new PlaybackBbsSession(target, bbsClient, pollInterval: TimeSpan.FromMinutes(10)));

            Assert.False(controller.IsRunning);
            Assert.Null(controller.GetOverlayUrl(PublishingOverlayKind.Combined));

            Assert.True(controller.EnsureRunning());
            Assert.True(controller.IsRunning);
            Assert.NotNull(controller.ActivePort);

            // 初期状態（未配信時フォールバック）と BBS 取得完了待ち
            var deadline = DateTime.UtcNow.AddSeconds(5);
            PublishingOverlaySnapshot snapshot;
            do
            {
                snapshot = controller.ReadSnapshot();
                if (snapshot.Bbs.Posts.Count >= 2)
                {
                    break;
                }

                await Task.Delay(25);
            } while (DateTime.UtcNow < deadline);

            Assert.False(snapshot.Live);
            Assert.Equal("待機中", snapshot.State);
            Assert.Equal("保存チャンネル", snapshot.ChannelName);
            Assert.Equal(2500, snapshot.BitrateKbps);
            Assert.True(snapshot.Bbs.Connected);
            Assert.Equal("テストスレ", snapshot.Bbs.ThreadTitle);
            Assert.Equal([1, 4], snapshot.Bbs.Posts.Select(static p => p.Number).ToArray());

            liveSnapshot = new ObsPublishOverlaySnapshot(
                IsLive: true,
                ListenerReady: true,
                PublisherConnected: true,
                State: ChannelSessionState.Receiving,
                Metadata: new ChannelMetadataSnapshot(
                    "ライブ配信名",
                    "音楽",
                    "ライブ概要",
                    "ライブコメント",
                    "https://jbbs.shitaraba.net/bbs/read.cgi/game/12345/100/",
                    4000,
                    "FLV"),
                EffectiveBitrateKbps: 3850,
                MeasuredBitrateKbps: 3850,
                Listeners: 12,
                Relays: 3,
                LocalRelays: 1,
                Hosts: 2,
                UptimeSeconds: 600);

            var liveRead = controller.ReadSnapshot();
            Assert.True(liveRead.Live);
            Assert.Equal("配信中", liveRead.State);
            Assert.Equal("ライブ配信名", liveRead.ChannelName);
            Assert.Equal(3850, liveRead.BitrateKbps);
            Assert.Equal(12, liveRead.Listeners);
            Assert.Equal(3, liveRead.Relays);
            Assert.Equal((uint)600, liveRead.UptimeSeconds);

            Assert.True(controller.SetEnabled(false));
            Assert.False(controller.IsRunning);
            Assert.Null(controller.ActivePort);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
