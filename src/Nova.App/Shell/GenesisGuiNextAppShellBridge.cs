using System.Collections.Concurrent;
using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

internal sealed partial class GenesisGuiNextAppShellBridge : IAsyncDisposable
{
    internal const int FavoriteButtonWidth = 132;
    internal const int FavoriteButtonGap = 8;
    internal const int RefreshButtonWidth = 72;
    internal const int RefreshButtonGap = 8;
    internal const int MinimumStatusTextWidth = 300;
    private const int NavigationControlIdBase = 1100;
    private const int RelayTreeNavigationControlId = 1142;
    internal static int NavigationControlIdFor(int index) =>
        index == (int)GenesisGuiNextTab.RelayTree ? RelayTreeNavigationControlId :
        index == (int)GenesisGuiNextTab.Ng ? NgNavigationControlId :
        index == (int)GenesisGuiNextTab.Filters ? FiltersNavigationControlId :
        NavigationControlIdBase + index;
    internal static int NavigationIndexFor(int id) =>
        id == RelayTreeNavigationControlId ? (int)GenesisGuiNextTab.RelayTree :
        id == NgNavigationControlId ? (int)GenesisGuiNextTab.Ng :
        id == FiltersNavigationControlId ? (int)GenesisGuiNextTab.Filters :
        id >= NavigationControlIdBase && id < NavigationControlIdBase + 10 ? id - NavigationControlIdBase : -1;
    private const int FavoriteControlId = 1110;
    internal const int RefreshControlId = 1111;
    internal const int PlayControlId = 1112;
    internal const int StopControlId = 1113;
    private const int DetailsCopyControlId = 1114;
    private const int DetailsRecordControlId = 1115;
    private const int DetailsStopRecordingControlId = 1116;
    private const int DetailsRecordingStatusControlId = 1117;
    private const int ActiveRecordingsModeControlId = 1118;
    private const int RecordingRulesModeControlId = 1119;
    private const int CreateRuleControlId = 1120;
    private const int EditRuleControlId = 1121;
    private const int ToggleRuleControlId = 1122;
    private const int DeleteRuleControlId = 1123;
    private const int MoveRuleUpControlId = 1124;
    private const int MoveRuleDownControlId = 1125;
    private const int RecordingLibraryModeControlId = 1126;
    private const int RecordingLibraryRefreshControlId = 1127;
    internal const int RecordingHistoryModeControlId = 1128;
    internal const int RecordingHistoryRefreshControlId = 1129;
    internal const int RecordingHistoryDetailsControlId = 1130;
    internal const int RelayStartControlId = 1131;
    internal const int RelayStopControlId = 1132;
    internal const int RelayStatusControlId = 1133;
    internal const int PublishingStartControlId = 1134;
    internal const int PublishingInterruptControlId = 1135;
    internal const int PublishingFinishControlId = 1136;
    internal const int RelayControlsTop = 148;
    internal const int RelayStatusTop = 180;
    internal static int RelayStatusWidth(int paneWidth) => Math.Max(1, paneWidth - 24);
    internal const uint RecordingHistoryDetailsStyle = 0x0800 | 0x0004 | 0x0040 | 0x0080 | 0x00200000 | 0x00100000;
    internal static (int Top, int Height) HistoryDetailsLayout => (40, 70);
    internal const int DetailsCopyButtonWidth = 112;
    internal const int DetailsCopyButtonHeight = 28;
    internal const int DetailsRecordButtonWidth = 68;
    internal const int DetailsStopRecordingButtonWidth = 82;
    internal const int DetailsTimeshiftButtonWidth = 108;
    internal const int DetailsRecordingButtonGap = 6;
    private const int RecordingModeButtonWidth = 78;
    private const int RecordingModeButtonGap = 6;
    internal const int ShowWindowHide = 0;
    internal const int ShowWindowShowNoActivate = 4;
    private const int NavigationItemTop = 8;
    private const int NavigationItemHeight = 36;
    private const int NavigationItemCount = 10;
    private const int PlaybackButtonHorizontalInset = 6;
    private const int PlaybackButtonGap = 8;
    private const int PlaybackButtonHeight = 30;
    private const int PlaybackButtonBottomInset = 10;
    private const int MinimumPlaybackButtonTop =
        NavigationItemTop + (NavigationItemCount * NavigationItemHeight) + 8;
    internal const int MinimumSidebarHeight = MinimumPlaybackButtonTop + PlaybackButtonHeight + PlaybackButtonBottomInset;
    internal const int ButtonStyleOwnerDraw = 0x0000000B;
    internal const uint WindowStyleChild = 0x40000000;
    internal const uint WindowStyleVisible = 0x10000000;
    internal const uint WindowStyleTabStop = 0x00010000;
    internal const uint WindowStyleClipSiblings = 0x04000000;
    internal const uint WindowStyleClipChildren = 0x02000000;
    internal const uint StaticStyleNoPrefix = 0x00000080;
    internal const uint StaticStyleOwnerDraw = 0x0000000D;
    internal const uint WindowMessageCommand = 0x0111;
    internal const uint WindowMessageNcDestroy = 0x0082;
    internal const uint WindowMessagePaint = 0x000F;
    internal const uint WindowMessageDrawItem = 0x002B;
    internal const uint WindowMessageNotify = 0x004E;
    internal const uint WindowMessageControlColorEdit = 0x0133;
    internal const uint WindowMessageControlColorListBox = 0x0134;
    internal const uint WindowMessageControlColorStatic = 0x0138;
    private const uint WindowMessageApplication = 0x8000;
    private const uint WindowMessageSynchronizeSelection = WindowMessageApplication + 0x716;
    private const uint WindowMessagePublishingDispatch = WindowMessageApplication + 0x717;
    internal const uint WindowMessageSynchronizeYellowPageFilter = WindowMessageApplication + 0x719;
    internal const int ButtonNotificationClicked = 0;
    internal const int NotifyCustomDraw = -12;
    private const uint CustomDrawStagePrePaint = 0x00000001;
    private const uint CustomDrawStageItemPrePaint = 0x00010001;
    private const uint CustomDrawStageItemPostPaint = 0x00010002;
    private const uint CustomDrawStateSelected = 0x0001;
    private const int CustomDrawNotifyPostPaint = 0x0010;
    private const int CustomDrawNotifyItemDraw = 0x0020;
    private const uint ListViewMessageFirst = 0x1000;
    private const uint ListViewMessageSetBackgroundColor = ListViewMessageFirst + 1;
    internal const uint ListViewMessageGetNextItem = ListViewMessageFirst + 12;
    private const uint ListViewMessageGetItemRectangle = ListViewMessageFirst + 14;
    private const uint ListViewMessageSetTextColor = ListViewMessageFirst + 36;
    private const uint ListViewMessageSetTextBackgroundColor = ListViewMessageFirst + 38;
    internal const int ListViewNextItemSelected = 0x0002;
    private const uint WindowMessageLeftButtonDown = 0x0201;
    private const uint WindowMessageLeftButtonUp = 0x0202;
    private const uint WindowMessageRightButtonDown = 0x0204;
    private const uint WindowMessageRightButtonUp = 0x0205;
    private const uint WindowMessageKeyDown = 0x0100;
    private const uint WindowMessageKeyUp = 0x0101;
    private const uint WindowMessageListViewSetItemState = ListViewMessageFirst + 43;
    // Win32 COLORREF stores channels in BGR order.
    internal static int BackgroundColor => GenesisGuiNextDesign.WindowBackgroundFallback;
    internal static int UnselectedColor => GenesisGuiNextDesign.WindowBackgroundFallback;
    internal static int SelectedColor => GenesisGuiNextDesign.Selected;
    internal static int AccentColor => GenesisGuiNextDesign.Accent;
    internal static int TextColor => GenesisGuiNextDesign.Text;
    internal static int DisabledTextColor => GenesisGuiNextDesign.DisabledText;
    internal const int TransparentBackgroundMode = 1;
    internal const uint DrawTextSingleLine = 0x0020;
    internal const uint DrawTextVerticalCenter = 0x0004;
    internal const uint DrawTextNoPrefix = 0x0800;
    internal const uint DrawItemDisabled = 0x0004;
    internal const uint DrawItemFocused = 0x0010;
    private const uint DrawItemTypeButton = 4;
    private const uint DrawItemTypeStatic = 5; // ODT_STATIC in WinUser.h (ODT_LISTBOX is 2).
    private const nuint ListViewSubclassIdentifier = 0x7144231;
    private const int AccentWidth = 5;
    private static int PlaybackAccentColor => GenesisGuiNextDesign.PrimaryButton;
    private static int StopAccentColor => GenesisGuiNextDesign.Recording;
    private static int RecordingAccentColor => GenesisGuiNextDesign.Recording;
    internal static int WarningTextColor => GenesisGuiNextDesign.Warning;
    private static readonly ConcurrentDictionary<nint, AppShellState> StatesByContainer = new();
    private static readonly ConcurrentDictionary<nint, AppShellState> StatesByListView = new();
    private static readonly Win32WindowProcedure WindowProcedureDelegate = ProcessWindowMessage;
    private static readonly Win32SubclassProcedure ListViewSubclassProcedureDelegate =
        ProcessListViewMessage;
    private readonly nint _listView;
    private readonly GenesisGuiNextAppShellPlacement.WindowRectangle _listRectangle;
    private readonly LegacyControlVisibility[] _legacyControls;
    private readonly nint _sidebar;
    private readonly nint _statusBar;
    private readonly nint _detailsPane;
    private readonly int _detailsTextWidth;
    private readonly GenesisChannelSearchBoxBridge _searchBox;
    private readonly string _className;
    private readonly nint _instance;
    private readonly nint _backgroundBrush;
    private int _disposed;

    internal static bool IsOwnerDrawButton(uint controlType) =>
        controlType == DrawItemTypeButton;

    internal static bool IsOwnerDrawStatic(uint controlType) =>
        controlType == DrawItemTypeStatic;

    internal static bool UsesModernDetailsStaticPanelBrush(
        bool isModern,
        bool usesChannelCard,
        bool usesRecordingPanel,
        bool usesPublishingPanel) =>
        isModern && (usesChannelCard || usesRecordingPanel || usesPublishingPanel);

    internal static bool IsRecordingStatusDraw(uint controlType, uint controlId) =>
        IsOwnerDrawStatic(controlType) && controlId == DetailsRecordingStatusControlId;

    internal static bool IsRecordingStatusVisible(bool isRulesPage) => !isRulesPage;

    internal static bool IsHistoryNavigationCommand(int id) =>
        NavigationIndexFor(id) >= 0 ||
        id is RefreshControlId or ActiveRecordingsModeControlId or RecordingRulesModeControlId or
            RecordingLibraryModeControlId or RecordingHistoryModeControlId or RecordingHistoryRefreshControlId;

    internal static bool IsPublishingNavigationCommand(int id) =>
        NavigationIndexFor(id) >= 0 ||
        id == RefreshControlId;

    internal static (int Top, int Height) RecordingStatusLayout(bool recordingPage, bool libraryPage) =>
        libraryPage ? (114, 32) : recordingPage ? (132, 14) : (122, 18);

    internal static string RecordingStatusText(bool libraryPage, string libraryText, string recordingText) =>
        libraryPage ? libraryText : recordingText;

    private GenesisGuiNextAppShellBridge(
        nint listView,
        GenesisGuiNextAppShellPlacement.WindowRectangle listRectangle,
        LegacyControlVisibility[] legacyControls,
        nint sidebar,
        nint statusBar,
        nint detailsPane,
        int detailsTextWidth,
        GenesisChannelSearchBoxBridge searchBox,
        string className,
        nint instance,
        nint backgroundBrush)
    {
        _listView = listView;
        _listRectangle = listRectangle;
        _legacyControls = legacyControls;
        _sidebar = sidebar;
        _statusBar = statusBar;
        _detailsPane = detailsPane;
        _detailsTextWidth = detailsTextWidth;
        _searchBox = searchBox;
        _className = className;
        _instance = instance;
        _backgroundBrush = backgroundBrush;
    }

    internal static bool TryResolveSelectedRowAccent(
        bool selected,
        int left,
        int top,
        int right,
        int bottom,
        out GenesisGuiNextListViewAccentRectangle accent)
    {
        if (!selected || right <= left || bottom <= top)
        {
            accent = default;
            return false;
        }

        accent = new(
            left,
            top,
            Math.Min(right, left + AccentWidth),
            bottom);
        return true;
    }

    internal static bool TryResolvePlaybackButtonLayout(
        int sidebarWidth,
        int sidebarHeight,
        out int playLeft,
        out int stopLeft,
        out int top,
        out int buttonWidth,
        out int buttonHeight)
    {
        playLeft = PlaybackButtonHorizontalInset;
        buttonWidth = (sidebarWidth - (PlaybackButtonHorizontalInset * 2) -
            PlaybackButtonGap) / 2;
        stopLeft = playLeft + buttonWidth + PlaybackButtonGap;
        top = sidebarHeight - PlaybackButtonBottomInset - PlaybackButtonHeight;
        buttonHeight = PlaybackButtonHeight;
        if (buttonWidth < 48 || top < MinimumPlaybackButtonTop)
        {
            playLeft = 0;
            stopLeft = 0;
            top = 0;
            buttonWidth = 0;
            buttonHeight = 0;
            return false;
        }

        return true;
    }

    internal static void ApplyListViewColors(nint listView)
    {
        GenesisWin32ScrollBarTheme.ApplyListViewTheme(listView);
        _ = SendMessageW(
            listView,
            ListViewMessageSetBackgroundColor,
            0,
            (nint)GenesisGuiNextDesign.List);
        _ = SendMessageW(
            listView,
            ListViewMessageSetTextBackgroundColor,
            0,
            (nint)GenesisGuiNextDesign.List);
        _ = SendMessageW(
            listView,
            ListViewMessageSetTextColor,
            0,
            (nint)TextColor);
        _ = InvalidateRect(listView, 0, true);
    }

    internal readonly record struct LegacyControlVisibility(
        nint Window,
        bool WasVisible);

    internal void HideLegacyControls()
    {
        foreach (var control in _legacyControls)
        {
            if (control.Window != 0 && IsWindow(control.Window))
            {
                _ = ShowWindow(control.Window, ShowWindowHide);
            }
        }
    }

    private void RestoreLegacyControls()
    {
        foreach (var control in _legacyControls)
        {
            if (control.Window != 0 && IsWindow(control.Window))
            {
                _ = ShowWindow(
                    control.Window,
                    control.WasVisible ? ShowWindowShowNoActivate : ShowWindowHide);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            if (StatesByContainer.TryRemove(_sidebar, out var state))
            {
                state.Detach();
                state.Settings.Destroy();
                await state.DrainAutomaticCommandsAsync().ConfigureAwait(false);
            }

            _ = StatesByContainer.TryRemove(_statusBar, out _);
            _ = StatesByContainer.TryRemove(_detailsPane, out _);
            _ = StatesByListView.TryRemove(_listView, out _);
            if (_listView != 0 && IsWindow(_listView))
            {
                _ = RemoveWindowSubclass(
                    _listView,
                    ListViewSubclassProcedureDelegate,
                    ListViewSubclassIdentifier);
            }

            await _searchBox.DisposeAsync().ConfigureAwait(false);
            DestroyWindowIfPresent(_detailsPane);
            DestroyWindowIfPresent(_statusBar);
            DestroyWindowIfPresent(_sidebar);
            _ = UnregisterClassW(_className, _instance);
            _ = DeleteObject(_backgroundBrush);
            RestoreLegacyControls();
            if (_listView != 0 && IsWindow(_listView))
            {
                _ = MoveWindow(
                    _listView,
                    _listRectangle.Left,
                    _listRectangle.Top,
                    _listRectangle.Width,
                    _listRectangle.Height,
                    true);
            }
        }

    }

    internal static bool TryResolveControlLayout(
        int totalWidth,
        out int statusTextWidth,
        out int searchLeft,
        out int searchWidth,
        out int refreshButtonLeft,
        out int favoriteButtonLeft) =>
        GenesisGuiNextTopBarLayout.TryResolve(totalWidth, out statusTextWidth, out searchLeft,
            out searchWidth, out refreshButtonLeft, out favoriteButtonLeft);

    internal static void SynchronizeRenderedList(nint listView,
        IReadOnlyList<GenesisNativeListColumnPresentation>? columns, IReadOnlyList<string[]> values)
    {
        if (!StatesByListView.TryGetValue(listView, out var state)) return;
        state.UpdateListPaintData(columns, values);
        if (state.IsActiveRecordingsPage())
            state.SynchronizeNativeSelection();
    }

    internal static string? ResolveRecordingCompletionMessage(
        GenesisGuiNextTab selectedTab,
        GenesisGuiNextRecordingPageMode pageMode,
        GenesisGuiNextNativeTabRow? row,
        string commandMessage) =>
        selectedTab == GenesisGuiNextTab.Recording &&
        pageMode == GenesisGuiNextRecordingPageMode.ActiveRecordings &&
        row is null
            ? commandMessage
            : null;

    internal static bool TryFocusSearchForOwner(nint owner) =>
        StatesByOwner.TryGetValue(owner, out var state) && state.FocusSearch();

    internal static bool TryEditChannelFilterForListView(nint listView, Guid filterId) =>
        StatesByListView.TryGetValue(listView, out var state) && state.EditChannelFilter(filterId);

    internal static bool TryCreateFilterFromChannelForListView(nint listView, GenesisChannelItem channel, bool asNg = false) =>
        StatesByListView.TryGetValue(listView, out var state) && state.CreateFilterFromChannel(channel, asNg);

    private static string AccessibleListTitle(GenesisGuiNextTab tab) =>
        tab switch
        {
            GenesisGuiNextTab.New => "新着チャンネル一覧",
            GenesisGuiNextTab.Favorites => "お気に入りチャンネル一覧",
            GenesisGuiNextTab.Ng => "NGチャンネル一覧",
            GenesisGuiNextTab.Filters => "チャンネルフィルタ一覧",
            GenesisGuiNextTab.Playing => "再生中チャンネル一覧",
            GenesisGuiNextTab.Recording => "録画一覧",
            GenesisGuiNextTab.Publishing => "配信設定",
            GenesisGuiNextTab.Logs => "ログ一覧",
            GenesisGuiNextTab.RelayTree => "リレーツリー",
            _ => "チャンネル一覧",
        };

    internal static bool RequiresFavoriteButtonSynchronization(uint message) =>
        message == WindowMessageLeftButtonDown ||
        message == WindowMessageLeftButtonUp ||
        message == WindowMessageRightButtonDown ||
        message == WindowMessageRightButtonUp ||
        message == WindowMessageKeyDown ||
        message == WindowMessageKeyUp ||
        message == WindowMessageListViewSetItemState;
}
