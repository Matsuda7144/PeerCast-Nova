using System.Net;
using System.Net.Http.Headers;
using PeerCast.Nova.Playback.Bbs;
using PeerCast.Nova.Windows;

namespace PeerCast.Nova.App.Tests;

public sealed class BbsEnhancementsTests
{
    [Fact]
    public void BbsPostTextAnalyzer_ExtractAnchorNumbers_ParsesSingleRangeCommaFullWidthAndDeduplicates()
    {
        var body = "＞＞１２、３４\n>>12-14 と >>99999 と >>0 と >>12 と >>5,6";
        var anchors = BbsPostTextAnalyzer.ExtractAnchorNumbers(body);

        Assert.Equal([12, 34, 13, 14, 5, 6], anchors);
    }

    [Fact]
    public void BbsPostTextAnalyzer_ExtractAnchorNumbers_RespectsMaxCount()
    {
        var anchors = BbsPostTextAnalyzer.ExtractAnchorNumbers(">>1 >>2 >>3 >>4 >>5", maxCount: 3);
        Assert.Equal([1, 2, 3], anchors);
    }

    [Fact]
    public void BbsPostTextAnalyzer_ExtractWebUrls_NormalizesTtpAndRejectsUnsafeSchemesOrUserInfo()
    {
        var body = """
            参照: https://example.com/watch?v=123),
            別URL: ttp://example.org/test.html。
            省略HTTPS: ttps://sub.example.net/path
            重複: https://EXAMPLE.COM/watch?v=123
            危険1: javascript:alert(1)
            危険2: file:///C:/Windows/win.ini
            危険3: https://user:pass@example.com/secret
            """;

        var urls = BbsPostTextAnalyzer.ExtractWebUrls(body);

        Assert.Equal(
            [
                "https://example.com/watch?v=123",
                "http://example.org/test.html",
                "https://sub.example.net/path",
            ],
            urls);
    }

    [Fact]
    public void BbsPostTextAnalyzer_FormatQuoteInsertion_FormatsCleanlyForEmptyAndNonEmptyInputs()
    {
        Assert.Equal(">>12 ", BbsPostTextAnalyzer.FormatQuoteInsertion(null, 12));
        Assert.Equal(">>12 ", BbsPostTextAnalyzer.FormatQuoteInsertion("   ", 12));
        Assert.Equal("こんにちは >>12 ", BbsPostTextAnalyzer.FormatQuoteInsertion("こんにちは", 12));
        Assert.Equal("こんにちは >>12 ", BbsPostTextAnalyzer.FormatQuoteInsertion("こんにちは ", 12));
        Assert.Equal("テスト", BbsPostTextAnalyzer.FormatQuoteInsertion("テスト", 0));
    }

    [Fact]
    public void BbsPostTextAnalyzer_ExtractNgWordSuggestion_StripsLeadingAnchorsAndTruncates()
    {
        Assert.Null(BbsPostTextAnalyzer.ExtractNgWordSuggestion(">>12 >>34\n   "));
        Assert.Equal(
            "荒らしワードテスト",
            BbsPostTextAnalyzer.ExtractNgWordSuggestion(">>12 >>34  荒らしワードテスト  \n2行目"));

        var longLine = new string('あ', 50);
        var suggested = BbsPostTextAnalyzer.ExtractNgWordSuggestion(longLine, maxLength: 10);
        Assert.Equal(10, suggested?.Length);
    }

    [Fact]
    public void BbsNgFilter_BlocksMatchingWordCaseInsensitivelyAndExactIdButIgnoresAnonymousQuestionId()
    {
        var filter = BbsNgFilter.Create(["SpamWord"], ["abc123"]);

        var blockedByBody = new BbsPost(1, "名無し", "sage", "2026/01/01", "xyz", "hello SPAMWORD world");
        var blockedByName = new BbsPost(2, "spamwordさん", "", "2026/01/01", "xyz", "本文");
        var blockedById = new BbsPost(3, "名無し", "", "2026/01/01", "abc123", "通常本文");
        var wrongCaseId = new BbsPost(4, "名無し", "", "2026/01/01", "ABC123", "通常本文");
        var anonQuestion = new BbsPost(5, "名無し", "", "2026/01/01", "???", "通常本文");

        Assert.True(filter.IsBlocked(blockedByBody));
        Assert.True(filter.IsBlocked(blockedByName));
        Assert.True(filter.IsBlocked(blockedById));
        Assert.False(filter.IsBlocked(wrongCaseId));
        Assert.False(filter.IsBlocked(anonQuestion));

        var filtered = filter.FilterPosts(
            [blockedByBody, blockedByName, blockedById, wrongCaseId, anonQuestion],
            out var hiddenCount);

        Assert.Equal(3, hiddenCount);
        Assert.Equal([4, 5], filtered.Select(static p => p.Number).ToArray());
        Assert.Equal(5, filter.FindLatestVisiblePost([wrongCaseId, anonQuestion, blockedById])?.Number);
        Assert.Null(filter.FindLatestVisiblePost([blockedByBody, blockedById]));
    }

    [Fact]
    public void BbsNgFilter_NormalizeList_RemovesControlCharsDuplicatesAndCapsCount()
    {
        var raw = new List<string> { "  wordA ", "WORDA", "bad\u0001word", "" };
        for (var i = 0; i < BbsNgFilter.MaxEntries + 10; i++)
        {
            raw.Add($"entry-{i}");
        }

        var normalized = BbsNgFilter.NormalizeList(raw, ignoreCase: true);
        Assert.NotNull(normalized);
        Assert.Equal(BbsNgFilter.MaxEntries, normalized!.Count);
        Assert.DoesNotContain(normalized, static x => x.Contains('\u0001'));
        Assert.Equal($"entry-{BbsNgFilter.MaxEntries + 9}", normalized[^1]);
    }

    [Fact]
    public void BbsNextThreadDetector_DetectsNextPartAndIgnoresBelowThresholdFullOrOlderThreads()
    {
        var threads = new BbsThreadSummary[]
        {
            new("1700000000", "雑談配信 Part3", 998),
            new("1700001000", "雑談配信 Part2", 500), // 過去パート
            new("1699999999", "雑談配信 Part4", 10),  // 古いキー
            new("1700002000", "雑談配信 Part4", 1000), // 満了
            new("1700003000", "雑談配信 Part4", 12),   // 正しい次スレ
            new("1700004000", "別の話題スレ Part4", 5),
        };

        Assert.Null(BbsNextThreadDetector.DetectNextThread("1700000000", "雑談配信 Part3", 949, threads));

        var detected = BbsNextThreadDetector.DetectNextThread("1700000000", "雑談配信 Part3", 950, threads);
        Assert.NotNull(detected);
        Assert.Equal("1700003000", detected!.Key);
    }

    [Fact]
    public void BbsNextThreadDetector_DetectsJapanesePartNumberWithFullWidthDigits()
    {
        var threads = new BbsThreadSummary[]
        {
            new("100", "ゲーム実況★１２", 1000),
            new("200", "ゲーム実況 ★13", 3),
        };

        var detected = BbsNextThreadDetector.DetectNextThread("100", "ゲーム実況★１２", 1000, threads);
        Assert.NotNull(detected);
        Assert.Equal("200", detected!.Key);
    }

    [Fact]
    public async Task PlaybackBbsSession_RefreshesThreadsWhenNearFullAndPopulatesNextThreadCandidate()
    {
        var target = new BbsTarget(BbsBoardKind.Shitaraba, "https://jbbs.shitaraba.net", "game", "12345", "100");
        var subjectCalls = 0;
        var hasNextThread = false;

        using var handler = new StubHttpMessageHandler(request =>
        {
            var uri = request.RequestUri?.AbsoluteUri ?? string.Empty;
            if (uri.EndsWith("/subject.txt", StringComparison.Ordinal))
            {
                subjectCalls++;
                var lines = hasNextThread
                    ? "100.cgi,配信スレ Part1(960)\n200.cgi,配信スレ Part2(2)\n"
                    : "100.cgi,配信スレ Part1(10)\n";
                var content = new ByteArrayContent(BbsTextCodec.EucJp.GetBytes(lines));
                content.Headers.ContentType = new MediaTypeHeaderValue("text/plain") { CharSet = "EUC-JP" };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }

            if (uri.Contains("/rawmode.cgi/", StringComparison.Ordinal))
            {
                var postLine = hasNextThread
                    ? "960<>名<>sage<>2026/01/01<>次スレ立てました<>配信スレ Part1<>id1\n"
                    : "10<>名<>sage<>2026/01/01<>まだ序盤<>配信スレ Part1<>id1\n";
                var content = new ByteArrayContent(BbsTextCodec.EucJp.GetBytes(postLine));
                content.Headers.ContentType = new MediaTypeHeaderValue("text/plain") { CharSet = "EUC-JP" };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var client = new PlaybackBbsClient(handler);
        await using var session = new PlaybackBbsSession(target, client);

        await session.RefreshAsync(CancellationToken.None);
        Assert.Equal(1, subjectCalls);
        Assert.Null(session.Snapshot.NextThreadCandidate);
        Assert.Equal("[ 配信スレ Part1 ] (10)", session.Snapshot.FormatThreadBarText());

        hasNextThread = true;
        await session.RefreshAsync(CancellationToken.None);
        Assert.Equal(2, subjectCalls);
        Assert.NotNull(session.Snapshot.NextThreadCandidate);
        Assert.Equal("200", session.Snapshot.NextThreadCandidate!.Key);
        Assert.Equal("[ 配信スレ Part1 ] (960) [次スレあり]", session.Snapshot.FormatThreadBarText());
    }

    [Fact]
    public void LibMpvPlaybackWindowState_PersistsAndNormalizesBbsNgListsWithLegacyCompatibility()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"peercast-nova-bbs-ng-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var storePath = Path.Combine(tempDir, "embedded-player-window.json");
            var store = new LibMpvPlaybackWindowStateStore(storePath);
            store.Update(s => s
                .WithAddedBbsNgWord("  spam ")
                .WithAddedBbsNgWord("SPAM")
                .WithAddedBbsNgWord("badword")
                .WithAddedBbsNgId("id001")
                .WithAddedBbsNgId("???"));

            Assert.Equal(["SPAM", "badword"], store.Current.BbsNgWords);
            Assert.Equal(["id001"], store.Current.BbsNgIds);

            var reloaded = new LibMpvPlaybackWindowStateStore(storePath);
            Assert.Equal(store.Current, reloaded.Current);
            Assert.Equal(store.Current.GetHashCode(), reloaded.Current.GetHashCode());

            var removedOne = reloaded.Current.WithoutBbsNgWord("spam").WithoutBbsNgId("id001");
            Assert.Equal(["badword"], removedOne.BbsNgWords);
            Assert.Null(removedOne.BbsNgIds);

            var cleared = removedOne.WithoutAllBbsNgRules();
            Assert.Null(cleared.BbsNgWords);
            Assert.Null(cleared.BbsNgIds);

            var legacyPath = Path.Combine(tempDir, "legacy.json");
            File.WriteAllText(legacyPath, """{"VideoWidth":960,"VideoHeight":540,"BbsUseSage":true}""");
            var legacyStore = new LibMpvPlaybackWindowStateStore(legacyPath);
            Assert.Null(legacyStore.Current.BbsNgWords);
            Assert.Null(legacyStore.Current.BbsNgIds);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void LibMpvPlaybackBbsPopup_HitTestAndAnchorPreviewResolutionWorkAsExpected()
    {
        var post1 = new BbsPost(1, "名1", "", "t1", "id1", "元レス1");
        var post2 = new BbsPost(2, "名2", "", "t2", "ngId", "NGレス2");
        var post3 = new BbsPost(3, "名3", "", "t3", "id3", ">>1 >>2 >>99");

        var regions = new LibMpvPlaybackBbsPopup.RenderedPostHitRegion[]
        {
            new(
                post3,
                new Win32WindowNativeMethods.WindowRectangle { Left = 10, Top = 20, Right = 300, Bottom = 90 },
                new Win32WindowNativeMethods.WindowRectangle { Left = 10, Top = 20, Right = 300, Bottom = 36 },
                new Win32WindowNativeMethods.WindowRectangle { Left = 16, Top = 38, Right = 300, Bottom = 86 }),
        };

        Assert.True(LibMpvPlaybackBbsPopup.TryHitTestPost(regions, 25, 28, out var hitHeader, out var onHeader));
        Assert.Equal(3, hitHeader.Post.Number);
        Assert.True(onHeader);

        Assert.True(LibMpvPlaybackBbsPopup.TryHitTestPost(regions, 25, 60, out var hitBody, out var bodyOnHeader));
        Assert.Equal(3, hitBody.Post.Number);
        Assert.False(bodyOnHeader);

        Assert.False(LibMpvPlaybackBbsPopup.TryHitTestPost(regions, 5, 60, out _, out _));

        var map = new Dictionary<int, BbsPost>
        {
            [1] = post1,
            [2] = post2,
            [3] = post3,
        };
        var filter = BbsNgFilter.Create(words: null, ids: ["ngId"]);
        var resolved = LibMpvPlaybackBbsPopup.ResolveAnchorPreviewPosts([1, 2, 99], map, filter);
        Assert.Equal(2, resolved.Count);
        Assert.Equal("元レス1", resolved[0].Body);
        Assert.Equal("(NG 設定により非表示)", resolved[1].Body);
    }

    [Fact]
    public void LibMpvPlaybackBbsPopup_DisposeReleasesAllGdiBrushesOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var popup = new LibMpvPlaybackBbsPopup(0, 0, embedded: false);
        Assert.True(popup.HasLiveGdiBrushes);
        popup.Dispose();
        Assert.False(popup.HasLiveGdiBrushes);
    }

    [Fact]
    public void LibMpvPlaybackWindowHost_BbsThreadMenuAnchorAndFlags_CenterOnThreadBar()
    {
        var barRect = new Win32WindowNativeMethods.WindowRectangle
        {
            Left = 100,
            Top = 500,
            Right = 900,
            Bottom = 520,
        };

        var normalAnchor = LibMpvPlaybackWindowHost.ComputeBbsThreadMenuAnchor(barRect, sidePanelActive: false);
        Assert.Equal(500, normalAnchor.X);
        Assert.Equal(500, normalAnchor.Y);

        var sidePanelAnchor = LibMpvPlaybackWindowHost.ComputeBbsThreadMenuAnchor(barRect, sidePanelActive: true);
        Assert.Equal(500, sidePanelAnchor.X);
        Assert.Equal(520, sidePanelAnchor.Y);

        var centeredFlags = LibMpvPlaybackWindowHost.BuildBbsThreadMenuTrackFlags(alignBottom: true, alignCenter: true);
        Assert.Equal(
            LibMpvPlaybackWindowHost.TrackPopupReturnCmd |
            LibMpvPlaybackWindowHost.TrackPopupBottomAlign |
            LibMpvPlaybackWindowHost.TrackPopupCenterAlign,
            centeredFlags);

        var cursorFlags = LibMpvPlaybackWindowHost.BuildBbsThreadMenuTrackFlags(alignBottom: false, alignCenter: false);
        Assert.Equal(LibMpvPlaybackWindowHost.TrackPopupReturnCmd, cursorFlags);
    }

    [Fact]
    public void LibMpvPlaybackWindowHost_BbsThreadTitleHover_IntentionalTitleOnlyHitAreaRejectsBarMargins()
    {
        // 意図的な仕様（バグではない）: コメントポップアップはスレッドバー行全体ではなく
        // 中央に描画されたスレッドタイトル文字列上でのホバー時のみ表示・維持する。
        var barRect = new Win32WindowNativeMethods.WindowRectangle
        {
            Left = 100,
            Top = 500,
            Right = 1100,
            Bottom = 520,
        };

        // inner = [108, 1092), width = 984, rendered = 200, text = [500, 700), slop = 4 -> [496, 704)
        Assert.True(LibMpvPlaybackWindowHost.TryComputeBbsThreadTitleHoverRect(barRect, 200, out var titleRect));
        Assert.Equal(496, titleRect.Left);
        Assert.Equal(500, titleRect.Top);
        Assert.Equal(704, titleRect.Right);
        Assert.Equal(520, titleRect.Bottom);

        Assert.True(LibMpvPlaybackWindowHost.IsScreenPointOverBbsThreadTitle(barRect, 200, 496, 510));
        Assert.True(LibMpvPlaybackWindowHost.IsScreenPointOverBbsThreadTitle(barRect, 200, 600, 510));
        Assert.True(LibMpvPlaybackWindowHost.IsScreenPointOverBbsThreadTitle(barRect, 200, 703, 510));

        // 同じ行でも左右余白では必ず false にし、行全体ホバーへの先祖返りを防ぐ。
        Assert.False(LibMpvPlaybackWindowHost.IsScreenPointOverBbsThreadTitle(barRect, 200, 120, 510));
        Assert.False(LibMpvPlaybackWindowHost.IsScreenPointOverBbsThreadTitle(barRect, 200, 495, 510));
        Assert.False(LibMpvPlaybackWindowHost.IsScreenPointOverBbsThreadTitle(barRect, 200, 704, 510));
        Assert.False(LibMpvPlaybackWindowHost.IsScreenPointOverBbsThreadTitle(barRect, 200, 1080, 510));

        // 縦方向外は false。
        Assert.False(LibMpvPlaybackWindowHost.IsScreenPointOverBbsThreadTitle(barRect, 200, 600, 499));
        Assert.False(LibMpvPlaybackWindowHost.IsScreenPointOverBbsThreadTitle(barRect, 200, 600, 520));

        // 省略表示時は内側パディング [Left + 8, Right - 8) にクランプされる。
        Assert.True(LibMpvPlaybackWindowHost.TryComputeBbsThreadTitleHoverRect(barRect, 5000, out var clampedRect));
        Assert.Equal(108, clampedRect.Left);
        Assert.Equal(1092, clampedRect.Right);
        Assert.False(LibMpvPlaybackWindowHost.IsScreenPointOverBbsThreadTitle(barRect, 5000, 107, 510));
        Assert.True(LibMpvPlaybackWindowHost.IsScreenPointOverBbsThreadTitle(barRect, 5000, 108, 510));
        Assert.True(LibMpvPlaybackWindowHost.IsScreenPointOverBbsThreadTitle(barRect, 5000, 1091, 510));
        Assert.False(LibMpvPlaybackWindowHost.IsScreenPointOverBbsThreadTitle(barRect, 5000, 1092, 510));

        // 無効幅・無効矩形では false。
        Assert.False(LibMpvPlaybackWindowHost.TryComputeBbsThreadTitleHoverRect(barRect, 0, out _));
        Assert.False(LibMpvPlaybackWindowHost.TryComputeBbsThreadTitleHoverRect(barRect, -10, out _));
        var narrowBar = barRect with { Right = 110 };
        Assert.False(LibMpvPlaybackWindowHost.TryComputeBbsThreadTitleHoverRect(narrowBar, 200, out _));
    }

    [Fact]
    public void LibMpvPlaybackPlayerLauncher_SelectBbsPostForOsd_AppliesOverlayAndNgFilter()
    {
        var post1 = new BbsPost(1, "名1", "", "t", "id1", "通常コメント");
        var post2 = new BbsPost(2, "名2", "", "t", "id2", "NGコメント");
        var filter = BbsNgFilter.Create(["NGコメント"], null);

        Assert.Null(LibMpvPlaybackPlayerLauncher.SelectBbsPostForOsd(false, [post1], filter));
        Assert.Null(LibMpvPlaybackPlayerLauncher.SelectBbsPostForOsd(true, [], filter));
        Assert.Equal(1, LibMpvPlaybackPlayerLauncher.SelectBbsPostForOsd(true, [post1, post2], filter)?.Number);
        Assert.Null(LibMpvPlaybackPlayerLauncher.SelectBbsPostForOsd(true, [post2], filter));
        Assert.Equal(2, LibMpvPlaybackPlayerLauncher.SelectBbsPostForOsd(true, [post1, post2], BbsNgFilter.Empty)?.Number);
    }

    public static IEnumerable<object[]> BbsPaletteContrastPairs()
    {
        foreach (var (name, palette) in new[]
        {
            ("Dark", LibMpvPlaybackBbsThemePalette.Dark),
            ("Light", LibMpvPlaybackBbsThemePalette.Light),
        })
        {
            yield return [name, "Body/Background", palette.Body, palette.Background];
            yield return [name, "HeaderName/Background", palette.HeaderName, palette.Background];
            yield return [name, "HeaderMeta/Background", palette.HeaderMeta, palette.Background];
            yield return [name, "HeaderName/HoverHeader", palette.HeaderName, palette.HoverHeader];
            yield return [name, "Body/PreviewBackground", palette.Body, palette.PreviewBackground];
            yield return [name, "HeaderName/PreviewBackground", palette.HeaderName, palette.PreviewBackground];
            yield return [name, "HeaderMeta/PreviewBackground", palette.HeaderMeta, palette.PreviewBackground];
            yield return [name, "BarText/BarPanel", palette.BarText, palette.BarPanel];
            yield return [name, "BarText/BarInput", palette.BarText, palette.BarInput];
            yield return [name, "BarText/BarSelected", palette.BarText, palette.BarSelected];
            yield return [name, "BarText/BarHover", palette.BarText, palette.BarHover];
            yield return [name, "BarAccent/BarHover", palette.BarAccent, palette.BarHover];
            yield return [name, "BarSecondaryText/BarInput", palette.BarSecondaryText, palette.BarInput];
        }
    }

    [Theory]
    [MemberData(nameof(BbsPaletteContrastPairs))]
    public void LibMpvPlaybackBbsThemePalette_MaintainsWcagContrastInDarkAndLightModes(
        string paletteName,
        string pairName,
        int foreground,
        int background)
    {
        _ = paletteName;
        _ = pairName;
        static double Luminance(int color)
        {
            static double Component(int value)
            {
                var fraction = value / 255.0;
                return fraction <= 0.04045 ? fraction / 12.92 : Math.Pow((fraction + 0.055) / 1.055, 2.4);
            }

            return 0.2126 * Component(color & 255) + 0.7152 * Component((color >> 8) & 255) + 0.0722 * Component((color >> 16) & 255);
        }

        var first = Luminance(foreground);
        var second = Luminance(background);
        Assert.True((Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05) >= 4.5);
    }

    [Fact]
    public void LibMpvPlaybackBbsPopup_SupportsInitialLightThemeAndDynamicSwitchOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var popup = new LibMpvPlaybackBbsPopup(0, 0, embedded: false, isLightTheme: true);
        Assert.True(popup.IsLightTheme);
        Assert.True(popup.HasLiveGdiBrushes);

        popup.SetLightTheme(false);
        Assert.False(popup.IsLightTheme);
        Assert.True(popup.HasLiveGdiBrushes);

        popup.SetLightTheme(true);
        Assert.True(popup.IsLightTheme);
        Assert.True(popup.HasLiveGdiBrushes);

        popup.Dispose();
        Assert.False(popup.HasLiveGdiBrushes);
    }

    [Fact]
    public void BbsNextThreadDetectorAndUrlParser_GeneratedRegexesConfigureFiniteTimeout()
    {
        var expectedTimeout = TimeSpan.FromMilliseconds(1000);
        var detectorMethods = new[] { "TrailingPartRegex", "EmbeddedPartRegex" };
        foreach (var methodName in detectorMethods)
        {
            var method = typeof(BbsNextThreadDetector).GetMethod(methodName, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.NotNull(method);
            var regex = Assert.IsAssignableFrom<System.Text.RegularExpressions.Regex>(method!.Invoke(null, null));
            Assert.Equal(expectedTimeout, regex.MatchTimeout);
        }

        var parserMethods = new[] { "ShitarabaThreadRegex", "ShitarabaBoardRegex", "JpnknThreadRegex", "JpnknBoardRegex" };
        foreach (var methodName in parserMethods)
        {
            var method = typeof(BbsUrlParser).GetMethod(methodName, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.NotNull(method);
            var regex = Assert.IsAssignableFrom<System.Text.RegularExpressions.Regex>(method!.Invoke(null, null));
            Assert.Equal(expectedTimeout, regex.MatchTimeout);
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
