namespace PeerCast.Nova.App.Tests;

public sealed class GenesisTextHoverTooltipTests
{
    [Fact]
    public void IsChannelListHoverColumnAllowsOnlyNameAndDetailsOnChannelColumns()
    {
        var channelColumns = GenesisGuiNextRecordingListPresentation.Columns(
            GenesisGuiNextTab.Channels,
            GenesisGuiNextRecordingPageMode.ActiveRecordings);
        var logColumns = GenesisGuiNextRecordingListPresentation.Columns(
            GenesisGuiNextTab.Logs,
            GenesisGuiNextRecordingPageMode.ActiveRecordings);
        var filterColumns = GenesisGuiNextRecordingListPresentation.Columns(
            GenesisGuiNextTab.Filters,
            GenesisGuiNextRecordingPageMode.ActiveRecordings);

        Assert.True(GenesisTextHoverTooltipPolicy.IsChannelListHoverColumn(channelColumns, 0));
        Assert.True(GenesisTextHoverTooltipPolicy.IsChannelListHoverColumn(channelColumns, 1));
        Assert.False(GenesisTextHoverTooltipPolicy.IsChannelListHoverColumn(channelColumns, 2));
        Assert.False(GenesisTextHoverTooltipPolicy.IsChannelListHoverColumn(channelColumns, 6));
        Assert.False(GenesisTextHoverTooltipPolicy.IsChannelListHoverColumn(channelColumns, -1));

        Assert.False(GenesisTextHoverTooltipPolicy.IsChannelListHoverColumn(logColumns, 0));
        Assert.False(GenesisTextHoverTooltipPolicy.IsChannelListHoverColumn(logColumns, 1));
        Assert.False(GenesisTextHoverTooltipPolicy.IsChannelListHoverColumn(filterColumns, 1));
        Assert.False(GenesisTextHoverTooltipPolicy.IsChannelListHoverColumn(null, 0));
    }

    [Theory]
    [InlineData(120, 120, false, false)]
    [InlineData(80, 120, false, false)]
    [InlineData(121, 120, false, true)]
    [InlineData(50, 0, false, true)]
    [InlineData(50, -10, false, true)]
    [InlineData(50, 120, true, true)]
    public void IsSingleLineTruncatedDetectsOverflowAndStartClip(
        int measuredWidth,
        int availableWidth,
        bool clippedAtStart,
        bool expected)
    {
        Assert.Equal(
            expected,
            GenesisTextHoverTooltipPolicy.IsSingleLineTruncated(measuredWidth, availableWidth, clippedAtStart));
    }

    [Theory]
    [InlineData(100, 32, 120, 36, false)]
    [InlineData(120, 36, 120, 36, false)]
    [InlineData(100, 37, 120, 36, true)]
    [InlineData(121, 20, 120, 36, true)]
    [InlineData(50, 16, 0, 36, true)]
    [InlineData(50, 16, 120, 0, true)]
    public void IsWrappedTextTruncatedDetectsWidthAndHeightOverflow(
        int measuredWidth,
        int measuredHeight,
        int availableWidth,
        int availableHeight,
        bool expected)
    {
        Assert.Equal(
            expected,
            GenesisTextHoverTooltipPolicy.IsWrappedTextTruncated(
                measuredWidth,
                measuredHeight,
                availableWidth,
                availableHeight));
    }

    [Fact]
    public void CalculatePlacementPlacesBelowCursorWhenRoomExists()
    {
        var workArea = new Win32NativeMethods.Win32Rect { Left = 0, Top = 0, Right = 1920, Bottom = 1040 };
        var bounds = GenesisTextHoverTooltipPolicy.CalculatePlacement(
            cursorX: 300,
            cursorY: 200,
            contentWidth: 200,
            contentHeight: 40,
            paddingX: 10,
            paddingY: 7,
            offsetY: 20,
            gapAbove: 8,
            maxWidth: 480,
            maxHeight: 320,
            workArea: workArea);

        Assert.Equal(300, bounds.Left);
        Assert.Equal(220, bounds.Top);
        Assert.Equal(220, bounds.Width);
        Assert.Equal(54, bounds.Height);
    }

    [Fact]
    public void CalculatePlacementFlipsAboveCursorWhenBottomOverflowed()
    {
        var workArea = new Win32NativeMethods.Win32Rect { Left = 0, Top = 0, Right = 1920, Bottom = 1040 };
        var bounds = GenesisTextHoverTooltipPolicy.CalculatePlacement(
            cursorX: 300,
            cursorY: 1010,
            contentWidth: 200,
            contentHeight: 40,
            paddingX: 10,
            paddingY: 7,
            offsetY: 20,
            gapAbove: 8,
            maxWidth: 480,
            maxHeight: 320,
            workArea: workArea);

        Assert.Equal(300, bounds.Left);
        Assert.Equal(1010 - 8 - 54, bounds.Top);
        Assert.True(bounds.Bottom <= workArea.Bottom);
    }

    [Fact]
    public void CalculatePlacementClampsBoundsAndMaxDimensionsWithinNegativeMultiMonitorWorkArea()
    {
        var workArea = new Win32NativeMethods.Win32Rect { Left = -1920, Top = -200, Right = 0, Bottom = 880 };
        var bounds = GenesisTextHoverTooltipPolicy.CalculatePlacement(
            cursorX: -40,
            cursorY: 860,
            contentWidth: 1000,
            contentHeight: 800,
            paddingX: 10,
            paddingY: 7,
            offsetY: 20,
            gapAbove: 8,
            maxWidth: 480,
            maxHeight: 320,
            workArea: workArea);

        Assert.Equal(480, bounds.Width);
        Assert.Equal(320, bounds.Height);
        Assert.Equal(-480, bounds.Left);
        Assert.True(bounds.Left >= workArea.Left);
        Assert.True(bounds.Right <= workArea.Right);
        Assert.True(bounds.Top >= workArea.Top);
        Assert.True(bounds.Bottom <= workArea.Bottom);
    }

    [Fact]
    public void StateMachineHandlesScheduleReuseQuickSwitchAndHide()
    {
        var machine = new GenesisTextHoverStateMachine();
        var cellA = new GenesisTextHoverTargetKey(GenesisTextHoverTargetKind.ListCell, Row: 0, SubItem: 0);
        var cellB = new GenesisTextHoverTargetKey(GenesisTextHoverTargetKind.ListCell, Row: 1, SubItem: 1);

        // 初回ホバーは 350ms 遅延でスケジュールされる
        var first = machine.UpdateHover(cellA, "長いチャンネル名", 100, 200);
        Assert.Equal(GenesisTextHoverActionKind.Schedule, first.Kind);
        Assert.Equal(GenesisTextHoverTooltipPolicy.InitialDelayMilliseconds, first.DelayMilliseconds);
        Assert.True(machine.HasPending);
        Assert.True(machine.MatchesTargetAndText(cellA, "長いチャンネル名"));

        // 待機中に同一キーでカーソル座標が動いた場合は再スケジュールせず座標のみ更新
        var movedWhilePending = machine.UpdateHover(cellA, "長いチャンネル名", 115, 210);
        Assert.Equal(GenesisTextHoverActionKind.None, movedWhilePending.Kind);

        Assert.True(machine.TryConsumePending(out var consumedKey, out var consumedText, out var x, out var y));
        Assert.Equal(cellA, consumedKey);
        Assert.Equal("長いチャンネル名", consumedText);
        Assert.Equal(115, x);
        Assert.Equal(210, y);
        Assert.True(machine.IsVisible);

        // 表示中に同一キー・同一テキストへホバー継続しても再表示しない
        var sameWhileVisible = machine.UpdateHover(cellA, "長いチャンネル名", 120, 215);
        Assert.Equal(GenesisTextHoverActionKind.None, sameWhileVisible.Kind);

        // 表示中に別セルへ移動すると 80ms の高速切替でスケジュールされる
        var quickSwitch = machine.UpdateHover(cellB, "とても長い詳細テキスト", 150, 240);
        Assert.Equal(GenesisTextHoverActionKind.Schedule, quickSwitch.Kind);
        Assert.Equal(GenesisTextHoverTooltipPolicy.QuickSwitchDelayMilliseconds, quickSwitch.DelayMilliseconds);

        // 空文字や None へ移ると非表示になる
        var hide = machine.UpdateHover(GenesisTextHoverTargetKey.None, string.Empty, 0, 0);
        Assert.Equal(GenesisTextHoverActionKind.Hide, hide.Kind);
        Assert.False(machine.IsVisible);
        Assert.False(machine.HasPending);
    }
}
