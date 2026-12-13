using System.Collections.Concurrent;
using System.ComponentModel;
using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

internal sealed partial class GenesisGuiNextAppShellBridge
{
    private sealed partial class AppShellState
    {
        private readonly nint _owner;
        private readonly nint _sidebar;
        private readonly nint _statusBar;
        private readonly nint _statusLabel;
        private readonly nint _detailsPane;
        private int _detailsTextWidth;
        private readonly GenesisChannelSearchBoxBridge _searchBox;
        private readonly nint _favoriteButton;
        private readonly GenesisNativePresentationUpdates _favoriteUpdates = new();
        private readonly GenesisNativePresentationUpdates _detailsUpdates = new();
        private readonly nint _refreshButton;
        private readonly nint[] _navigationButtons;
        private readonly nint _playButton;
        private readonly nint _stopButton;
        private readonly nint _detailsTitle;
        private readonly nint _relayStart;
        private readonly nint _relayStop;
        private readonly nint _relayStatus;
        private readonly nint _activeRecordingsModeButton;
        private readonly nint _recordingRulesModeButton;
        private readonly nint _recordingLibraryModeButton;
        private readonly nint _recordingLibraryRefreshButton;
        private readonly nint _recordingHistoryModeButton;
        private readonly nint _recordingHistoryRefreshButton;
        private readonly nint _recordingHistoryDetails;
        private GenesisRecordingHistoryPresentation _historyStatusPresentation = new(string.Empty, false);
        private string _historyDetailsText = string.Empty;
        private readonly nint _createRuleButton;
        private readonly nint _editRuleButton;
        private readonly nint _toggleRuleButton;
        private readonly nint _deleteRuleButton;
        private readonly nint _moveRuleUpButton;
        private readonly nint _moveRuleDownButton;
        private string _toggleRuleLabel = "有効化";
        private readonly nint _createFilterButton;
        private readonly nint _editFilterButton;
        private readonly nint _toggleFilterButton;
        private readonly nint _deleteFilterButton;
        private readonly nint _moveFilterUpButton;
        private readonly nint _moveFilterDownButton;
        private string _toggleFilterLabel = "有効化";
        private readonly nint _playingActiveModeButton;
        private readonly nint _playingHistoryModeButton;
        private readonly nint _clearWatchHistoryButton;
        private readonly nint _favoriteGroupFilterButton;
        private string _favoriteGroupFilterLabel = "グループ: すべて";
        private readonly nint _detailsDescription;
        private readonly nint _detailsMetadata;
        private readonly nint _detailsIdentity;
        private readonly nint _detailsRecordingStatus;
        private readonly nint _detailsRecordButton;
        private readonly nint _detailsStopRecordingButton;
        private readonly nint _detailsTimeshiftButton;
        private readonly nint _detailsCopyButton;
        private readonly nint _publishingStartButton;
        private readonly nint _publishingInterruptButton;
        private readonly nint _publishingFinishButton;
        private readonly ConcurrentQueue<Action> _publishingUi = new();
        private readonly nint _listView;
        private readonly GenesisGuiNextTabsViewModel _tabs;
        private readonly GenesisMainViewModel _viewModel;
        private readonly GenesisMainWindowInteraction _interaction;
        private readonly nint _backgroundBrush;
        private readonly GenesisGuiNextUtilityNavigationSelection _utilityNavigationSelection = new();
        private readonly GenesisRelayTreeTabController _relayTree;
        internal GenesisRelayTreeTabController RelayTree => _relayTree;
        private readonly GenesisIntegratedSettingsController _settings;
        internal GenesisIntegratedSettingsController Settings => _settings;
        private readonly GenesisPublishingTabController _publishing;
        internal GenesisPublishingTabController Publishing => _publishing;
        private int _playCommandInFlight;
        private int _stopCommandInFlight;
        private int _timeshiftCommandInFlight;
        private int _detached;

        public AppShellState(
            nint owner,
            nint sidebar,
            nint statusBar,
            nint statusLabel,
            nint detailsPane,
            int detailsTextWidth,
            GenesisChannelSearchBoxBridge searchBox,
            nint favoriteButton,
            nint refreshButton,
            nint[] navigationButtons,
            nint playButton,
            nint stopButton,
            nint detailsTitle,
            nint activeRecordingsModeButton,
            nint recordingRulesModeButton,
            nint recordingLibraryModeButton,
            nint recordingLibraryRefreshButton,
            nint detailsDescription,
            nint detailsMetadata,
            nint detailsIdentity,
            nint detailsRecordingStatus,
            nint detailsRecordButton,
            nint detailsStopRecordingButton,
            nint detailsTimeshiftButton,
            nint detailsCopyButton,
            nint listView,
            GenesisGuiNextTabsViewModel tabs,
            GenesisMainViewModel viewModel,
            GenesisMainWindowInteraction interaction,
            nint backgroundBrush)
        {
            _owner = owner;
            _sidebar = sidebar;
            _statusBar = statusBar;
            _statusLabel = statusLabel;
            _detailsPane = detailsPane;
            _detailsTextWidth = detailsTextWidth;
            _favoriteButton = favoriteButton;
            _refreshButton = refreshButton;
            _searchBox = searchBox;
            _navigationButtons = navigationButtons;
            _playButton = playButton;
            _stopButton = stopButton;
            _detailsTitle = detailsTitle;
            _activeRecordingsModeButton = activeRecordingsModeButton;
            _recordingRulesModeButton = recordingRulesModeButton;
            _recordingLibraryModeButton = recordingLibraryModeButton;
            _recordingLibraryRefreshButton = recordingLibraryRefreshButton;
            _recordingHistoryModeButton = CreateRecordingModeButton(
                GenesisGuiNextRecordingPageModePresentation.HistoryLabel, detailsPane,
                RecordingHistoryModeControlId, RecordingToolbarLeft(3), GetModuleHandleW(null));
            _recordingHistoryRefreshButton = CreateRecordingModeButton(
                "更新", detailsPane, RecordingHistoryRefreshControlId, RecordingToolbarLeft(4), GetModuleHandleW(null));
            _recordingHistoryDetails = CreateWindowExW(0, "EDIT", string.Empty,
                WindowStyleChild | WindowStyleTabStop | RecordingHistoryDetailsStyle,
                12, HistoryDetailsLayout.Top, Math.Max(1, detailsTextWidth), HistoryDetailsLayout.Height,
                detailsPane, (nint)RecordingHistoryDetailsControlId, GetModuleHandleW(null), 0);
            _ = PeerCast.Nova.Windows.Win32AccessibilityAnnotation.SetName(_recordingHistoryDetails, "録画履歴の詳細");
            ApplyDefaultFont(_recordingHistoryDetails);
            GenesisWin32ScrollBarTheme.ApplyDarkScrollBarTheme(_recordingHistoryDetails);
            ApplyDefaultFont(_recordingHistoryModeButton);
            ApplyDefaultFont(_recordingHistoryRefreshButton);
            _createRuleButton = CreateRecordingModeButton("新規", detailsPane,
                CreateRuleControlId, RecordingToolbarLeft(4), GetModuleHandleW(null));
            _editRuleButton = CreateRecordingModeButton("編集", detailsPane,
                EditRuleControlId, RecordingToolbarLeft(5), GetModuleHandleW(null));
            _toggleRuleButton = CreateRecordingModeButton("有効化", detailsPane,
                ToggleRuleControlId, RecordingToolbarLeft(6), GetModuleHandleW(null));
            _deleteRuleButton = CreateRecordingModeButton("削除", detailsPane,
                DeleteRuleControlId, RecordingToolbarLeft(7), GetModuleHandleW(null));
            _moveRuleUpButton = CreateRecordingModeButton("上へ", detailsPane,
                MoveRuleUpControlId, RecordingToolbarLeft(8), GetModuleHandleW(null));
            _moveRuleDownButton = CreateRecordingModeButton("下へ", detailsPane,
                MoveRuleDownControlId, RecordingToolbarLeft(9), GetModuleHandleW(null));
            ApplyDefaultFont(_createRuleButton);
            ApplyDefaultFont(_editRuleButton);
            ApplyDefaultFont(_toggleRuleButton);
            ApplyDefaultFont(_deleteRuleButton);
            ApplyDefaultFont(_moveRuleUpButton);
            ApplyDefaultFont(_moveRuleDownButton);
            _createFilterButton = CreateRecordingModeButton("新規", detailsPane,
                CreateFilterControlId, RecordingToolbarLeft(0), GetModuleHandleW(null));
            _editFilterButton = CreateRecordingModeButton("編集", detailsPane,
                EditFilterControlId, RecordingToolbarLeft(1), GetModuleHandleW(null));
            _toggleFilterButton = CreateRecordingModeButton("有効化", detailsPane,
                ToggleFilterControlId, RecordingToolbarLeft(2), GetModuleHandleW(null));
            _deleteFilterButton = CreateRecordingModeButton("削除", detailsPane,
                DeleteFilterControlId, RecordingToolbarLeft(3), GetModuleHandleW(null));
            _moveFilterUpButton = CreateRecordingModeButton("上へ", detailsPane,
                MoveFilterUpControlId, RecordingToolbarLeft(4), GetModuleHandleW(null));
            _moveFilterDownButton = CreateRecordingModeButton("下へ", detailsPane,
                MoveFilterDownControlId, RecordingToolbarLeft(5), GetModuleHandleW(null));
            ApplyDefaultFont(_createFilterButton);
            ApplyDefaultFont(_editFilterButton);
            ApplyDefaultFont(_toggleFilterButton);
            ApplyDefaultFont(_deleteFilterButton);
            ApplyDefaultFont(_moveFilterUpButton);
            ApplyDefaultFont(_moveFilterDownButton);
            _playingActiveModeButton = CreateRecordingModeButton("視聴中", detailsPane,
                PlayingActiveModeControlId, 12, GetModuleHandleW(null));
            _playingHistoryModeButton = CreateRecordingModeButton("視聴履歴", detailsPane,
                PlayingHistoryModeControlId, 86, GetModuleHandleW(null));
            _clearWatchHistoryButton = CreateRecordingModeButton("履歴クリア", detailsPane,
                ClearWatchHistoryControlId, 160, GetModuleHandleW(null));
            _favoriteGroupFilterButton = CreateRecordingModeButton("グループ: すべて", detailsPane,
                FavoriteGroupFilterControlId, 310, GetModuleHandleW(null));
            ApplyDefaultFont(_playingActiveModeButton);
            ApplyDefaultFont(_playingHistoryModeButton);
            ApplyDefaultFont(_clearWatchHistoryButton);
            ApplyDefaultFont(_favoriteGroupFilterButton);
            _ = ShowWindow(_playingActiveModeButton, ShowWindowHide);
            _ = ShowWindow(_playingHistoryModeButton, ShowWindowHide);
            _ = ShowWindow(_clearWatchHistoryButton, ShowWindowHide);
            _ = ShowWindow(_favoriteGroupFilterButton, ShowWindowHide);
            _detailsDescription = detailsDescription;
            _detailsMetadata = detailsMetadata;
            _detailsIdentity = detailsIdentity;
            _detailsRecordingStatus = detailsRecordingStatus;
            _detailsRecordButton = detailsRecordButton;
            _detailsStopRecordingButton = detailsStopRecordingButton;
            _detailsTimeshiftButton = detailsTimeshiftButton;
            _detailsCopyButton = detailsCopyButton;
            _publishingStartButton = CreateRecordingModeButton(
                GenesisGuiNextPublishingPresentation.StartLabel, detailsPane,
                PublishingStartControlId, detailsTextWidth + 20, GetModuleHandleW(null));
            _publishingInterruptButton = CreateRecordingModeButton(
                GenesisGuiNextPublishingPresentation.InterruptLabel, detailsPane,
                PublishingInterruptControlId, detailsTextWidth + 188, GetModuleHandleW(null));
            _publishingFinishButton = CreateRecordingModeButton(
                GenesisGuiNextPublishingPresentation.FinishLabel, detailsPane,
                PublishingFinishControlId, detailsTextWidth + 104, GetModuleHandleW(null));
            ApplyDefaultFont(_publishingFinishButton);
            _ = ShowWindow(_publishingFinishButton, ShowWindowHide);
            _ = EnableWindow(_publishingFinishButton, false);
            ApplyDefaultFont(_publishingStartButton);
            ApplyDefaultFont(_publishingInterruptButton);
            _ = ShowWindow(_publishingStartButton, ShowWindowHide);
            _ = ShowWindow(_publishingInterruptButton, ShowWindowHide);
            _ = EnableWindow(_publishingStartButton, false);
            _ = EnableWindow(_publishingInterruptButton, false);
            _listView = listView;
            _ = PeerCast.Nova.Windows.Win32AccessibilityAnnotation.SetName(_listView, "チャンネル一覧");
            _tabs = tabs;
            _viewModel = viewModel;
            _interaction = interaction;
            _backgroundBrush = backgroundBrush;
            _relayStart = CreateRecordingModeButton("Relay開始", detailsPane, RelayStartControlId, 12, GetModuleHandleW(null));
            _relayStop = CreateRecordingModeButton("Relay停止", detailsPane, RelayStopControlId, 102, GetModuleHandleW(null));
            _ = MoveWindow(_relayStart, 12, RelayControlsTop, 84, 26, true);
            _ = MoveWindow(_relayStop, 102, RelayControlsTop, 84, 26, true);
            _relayStatus = CreateWindowExW(0, "STATIC", string.Empty,
                WindowStyleChild | WindowStyleVisible | StaticStyleOwnerDraw, 12, RelayStatusTop,
                Math.Max(1, detailsTextWidth), 40, detailsPane, (nint)RelayStatusControlId, GetModuleHandleW(null), 0);
            ApplyDefaultFont(_relayStart);
            ApplyDefaultFont(_relayStop);
            ApplyDefaultFont(_relayStatus);
            _settings = new(this);
            _publishing = new(this);
            _publishing.CreateGuide(GetModuleHandleW(null));
            _relayTree = new(this);
            _relayTree.Create();
        }

        public void Attach()
        {
            InitializeHoverTooltip();
            _publishing.AttachEditor();
            _tabs.SetPublishingDispatcher(PostPublishingUi);
            _viewModel.PlaybackSucceededRecorder = request => _tabs.RecordPlaybackHistory(request);
            _tabs.PropertyChanged += OnTabsPropertyChanged;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        public bool RuleButtonsAvailable => _publishing.IsGuideAvailable && _publishingStartButton != 0 && _publishingInterruptButton != 0 && _publishingFinishButton != 0 && _relayStart != 0 && _relayStop != 0 && _relayStatus != 0 && _recordingHistoryDetails != 0 && _recordingHistoryModeButton != 0 && _recordingHistoryRefreshButton != 0 && _createRuleButton != 0 && _editRuleButton != 0 &&
            _toggleRuleButton != 0 && _deleteRuleButton != 0 && _moveRuleUpButton != 0 && _moveRuleDownButton != 0;

        public void Detach()
        {
            if (Interlocked.Exchange(ref _detached, 1) == 0)
            {
                if (_detailsHeight is { } savedDetailsHeight)
                {
                    GenesisMainWindowResizeGuard.SaveDetailsHeight(_owner, savedDetailsHeight);
                }

                _ = PeerCast.Nova.Windows.Win32AccessibilityAnnotation.Clear(_listView);
                _ = PeerCast.Nova.Windows.Win32AccessibilityAnnotation.Clear(_recordingHistoryDetails);
                _relayTree.Detach();
                DestroyPaneSplitter();
                _ = StatesByOwner.TryRemove(_owner, out _);
                _publishing.Detach();
                DetachVisuals();
                DisposeHoverTooltip();
                _settings.Detach();
                _detailsUpdates.Close();
                _favoriteUpdates.Close();
                _tabs.SetPublishingDispatcher(null);
                while (_publishingUi.TryDequeue(out _)) { }
                _tabs.PropertyChanged -= OnTabsPropertyChanged;
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            }
        }

        private void PostPublishingUi(Action action)
        {
            if (Volatile.Read(ref _detached) != 0) return;
            _publishingUi.Enqueue(action);
            _ = PostMessageW(_detailsPane, WindowMessagePublishingDispatch, 0, 0);
        }

        internal void DrainPublishingUi()
        {
            while (_publishingUi.TryDequeue(out var action))
                if (Volatile.Read(ref _detached) == 0) action();
        }

        private void OnTabsPropertyChanged(
            object? sender,
            PropertyChangedEventArgs eventArgs)
        {
            _ = sender;
            if (Volatile.Read(ref _detached) == 0)
            {
                if (eventArgs.PropertyName == nameof(GenesisGuiNextTabsViewModel.SelectedTab))
                {
                    _settings.Close(synchronizeVisibility: false);
                    _utilityNavigationSelection.OnSelectedTabChanged();
                    SynchronizeMainPaneVisibility();
                    _ = InvalidateRect(_sidebar, 0, false);
                }

                _ = PostMessageW(
                    _sidebar,
                    WindowMessageSynchronizeSelection,
                    0,
                    0);
                _ = PostMessageW(
                    _statusBar,
                    WindowMessageSynchronizeSelection,
                    0,
                    0);
                _ = PostMessageW(
                    _detailsPane,
                    WindowMessageSynchronizeSelection,
                    0,
                    0);
            }
        }

        private void OnViewModelPropertyChanged(
            object? sender,
            PropertyChangedEventArgs eventArgs)
        {
            _ = sender;
            if (Volatile.Read(ref _detached) == 0 &&
                eventArgs.PropertyName is nameof(GenesisMainViewModel.RecordingPresentationRevision) or
                    nameof(GenesisMainViewModel.RelaySnapshot))
            {
                _ = PostMessageW(
                    _detailsPane,
                    WindowMessageSynchronizeSelection,
                    0,
                    0);
                return;
            }

            if (Volatile.Read(ref _detached) == 0 &&
                eventArgs.PropertyName is nameof(GenesisMainViewModel.CanPlay) or
                    nameof(GenesisMainViewModel.CanStop) or
                    nameof(GenesisMainViewModel.PlaybackState))
            {
                _ = PostMessageW(
                    _sidebar,
                    WindowMessageSynchronizeSelection,
                    0,
                    0);
            }
        }
    }
}
