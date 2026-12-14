using System.Net;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Core.Recording;

namespace PeerCast.Nova.App.Tests;

public sealed class RecordingTimeshiftHttpHostTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "PeerCast-Nova-RecordingTimeshiftHttpHostTests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task StreamsGrowingPartialFileAndCompletesCleanlyAfterFinalization()
    {
        Directory.CreateDirectory(_directory);
        var partialPath = Path.Combine(_directory, ".rec.partial");
        var finalPath = Path.Combine(_directory, "rec.flv");
        var handle = new RecordingLiveFileHandle(
            new RecordingSessionId(Guid.NewGuid()),
            new ChannelId(Guid.NewGuid()),
            finalPath);

        var part1 = new byte[] { (byte)'F', (byte)'L', (byte)'V', 1, 5, 0, 0, 0, 9, 0, 0, 0, 0 };
        var part2 = new byte[] { 10, 20, 30, 40, 50 };

        await using var host = new RecordingTimeshiftHttpHost();
        host.Start();
        var url = host.RegisterSession(handle);

        var writer = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete);
        handle.SetActivePath(partialPath);
        await writer.WriteAsync(part1);
        await writer.FlushAsync();
        handle.ReportProgress(part1.Length);

        using var http = new HttpClient();
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("video/x-flv", response.Content.Headers.ContentType?.MediaType);

        await using var responseStream = await response.Content.ReadAsStreamAsync();
        var buf = new byte[64];
        var read1 = await responseStream.ReadAsync(buf);
        Assert.Equal(part1, buf.AsSpan(0, read1).ToArray());

        await writer.WriteAsync(part2);
        await writer.FlushAsync();
        await writer.DisposeAsync();
        File.Move(partialPath, finalPath);
        handle.MarkFinalized(finalPath, part1.Length + part2.Length);

        var remaining = new List<byte>();
        while (true)
        {
            var r = await responseStream.ReadAsync(buf);
            if (r == 0)
            {
                break;
            }

            remaining.AddRange(buf.AsSpan(0, r).ToArray());
        }

        Assert.Equal(part2, remaining.ToArray());
    }

    [Fact]
    public async Task SeekAndLiveQueriesDeliverBootstrapAndKeyframeSlice()
    {
        Directory.CreateDirectory(_directory);
        var finalPath = Path.Combine(_directory, "seek.flv");
        var handle = new RecordingLiveFileHandle(
            new RecordingSessionId(Guid.NewGuid()),
            new ChannelId(Guid.NewGuid()),
            finalPath);

        var flvHeader = new byte[] { (byte)'F', (byte)'L', (byte)'V', 1, 5, 0, 0, 0, 9, 0, 0, 0, 0 };
        var kf0 = new byte[] { 0x11, 0x22, 0x33 };
        var kf1 = new byte[] { 0x44, 0x55, 0x66, 0x77 };
        var allBytes = new byte[flvHeader.Length + kf0.Length + kf1.Length];
        flvHeader.CopyTo(allBytes, 0);
        kf0.CopyTo(allBytes, flvHeader.Length);
        kf1.CopyTo(allBytes, flvHeader.Length + kf0.Length);

        await File.WriteAllBytesAsync(finalPath, allBytes);
        handle.SetFlvHeader(flvHeader);
        handle.RecordKeyframe(0, flvHeader.Length);
        handle.RecordKeyframe(5000, flvHeader.Length + kf0.Length);
        handle.MarkFinalized(finalPath, allBytes.Length);

        await using var host = new RecordingTimeshiftHttpHost();
        host.Start();
        _ = host.RegisterSession(handle);

        using var http = new HttpClient();
        var seekBytes = await http.GetByteArrayAsync(host.BuildSeekUrl(handle.SessionId, 5000));
        Assert.Equal([.. flvHeader, .. kf1], seekBytes);

        var liveBytes = await http.GetByteArrayAsync(host.BuildLiveUrl(handle.SessionId));
        Assert.Equal([.. flvHeader, .. kf1], liveBytes);
    }

    [Fact]
    public async Task RejectsUnknownSessionsInvalidQueriesAndUnsupportedMethods()
    {
        await using var host = new RecordingTimeshiftHttpHost();
        host.Start();

        using var http = new HttpClient();
        var notFound = await http.GetAsync($"http://127.0.0.1:{host.Port}/timeshift/{Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);

        var badRequest = await http.GetAsync($"http://127.0.0.1:{host.Port}/timeshift/{Guid.NewGuid():N}?foo=bar");
        Assert.Equal(HttpStatusCode.BadRequest, badRequest.StatusCode);

        using var post = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{host.Port}/timeshift/{Guid.NewGuid():N}");
        var methodNotAllowed = await http.SendAsync(post);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, methodNotAllowed.StatusCode);

        using var originReq = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{host.Port}/timeshift/{Guid.NewGuid():N}");
        originReq.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(originReq)).StatusCode);

        using var badHostReq = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{host.Port}/timeshift/{Guid.NewGuid():N}");
        badHostReq.Headers.Host = $"evil.example:{host.Port}";
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(badHostReq)).StatusCode);

        using var crossSiteReq = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{host.Port}/timeshift/{Guid.NewGuid():N}");
        crossSiteReq.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(crossSiteReq)).StatusCode);
    }

    [Fact]
    public async Task SlowHeaderClientTimesOutAndReleasesSlot()
    {
        await using var host = new RecordingTimeshiftHttpHost(port: 0, headerReadTimeout: TimeSpan.FromMilliseconds(200));
        host.Start();

        using var stalledClient = new System.Net.Sockets.TcpClient();
        await stalledClient.ConnectAsync(IPAddress.Loopback, host.Port);
        await using var stream = stalledClient.GetStream();
        await stream.WriteAsync("GET /timeshift/00000000000000000000000000000000 HTTP/1.1\r\n"u8.ToArray());
        await stream.FlushAsync();

        var buf = new byte[16];
        var read = await stream.ReadAsync(buf);
        Assert.Equal(0, read);

        using var http = new HttpClient();
        var normal = await http.GetAsync($"http://127.0.0.1:{host.Port}/timeshift/{Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.NotFound, normal.StatusCode);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch
            {
            }
        }

        GC.SuppressFinalize(this);
    }
}
