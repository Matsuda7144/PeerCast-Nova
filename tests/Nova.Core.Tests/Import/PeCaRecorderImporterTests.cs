using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using PeerCast.Nova.Core.Import;

namespace PeerCast.Nova.Core.Tests.Import;

public sealed class PeCaRecorderImporterTests : IDisposable
{
    private readonly string _tempDir;

    public PeCaRecorderImporterTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"peca-import-core-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void TextDecoder_DecodesUtf8BomStrictUtf8AndCp932Fallback()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var cp932 = Encoding.GetEncoding(932);
        const string sample = "日本語テスト＝配信チャンネル";

        var sjisBytes = cp932.GetBytes(sample);
        Assert.Equal(sample, PeCaRecorderTextDecoder.DecodeBytes(sjisBytes));

        var utf8NoBom = Encoding.UTF8.GetBytes(sample);
        Assert.Equal(sample, PeCaRecorderTextDecoder.DecodeBytes(utf8NoBom));

        var utf8Bom = Encoding.UTF8.GetPreamble().Concat(utf8NoBom).ToArray();
        Assert.Equal(sample, PeCaRecorderTextDecoder.DecodeBytes(utf8Bom));
    }

    [Fact]
    public void ImportSource_RejectsFilesExceedingSizeLimit()
    {
        var iniPath = Path.Combine(_tempDir, "PeCaRecorder.ini");
        File.WriteAllText(iniPath, "[YellowPage]\r\nnCount=0\r\n");

        var source = new PeCaRecorderImportSource(maxFileBytes: 8);
        var bundle = source.Load(PeCaRecorderImportInput.FromFiles(peCaRecorderIniPath: iniPath));

        Assert.Empty(bundle.DetectedFiles);
        Assert.Contains(bundle.Diagnostics, d => d.Code == "IniReadFailed" && d.Severity == ImportDiagnosticSeverity.Error);
    }

    [Fact]
    public void FromDirectory_DetectsTargetInisAndIgnoresVisualIni()
    {
        File.WriteAllText(Path.Combine(_tempDir, "PeCaRecorder.ini"), "[YellowPage]\r\nnCount=0\r\n");
        File.WriteAllText(Path.Combine(_tempDir, "Filter.ini"), "[Version]\r\nnFilterVer=39\r\n[Filter]\r\nnCount=0\r\n");
        File.WriteAllText(Path.Combine(_tempDir, "Visual.ini"), "[Font]\r\nInvalidBinary=ZZZZ\r\n");

        var input = PeCaRecorderImportInput.FromDirectory(_tempDir);
        var bundle = new PeCaRecorderImportSource().Load(input);

        Assert.Equal(2, bundle.DetectedFiles.Count);
        Assert.DoesNotContain(bundle.DetectedFiles, f => f.EndsWith("Visual.ini", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(bundle.Diagnostics, d => d.Severity == ImportDiagnosticSeverity.Error);
    }

    [Fact]
    public void Win32StructCodec_ValidatesChecksumAndRejectsCorruptEntries()
    {
        var validHex = BuildStructHex(new byte[] { 0x1B, 0x60, 0x9E, 0x25, 0x01, 0x02 });
        Assert.True(Win32PrivateProfileStructCodec.TryDecode(validHex, out var payload, out var failure));
        Assert.Equal(Win32StructDecodeFailure.None, failure);
        Assert.Equal(new byte[] { 0x1B, 0x60, 0x9E, 0x25, 0x01, 0x02 }, payload);

        // チェックサム破損
        var corruptedChecksum = validHex[..^2] + (validHex[^2..] == "00" ? "01" : "00");
        Assert.False(Win32PrivateProfileStructCodec.TryDecode(corruptedChecksum, out _, out var chkFailure));
        Assert.Equal(Win32StructDecodeFailure.ChecksumMismatch, chkFailure);

        // 奇数長
        Assert.False(Win32PrivateProfileStructCodec.TryDecode("ABC", out _, out var lenFailure));
        Assert.Equal(Win32StructDecodeFailure.InvalidLength, lenFailure);

        // 長さ不足（ペイロードなし）
        Assert.False(Win32PrivateProfileStructCodec.TryDecode("00", out _, out var shortFailure));
        Assert.Equal(Win32StructDecodeFailure.InvalidLength, shortFailure);

        // 非16進文字
        Assert.False(Win32PrivateProfileStructCodec.TryDecode("ZZZZ", out _, out var hexFailure));
        Assert.Equal(Win32StructDecodeFailure.InvalidHexCharacter, hexFailure);
    }

    [Fact]
    public void ColorRefConverter_ConvertsBgrToRgbHex()
    {
        // 0x00BBGGRR: R=0x12, G=0x34, B=0xAB -> 0x00AB3412
        Assert.Equal("#1234AB", Win32ColorRefConverter.ToHex(0x00AB3412u));
        Assert.Equal("#FF8040", Win32ColorRefConverter.ToHex(0x004080FFu));
        Assert.Equal("#FFFFFF", Win32ColorRefConverter.ToHex(16777215u));
    }

    [Fact]
    public void PeCaRecorderIni_HandlesDirtyDataAndDoesNotCreateDirectories()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var cp932 = Encoding.GetEncoding(932);

        var existingSound = Path.Combine(_tempDir, "alarm.wav");
        var existingDownloadDir = Path.Combine(_tempDir, "downloads");
        var existingPlayerExe = Path.Combine(_tempDir, "player.exe");
        var missingDownloadDir = Path.Combine(_tempDir, "missing-dir-must-not-be-created");

        var iniContent = string.Join("\r\n",
        [
            "[Version]",
            "nProfileVer=39",
            "[Visual]",
            "dummy=1",
            "[YellowPage]",
            "nCount=6",
            "[YellowPage0]",
            "wsName=空URL",
            "wsURL=",
            "bCheck=1",
            "[YellowPage1]",
            "wsName=末尾スラッシュ",
            "wsURL=http://example.com/yp/ /",
            "bCheck=1",
            "[YellowPage2]",
            "wsName=不正スキーム",
            "wsURL=ttp://example.com/yp/",
            "bCheck=1",
            "[YellowPage3]",
            "wsName=スキームなし",
            "wsURL=root.example.invalid",
            "bCheck=1",
            "[YellowPage4]",
            "wsName=無効YP",
            "wsURL=https://disabled.example.com/",
            "bCheck=0",
            "[YellowPage5]",
            "wsName=末尾index空白",
            "wsURL=https://example.org/index.txt /",
            "bCheck=1",
            "[Refresh]",
            "bAutoRefreshAtStart=0",
            "nAutoRefreshMinute=999",
            "[Notify]",
            "bNotifyNew=1",
            "bNotifyFavorite=0",
            "bNotifyNewAlarm=1",
            $@"wsNotifyNewAlarm={Path.Combine(_tempDir, "missing.wav")}",
            "[Download]",
            $@"wsDownloadPath={missingDownloadDir}",
            "wsFormatFileName=$0_$Y$M$D_$w_$h$m$s_$x",
            "nDownloadMax=120",
            "[Player]",
            "nCount=2",
            "[Player0]",
            "bCheck=0",
            $@"wsPath={existingPlayerExe}",
            "wsArg=\"$x\" \"$0\"",
            "[Player1]",
            "bCheck=1",
            $@"wsPath={existingPlayerExe}",
            "wsArg=\"$x\" \"$0\"",
        ]);

        var iniPath = Path.Combine(_tempDir, "PeCaRecorder.ini");
        File.WriteAllBytes(iniPath, cp932.GetBytes(iniContent));

        var source = new PeCaRecorderImportSource(
            fileExists: p => string.Equals(p, existingSound, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(p, existingPlayerExe, StringComparison.OrdinalIgnoreCase),
            directoryExists: d => string.Equals(d, existingDownloadDir, StringComparison.OrdinalIgnoreCase));

        var bundle = source.Load(PeCaRecorderImportInput.FromFiles(peCaRecorderIniPath: iniPath));

        // 存在しないディレクトリを自動作成していないこと
        Assert.False(Directory.Exists(missingDownloadDir));

        // YP: 有効2件 + 無効1件が候補、空/不正スキームはスキップ＋診断
        Assert.Equal(3, bundle.YellowPages.Count);
        Assert.Equal("http://example.com/yp/", bundle.YellowPages[0].IndexUri.AbsoluteUri);
        Assert.True(bundle.YellowPages[0].UrlWasNormalized);
        Assert.Equal("https://disabled.example.com/", bundle.YellowPages[1].IndexUri.AbsoluteUri);
        Assert.False(bundle.YellowPages[1].IsEnabled);
        Assert.Equal("https://example.org/index.txt", bundle.YellowPages[2].IndexUri.AbsoluteUri);

        Assert.Contains(bundle.Diagnostics, d => d.Code == "YpEmptyUrl");
        Assert.Contains(bundle.Diagnostics, d => d.Code == "YpNormalizedTrailingGarbage");
        Assert.Equal(2, bundle.Diagnostics.Count(d => d.Code == "YpInvalidScheme"));

        // 自動更新: 範囲外クランプ
        Assert.NotNull(bundle.AutoRefresh);
        Assert.False(bundle.AutoRefresh!.AutoRefreshAtStart);
        Assert.Equal(60, bundle.AutoRefresh.IntervalMinutes);
        Assert.Contains(bundle.Diagnostics, d => d.Code == "RefreshIntervalClamped");

        // 通知: 未存在音声パススキップ
        Assert.NotNull(bundle.Notifications);
        Assert.Null(bundle.Notifications!.CustomSoundFilePath);
        Assert.Contains(bundle.Diagnostics, d => d.Code == "NotifySoundNotFound");

        // 録画: 未存在保存先スキップ + wsFormatFileName Unsupported + nDownloadMax クランプ
        Assert.NotNull(bundle.Recording);
        Assert.Null(bundle.Recording!.OutputDirectory);
        Assert.Equal(64, bundle.Recording.MaxConcurrentDownloads);
        Assert.Contains(bundle.Diagnostics, d => d.Code == "DownloadPathNotFound");
        Assert.Contains(bundle.Diagnostics, d => d.Code == "DownloadMaxClamped");
        Assert.Contains(bundle.Diagnostics, d => d.Code == "UnsupportedFormatFileName");

        // 外部プレイヤー: bCheck=1 のみ候補化＆引数変換
        var player = Assert.Single(bundle.ExternalPlayers);
        Assert.Equal(existingPlayerExe, player.ExecutablePath);
        Assert.Equal("\"{url}\" \"{title}\"", player.ConvertedArguments);

        // 無効 YP の除外切り替え検証
        var emptySnapshot = new CurrentNovaSettingsSnapshot([], [], true, null, true, true, true, null, null, null, null, null);
        var planDefault = SettingsImportPlanner.BuildPlan(bundle, emptySnapshot, new SettingsImportOptions(IncludeDisabledYellowPages: false));
        Assert.Equal(1, planDefault.DisabledYellowPagesExcludedCount);
        Assert.Equal(2, planDefault.GetCategorySummary(ImportCategory.YellowPages).AddCount);

        var planWithDisabled = SettingsImportPlanner.BuildPlan(bundle, emptySnapshot, new SettingsImportOptions(IncludeDisabledYellowPages: true));
        Assert.Equal(0, planWithDisabled.DisabledYellowPagesExcludedCount);
        Assert.Equal(3, planWithDisabled.GetCategorySummary(ImportCategory.YellowPages).AddCount);
    }

    [Fact]
    public void FilterIni_ParsesFlagsFieldOrderColorsLongRegexInvalidRegexAndMissingAlarm()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var cp932 = Encoding.GetEncoding(932);

        var longPattern = string.Join("|", Enumerable.Range(1, 220).Select(i => $"チャンネル名{i:D3}"));
        Assert.True(longPattern.Length > 1500);

        // Filter0: NG (bit0=1, bit1=1, bit3=1, bit4=ChannelName, bit16=Status, bit17=ChannelId)
        var ngFlags = 0x00000001u | 0x00000002u | 0x00000008u | (1u << 4) | (1u << 16) | (1u << 17) | (1u << 19) | (1u << 20);
        var ngStruct = BuildFilterStructHex(ngFlags, enableText: false, textColorRef: 0, enableBg: false, bgColorRef: 0x00FFFFFF);

        // Filter1: お気に入り + 長大正規表現 + 文字色/背景色 + 存在しないアラーム + 非ゼロ拡張バイト + AND検索
        var favFlags = 0x00000001u | 0x00000002u | (1u << 4) | (1u << 5) | (1u << 19) | (1u << 20);
        var favStruct = BuildFilterStructHex(
            favFlags,
            enableText: true,
            textColorRef: 0x00112233,
            enableBg: true,
            bgColorRef: 0x00FFEEDD,
            tailByteOffset20: 0x05);
        var andHex = BuildDwAndSearchHex(0x00000001u | (1u << 3)); // AND有効 + Detail (bit3)

        // Filter2: 不正正規表現 -> Unsupported に隔離
        var invalidRegexStruct = BuildFilterStructHex(favFlags, false, 0, false, 0);

        // Filter3: チェックサム破損 -> スキップ＆診断
        var corruptStruct = favStruct[..^2] + (favStruct[^2..] == "00" ? "01" : "00");

        var filterContent = string.Join("\r\n",
        [
            "[Version]",
            "nFilterVer=39",
            "[Filter]",
            "nCount=4",
            "[Filter0]",
            "wsName=NG",
            "wsSearch=スパム配信|荒らし",
            "wsAlarm=",
            $"stValues={ngStruct}",
            "dwAndSearch=FC000000FC",
            "wsAndSearch=",
            "[Filter1]",
            "wsName=お気に入り",
            $"wsSearch={longPattern}",
            $@"wsAlarm={Path.Combine(_tempDir, "not-found-alarm.wav")}",
            $"stValues={favStruct}",
            $"dwAndSearch={andHex}",
            "wsAndSearch=雑談|ゲーム",
            "[Filter2]",
            "wsName=壊れた正規表現",
            "wsSearch=[未閉じカッコ",
            "wsAlarm=",
            $"stValues={invalidRegexStruct}",
            "dwAndSearch=FC000000FC",
            "wsAndSearch=",
            "[Filter3]",
            "wsName=破損構造体",
            "wsSearch=abc",
            "wsAlarm=",
            $"stValues={corruptStruct}",
            "dwAndSearch=FC000000FC",
            "wsAndSearch=",
        ]);

        var filterPath = Path.Combine(_tempDir, "Filter.ini");
        File.WriteAllBytes(filterPath, cp932.GetBytes(filterContent));

        var source = new PeCaRecorderImportSource(fileExists: static _ => false);
        var bundle = source.Load(PeCaRecorderImportInput.FromFiles(filterIniPath: filterPath));

        Assert.Equal(2, bundle.Filters.Count);

        var ng = bundle.Filters[0];
        Assert.True(ng.IsIgnoreNg);
        Assert.False(ng.AddToFavorites);
        Assert.Equal(
            ImportFilterFields.ChannelName | ImportFilterFields.Status | ImportFilterFields.ChannelId,
            ng.BasicSearch!.Fields);

        var fav = bundle.Filters[1];
        Assert.False(fav.IsIgnoreNg);
        Assert.True(fav.AddToFavorites);
        Assert.Equal(longPattern, fav.BasicSearch!.Pattern);
        Assert.Equal("#332211", fav.TextColorHex);
        Assert.Equal("#DDEEFF", fav.BackgroundColorHex);
        Assert.Null(fav.ValidatedAlarmSoundPath);
        Assert.NotNull(fav.AndSearch);
        Assert.Equal("雑談|ゲーム", fav.AndSearch!.Pattern);
        Assert.Equal(ImportFilterFields.Detail, fav.AndSearch.Fields);

        Assert.Contains(bundle.Diagnostics, d => d.Code == "FilterAlarmNotFound");
        Assert.Contains(bundle.Diagnostics, d => d.Code == "FilterUnsupportedNumericBytes");
        Assert.Contains(bundle.Diagnostics, d => d.Code == "FilterInvalidRegex");
        Assert.Contains(bundle.Diagnostics, d => d.Code == "ChecksumMismatch");
        Assert.Equal(2, bundle.UnsupportedItems.Count);
    }

    [Fact]
    public async Task ApplyAsync_IsIdempotentAndRequiresBackupBeforeApplying()
    {
        var bundle = new ImportCandidateBundle(
            ["PeCaRecorder.ini", "Filter.ini"],
            [new ImportYellowPageCandidate("TP", new Uri("http://temp.example.com/yp/"), null, true, "YellowPage0")],
            [new ImportFilterCandidate("お気に入り", true, true, false, new ImportFilterTextCondition("雑談", ImportFilterFields.ChannelName), null, "#FFFFFF", "#112233", true, false, null, "Filter0")],
            new ImportAutoRefreshCandidate(true, 5),
            new ImportNotificationCandidate(false, true, true, null),
            null,
            [],
            [],
            []);

        var target = new InMemoryImportTarget();
        var allCategories = Enum.GetValues<ImportCategory>().ToHashSet();

        // 1回目適用
        var plan1 = SettingsImportPlanner.BuildPlan(bundle, await target.ReadCurrentAsync());
        var result1 = await SettingsImportApplier.ApplyAsync(plan1, allCategories, target);
        Assert.True(result1.Succeeded);
        Assert.Equal(4, result1.AddedCount);
        Assert.NotNull(result1.BackupPath);
        Assert.Equal(1, target.BackupCallCount);
        Assert.Equal(1, target.ApplyCallCount);
        Assert.Single(target.YellowPages);
        Assert.Single(target.Filters);

        // 2回目適用（冪等性：重複増殖せず Backup も Apply も呼ばれない）
        var plan2 = SettingsImportPlanner.BuildPlan(bundle, await target.ReadCurrentAsync());
        Assert.Equal(0, plan2.GetCategorySummary(ImportCategory.YellowPages).AddCount);
        Assert.Equal(1, plan2.GetCategorySummary(ImportCategory.YellowPages).SkipDuplicateCount);
        Assert.Equal(0, plan2.GetCategorySummary(ImportCategory.FiltersAndNg).AddCount);
        Assert.Equal(1, plan2.GetCategorySummary(ImportCategory.FiltersAndNg).SkipDuplicateCount);

        var result2 = await SettingsImportApplier.ApplyAsync(plan2, allCategories, target);
        Assert.True(result2.Succeeded);
        Assert.Equal(0, result2.AddedCount);
        Assert.Equal(4, result2.SkippedCount);
        Assert.Equal(1, target.BackupCallCount);
        Assert.Equal(1, target.ApplyCallCount);
        Assert.Single(target.YellowPages);
        Assert.Single(target.Filters);
    }

    [Fact]
    public async Task ApplyAsync_AbortsWithoutMutationWhenBackupFails()
    {
        var bundle = new ImportCandidateBundle(
            ["PeCaRecorder.ini"],
            [new ImportYellowPageCandidate("TP", new Uri("http://temp.example.com/yp/"), null, true, "YellowPage0")],
            [],
            null,
            null,
            null,
            [],
            [],
            []);

        var target = new InMemoryImportTarget { ThrowOnBackup = true };
        var plan = SettingsImportPlanner.BuildPlan(bundle, await target.ReadCurrentAsync());
        var result = await SettingsImportApplier.ApplyAsync(plan, new HashSet<ImportCategory> { ImportCategory.YellowPages }, target);

        Assert.False(result.Succeeded);
        Assert.Null(result.BackupPath);
        Assert.Equal(0, target.ApplyCallCount);
        Assert.Empty(target.YellowPages);
    }

    [Theory]
    [InlineData("http://twitteryp.appspot.com/index.txt /", true, true, "http://twitteryp.appspot.com/index.txt")]
    [InlineData("http://takami98.ddo.jp/yp/ /", true, true, "http://takami98.ddo.jp/yp/")]
    [InlineData("http://1st.geocities.jp/hmx_12pr/peer/index.html /", true, true, "http://1st.geocities.jp/hmx_12pr/peer/index.html")]
    [InlineData("http://example.com/yp/\u3000/", true, true, "http://example.com/yp/")]
    [InlineData("http://example.com/yp/ / /", true, true, "http://example.com/yp/")]
    [InlineData("http://example.com/yp/ foo", false, false, null)]
    [InlineData("http://example.com/index.txt /bar", false, false, null)]
    public void YellowPageUriNormalization_HandlesTrailingWhitespaceSlashAndRejectsInnerSpaces(
        string rawUrl,
        bool expectedValid,
        bool expectedNormalized,
        string? expectedUri)
    {
        var actualValid = PeCaRecorderImportSource.TryNormalizeYellowPageUri(
            rawUrl,
            out var uri,
            out var wasNormalized,
            out _);

        Assert.Equal(expectedValid, actualValid);
        if (expectedValid)
        {
            Assert.Equal(expectedNormalized, wasNormalized);
            Assert.Equal(expectedUri, uri!.AbsoluteUri);
        }
        else
        {
            Assert.Null(uri);
        }
    }

    [Fact]
    public void ExternalPlayerArgs_RejectsCommentMixedAndUnsupportedPlaceholdersWithWarning()
    {
        var playerExe = Path.Combine(_tempDir, "player.exe");
        var iniContent = string.Join("\r\n",
        [
            "[Player]",
            "nCount=2",
            "[Player0]",
            "bCheck=1",
            $"wsPath={playerExe}",
            "wsArg=\"$x\" \"$9\" \"$0\" ⇒\u3000\"ストリームURL\" \"タイプ\" \"チャンネル名\"",
            "[Player1]",
            "bCheck=1",
            $"wsPath={playerExe}",
            "wsArg=\"$x\"   \"$0\"",
        ]);

        var iniPath = Path.Combine(_tempDir, "PeCaRecorder.ini");
        File.WriteAllText(iniPath, iniContent, Encoding.UTF8);

        var source = new PeCaRecorderImportSource(
            fileExists: p => string.Equals(p, playerExe, StringComparison.OrdinalIgnoreCase));
        var bundle = source.Load(PeCaRecorderImportInput.FromFiles(peCaRecorderIniPath: iniPath));

        Assert.Equal(2, bundle.ExternalPlayers.Count);
        Assert.Null(bundle.ExternalPlayers[0].ConvertedArguments);
        Assert.Equal("\"{url}\" \"{title}\"", bundle.ExternalPlayers[1].ConvertedArguments);
        Assert.Single(bundle.Diagnostics, d => d.Code == "ExternalPlayerArgsNotConverted" && d.Section == "Player0");
    }

    [Fact]
    public void UncPathsAreRejectedWithoutProbingFileSystem()
    {
        var probeCount = 0;
        Assert.False(PeCaRecorderImportSource.IsValidLocalFilePath(@"\\attacker.example\share\player.exe", ".exe", _ => { probeCount++; return true; }));
        Assert.False(PeCaRecorderImportSource.IsValidLocalFilePath(@"C:\temp\player.exe:stream.exe", ".exe", _ => { probeCount++; return true; }));
        Assert.False(PeCaRecorderImportSource.IsValidExistingDirectoryPath(@"\\attacker.example\share\rec", _ => { probeCount++; return true; }));
        Assert.Equal(0, probeCount);
    }

    private static string BuildStructHex(byte[] payload)
    {
        var sum = 0;
        foreach (var b in payload)
        {
            sum = (sum + b) & 0xFF;
        }

        var sb = new StringBuilder((payload.Length + 1) * 2);
        foreach (var b in payload)
        {
            sb.Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }

        sb.Append(((byte)sum).ToString("X2", CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    private static string BuildFilterStructHex(
        uint flags,
        bool enableText,
        uint textColorRef,
        bool enableBg,
        uint bgColorRef,
        byte tailByteOffset20 = 0)
    {
        var payload = new byte[96];
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4, 4), enableText ? 1u : 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(8, 4), textColorRef);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(12, 4), enableBg ? 1u : 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(16, 4), bgColorRef);
        payload[20] = tailByteOffset20;
        return BuildStructHex(payload);
    }

    private static string BuildDwAndSearchHex(uint flags)
    {
        var payload = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, flags);
        return BuildStructHex(payload);
    }

    private sealed class InMemoryImportTarget : ISettingsImportTarget
    {
        public List<ImportYellowPageCandidate> YellowPages { get; } = [];
        public List<ImportFilterCandidate> Filters { get; } = [];
        public bool AutoRefreshAtStart { get; set; } = true;
        public int? AutoRefreshIntervalMinutes { get; set; }
        public bool NotifyNew { get; set; } = true;
        public bool NotifyFav { get; set; } = true;
        public bool PlaySound { get; set; } = true;
        public int BackupCallCount { get; private set; }
        public int ApplyCallCount { get; private set; }
        public bool ThrowOnBackup { get; init; }

        public ValueTask<CurrentNovaSettingsSnapshot> ReadCurrentAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new CurrentNovaSettingsSnapshot(
                YellowPages.ToArray(),
                Filters.ToArray(),
                AutoRefreshAtStart,
                AutoRefreshIntervalMinutes,
                NotifyNew,
                NotifyFav,
                PlaySound,
                null,
                null,
                null,
                null,
                null));

        public ValueTask<string> CreateBackupAsync(CancellationToken cancellationToken = default)
        {
            BackupCallCount++;
            if (ThrowOnBackup)
            {
                throw new IOException("ディスク容量不足（模擬エラー）");
            }

            return ValueTask.FromResult(@"C:\mock-backups\backup.zip");
        }

        public ValueTask ApplyAsync(SettingsImportMutation mutation, CancellationToken cancellationToken = default)
        {
            ApplyCallCount++;
            YellowPages.AddRange(mutation.YellowPagesToAdd);
            Filters.AddRange(mutation.FiltersToAdd);
            if (mutation.AutoRefresh is { } refresh)
            {
                AutoRefreshAtStart = refresh.AutoRefreshAtStart;
                AutoRefreshIntervalMinutes = refresh.IntervalMinutes;
            }

            if (mutation.Notifications is { } notify)
            {
                NotifyNew = notify.NotifyNewChannels;
                NotifyFav = notify.NotifyFavoriteChannels;
                PlaySound = notify.PlaySound;
            }

            return ValueTask.CompletedTask;
        }
    }
}
