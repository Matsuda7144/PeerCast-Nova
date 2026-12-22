using PeerCast.Nova.Playback.Bbs;
using static PeerCast.Nova.Windows.Win32WindowNativeMethods;

namespace PeerCast.Nova.Windows;

internal sealed record LibMpvPlaybackWindowOptions
{
    public string Title { get; init; } = "PeerCast Nova - FLV Playback";
    public string? ChannelName { get; init; }
    public string? StatusLabel { get; init; }
    public string? StatusModePrefix { get; init; }
    public LibMpvPlaybackChannelStatus? InitialChannelStatus { get; init; }
    public string? ContactUrl { get; init; }
    public int VideoWidth { get; init; } = 960;
    public int VideoHeight { get; init; } = 540;
    public LibMpvPlaybackAudioState InitialAudioState { get; init; } = LibMpvPlaybackAudioState.Default;
    public LibMpvPlaybackWindowState? InitialWindowState { get; init; }
    public string? ApplicationIconPath { get; init; } = Environment.ProcessPath;
    public PlaybackBbsSession? BbsSession { get; init; }
    public bool IsTimeshift { get; init; }
    public bool SupportsClipExport { get; init; }
    public string? ClipOutputDirectory { get; init; }
    public bool InitialLightTheme { get; init; }
}

internal sealed record LibMpvClipExportResult(
    bool Succeeded,
    string? OutputPath = null,
    TimeSpan Duration = default,
    long OutputBytes = 0,
    string? Message = null);

internal sealed partial class LibMpvPlaybackWindowHost : IAsyncDisposable
{
    // PeerCast Nova Modern palette (Win32 COLORREF: 0x00BBGGRR), matching GenesisGuiNextDesign.
    private const int ColorPanel = 0x0033230D;
    private const int ColorInput = 0x00422B10;
    private const int ColorBorder = 0x006D4920;
    private const int ColorSeparator = 0x00463016;
    private const int ColorSelected = 0x00C65B08;
    private const int ColorHover = 0x005B3512;
    private const int ColorAccent = 0x00FFBF00;
    private const int ColorText = 0x00FFF7EC;
    private const int ColorSecondaryText = 0x00CBB69A;
    private const int ColorDisabledText = 0x0093826C;

    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmCaptionColor = 35;
    private const int DwmTextColor = 36;
    private const uint SpiGetHighContrast = 0x0042;
    private const uint HcfHighContrastOn = 0x0001;

    private const int StatusBarHeight = 20;
    private const int TimeshiftBarHeight = 28;
    private const int ThreadBarHeight = 20;
    private const int BbsInputBarHeight = 22;
    private const int BbsSendButtonWidth = 26;
    internal const int BbsSidePanelSplitterWidth = 4;
    private const int VolumeButtonWidth = 58;
    private const int ClockWidth = 66;
    private const int StatusTooltipToolId = 1;
    private const string TooltipClassName = "tooltips_class32";
    private const uint WindowExStyleTopMost = 0x00000008;
    private const uint TooltipStyleAlwaysTipNoPrefix = 0x80000003; // WS_POPUP | TTS_ALWAYSTIP | TTS_NOPREFIX
    private const uint TtfSubclass = 0x0010;
    private const uint TtmSetDelayTime = 0x0403;
    internal const uint TtmGetToolCount = 0x040D;
    private const uint TtmSetMaxTipWidth = 0x0418;
    internal const uint TtmAddToolW = 0x0432;
    internal const uint TtmNewToolRectW = 0x0434;
    internal const uint TtmUpdateTipTextW = 0x0439;
    private const nuint TtdtAutoPop = 2;

    private const uint ClassStyleOwnDeviceContextDoubleClicks = 0x0028; // CS_OWNDC | CS_DBLCLKS
    private const uint WindowStyleVisible = 0x10000000; // WS_VISIBLE
    private const uint WindowStyleOverlappedClipChildren = 0x02CF0000;
    private const uint WindowStyleBorderlessClipChildren = 0x82000000; // WS_POPUP | WS_CLIPCHILDREN
    private const uint ChildVideoDisabled = 0x58000000;
    private const uint ChildOwnerDrawButton = 0x5000000B; // WS_CHILD | WS_VISIBLE | BS_OWNERDRAW
    private const uint ChildOwnerDrawButtonTabStop = 0x5001000B; // WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_OWNERDRAW
    private const uint ChildBbsInputEdit = 0x50811044; // WS_CHILD | WS_VISIBLE | WS_TABSTOP | WS_BORDER | ES_MULTILINE | ES_AUTOVSCROLL | ES_WANTRETURN
    private const int ShowWindowHide = 0;
    private const int ShowWindowNormal = 1;
    private const int ShowWindowMaximize = 3;
    private const int ShowWindowMinimize = 6;
    private const int ShowWindowRestore = 9;
    private const int CursorArrow = 32512;
    private const int CursorSizeWe = 32644;
    private const int StockBlackBrush = 4;
    private const int StockDefaultGuiFont = 17;
    private const uint CommonControlsBarClasses = 0x000000FF; // ICC_WIN95_CLASSES（ツールチップ含む）

    private const uint WindowMessageDestroy = 0x0002;
    private const uint WindowMessageMove = 0x0003;
    private const uint WindowMessageSize = 0x0005;
    private const uint WindowMessageActivate = 0x0006;
    private const uint WindowMessagePaint = 0x000F;
    private const uint WindowMessageClose = 0x0010;
    private const uint WindowMessageSetCursor = 0x0020;
    private const uint WindowMessageDrawItem = 0x002B;
    private const uint WindowMessageSetFont = 0x0030;
    private const uint WindowMessageNcHitTest = 0x0084;
    private const uint WindowMessageNcLeftButtonDown = 0x00A1;
    private const uint WindowMessageKeyDown = 0x0100;
    private const uint WindowMessageSysKeyDown = 0x0104;
    private const uint WindowMessageCommand = 0x0111;
    private const uint WindowMessageTimer = 0x0113;
    private const uint WindowMessageCtlColorEdit = 0x0133;
    private const uint WindowMessageMouseMove = 0x0200;
    private const uint WindowMessageLeftButtonDown = 0x0201;
    private const uint WindowMessageLeftButtonUp = 0x0202;
    private const uint WindowMessageLeftButtonDblClk = 0x0203;
    private const uint WindowMessageRightButtonDown = 0x0204;
    private const uint WindowMessageRightButtonUp = 0x0205;
    private const uint WindowMessageMiddleButtonUp = 0x0208;
    private const uint WindowMessageMouseWheel = 0x020A;
    private const uint WindowMessageCaptureChanged = 0x0215;
    private const uint WindowMessageMoving = 0x0216;
    private const uint WindowMessageExitSizeMove = 0x0232;
    private const uint WindowMessageCancelMode = 0x001F;
    private const uint WindowMessageBbsStateChanged = 0x8001;
    private const uint WindowMessageBbsPostCompleted = 0x8002;
    private const uint WindowMessageApplyAutoScale = 0x8003;
    private const uint WindowMessageTimeshiftInvalidate = 0x8004;
    private const uint WindowMessageThemeChanged = 0x8005;
    private const uint WindowMessageExclusiveMuteChanged = 0x8006;
    private const uint WindowMessageStatusUpdated = 0x8007;

    private const int GwlStyle = -16;
    private const nint HwndTopMost = -1;
    private const nint HwndNoTopMost = -2;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpShowWindow = 0x0040;
    private const uint MonitorDefaultToNearest = 2;
    private const uint MonitorDefaultToNull = 0;

    private const int HitCaption = 2;
    private const int HitLeft = 10;
    private const int HitRight = 11;
    private const int HitTop = 12;
    private const int HitTopLeft = 13;
    private const int HitTopRight = 14;
    private const int HitBottom = 15;
    private const int HitBottomLeft = 16;
    private const int HitBottomRight = 17;
    private const int BorderlessResizeEdge = 6;

    private const uint OdsSelected = 0x0001;
    private const uint OdsFocus = 0x0010;
    private const int BkModeTransparent = 1;
    private const uint DrawTextSingleLineCenter = 0x00000025; // DT_CENTER | DT_VCENTER | DT_SINGLELINE
    private const uint DrawTextSingleLineCenterEllipsis = 0x00008825; // DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX | DT_END_ELLIPSIS
    private const uint DrawTextCalcSingleLineNoPrefix = 0x00000C20; // DT_CALCRECT | DT_SINGLELINE | DT_NOPREFIX
    private const uint DrawTextSingleLineLeftEllipsis = 0x00008824; // DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX | DT_END_ELLIPSIS
    private const uint DrawTextSingleLineRight = 0x00000826; // DT_RIGHT | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX

    private const int ButtonClicked = 0;
    private const int VolumeButtonId = 1001;
    private const int BbsThreadBarId = 1004;
    private const int BbsInputEditId = 1005;
    private const int BbsSendButtonId = 1006;

    private const nuint BbsHoverTimerId = 1;
    private const nuint ClockTimerId = 2;
    private const nuint CaptionOverlayTimerId = 3;
    private const uint MenuFlagString = 0x0000;
    private const uint MenuFlagGrayed = 0x0001;
    private const uint MenuFlagPopup = 0x0010;
    private const uint MenuFlagSeparator = 0x0800;
    private const uint MenuFlagChecked = 0x0008;
    internal const uint TrackPopupReturnCmd = 0x0100;
    internal const uint TrackPopupCenterAlign = 0x0004;
    internal const uint TrackPopupBottomAlign = 0x0020;
    private const uint EditSetSelMessage = 0x00B1;
    private const uint MenuCmdRefresh = 2001;
    private const uint MenuCmdToggleSage = 2002;
    private const uint MenuCmdOpenBrowser = 2003;
    private const uint MenuCmdToggleBbsCommentOverlay = 2004;
    private const uint MenuCmdToggleBbsSidePanel = 2005;
    private const uint MenuCmdSelectNextThread = 2006;
    private const uint MenuCmdRefreshThreads = 2007;
    private const uint MenuCmdQuotePost = 2010;
    private const uint MenuCmdPreviewAnchors = 2011;
    private const uint MenuCmdAddNgId = 2012;
    private const uint MenuCmdAddNgWordFromPost = 2013;
    private const uint MenuCmdAddNgWordFromInput = 2014;
    private const uint MenuCmdClearAllNg = 2015;
    private const uint MenuCmdToggleAlwaysOnTop = 2101;
    private const uint MenuCmdToggleBorderless = 2102;
    private const uint MenuCmdToggleFullscreen = 2103;
    private const uint MenuCmdToggleMute = 2104;
    private const uint MenuCmdScreenshot = 2105;
    private const uint MenuCmdOpenScreenshotFolder = 2106;
    private const uint MenuCmdTogglePause = 2107;
    private const uint MenuCmdReload = 2108;
    private const uint MenuCmdToggleMiniPlayer = 2109;
    private const uint MenuCmdResizeSmall = 2110;
    private const uint MenuCmdResizeMedium = 2111;
    private const uint MenuCmdResizeHd = 2112;
    private const uint MenuCmdResizeLarge = 2113;
    private const uint MenuCmdBrightUp = 2120;
    private const uint MenuCmdBrightDown = 2121;
    private const uint MenuCmdContrastUp = 2122;
    private const uint MenuCmdContrastDown = 2123;
    private const uint MenuCmdSatUp = 2124;
    private const uint MenuCmdSatDown = 2125;
    private const uint MenuCmdGammaUp = 2126;
    private const uint MenuCmdGammaDown = 2127;
    private const uint MenuCmdVideoAdjustReset = 2128;
    private const uint MenuCmdScaleBase = 2140;
    private const uint MenuCmdToggleAutoResize100 = 2150;
    private const uint MenuCmdSpeedBase = 2160;
    private const uint MenuCmdSeekBack30 = 2170;
    private const uint MenuCmdSeekBack5 = 2171;
    private const uint MenuCmdSeekForward5 = 2172;
    private const uint MenuCmdSeekForward30 = 2173;
    private const uint MenuCmdSeekToStart = 2174;
    private const uint MenuCmdJumpToLive = 2175;
    private const uint MenuCmdVolumeUp = 2180;
    private const uint MenuCmdVolumeDown = 2181;
    private const uint MenuCmdVolumePresetBase = 2182;
    private const uint MenuCmdAudioDeviceBase = 2300;
    private const uint MenuCmdToggleMouseGestures = 2200;
    private const uint MenuCmdShowGestureGuide = 2201;
    private const uint MenuCmdRightWheelBase = 2210;
    private const uint MenuCmdMiddleClickBase = 2220;
    private const uint MenuCmdLoudnessNormBase = 2230;
    private const uint MenuCmdTogglePerChannelVolume = 2235;
    private const uint MenuCmdResetChannelVolume = 2236;
    private const uint MenuCmdClearAllChannelVolumes = 2237;
    private const uint MenuCmdClipSetStart = 2240;
    private const uint MenuCmdClipSetEnd = 2241;
    private const uint MenuCmdClipExport = 2242;
    private const uint MenuCmdClipClear = 2243;
    private const uint MenuCmdClipOpenFolder = 2244;
    private const uint MenuCmdAudioDelayPlus = 2250;
    private const uint MenuCmdAudioDelayMinus = 2251;
    private const uint MenuCmdAudioDelayReset = 2252;
    private const uint MenuCmdAspectRatioBase = 2255;
    private const uint MenuCmdZoomIn = 2260;
    private const uint MenuCmdZoomOut = 2261;
    private const uint MenuCmdToggleCropBlackBars = 2262;
    private const uint MenuCmdVideoTransformReset = 2263;
    private const uint MenuCmdHwdecBase = 2270;
    private const uint MenuCmdScreenshotCopyClipboard = 2275;
    private const uint MenuCmdChangeScreenshotFolder = 2276;
    private const uint MenuCmdResetScreenshotFolder = 2277;
    private const uint MenuCmdToggleExclusiveAudioFocus = 2280;
    private const uint MenuCmdThreadBase = 3000;
    private const uint MenuCmdOpenPostUrlBase = 3100;
    private const uint MenuCmdRemoveNgWordBase = 3200;
    private const uint MenuCmdRemoveNgIdBase = 3300;
    private const int MaxAudioDeviceMenuItems = 32;

    private const nuint VirtualKeyBack = 0x08;
    private const nuint VirtualKeyReturn = 0x0D;
    private const int VirtualKeyShift = 0x10;
    private const nuint VirtualKeyEscape = 0x1B;
    private const nuint VirtualKeySpace = 0x20;
    private const nuint VirtualKeyEnd = 0x23;
    private const nuint VirtualKeyHome = 0x24;
    private const nuint VirtualKeyLeft = 0x25;
    private const nuint VirtualKeyUp = 0x26;
    private const nuint VirtualKeyRight = 0x27;
    private const nuint VirtualKeyDown = 0x28;
    private const nuint VirtualKey0 = 0x30;
    private const nuint VirtualKeyA = 0x41;
    private const nuint VirtualKeyB = 0x42;
    private const nuint VirtualKeyC = 0x43;
    private const nuint VirtualKeyE = 0x45;
    private const nuint VirtualKeyF = 0x46;
    private const nuint VirtualKeyG = 0x47;
    private const nuint VirtualKeyI = 0x49;
    private const nuint VirtualKeyK = 0x4B;
    private const nuint VirtualKeyM = 0x4D;
    private const nuint VirtualKeyN = 0x4E;
    private const nuint VirtualKeyO = 0x4F;
    private const nuint VirtualKeyP = 0x50;
    private const nuint VirtualKeyR = 0x52;
    private const nuint VirtualKeyS = 0x53;
    private const nuint VirtualKeyT = 0x54;
    private const nuint VirtualKeyX = 0x58;
    private const nuint VirtualKeyZ = 0x5A;
    private const nuint VirtualKeyOemOpenBrackets = 0xDB;
    private const nuint VirtualKeyOemCloseBrackets = 0xDD;
    private static readonly int[] VolumePresets = [100, 80, 60, 40, 20];
    private static readonly LibMpvLoudnessNormalizationMode[] LoudnessNormalizationModes =
    [
        LibMpvLoudnessNormalizationMode.Off,
        LibMpvLoudnessNormalizationMode.Standard,
        LibMpvLoudnessNormalizationMode.Strong,
    ];

    private readonly object _sync = new();
    private readonly LibMpvPlaybackWindowOptions _options;
    private readonly LibMpvPlaybackAudioController _audio;
    private readonly WindowProcedure _windowProcedure;
    private readonly TaskCompletionSource<uint> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Thread? _thread;
    private nint _window;
    private nint _videoWindow;
    private nint _volumeButton;
    private nint _bbsThreadBar;
    private nint _bbsInputEdit;
    private nint _bbsSendButton;
    private LibMpvPlaybackBbsPopup? _bbsPopup;
    private LibMpvPlaybackBbsPopup? _bbsSidePanel;
    private LibMpvPlaybackCaptionOverlay? _captionOverlay;
    private nint _panelBrush;
    private nint _inputBrush;
    private nint _borderBrush;
    private nint _separatorBrush;
    private nint _selectedBrush;
    private nint _hoverBrush;
    private nint _accentBrush;
    private bool _bbsIsLightTheme;
    private LibMpvPlaybackBbsThemePalette _bbsPalette;
    private nint _bbsPanelBrush;
    private nint _bbsInputBrush;
    private nint _bbsBorderBrush;
    private nint _bbsSeparatorBrush;
    private nint _bbsSelectedBrush;
    private nint _bbsHoverBrush;
    private nint _bbsAccentBrush;
    private bool _stopRequested;
    private bool _disposed;
    private bool _bbsUseSage = true;
    private bool _bbsCommentOverlayEnabled = true;
    private bool _bbsSidePanelEnabled;
    private int _bbsSidePanelWidth = LibMpvPlaybackWindowState.DefaultBbsSidePanelWidth;
    private bool _bbsSplitterDragging;
    private bool _bbsPosting;
    private bool _bbsHoverTimerActive;
    private string? _bbsPostError;
    private string? _lastBbsThreadBarText;
    private string? _cachedBbsThreadTitleText;
    private int _cachedBbsThreadTitleWidth;
    private string? _notifiedNextThreadKey;
    private bool _alwaysOnTop;
    private bool _borderless;
    private bool _borderlessMaximized;
    private bool _fullscreen;
    private bool _miniPlayer;
    private bool _paused;
    private double _playbackSpeed = 1.0;
    private bool _captionOverlayTimerActive;
    private WindowRectangle _preMaximizeRect;
    private WindowRectangle _preFullscreenRect;
    private WindowRectangle _preMiniPlayerRect;
    private bool _preMiniPlayerAlwaysOnTop;
    private bool _preMiniPlayerBorderless;
    private bool _preMiniPlayerBorderlessMaximized;
    private bool _preMiniPlayerMaximized;
    private LibMpvPlaybackWindowState _windowState;
    private LibMpvVideoAdjustment _videoAdjustment = LibMpvVideoAdjustment.Default;
    private string? _statusStatsText;
    private LibMpvPlaybackChannelStatus? _channelStatus;
    private LibMpvPlaybackStats? _lastVideoStats;
    private bool _statusBarShowClock;
    private nint _statusTooltip;
    private string? _lastStatusTooltipText;
    private int _nativeVideoWidth;
    private int _nativeVideoHeight;
    private bool _autoResizeTo100PercentOnStart;
    private bool _appliedInitialAutoResize;
    private bool _userResized;
    private readonly object _timeshiftSync = new();
    private double _timeshiftPositionSeconds;
    private double _timeshiftDurationSeconds;
    private double? _timeshiftCacheEndSeconds;
    private double? _clipStartSeconds;
    private double? _clipEndSeconds;
    private bool _clipExportInProgress;
    private bool _timeshiftRecordingActive = true;
    private bool _timeshiftDragging;
    private double _timeshiftDragSeconds;
    private static readonly double[] TimeshiftSpeedCycle = [1.0, 1.25, 1.5, 2.0, 0.75];
    private readonly LibMpvMouseGestureTracker _gestureTracker = new();
    private bool _mouseGesturesEnabled;
    private LibMpvRightWheelAction _rightWheelAction;
    private LibMpvMouseGestureAction _middleClickAction;
    private Dictionary<string, string>? _mouseGestureBindings;
    private readonly string? _channelVolumeKey;
    private readonly bool _restoredChannelVolume;
    private bool _perChannelVolumeEnabled;
    private bool _hasRememberedChannelVolume;
    private int _loudnessNormalizationValue;
    private double _audioDelaySeconds;
    private LibMpvVideoTransform _videoTransform = LibMpvVideoTransform.Default;
    private int _hardwareDecodeModeValue;
    private string? _screenshotOutputDirectory;
    private bool _exclusiveAudioFocusEnabled;
    private bool _exclusiveAudioMuted;
    private readonly Guid _exclusiveFocusWindowId = Guid.NewGuid();

    public LibMpvPlaybackWindowHost(LibMpvPlaybackWindowOptions? options = null)
    {
        _options = options is null ? new() : options with { };
        _bbsIsLightTheme = _options.InitialLightTheme;
        _bbsPalette = LibMpvPlaybackBbsThemePalette.For(_bbsIsLightTheme);
        var initialState = (_options.InitialWindowState ?? LibMpvPlaybackWindowState.Default with
        {
            VideoWidth = _options.VideoWidth,
            VideoHeight = _options.VideoHeight,
            Volume = _options.InitialAudioState.Volume,
            Muted = _options.InitialAudioState.Muted,
        }).Normalized();
        _windowState = initialState;
        _alwaysOnTop = initialState.AlwaysOnTop;
        _borderless = initialState.Borderless;
        _bbsUseSage = initialState.BbsUseSage;
        _bbsCommentOverlayEnabled = initialState.BbsCommentOverlayEnabled;
        _bbsSidePanelEnabled = initialState.BbsSidePanelEnabled;
        _bbsSidePanelWidth = initialState.BbsSidePanelWidth;
        _autoResizeTo100PercentOnStart = initialState.AutoResizeTo100PercentOnStart;
        _mouseGesturesEnabled = initialState.MouseGesturesEnabled;
        _rightWheelAction = initialState.RightWheelAction;
        _middleClickAction = initialState.MiddleClickAction;
        _mouseGestureBindings = initialState.MouseGestureBindings;
        _channelVolumeKey = LibMpvPlaybackWindowState.NormalizeChannelVolumeKey(_options.ChannelName);
        _perChannelVolumeEnabled = initialState.PerChannelVolumeEnabled;
        _loudnessNormalizationValue = (int)initialState.LoudnessNormalization;
        _hardwareDecodeModeValue = (int)initialState.HardwareDecodeMode;
        _screenshotOutputDirectory = initialState.ScreenshotOutputDirectory;
        _exclusiveAudioFocusEnabled = initialState.ExclusiveAudioFocusEnabled;
        _channelStatus = _options.InitialChannelStatus;
        _statusBarShowClock = initialState.StatusBarShowClock;
        var restored = false;
        var initialAudio = _options.InitialWindowState is not null
            ? initialState.ResolveInitialAudioState(_options.ChannelName, out restored)
            : initialState.AudioState;
        _restoredChannelVolume = restored;
        _hasRememberedChannelVolume = restored || initialState.TryGetChannelVolume(_options.ChannelName, out _);
        _audio = new(initialAudio);
        _audio.StateChanged += state =>
        {
            AudioStateChanged?.Invoke(state);
            EffectiveMuteChanged?.Invoke(state.Muted || Volatile.Read(ref _exclusiveAudioMuted));
            if (_perChannelVolumeEnabled && _channelVolumeKey is not null)
            {
                _hasRememberedChannelVolume = true;
                UpdateSavedWindowState(s =>
                    s.WithChannelVolume(_channelVolumeKey, state.Volume) with { Volume = state.Volume, Muted = state.Muted });
            }
            else
            {
                UpdateSavedWindowState(s => s with { Volume = state.Volume, Muted = state.Muted });
            }
        };
        _windowProcedure = ProcessWindowMessage;
    }

    public event Action<LibMpvPlaybackAudioState>? AudioStateChanged;

    public event Action<LibMpvPlaybackWindowState>? WindowStateChanged;

    public event Action? ScreenshotRequested;

    public event Action<bool>? PauseChanged;

    public event Action<double>? SpeedChanged;

    public event Action? ReloadRequested;

    public event Action<double>? SeekRequested;

    public event Action<double>? SeekAbsoluteRequested;

    public event Action? SeekToStartRequested;

    public event Action? JumpToLiveRequested;

    public event Action<TimeSpan, TimeSpan>? ClipExportRequested;

    private bool SupportsClipExport => IsTimeshift && _options.SupportsClipExport;

    public void SetClipExportInProgress(bool inProgress)
    {
        lock (_timeshiftSync)
        {
            _clipExportInProgress = inProgress;
        }

        nint window;
        lock (_sync)
        {
            window = _window;
        }

        if (window != 0 && IsWindow(window))
        {
            _ = PostMessageW(window, WindowMessageTimeshiftInvalidate, 0, 0);
        }
    }

    public Func<(IReadOnlyList<LibMpvAudioDevice> Devices, string? CurrentDevice)>? AudioDevicesProvider { get; set; }

    public event Action<string>? AudioDeviceSelected;

    public event Action<LibMpvVideoAdjustment, string>? VideoAdjustmentChanged;

    public event Action<string, int>? OsdMessageRequested;

    public event Action<LibMpvLoudnessNormalizationMode>? LoudnessNormalizationChanged;

    public event Action<double>? AudioDelayChanged;

    public event Action<LibMpvVideoTransform, string>? VideoTransformChanged;

    public event Action<LibMpvHardwareDecodeMode>? HardwareDecodeModeChanged;

    public event Action? ScreenshotClipboardRequested;

    public event Action<bool>? EffectiveMuteChanged;

    public event Action<Func<LibMpvPlaybackWindowState, LibMpvPlaybackWindowState>>? WindowStateMutationRequested;

    public Func<int>? RememberedChannelVolumeCountProvider { get; set; }

    public LibMpvLoudnessNormalizationMode LoudnessNormalization =>
        (LibMpvLoudnessNormalizationMode)Volatile.Read(ref _loudnessNormalizationValue);

    public LibMpvHardwareDecodeMode HardwareDecodeMode =>
        LibMpvHardwareDecodeModes.Normalize((LibMpvHardwareDecodeMode)Volatile.Read(ref _hardwareDecodeModeValue));

    public string? ScreenshotOutputDirectory
    {
        get { lock (_sync) { return _screenshotOutputDirectory; } }
    }

    public bool ExclusiveAudioFocusEnabled => Volatile.Read(ref _exclusiveAudioFocusEnabled);

    public bool EffectiveMuted => _audio.Current.Muted || Volatile.Read(ref _exclusiveAudioMuted);

    public bool RestoredChannelVolume => _restoredChannelVolume;

    public void UpdateStatusStats(string? statsText)
    {
        Volatile.Write(ref _statusStatsText, statsText);
    }

    public void UpdateChannelStatus(LibMpvPlaybackChannelStatus? status)
    {
        var previous = Volatile.Read(ref _channelStatus);
        if (Equals(previous, status))
        {
            return;
        }

        Volatile.Write(ref _channelStatus, status);
        nint window;
        lock (_sync)
        {
            window = _window;
        }

        if (window != 0 && IsWindow(window))
        {
            _ = PostMessageW(window, WindowMessageStatusUpdated, 0, 0);
        }
    }

    public void UpdateTimeshiftProgress(
        double positionSeconds,
        double durationSeconds,
        double? cacheEndSeconds,
        bool isRecordingActive,
        bool? isPaused)
    {
        lock (_timeshiftSync)
        {
            _timeshiftPositionSeconds = double.IsFinite(positionSeconds) ? Math.Max(0.0, positionSeconds) : 0.0;
            _timeshiftDurationSeconds = double.IsFinite(durationSeconds) ? Math.Max(0.0, durationSeconds) : 0.0;
            _timeshiftCacheEndSeconds = cacheEndSeconds is { } end && double.IsFinite(end) ? Math.Max(0.0, end) : null;
            _timeshiftRecordingActive = isRecordingActive;
            if (isPaused.HasValue)
            {
                _paused = isPaused.Value;
            }
        }

        nint window;
        lock (_sync)
        {
            window = _window;
        }

        if (window != 0 && IsWindow(window))
        {
            _ = PostMessageW(window, WindowMessageTimeshiftInvalidate, 0, 0);
        }
    }

    public void UpdateVideoStats(LibMpvPlaybackStats stats)
    {
        ArgumentNullException.ThrowIfNull(stats);
        var previousStats = Volatile.Read(ref _lastVideoStats);
        Volatile.Write(ref _lastVideoStats, stats);
        var formatted = stats.FormatCompact();
        if (!string.IsNullOrEmpty(formatted))
        {
            Volatile.Write(ref _statusStatsText, formatted);
        }

        var resolutionChanged = previousStats?.VideoWidth != stats.VideoWidth ||
                                previousStats?.VideoHeight != stats.VideoHeight;
        if (resolutionChanged)
        {
            nint statusWindow;
            lock (_sync)
            {
                statusWindow = _window;
            }

            if (statusWindow != 0 && IsWindow(statusWindow))
            {
                _ = PostMessageW(statusWindow, WindowMessageStatusUpdated, 0, 0);
            }
        }

        if (stats.VideoWidth <= 0 || stats.VideoHeight <= 0)
        {
            return;
        }

        Volatile.Write(ref _nativeVideoWidth, stats.VideoWidth);
        Volatile.Write(ref _nativeVideoHeight, stats.VideoHeight);

        if (!_autoResizeTo100PercentOnStart || _appliedInitialAutoResize || _userResized)
        {
            return;
        }

        nint window;
        lock (_sync)
        {
            window = _window;
        }

        if (window != 0 && IsWindow(window))
        {
            _ = PostMessageW(window, WindowMessageApplyAutoScale, 0, 0);
        }
    }

    public LibMpvPlaybackAudioState AudioState => _audio.Current;

    public bool BbsCommentOverlayEnabled => Volatile.Read(ref _bbsCommentOverlayEnabled);

    public bool BbsSidePanelEnabled => Volatile.Read(ref _bbsSidePanelEnabled);

    public PeerCast.Nova.Playback.Bbs.BbsNgFilter CurrentBbsNgFilter => WindowState.CreateBbsNgFilter();

    public LibMpvPlaybackWindowState WindowState
    {
        get
        {
            lock (_sync)
            {
                return _windowState;
            }
        }
    }

    public Task Closed => _closed.Task;

    public async ValueTask<uint> StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            throw new LibMpvPlaybackException("Embedded libmpv playback requires Windows.");
        }

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_thread is not null)
            {
                throw new InvalidOperationException("The embedded playback window has already been started.");
            }

            _thread = new Thread(RunWindowThread)
            {
                IsBackground = true,
                Name = "PeerCastNova-LibMpvWindow",
            };
            if (OperatingSystem.IsWindows())
            {
                _thread.SetApartmentState(ApartmentState.STA);
            }
            _thread.Start();
        }

        try
        {
            var windowId = await _started.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (windowId != 0)
            {
                LibMpvExclusiveAudioFocusCoordinator.Shared.Register(
                    _exclusiveFocusWindowId,
                    SetExclusiveAudioMuted,
                    _exclusiveAudioFocusEnabled);
            }

            return windowId;
        }
        catch (OperationCanceledException)
        {
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        LibMpvExclusiveAudioFocusCoordinator.Shared.Unregister(_exclusiveFocusWindowId);
        nint window;
        lock (_sync)
        {
            if (_disposed)
            {
                window = 0;
            }
            else
            {
                _disposed = true;
                _stopRequested = true;
                window = _window;
            }
        }

        if (window != 0 && IsWindow(window))
        {
            _ = PostMessageW(window, WindowMessageClose, 0, 0);
        }

        if (_thread is not null)
        {
            try
            {
                await _closed.Task.ConfigureAwait(false);
            }
            catch (LibMpvPlaybackException)
            {
                // Window startup or runtime failure is already reported to observers.
            }
        }
    }

    private void UpdateSavedWindowState(Func<LibMpvPlaybackWindowState, LibMpvPlaybackWindowState> updater)
    {
        LibMpvPlaybackWindowState updated;
        lock (_sync)
        {
            var next = updater(_windowState).Normalized();
            if (next != _windowState)
            {
                _windowState = next;
            }

            updated = _windowState;
        }

        WindowStateChanged?.Invoke(updated);
        WindowStateMutationRequested?.Invoke(updater);
    }

    private void SyncControls()
    {
        var state = _audio.Current;
        if (_volumeButton != 0)
        {
            var label = EffectiveMuted ? "Muted" : state.FormatVolumeLabel();
            _ = SetWindowTextW(_volumeButton, label);
            _ = InvalidateRect(_volumeButton, 0, true);
        }
    }

    private void FailStart(string message)
    {
        var exception = new LibMpvPlaybackException(message);
        _started.TrySetException(exception);
        _closed.TrySetException(exception);
    }
}
