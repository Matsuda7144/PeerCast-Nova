namespace PeerCast.Nova.App.Tests;

public sealed class GenesisGuiNextSettingsLayoutTests
{
    [Theory]
    [InlineData(96u)]
    [InlineData(144u)]
    [InlineData(192u)]
    public void UpdateControlsFitMinimumInitialAndExpandedShellsWithoutOverlap(uint dpi)
    {
        foreach (var size in new[] { (GenesisMainWindowLayout.MinimumClientWidth, GenesisMainWindowLayout.MinimumClientHeight), (1120, 620), (1920, 1080) })
        {
            int S(int value) => GenesisMainWindowLayout.Scale(value, dpi);
            Assert.True(GenesisMainWindowLayout.TryResolve(S(size.Item1), S(size.Item2), dpi, out _, out _, out var list, out var details));
            var layout = new GenesisGuiNextSettingsLayout(list.Width, details.Bottom - list.Top);
            GenesisGuiNextAppShellPlacement.WindowRectangle[] boxes = [layout.Title,
                GenesisGuiNextSettingsLayout.PlaybackTab, GenesisGuiNextSettingsLayout.RecordingTab, GenesisGuiNextSettingsLayout.NotificationsTab,
                GenesisGuiNextSettingsLayout.ConnectionTab, GenesisGuiNextSettingsLayout.YellowPagesTab, GenesisGuiNextSettingsLayout.BackupTab, GenesisGuiNextSettingsLayout.UpdateTab,
                layout.CardTitle, layout.UpdateNotice, layout.UpdateStatus, GenesisGuiNextSettingsLayout.CheckUpdates, GenesisGuiNextSettingsLayout.InstallUpdate, GenesisGuiNextSettingsLayout.OpenReleasePage, layout.Back];
            foreach (var b in boxes)
            {
                Assert.True(b.Width > 0 && b.Height > 0);
                Assert.InRange(S(b.Left), S(16), S(layout.Width - 16));
                Assert.True(S(b.Right) <= S(layout.Width - 16));
                Assert.InRange(S(b.Top), 0, S(layout.Height));
                Assert.True(S(b.Bottom) <= S(layout.Height));
            }
            for (var i = 0; i < boxes.Length; i++)
                for (var j = i + 1; j < boxes.Length; j++)
                {
                    var a = boxes[i]; var b = boxes[j];
                    Assert.False(S(a.Left) < S(b.Right) && S(b.Left) < S(a.Right) && S(a.Top) < S(b.Bottom) && S(b.Top) < S(a.Bottom));
                }
            Assert.True(layout.Card.Top < layout.CardTitle.Top && GenesisGuiNextSettingsLayout.CheckUpdates.Bottom < layout.Card.Bottom);
            Assert.True(layout.Card.Bottom < layout.Back.Top);
        }
    }

    [Theory]
    [InlineData(0, 96u)]
    [InlineData(1, 96u)]
    [InlineData(2, 96u)]
    [InlineData(0, 144u)]
    [InlineData(1, 144u)]
    [InlineData(2, 144u)]
    [InlineData(0, 192u)]
    [InlineData(1, 192u)]
    [InlineData(2, 192u)]
    public void AdditionalCategoriesFitWithoutScrollingOrControlOverlap(int category, uint dpi)
    {
        foreach (var size in new[] { (GenesisMainWindowLayout.MinimumClientWidth, GenesisMainWindowLayout.MinimumClientHeight), (1120, 620), (1920, 1080) })
        {
            int S(int value) => GenesisMainWindowLayout.Scale(value, dpi);
            Assert.True(GenesisMainWindowLayout.TryResolve(S(size.Item1), S(size.Item2), dpi, out _, out _, out var list, out var details));
            var layout = new GenesisGuiNextSettingsLayout(list.Width, details.Bottom - list.Top);
            var playback = category == (int)GenesisIntegratedSettingsCategory.Playback;
            var boxes = new List<GenesisGuiNextAppShellPlacement.WindowRectangle> { layout.Title,
                GenesisGuiNextSettingsLayout.PlaybackTab, GenesisGuiNextSettingsLayout.RecordingTab, GenesisGuiNextSettingsLayout.NotificationsTab,
                GenesisGuiNextSettingsLayout.ConnectionTab, GenesisGuiNextSettingsLayout.YellowPagesTab, GenesisGuiNextSettingsLayout.BackupTab, GenesisGuiNextSettingsLayout.UpdateTab,
                layout.CardTitle, layout.PathNotice(playback), layout.Back };
            if (playback)
                boxes.AddRange([GenesisGuiNextSettingsLayout.InternalPlayerChoice,
                    GenesisGuiNextSettingsLayout.ExternalPlayerChoice, layout.LowLatencyPlayback]);
            if (category == (int)GenesisIntegratedSettingsCategory.Notifications)
            {
                boxes.AddRange(Enumerable.Range(0, 3).Select(layout.NotificationCheck));
                boxes.AddRange([GenesisGuiNextSettingsLayout.NotificationSoundLabel, layout.NotificationSoundPath,
                    layout.NotificationSoundBrowse, layout.NotificationSoundReset]);
                boxes.Add(layout.NotificationStatus); boxes.Add(layout.SoundTest);
                Assert.True(layout.NotificationStatus.Bottom < layout.Card.Bottom);
            }
            else
            {
                boxes.AddRange([layout.PathRuntime(playback), layout.PathSaved(playback), layout.PathInput(playback),
                    layout.PathStatus(playback), layout.Reset, layout.Save, layout.Cancel, layout.Browse(playback)]);
                if (category == (int)GenesisIntegratedSettingsCategory.Recording)
                {
                    boxes.AddRange([GenesisGuiNextSettingsLayout.TimeshiftRetentionLabel, GenesisGuiNextSettingsLayout.TimeshiftRetentionInput,
                        GenesisGuiNextSettingsLayout.TimeshiftMaxGbLabel, GenesisGuiNextSettingsLayout.TimeshiftMaxGbInput,
                        layout.TimeshiftSummaryLabel, GenesisGuiNextSettingsLayout.AutoRemuxToMp4Check,
                        layout.DeleteFlvAfterAutoRemuxCheck]);
                    Assert.True(GenesisGuiNextSettingsLayout.TimeshiftRetentionLabel.Width >= 160);
                    Assert.True(GenesisGuiNextSettingsLayout.TimeshiftMaxGbLabel.Width >= 152);
                    Assert.True(GenesisGuiNextSettingsLayout.AutoRemuxToMp4Check.Width >= 360);
                    Assert.True(layout.DeleteFlvAfterAutoRemuxCheck.Width >= 330);
                }
                Assert.True(layout.PathStatus(playback).Bottom < layout.Card.Bottom);
            }
            Assert.True(layout.PathNotice(playback).Height >= 40);
            foreach (var b in boxes)
            {
                Assert.True(b.Width > 0 && b.Height > 0);
                Assert.True(S(b.Left) >= S(16) && S(b.Right) <= S(layout.Width - 16));
                Assert.True(S(b.Top) >= 0 && S(b.Bottom) <= S(layout.Height));
            }
            for (var i = 0; i < boxes.Count; i++)
                for (var j = i + 1; j < boxes.Count; j++)
                {
                    var a = boxes[i]; var b = boxes[j];
                    Assert.False(S(a.Left) < S(b.Right) && S(b.Left) < S(a.Right) && S(a.Top) < S(b.Bottom) && S(b.Top) < S(a.Bottom));
                }
        }
    }

    [Theory]
    [InlineData(false, 96u)]
    [InlineData(true, 96u)]
    [InlineData(false, 120u)]
    [InlineData(true, 120u)]
    [InlineData(false, 144u)]
    [InlineData(true, 144u)]
    [InlineData(false, 192u)]
    [InlineData(true, 192u)]
    public void NetworkAndYpFieldsFitMinimumInitialAndExpandedShells(bool yp, uint dpi)
    {
        foreach (var size in new[] { (GenesisMainWindowLayout.MinimumClientWidth, GenesisMainWindowLayout.MinimumClientHeight), (1120, 620), (1920, 1080) })
        {
            int S(int n) => GenesisMainWindowLayout.Scale(n, dpi);
            Assert.True(GenesisMainWindowLayout.TryResolve(S(size.Item1), S(size.Item2), dpi, out _, out _, out var list, out var details));
            var layout = new GenesisGuiNextSettingsLayout(list.Width, details.Bottom - list.Top);
            var n = new GenesisGuiNextNetworkSettingsLayout(layout.Width);
            var boxes = new List<GenesisGuiNextAppShellPlacement.WindowRectangle> { layout.Title,
                GenesisGuiNextSettingsLayout.PlaybackTab, GenesisGuiNextSettingsLayout.RecordingTab, GenesisGuiNextSettingsLayout.NotificationsTab,
                GenesisGuiNextSettingsLayout.ConnectionTab, GenesisGuiNextSettingsLayout.YellowPagesTab, GenesisGuiNextSettingsLayout.BackupTab, GenesisGuiNextSettingsLayout.UpdateTab, layout.Back, layout.Save, layout.Cancel };
            var fields = new List<GenesisGuiNextAppShellPlacement.WindowRectangle>();
            if (yp)
            {
                var ypList = GenesisGuiNextNetworkSettingsLayout.YpList(layout);
                var ypEnabled = GenesisGuiNextNetworkSettingsLayout.Enabled(layout);
                Assert.True(ypEnabled.Top > ypList.Bottom && ypEnabled.Bottom < layout.Card.Bottom);
                fields.AddRange([layout.CardTitle, n.YpStatus, ypList, ypEnabled]);
                for (var j = 0; j < 5; j++) fields.AddRange([n.YpInput(j), GenesisGuiNextNetworkSettingsLayout.YpLabel(j)]);
                boxes.AddRange([GenesisGuiNextNetworkSettingsLayout.New(layout.Height), GenesisGuiNextNetworkSettingsLayout.Remove(layout.Height), GenesisGuiNextNetworkSettingsLayout.Toggle(layout.Height)]);
            }
            else
            {
                fields.AddRange([n.ConnectionTitle, n.Ipv6, n.AutoMapping, n.Body(layout)]);
                Assert.True(n.Body(layout).Height > 0);
            }
            foreach (var b in fields) Assert.True(b.Top >= layout.Card.Top && b.Bottom < layout.Card.Bottom);
            boxes.AddRange(fields);
            foreach (var b in boxes)
            {
                Assert.True(b.Width > 0 && b.Height > 0);
                Assert.True(S(b.Left) >= S(16) && S(b.Right) <= S(layout.Width - 16));
                Assert.True(S(b.Top) >= 0 && S(b.Bottom) <= S(layout.Height));
            }
            for (var a = 0; a < boxes.Count; a++)
                for (var b = a + 1; b < boxes.Count; b++)
                    Assert.False(boxes[a].Left < boxes[b].Right && boxes[b].Left < boxes[a].Right && boxes[a].Top < boxes[b].Bottom && boxes[b].Top < boxes[a].Bottom);
        }
    }

    [Theory]
    [InlineData(96u)]
    [InlineData(144u)]
    [InlineData(192u)]
    public void ExternalPlaybackArgsControlsFitWithoutOverlap(uint dpi)
    {
        foreach (var size in new[] { (GenesisMainWindowLayout.MinimumClientWidth, GenesisMainWindowLayout.MinimumClientHeight), (1120, 620), (1920, 1080) })
        {
            int S(int value) => GenesisMainWindowLayout.Scale(value, dpi);
            Assert.True(GenesisMainWindowLayout.TryResolve(S(size.Item1), S(size.Item2), dpi, out _, out _, out var list, out var details));
            var layout = new GenesisGuiNextSettingsLayout(list.Width, details.Bottom - list.Top);
            GenesisGuiNextAppShellPlacement.WindowRectangle[] boxes =
            [
                layout.Title,
                GenesisGuiNextSettingsLayout.PlaybackTab, GenesisGuiNextSettingsLayout.RecordingTab, GenesisGuiNextSettingsLayout.NotificationsTab,
                GenesisGuiNextSettingsLayout.ConnectionTab, GenesisGuiNextSettingsLayout.YellowPagesTab, GenesisGuiNextSettingsLayout.BackupTab, GenesisGuiNextSettingsLayout.UpdateTab,
                layout.CardTitle, GenesisGuiNextSettingsLayout.InternalPlayerChoice, GenesisGuiNextSettingsLayout.ExternalPlayerChoice,
                GenesisGuiNextSettingsLayout.ExternalPlayerArgsLabel, layout.ExternalPlayerArgsInput,
                layout.PathNotice(true), layout.PathRuntime(true), layout.PathSaved(true), layout.PathInput(true),
                layout.Browse(true), layout.PathStatus(true), layout.Reset, layout.Save, layout.Cancel, layout.Back,
            ];
            foreach (var box in boxes)
            {
                Assert.True(box.Width > 0 && box.Height > 0);
                Assert.True(S(box.Left) >= S(16) && S(box.Right) <= S(layout.Width - 16));
                Assert.True(S(box.Top) >= 0 && S(box.Bottom) <= S(layout.Height));
            }
            for (var i = 0; i < boxes.Length; i++)
                for (var j = i + 1; j < boxes.Length; j++)
                {
                    var a = boxes[i]; var b = boxes[j];
                    Assert.False(S(a.Left) < S(b.Right) && S(b.Left) < S(a.Right) && S(a.Top) < S(b.Bottom) && S(b.Top) < S(a.Bottom));
                }
        }
    }

    [Theory]
    [InlineData(96u)]
    [InlineData(120u)]
    [InlineData(144u)]
    [InlineData(192u)]
    public void BackupCategoryControlsFitMinimumInitialAndExpandedShellsWithoutOverlap(uint dpi)
    {
        foreach (var size in new[] { (GenesisMainWindowLayout.MinimumClientWidth, GenesisMainWindowLayout.MinimumClientHeight), (1120, 620), (1920, 1080) })
        {
            int S(int value) => GenesisMainWindowLayout.Scale(value, dpi);
            Assert.True(GenesisMainWindowLayout.TryResolve(S(size.Item1), S(size.Item2), dpi, out _, out _, out var list, out var details));
            var layout = new GenesisGuiNextSettingsLayout(list.Width, details.Bottom - list.Top);
            GenesisGuiNextAppShellPlacement.WindowRectangle[] boxes =
            [
                layout.Title,
                GenesisGuiNextSettingsLayout.PlaybackTab, GenesisGuiNextSettingsLayout.RecordingTab, GenesisGuiNextSettingsLayout.NotificationsTab,
                GenesisGuiNextSettingsLayout.ConnectionTab, GenesisGuiNextSettingsLayout.YellowPagesTab, GenesisGuiNextSettingsLayout.BackupTab, GenesisGuiNextSettingsLayout.UpdateTab,
                layout.CardTitle, layout.BackupNotice, layout.BackupSummary,
                GenesisGuiNextSettingsLayout.BackupExport, GenesisGuiNextSettingsLayout.BackupRestore,
                GenesisGuiNextSettingsLayout.BackupImportPeCaRecorder, layout.BackupStatus,
                layout.Back,
            ];
            foreach (var b in boxes)
            {
                Assert.True(b.Width > 0 && b.Height > 0);
                Assert.True(S(b.Left) >= S(16) && S(b.Right) <= S(layout.Width - 16));
                Assert.True(S(b.Top) >= 0 && S(b.Bottom) <= S(layout.Height));
            }
            for (var i = 0; i < boxes.Length; i++)
                for (var j = i + 1; j < boxes.Length; j++)
                {
                    var a = boxes[i];
                    var b = boxes[j];
                    Assert.False(S(a.Left) < S(b.Right) && S(b.Left) < S(a.Right) && S(a.Top) < S(b.Bottom) && S(b.Top) < S(a.Bottom));
                }
            Assert.True(layout.Card.Top < layout.CardTitle.Top && layout.BackupStatus.Bottom < layout.Card.Bottom);
            Assert.True(layout.BackupNotice.Height >= 66);
            Assert.True(layout.BackupSummary.Height >= 44);
            Assert.True(GenesisGuiNextSettingsLayout.BackupImportPeCaRecorder.Width >= 240);
            Assert.True(layout.BackupStatus.Height >= 22);
            Assert.True(layout.BackupNotice.Bottom < layout.BackupSummary.Top);
            Assert.True(layout.BackupSummary.Bottom < GenesisGuiNextSettingsLayout.BackupExport.Top);
            Assert.True(GenesisGuiNextSettingsLayout.BackupExport.Bottom < layout.BackupStatus.Top);
        }
    }

    [Fact]
    public void YpListExpandsWithWindowHeightAndKeepsEnabledCheckboxBelow()
    {
        var heights = new List<int>();
        foreach (var size in new[] { (GenesisMainWindowLayout.MinimumClientWidth, GenesisMainWindowLayout.MinimumClientHeight), (1120, 620), (1920, 1080) })
        {
            Assert.True(GenesisMainWindowLayout.TryResolve(size.Item1, size.Item2, 96u, out _, out _, out var list, out var details));
            var layout = new GenesisGuiNextSettingsLayout(list.Width, details.Bottom - list.Top);
            var ypList = GenesisGuiNextNetworkSettingsLayout.YpList(layout);
            var ypEnabled = GenesisGuiNextNetworkSettingsLayout.Enabled(layout);
            Assert.Equal(ypList.Bottom + 8, ypEnabled.Top);
            Assert.True(ypEnabled.Bottom < layout.Card.Bottom);
            heights.Add(ypList.Height);
        }

        Assert.True(heights[0] < heights[1] && heights[1] < heights[2]);
    }

    [Theory]
    [InlineData(96u)]
    [InlineData(144u)]
    [InlineData(192u)]
    public void AppearanceCategoryControlsFitMinimumInitialAndExpandedShellsWithoutOverlap(uint dpi)
    {
        foreach (var size in new[] { (GenesisMainWindowLayout.MinimumClientWidth, GenesisMainWindowLayout.MinimumClientHeight), (1120, 620), (1920, 1080) })
        {
            int S(int value) => GenesisMainWindowLayout.Scale(value, dpi);
            Assert.True(GenesisMainWindowLayout.TryResolve(S(size.Item1), S(size.Item2), dpi, out _, out _, out var list, out var details));
            var layout = new GenesisGuiNextSettingsLayout(list.Width, details.Bottom - list.Top);
            GenesisGuiNextAppShellPlacement.WindowRectangle[] boxes =
            [
                layout.Title,
                GenesisGuiNextSettingsLayout.PlaybackTab, GenesisGuiNextSettingsLayout.RecordingTab, GenesisGuiNextSettingsLayout.NotificationsTab,
                GenesisGuiNextSettingsLayout.ConnectionTab, GenesisGuiNextSettingsLayout.YellowPagesTab, GenesisGuiNextSettingsLayout.BackupTab,
                GenesisGuiNextSettingsLayout.UpdateTab, GenesisGuiNextSettingsLayout.AppearanceTab,
                layout.CardTitle, layout.AppearanceNotice,
                GenesisGuiNextSettingsLayout.ThemeDarkChoice, GenesisGuiNextSettingsLayout.ThemeLightChoice, GenesisGuiNextSettingsLayout.ThemeSystemChoice,
                layout.AppearanceStatus, layout.Back,
            ];
            foreach (var b in boxes)
            {
                Assert.True(b.Width > 0 && b.Height > 0);
                Assert.True(S(b.Left) >= S(16) && S(b.Right) <= S(layout.Width - 16));
                Assert.True(S(b.Top) >= 0 && S(b.Bottom) <= S(layout.Height));
            }
            for (var i = 0; i < boxes.Length; i++)
                for (var j = i + 1; j < boxes.Length; j++)
                {
                    var a = boxes[i];
                    var b = boxes[j];
                    Assert.False(S(a.Left) < S(b.Right) && S(b.Left) < S(a.Right) && S(a.Top) < S(b.Bottom) && S(b.Top) < S(a.Bottom));
                }
            Assert.True(layout.Card.Top < layout.CardTitle.Top && layout.AppearanceStatus.Bottom < layout.Card.Bottom);
        }
    }

    [Theory]
    [InlineData(96u)]
    [InlineData(120u)]
    [InlineData(144u)]
    [InlineData(192u)]
    public void AllSettingsInputBoxesShareUnifiedHeightWithoutOverflow(uint dpi)
    {
        const int expectedHeight = GenesisGuiNextSettingsLayout.InputHeight;
        Assert.Equal(24, expectedHeight);

        foreach (var size in new[] { (GenesisMainWindowLayout.MinimumClientWidth, GenesisMainWindowLayout.MinimumClientHeight), (1120, 620), (1920, 1080) })
        {
            Assert.True(GenesisMainWindowLayout.TryResolve(
                GenesisMainWindowLayout.Scale(size.Item1, dpi),
                GenesisMainWindowLayout.Scale(size.Item2, dpi),
                dpi,
                out _,
                out _,
                out var list,
                out var details));
            var layout = new GenesisGuiNextSettingsLayout(list.Width, details.Bottom - list.Top);
            var network = new GenesisGuiNextNetworkSettingsLayout(layout.Width);

            var playbackPath = layout.PathInput(playback: true);
            var playbackArgs = layout.ExternalPlayerArgsInput;
            var recordingPath = layout.PathInput(playback: false);
            var retentionInput = GenesisGuiNextSettingsLayout.TimeshiftRetentionInput;
            var maxGbInput = GenesisGuiNextSettingsLayout.TimeshiftMaxGbInput;
            var soundPath = layout.NotificationSoundPath;

            Assert.Equal(expectedHeight, playbackPath.Height);
            Assert.Equal(expectedHeight, playbackArgs.Height);
            Assert.Equal(expectedHeight, recordingPath.Height);
            Assert.Equal(expectedHeight, retentionInput.Height);
            Assert.Equal(expectedHeight, maxGbInput.Height);
            Assert.Equal(expectedHeight, soundPath.Height);
            for (var i = 0; i < 5; i++)
            {
                Assert.Equal(expectedHeight, network.YpInput(i).Height);
            }

            // パス入力欄の右端と「参照…」ボタンの高さを揃える。
            Assert.Equal(playbackPath.Right, recordingPath.Right);
            Assert.Equal(playbackPath.Right, soundPath.Right);
            Assert.Equal(playbackPath.Height, layout.Browse(true).Height);
            Assert.Equal(recordingPath.Height, layout.Browse(false).Height);
            Assert.Equal(soundPath.Height, layout.NotificationSoundBrowse.Height);
            Assert.True(soundPath.Right < layout.NotificationSoundBrowse.Left);

            // 録画タブは ±1px の枠線ペイント込みでも重なり・はみ出しがないこと。
            Assert.True(recordingPath.Bottom + 1 < retentionInput.Top - 1);
            Assert.True(retentionInput.Bottom + 1 < GenesisGuiNextSettingsLayout.AutoRemuxToMp4Check.Top);
            Assert.True(maxGbInput.Bottom + 1 < GenesisGuiNextSettingsLayout.AutoRemuxToMp4Check.Top);
            Assert.True(layout.PathStatus(playback: false).Bottom < layout.Card.Bottom);
        }
    }
}
