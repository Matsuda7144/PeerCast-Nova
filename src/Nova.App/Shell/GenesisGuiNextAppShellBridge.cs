using System.Collections.Concurrent;
using System.Runtime.InteropServices;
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
    internal const int BackgroundColor = 0x00412917;
    internal const int UnselectedColor = 0x00412917;
    internal const int SelectedColor = 0x006A4629;
    internal const int AccentColor = 0xFF8C3A;
    internal const int TextColor = 0x00F7F4F2;
    internal const int DisabledTextColor = 0x009D9188;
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
    private const int PlaybackAccentColor = 0x00B87832;
    private const int StopAccentColor = 0x003C43D8;
    private const int RecordingAccentColor = 0x000030E0;
    internal const int WarningTextColor = 0x000055FF;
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

    internal static void ApplyListViewColors(nint listView, bool modernAppearance = false)
    {
        GenesisWin32ScrollBarTheme.ApplyListViewTheme(listView, modernAppearance);
        _ = SendMessageW(
            listView,
            ListViewMessageSetBackgroundColor,
            0,
            (nint)(modernAppearance ? GenesisGuiNextDesign.List : BackgroundColor));
        _ = SendMessageW(
            listView,
            ListViewMessageSetTextBackgroundColor,
            0,
            (nint)(modernAppearance ? GenesisGuiNextDesign.List : UnselectedColor));
        _ = SendMessageW(
            listView,
            ListViewMessageSetTextColor,
            0,
            (nint)TextColor);
        _ = InvalidateRect(listView, 0, true);
    }

    public static GenesisGuiNextAppShellBridge? TryCreate(
        nint owner,
        nint parent,
        nint listView,
        GenesisGuiNextAppShellPlacement.WindowRectangle listRectangle,
        GenesisGuiNextAppShellPlacement.WindowRectangle sidebarRectangle,
        GenesisGuiNextAppShellPlacement.WindowRectangle statusRectangle,
        GenesisGuiNextAppShellPlacement.WindowRectangle detailsRectangle,
        GenesisGuiNextTabsViewModel tabs,
        GenesisMainViewModel viewModel,
        GenesisMainWindowInteraction interaction,
        LegacyControlVisibility[] legacyControls)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(interaction);
        ArgumentNullException.ThrowIfNull(legacyControls);
        var instance = GetModuleHandleW(null);
        if (parent == 0 ||
            listView == 0 ||
            instance == 0 ||
            !TryResolvePlaybackButtonLayout(
                sidebarRectangle.Width,
                sidebarRectangle.Height,
                out var playButtonLeft,
                out var stopButtonLeft,
                out var playbackButtonTop,
                out var playbackButtonWidth,
                out var playbackButtonHeight) ||
            !TryResolveControlLayout(
                statusRectangle.Width,
                out var statusTextWidth,
                out var searchLeft,
                out var searchWidth,
                out var refreshButtonLeft,
                out var favoriteButtonLeft, viewModel.UsesModernAppearance))
        {
            return null;
        }

        var className = $"PeerCastNovaGenesisShell-{Guid.NewGuid():N}";
        var backgroundBrush = CreateSolidBrush((uint)BackgroundColor);
        if (backgroundBrush == 0)
        {
            return null;
        }

        var windowClass = new Win32WindowClassEx
        {
            Size = (uint)Marshal.SizeOf<Win32WindowClassEx>(),
            WindowProcedure = Marshal.GetFunctionPointerForDelegate(WindowProcedureDelegate),
            Instance = instance,
            BackgroundBrush = backgroundBrush,
            ClassName = className,
        };
        if (RegisterClassExW(ref windowClass) == 0)
        {
            _ = DeleteObject(backgroundBrush);
            return null;
        }

        var sidebar = CreateWindowExW(
            0,
            className,
            string.Empty,
            WindowStyleChild | WindowStyleVisible | WindowStyleClipChildren | WindowStyleClipSiblings,
            sidebarRectangle.Left,
            sidebarRectangle.Top,
            sidebarRectangle.Width,
            sidebarRectangle.Height,
            parent,
            0,
            instance,
            0);
        var statusBar = CreateWindowExW(
            0,
            className,
            string.Empty,
            WindowStyleChild | WindowStyleVisible | WindowStyleClipChildren | WindowStyleClipSiblings,
            statusRectangle.Left,
            statusRectangle.Top,
            statusRectangle.Width,
            statusRectangle.Height,
            parent,
            0,
            instance,
            0);
        var detailsPane = CreateWindowExW(
            0,
            className,
            string.Empty,
            WindowStyleChild | WindowStyleVisible | WindowStyleClipChildren | WindowStyleClipSiblings,
            detailsRectangle.Left,
            detailsRectangle.Top,
            detailsRectangle.Width,
            detailsRectangle.Height,
            parent,
            0,
            instance,
            0);
        if (sidebar == 0 || statusBar == 0 || detailsPane == 0)
        {
            DestroyWindowIfPresent(detailsPane);
            DestroyWindowIfPresent(statusBar);
            DestroyWindowIfPresent(sidebar);
            _ = UnregisterClassW(className, instance);
            _ = DeleteObject(backgroundBrush);
            return null;
        }

        var navigationEntries = GenesisGuiNextNavigationPresentation.NavigationEntriesFor(viewModel.UsesModernAppearance);
        var navigationRowHeight = GenesisGuiNextNavigationPresentation.RowHeight(viewModel.UsesModernAppearance);
        var navigationButtons = new nint[navigationEntries.Count];
        for (var index = 0; index < navigationButtons.Length; index++)
        {
            var entry = navigationEntries[index];
            navigationButtons[index] = CreateWindowExW(
                0,
                "BUTTON",
                entry.Label,
                WindowStyleChild |
                    WindowStyleVisible |
                    WindowStyleTabStop |
                    ButtonStyleOwnerDraw,
                0,
                NavigationItemTop + GenesisGuiNextNavigationPresentation.Row(entry.TabIndex, viewModel.UsesModernAppearance) * navigationRowHeight,
                sidebarRectangle.Width,
                navigationRowHeight - 2,
                sidebar,
                (nint)NavigationControlIdFor(entry.TabIndex),
                instance,
                0);
            if (navigationButtons[index] == 0)
            {
                DestroyWindowIfPresent(detailsPane);
                DestroyWindowIfPresent(statusBar);
                DestroyWindowIfPresent(sidebar);
                _ = UnregisterClassW(className, instance);
                _ = DeleteObject(backgroundBrush);
                return null;
            }

            ApplyDefaultFont(navigationButtons[index]);
            _ = EnableWindow(
                navigationButtons[index],
                GenesisGuiNextNavigationPresentation.IsImplemented(entry.TabIndex));
        }

        var playButton = CreatePlaybackButton(
            "再生",
            sidebar,
            PlayControlId,
            playButtonLeft,
            playbackButtonTop,
            playbackButtonWidth,
            playbackButtonHeight,
            instance);
        var stopButton = CreatePlaybackButton(
            "停止",
            sidebar,
            StopControlId,
            stopButtonLeft,
            playbackButtonTop,
            playbackButtonWidth,
            playbackButtonHeight,
            instance);
        if (playButton == 0 || stopButton == 0)
        {
            DestroyWindowIfPresent(detailsPane);
            DestroyWindowIfPresent(statusBar);
            DestroyWindowIfPresent(sidebar);
            _ = UnregisterClassW(className, instance);
            _ = DeleteObject(backgroundBrush);
            return null;
        }

        var statusLabel = CreateWindowExW(
            0,
            "STATIC",
            GenesisGuiNextTopStatusPresentation.FormatUnavailable(),
            WindowStyleChild | WindowStyleVisible | 0x0100, // SS_NOTIFY: Port セルクリックでポート確認を実行するため通知を有効化する。
            8,
            0,
            statusTextWidth,
            statusRectangle.Height,
            statusBar,
            0,
            instance,
            0);
        var searchBox = statusLabel == 0
            ? null
            : GenesisChannelSearchBoxBridge.TryCreate(
                statusBar,
                searchLeft,
                searchWidth,
                statusRectangle.Height,
                tabs, viewModel.UsesModernAppearance);
        var favoriteButton = CreateWindowExW(
            0,
            "BUTTON",
            "Add Favorite",
            WindowStyleChild | WindowStyleVisible | WindowStyleTabStop |
                (viewModel.UsesModernAppearance ? ButtonStyleOwnerDraw : 0u),
            favoriteButtonLeft,
            2,
            FavoriteButtonWidth,
            Math.Max(1, statusRectangle.Height - 4),
            statusBar,
            (nint)FavoriteControlId,
            instance,
            0);
        var refreshButton = CreateWindowExW(
            0,
            "BUTTON",
            "更新",
            WindowStyleChild |
                WindowStyleVisible |
                WindowStyleTabStop |
                ButtonStyleOwnerDraw,
            refreshButtonLeft,
            2,
            RefreshButtonWidth,
            Math.Max(1, statusRectangle.Height - 4),
            statusBar,
            (nint)RefreshControlId,
            instance,
            0);
        var (detailsRecordButtonLeft, detailsStopRecordingButtonLeft, detailsCopyButtonLeft, detailsTextWidth) =
            ResolveDetailsActions(detailsRectangle.Width);
        var detailsTitle = CreateDetailsTextControl(
            detailsPane,
            left: 12,
            top: 8,
            width: detailsTextWidth,
            height: 24,
            instance);
        var activeRecordingsModeButton = CreateRecordingModeButton(
            GenesisGuiNextRecordingPageModePresentation.ActiveRecordingsLabel,
            detailsPane,
            ActiveRecordingsModeControlId,
            left: RecordingToolbarLeft(0),
            instance);
        var recordingRulesModeButton = CreateRecordingModeButton(
            GenesisGuiNextRecordingPageModePresentation.RulesLabel,
            detailsPane,
            RecordingRulesModeControlId,
            left: RecordingToolbarLeft(2),
            instance);
        var recordingLibraryModeButton = CreateRecordingModeButton(
            GenesisGuiNextRecordingPageModePresentation.LibraryLabel,
            detailsPane, RecordingLibraryModeControlId,
            left: RecordingToolbarLeft(1), instance);
        var recordingLibraryRefreshButton = CreateRecordingModeButton(
            "更新", detailsPane, RecordingLibraryRefreshControlId,
            left: RecordingToolbarLeft(4), instance);
        var detailsDescription = CreateDetailsTextControl(
            detailsPane,
            left: 12,
            top: 36,
            width: Math.Max(1, detailsRectangle.Width - 24),
            height: 32,
            instance);
        var detailsMetadata = CreateDetailsTextControl(
            detailsPane,
            left: 12,
            top: 74,
            width: Math.Max(1, detailsRectangle.Width - 24),
            height: 22,
            instance);
        var detailsIdentity = CreateDetailsTextControl(
            detailsPane,
            left: 12,
            top: 100,
            width: Math.Max(1, detailsRectangle.Width - 24),
            height: 18,
            instance);
        var detailsRecordingStatus = CreateWindowExW(
            0,
            "STATIC",
            string.Empty,
            WindowStyleChild | WindowStyleVisible | StaticStyleOwnerDraw,
            12,
            122,
            Math.Max(1, detailsRectangle.Width - 24),
            18,
            detailsPane,
            (nint)DetailsRecordingStatusControlId,
            instance,
            0);
        var detailsRecordButton = CreateWindowExW(
            0,
            "BUTTON",
            "録画",
            WindowStyleChild |
                WindowStyleVisible |
                WindowStyleTabStop |
                ButtonStyleOwnerDraw,
            detailsRecordButtonLeft,
            8,
            DetailsRecordButtonWidth,
            DetailsCopyButtonHeight,
            detailsPane,
            (nint)DetailsRecordControlId,
            instance,
            0);
        var detailsStopRecordingButton = CreateWindowExW(
            0,
            "BUTTON",
            "録画停止",
            WindowStyleChild |
                WindowStyleVisible |
                WindowStyleTabStop |
                ButtonStyleOwnerDraw,
            detailsStopRecordingButtonLeft,
            8,
            DetailsStopRecordingButtonWidth,
            DetailsCopyButtonHeight,
            detailsPane,
            (nint)DetailsStopRecordingControlId,
            instance,
            0);
        var detailsTimeshiftButton = CreateWindowExW(
            0,
            "BUTTON",
            "追っかけ再生",
            WindowStyleChild |
                WindowStyleVisible |
                WindowStyleTabStop |
                ButtonStyleOwnerDraw,
            192,
            RelayControlsTop,
            DetailsTimeshiftButtonWidth,
            26,
            detailsPane,
            (nint)DetailsTimeshiftControlId,
            instance,
            0);
        var detailsCopyButton = CreateWindowExW(
            0,
            "BUTTON",
            "情報をコピー",
            WindowStyleChild |
                WindowStyleVisible |
                WindowStyleTabStop |
                ButtonStyleOwnerDraw,
            detailsCopyButtonLeft,
            8,
            DetailsCopyButtonWidth,
            DetailsCopyButtonHeight,
            detailsPane,
            (nint)DetailsCopyControlId,
            instance,
            0);
        if (statusLabel == 0 || searchBox is null || favoriteButton == 0 || refreshButton == 0 ||
            detailsTitle == 0 || activeRecordingsModeButton == 0 ||
            recordingRulesModeButton == 0 || recordingLibraryModeButton == 0 ||
            recordingLibraryRefreshButton == 0 || detailsDescription == 0 || detailsMetadata == 0 ||
            detailsIdentity == 0 || detailsRecordingStatus == 0 ||
            detailsRecordButton == 0 || detailsStopRecordingButton == 0 ||
            detailsTimeshiftButton == 0 || detailsCopyButton == 0)
        {
            if (searchBox is not null)
            {
                searchBox.Dispose();
            }

            DestroyWindowIfPresent(detailsPane);
            DestroyWindowIfPresent(statusBar);
            DestroyWindowIfPresent(sidebar);
            _ = UnregisterClassW(className, instance);
            _ = DeleteObject(backgroundBrush);
            return null;
        }

        ApplyDefaultFont(statusLabel);
        ApplyDefaultFont(favoriteButton);
        ApplyDefaultFont(refreshButton);
        ApplyDefaultFont(detailsTitle);
        ApplyDefaultFont(activeRecordingsModeButton);
        ApplyDefaultFont(recordingRulesModeButton);
        ApplyDefaultFont(recordingLibraryModeButton);
        ApplyDefaultFont(recordingLibraryRefreshButton);
        ApplyDefaultFont(detailsDescription);
        ApplyDefaultFont(detailsMetadata);
        ApplyDefaultFont(detailsIdentity);
        ApplyDefaultFont(detailsRecordingStatus);
        ApplyDefaultFont(detailsRecordButton);
        ApplyDefaultFont(detailsStopRecordingButton);
        ApplyDefaultFont(detailsTimeshiftButton);
        ApplyDefaultFont(detailsCopyButton);
        _ = EnableWindow(
            refreshButton,
            GenesisChannelRefreshButtonBridge.CanRefreshForOwner(owner));
        var state = new AppShellState(
            owner,
            sidebar,
            statusBar,
            statusLabel,
            detailsPane,
            detailsTextWidth,
            searchBox,
            favoriteButton,
            refreshButton,
            navigationButtons,
            playButton,
            stopButton,
            detailsTitle,
            activeRecordingsModeButton,
            recordingRulesModeButton,
            recordingLibraryModeButton,
            recordingLibraryRefreshButton,
            detailsDescription,
            detailsMetadata,
            detailsIdentity,
            detailsRecordingStatus,
            detailsRecordButton,
            detailsStopRecordingButton,
            detailsTimeshiftButton,
            detailsCopyButton,
            listView,
            tabs,
            viewModel,
            interaction,
            backgroundBrush);
        state.CreatePaneSplitter(instance);
        state.Settings.Create(className, instance);
        if (!state.RuleButtonsAvailable || !StatesByContainer.TryAdd(sidebar, state) ||
            !StatesByContainer.TryAdd(statusBar, state) ||
            !StatesByContainer.TryAdd(detailsPane, state) ||
            !StatesByListView.TryAdd(listView, state) ||
            !SetWindowSubclass(
                listView,
                ListViewSubclassProcedureDelegate,
                ListViewSubclassIdentifier,
                0))
        {
            state.DestroyPaneSplitter();
            state.Settings.Destroy();
            _ = StatesByContainer.TryRemove(sidebar, out _);
            _ = StatesByContainer.TryRemove(statusBar, out _);
            _ = StatesByContainer.TryRemove(detailsPane, out _);
            _ = StatesByListView.TryRemove(listView, out _);
            searchBox.Dispose();
            DestroyWindowIfPresent(detailsPane);
            DestroyWindowIfPresent(statusBar);
            DestroyWindowIfPresent(sidebar);
            _ = UnregisterClassW(className, instance);
            _ = DeleteObject(backgroundBrush);
            return null;
        }

        state.Attach();
        StatesByOwner[owner] = state;
        if (viewModel.UsesModernAppearance) state.AttachVisuals();
        state.ApplyClientLayout();
        state.SynchronizeNativeSelection();
        return new(
            listView,
            listRectangle,
            legacyControls,
            sidebar,
            statusBar,
            detailsPane,
            detailsTextWidth,
            searchBox,
            className,
            instance,
            backgroundBrush);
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
        out int favoriteButtonLeft,
        bool modernAppearance = false)
    {
        if (modernAppearance)
            return GenesisGuiNextTopBarLayout.TryResolve(totalWidth, out statusTextWidth, out searchLeft,
                out searchWidth, out refreshButtonLeft, out favoriteButtonLeft);
        const int statusTextLeft = 8;
        const int statusSearchGap = 8;
        favoriteButtonLeft = totalWidth - FavoriteButtonWidth;
        statusTextWidth = MinimumStatusTextWidth;
        searchLeft = statusTextLeft + statusTextWidth + statusSearchGap;
        refreshButtonLeft = favoriteButtonLeft - FavoriteButtonGap - RefreshButtonWidth;
        searchWidth = refreshButtonLeft - RefreshButtonGap - searchLeft;
        if (totalWidth <= 0 ||
            !GenesisChannelSearchBoxBridge.TryResolveControlLayout(
                searchWidth,
                out _,
                out _))
        {
            statusTextWidth = 0;
            searchLeft = 0;
            searchWidth = 0;
            refreshButtonLeft = 0;
            favoriteButtonLeft = 0;
            return false;
        }

        return true;
    }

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

    internal static void ApplyDefaultFont(nint control) => _ = GenesisWindowUiFont.Apply(control);

    private static nint CreatePlaybackButton(
        string label,
        nint sidebar,
        int controlId,
        int left,
        int top,
        int width,
        int height,
        nint instance)
    {
        var button = CreateWindowExW(
            0,
            "BUTTON",
            label,
            WindowStyleChild |
                WindowStyleVisible |
                WindowStyleTabStop |
                ButtonStyleOwnerDraw,
            left,
            top,
            width,
            height,
            sidebar,
            (nint)controlId,
            instance,
            0);
        ApplyDefaultFont(button);
        return button;
    }

    private static nint CreateDetailsTextControl(
        nint parent,
        int left,
        int top,
        int width,
        int height,
        nint instance) =>
        CreateWindowExW(
            0,
            "STATIC",
            string.Empty,
            WindowStyleChild | WindowStyleVisible | StaticStyleNoPrefix,
            left,
            top,
            width,
            height,
            parent,
            0,
            instance,
            0);

    internal static nint CreateRecordingModeButton(
        string text,
        nint parent,
        int controlId,
        int left,
        nint instance) =>
        CreateWindowExW(
            0,
            "BUTTON",
            text,
            WindowStyleChild |
                WindowStyleVisible |
                WindowStyleTabStop |
                ButtonStyleOwnerDraw,
            left,
            8,
            RecordingModeButtonWidth,
            26,
            parent,
            (nint)controlId,
            instance,
            0);

    private static nint ProcessWindowMessage(
        nint window,
        uint message,
        nuint wParam,
        nint lParam)
    {
        if (message == WindowMessageNcDestroy)
        {
            if (StatesByContainer.TryRemove(window, out var removedState))
            {
                removedState.Detach();
            }

            return DefWindowProcW(window, message, wParam, lParam);
        }

        if (!StatesByContainer.TryGetValue(window, out var state))
        {
            return DefWindowProcW(window, message, wParam, lParam);
        }

        if (message == NetworkSettingsSaveCompleted)
        {
            state.Settings.CompleteNetworkSave(wParam);
            return 0;
        }
        if (message == NatSettingsSaveCompleted)
        {
            state.Settings.CompleteNatSave(wParam, (long)lParam);
            return 0;
        }
        if (message == LivePublicSettingsApplied)
        {
            state.Settings.CompleteLivePublicApply(wParam);
            return 0;
        }
        if (message == PublishingExternalProbeCompleted)
        {
            state.Publishing.CompleteExternalProbe(wParam);
            return 0;
        }
        if (message == PortReachabilityCheckCompleted)
        {
            state.Settings.CompletePortCheck(wParam);
            state.RefreshTopStatus();
            return 0;
        }
        if (message == WindowMessageCommand)
        {
            state.ProcessCommand(wParam, lParam);
        }
        else if (message == 0x0014 && state.PaintPaneBackground(window, (nint)wParam))
        {
            return 1;
        }
        else if (message == WindowMessageDrawItem &&
            state.DrawNavigationItem(lParam))
        {
            return 1;
        }
        else if (message == WindowMessageNotify &&
            state.HandleListViewCustomDraw(lParam, out var customDrawResult))
        {
            return customDrawResult;
        }
        else if (message == 0x0135) // WM_CTLCOLORBTN: ボタン系子コントロールの既定白・明灰背景を抑止する
        {
            return state.PrepareButtonControl(wParam, window);
        }
        else if (message == WindowMessageControlColorStatic)
        {
            if (state.RelayTree.IsTreeControl(lParam)) return state.RelayTree.PrepareControl(wParam);
            // Win32 read-only EDIT controls send WM_CTLCOLORSTATIC too. Their
            // text and scroll repaints need the same opaque fill as other edits.
            if (state.IsReadOnlyDetailsEdit(window, lParam)) return state.PrepareDarkControl(wParam, window);
            return state.PrepareStaticControl(wParam, window);
        }
        else if (message == WindowMessageControlColorEdit ||
            message == WindowMessageControlColorListBox)
        {
            return state.PrepareDarkControl(wParam, window);
        }
        else if (message == WindowMessageSynchronizeYellowPageFilter)
        {
            state.SynchronizeYellowPageFilter();
            return 0;
        }
        else if (message == WindowMessagePublishingDispatch)
        {
            state.DrainPublishingUi();
            return 0;
        }
        else if (message == WindowMessageSynchronizeSelection)
        {
            state.SynchronizeNativeSelection();
            return 0;
        }
        else if ((message is 0x0005 or 0x02E3) && state.IsDetailsPane(window) && !state.LayoutInProgress) // WM_SIZE / WM_DPICHANGED_AFTERPARENT
        {
            state.ResetDetailsPresentation();
            state.SynchronizeNativeSelection();
        }
        else if (state.IsDetailsPane(window) && message is (0x0200 or 0x02A3))
        {
            state.TrackDetailsPaneTooltip(message, lParam);
        }
        else if (state.IsDetailsPane(window) && message is (0x0201 or 0x0204 or 0x020A))
        {
            state.HideHoverTooltip();
        }

        return DefWindowProcW(window, message, wParam, lParam);
    }

    private static nint ProcessListViewMessage(
        nint window,
        uint message,
        nuint wParam,
        nint lParam,
        nuint subclassIdentifier,
        nuint referenceData)
    {
        _ = subclassIdentifier;
        _ = referenceData;
        // Release the row image list before the native list's WM_DESTROY owns cleanup.
        if (message == 0x0002 && StatesByListView.TryGetValue(window, out var destroyingState))
        {
            destroyingState.HideHoverTooltip();
            destroyingState.DetachVisuals();
        }
        if (message == WindowMessageNotify && StatesByListView.TryGetValue(window, out var headerState) &&
            headerState.DrawListHeader(lParam, out var headerResult)) return headerResult;
        if (message == WindowMessageNcDestroy)
        {
            if (StatesByListView.TryRemove(window, out var removedState))
            {
                removedState.Detach();
            }

            _ = RemoveWindowSubclass(
                window,
                ListViewSubclassProcedureDelegate,
                ListViewSubclassIdentifier);
            return DefSubclassProc(window, message, wParam, lParam);
        }

        var result = DefSubclassProc(window, message, wParam, lParam);
        if (StatesByListView.TryGetValue(window, out var state))
        {
            if (state.IsModern && message is (0x0200 or 0x02A3)) state.TrackListHover(message, lParam);
            if (message is (0x0200 or 0x02A3)) state.TrackListCellTooltip(message, lParam);
            else if (message is (0x0201 or 0x0204 or 0x0207 or 0x020A or 0x020E or 0x0114 or 0x0115 or 0x0100 or 0x0008)) state.HideHoverTooltip();
            if (message == WindowMessagePaint)
            {
                state.PaintSelectedRowAccent();
            }

            if (RequiresFavoriteButtonSynchronization(message))
            {
                state.SynchronizeFavoriteButtonPresentation();
            }
        }

        return result;
    }

    internal static void DestroyWindowIfPresent(nint window)
    {
        if (window != 0 && IsWindow(window))
        {
            _ = DestroyWindow(window);
        }
    }

    private static void FillRectangle(
        nint deviceContext,
        Win32Rect rectangle,
        int color)
    {
        var brush = CreateSolidBrush((uint)color);
        if (brush != 0)
        {
            _ = FillRect(deviceContext, ref rectangle, brush);
            _ = DeleteObject(brush);
        }
    }
}
