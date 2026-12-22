using System.Runtime.InteropServices;
using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

internal sealed partial class GenesisGuiNextAppShellBridge
{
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
                out var favoriteButtonLeft))
        {
            return null;
        }

        var className = $"PeerCastNovaGenesisShell-{Guid.NewGuid():N}";
        var backgroundBrush = CreateSolidBrush((uint)GenesisGuiNextDesign.Background);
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

        var navigationEntries = GenesisGuiNextNavigationPresentation.Entries;
        const int navigationRowHeight = GenesisGuiNextNavigationPresentation.RowHeight;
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
                NavigationItemTop + GenesisGuiNextNavigationPresentation.Row(entry.TabIndex) * navigationRowHeight,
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
            GenesisGuiNextTopBarLayout.ControlTop,
            statusTextWidth,
            Math.Max(1, statusRectangle.Height - GenesisGuiNextTopBarLayout.ControlTop * 2),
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
                tabs);
        var favoriteButton = CreateWindowExW(
            0,
            "BUTTON",
            "Add Favorite",
            WindowStyleChild | WindowStyleVisible | WindowStyleTabStop | ButtonStyleOwnerDraw,
            favoriteButtonLeft,
            GenesisGuiNextTopBarLayout.ControlTop,
            FavoriteButtonWidth,
            Math.Max(1, statusRectangle.Height - GenesisGuiNextTopBarLayout.ControlTop * 2),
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
            GenesisGuiNextTopBarLayout.ControlTop,
            RefreshButtonWidth,
            Math.Max(1, statusRectangle.Height - GenesisGuiNextTopBarLayout.ControlTop * 2),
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
        state.AttachVisuals();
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
}
