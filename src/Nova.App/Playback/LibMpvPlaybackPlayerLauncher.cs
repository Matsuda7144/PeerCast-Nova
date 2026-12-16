using System.Globalization;
using PeerCast.Nova.Playback;
using PeerCast.Nova.Playback.Bbs;
using PeerCast.Nova.Windows;

namespace PeerCast.Nova.App;

internal sealed partial class LibMpvPlaybackPlayerLauncher : IDailyPlaybackPlayerLauncher
{
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(15);
    private readonly string _libraryPath;
    private readonly LibMpvPlaybackAudioSessionStore _audioStore;
    private readonly bool _lowLatency;
    private readonly Func<string, ILibMpvPlaybackClient> _openClient;
    private readonly Func<DailyPlaybackPlayerSource, LibMpvPlaybackAudioState, CancellationToken, ValueTask<ILibMpvPlaybackWindow>> _openWindow;

    public LibMpvPlaybackPlayerLauncher(
        string libraryPath,
        LibMpvPlaybackAudioSessionStore? audioStore = null,
        bool lowLatency = false,
        LibMpvPlaybackWindowStateStore? windowStateStore = null)
        : this(
            libraryPath,
            LibMpvPlaybackClient.Open,
            (source, initialAudio, token) => OpenWindowAsync(source, initialAudio, windowStateStore, token),
            audioStore,
            lowLatency)
    {
    }

    internal LibMpvPlaybackPlayerLauncher(
        string libraryPath,
        Func<string, ILibMpvPlaybackClient> openClient,
        Func<CancellationToken, ValueTask<ILibMpvPlaybackWindow>> openWindow,
        LibMpvPlaybackAudioSessionStore? audioStore = null,
        bool lowLatency = false)
        : this(
            libraryPath,
            openClient,
            (_, _, cancellationToken) => openWindow(cancellationToken),
            audioStore,
            lowLatency)
    {
    }

    internal LibMpvPlaybackPlayerLauncher(
        string libraryPath,
        Func<string, ILibMpvPlaybackClient> openClient,
        Func<DailyPlaybackPlayerSource, LibMpvPlaybackAudioState, CancellationToken, ValueTask<ILibMpvPlaybackWindow>> openWindow,
        LibMpvPlaybackAudioSessionStore? audioStore = null,
        bool lowLatency = false)
    {
        _libraryPath = libraryPath;
        _audioStore = audioStore ?? new();
        _lowLatency = lowLatency;
        _openClient = openClient;
        _openWindow = openWindow;
    }

    internal static bool ShouldShowBbsPostOsd(bool overlayEnabled, int postCount) =>
        overlayEnabled && postCount > 0;

    internal static BbsPost? SelectBbsPostForOsd(
        bool overlayEnabled,
        IReadOnlyList<BbsPost> posts,
        BbsNgFilter? ngFilter)
    {
        if (!ShouldShowBbsPostOsd(overlayEnabled, posts.Count))
        {
            return null;
        }

        return ngFilter is { IsEmpty: false }
            ? ngFilter.FindLatestVisiblePost(posts)
            : posts[^1];
    }

    internal static bool IsLibraryPath(string path) =>
        GenesisGuiNextPlaybackSettings.IsSafeLocalBinaryPath(path, ".dll");

    public void ValidateConfiguration()
    {
        if (!IsLibraryPath(_libraryPath) || !File.Exists(_libraryPath))
        {
            throw new LibMpvPlaybackException(
                "Specify an existing absolute libmpv DLL path in Playback Settings or with --libmpv-library.");
        }
    }

    public async ValueTask<IDailyPlaybackPlayerLifetime> LaunchAsync(
        DailyPlaybackPlayerSource source,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateConfiguration();
        var validUrl = source.IsLocalRecordedFile
            ? IsLocalRecordedFilePath(source.StreamUrl)
            : source.IsTimeshift
                ? IsTimeshiftLoopbackStream(source.StreamUrl, source.Container)
                : IsLoopbackStream(source.StreamUrl, source.Container);
        if (!validUrl)
        {
            throw new LibMpvPlaybackException(source.IsLocalRecordedFile
                ? "指定された録画ファイルが見つからないか、再生に対応していない形式です。"
                : "Embedded playback requires Nova's loopback HTTP stream URL for the selected format.");
        }

        var window = await _openWindow(source, _audioStore.Current, cancellationToken).ConfigureAwait(false);
        var lifetime = new Lifetime(window, () => _openClient(_libraryPath), source, _audioStore, _lowLatency);
        try
        {
            await lifetime.WaitUntilReadyAsync(cancellationToken).ConfigureAwait(false);
            return lifetime;
        }
        catch
        {
            await lifetime.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal static bool IsLoopbackStream(string url, PlaybackMediaContainer container)
    {
        var pathPrefix = container switch
        {
            PlaybackMediaContainer.FlashVideo => "/stream/",
            PlaybackMediaContainer.FragmentedMp4 => "/fmp4/",
            _ => null,
        };

        if (pathPrefix is null ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttp ||
            uri.Host != "127.0.0.1" ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            !uri.AbsolutePath.StartsWith(pathPrefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(uri.AbsolutePath.AsSpan(pathPrefix.Length), "N", out var channelId) ||
            channelId == Guid.Empty)
        {
            return false;
        }

        // The preview accepts the exact authority and path emitted by Nova.
        // Do not pass URI aliases or a rewritten path to libmpv.
        return container != PlaybackMediaContainer.FragmentedMp4 ||
            (uri.Port > 0 && url == string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{uri.Port}{uri.AbsolutePath}"));
    }

    internal static bool IsLocalRecordedFilePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) ||
            path.Any(char.IsControl) ||
            GenesisGuiNextPlaybackSettings.IsUncOrDevicePath(path) ||
            !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        var fileName = Path.GetFileName(path);
        if (string.IsNullOrEmpty(fileName) || fileName.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        var ext = Path.GetExtension(fileName);
        if (!string.Equals(ext, ".flv", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(ext, ".mp4", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(ext, ".bin", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return File.Exists(path);
    }

    internal static bool IsTimeshiftLoopbackStream(string url, PlaybackMediaContainer container)
    {
        if (container != PlaybackMediaContainer.FlashVideo ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttp ||
            uri.Host != "127.0.0.1" ||
            uri.Port <= 0 ||
            uri.UserInfo.Length != 0 ||
            uri.Fragment.Length != 0)
        {
            return false;
        }

        const string prefix = "/timeshift/";
        if (!uri.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal) ||
            uri.AbsolutePath.Length != prefix.Length + 32 ||
            !Guid.TryParseExact(uri.AbsolutePath.AsSpan(prefix.Length), "N", out var sessionId) ||
            sessionId == Guid.Empty)
        {
            return false;
        }

        if (string.IsNullOrEmpty(uri.Query))
        {
            return true;
        }

        var query = uri.Query.AsSpan(1);
        if (query.SequenceEqual("live=1"))
        {
            return true;
        }

        return query.StartsWith("startMs=", StringComparison.Ordinal) &&
            uint.TryParse(query["startMs=".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out _);
    }

    private static async ValueTask<ILibMpvPlaybackWindow> OpenWindowAsync(
        DailyPlaybackPlayerSource source,
        LibMpvPlaybackAudioState initialAudio,
        LibMpvPlaybackWindowStateStore? windowStateStore,
        CancellationToken cancellationToken)
    {
        var format = source.IsLocalRecordedFile &&
                     string.Equals(Path.GetExtension(source.StreamUrl), ".mp4", StringComparison.OrdinalIgnoreCase)
            ? "MP4"
            : source.Container == PlaybackMediaContainer.FragmentedMp4
                ? "fMP4"
                : "FLV";
        var prefix = source.IsLocalRecordedFile
            ? "[録画再生] "
            : source.IsTimeshift
                ? "[追っかけ] "
                : string.Empty;
        var title = string.IsNullOrWhiteSpace(source.ChannelName)
            ? $"PeerCast Nova - {prefix}{format} Playback"
            : $"PeerCast Nova - {prefix}{source.ChannelName.Trim()}";
        var statusLabel = string.IsNullOrWhiteSpace(source.ChannelName)
            ? $"{prefix}{format}"
            : $"{prefix}{source.ChannelName.Trim()} ({format})";
        PlaybackBbsSession? bbsSession = BbsUrlParser.TryParse(source.ContactUrl, out var bbsTarget)
            ? new PlaybackBbsSession(bbsTarget!)
            : null;
        var initialWindowState = windowStateStore?.Current;
        var initialResolvedAudio = initialWindowState?.ResolveInitialAudioState(source.ChannelName, out _) ?? initialAudio;
        var host = new LibMpvPlaybackWindowHost(new()
        {
            Title = title,
            ChannelName = source.ChannelName,
            StatusLabel = statusLabel,
            ContactUrl = GenesisContactUrl.Normalize(source.ContactUrl),
            VideoWidth = initialWindowState?.VideoWidth ?? 960,
            VideoHeight = initialWindowState?.VideoHeight ?? 540,
            InitialAudioState = initialResolvedAudio,
            InitialWindowState = initialWindowState,
            BbsSession = bbsSession,
            IsTimeshift = source.IsTimeshift || source.IsLocalRecordedFile,
            SupportsClipExport = source.ClipExportHandler is not null,
            ClipOutputDirectory = source.ClipOutputDirectory,
            InitialLightTheme = GenesisGuiNextDesign.IsLightTheme,
        });
        Action<Func<LibMpvPlaybackWindowState, LibMpvPlaybackWindowState>>? applyWindowStateMutation = null;
        if (windowStateStore is not null)
        {
            applyWindowStateMutation = mutation => _ = windowStateStore.Update(mutation);
            host.WindowStateMutationRequested += applyWindowStateMutation;
            host.RememberedChannelVolumeCountProvider = () => windowStateStore.Current.RememberedChannelVolumeCount;
        }

        try
        {
            var windowId = await host.StartAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (windowId == 0)
            {
                throw new LibMpvPlaybackException("The embedded playback window could not be opened.");
            }

            bbsSession?.Start();
            return new PlaybackWindow(host, windowId, bbsSession, windowStateStore, applyWindowStateMutation);
        }
        catch
        {
            if (applyWindowStateMutation is not null)
            {
                host.WindowStateMutationRequested -= applyWindowStateMutation;
            }

            host.RememberedChannelVolumeCountProvider = null;

            await host.DisposeAsync().ConfigureAwait(false);
            if (bbsSession is not null)
            {
                await bbsSession.DisposeAsync().ConfigureAwait(false);
            }

            throw;
        }
    }

    private sealed class PlaybackWindow : ILibMpvPlaybackWindow
    {
        private readonly LibMpvPlaybackWindowHost _host;
        private readonly PlaybackBbsSession? _bbsSession;
        private readonly LibMpvPlaybackWindowStateStore? _windowStateStore;
        private readonly Action<Func<LibMpvPlaybackWindowState, LibMpvPlaybackWindowState>>? _applyWindowStateMutation;

        public PlaybackWindow(
            LibMpvPlaybackWindowHost host,
            uint windowId,
            PlaybackBbsSession? bbsSession,
            LibMpvPlaybackWindowStateStore? windowStateStore,
            Action<Func<LibMpvPlaybackWindowState, LibMpvPlaybackWindowState>>? applyWindowStateMutation = null)
        {
            _host = host;
            _bbsSession = bbsSession;
            _windowStateStore = windowStateStore;
            _applyWindowStateMutation = applyWindowStateMutation;
            WindowId = windowId;
            _host.AudioStateChanged += OnAudioStateChanged;
            _host.LoudnessNormalizationChanged += OnLoudnessNormalizationChanged;
            _host.ScreenshotRequested += OnScreenshotRequested;
            _host.PauseChanged += OnPauseChanged;
            _host.SpeedChanged += OnSpeedChanged;
            _host.ReloadRequested += OnReloadRequested;
            _host.SeekRequested += OnSeekRequested;
            _host.SeekAbsoluteRequested += OnSeekAbsoluteRequested;
            _host.SeekToStartRequested += OnSeekToStartRequested;
            _host.JumpToLiveRequested += OnJumpToLiveRequested;
            _host.ClipExportRequested += OnClipExportRequested;
            _host.AudioDeviceSelected += OnAudioDeviceSelected;
            _host.VideoAdjustmentChanged += OnVideoAdjustmentChanged;
            _host.AudioDelayChanged += OnAudioDelayChanged;
            _host.VideoTransformChanged += OnVideoTransformChanged;
            _host.HardwareDecodeModeChanged += OnHardwareDecodeModeChanged;
            _host.ScreenshotClipboardRequested += OnScreenshotClipboardRequested;
            _host.EffectiveMuteChanged += OnEffectiveMuteChanged;
            _host.OsdMessageRequested += OnOsdMessageRequested;
            GenesisGuiNextDesign.ThemeChanged += OnDesignThemeChanged;
            _host.SetLightTheme(GenesisGuiNextDesign.IsLightTheme);
        }

        public uint WindowId { get; }
        public LibMpvPlaybackAudioState AudioState => _host.AudioState;
        public LibMpvLoudnessNormalizationMode LoudnessNormalization => _host.LoudnessNormalization;
        public LibMpvHardwareDecodeMode HardwareDecodeMode => _host.HardwareDecodeMode;
        public string? ScreenshotOutputDirectory => _host.ScreenshotOutputDirectory;
        public bool EffectiveMuted => _host.EffectiveMuted;
        public bool RestoredChannelVolume => _host.RestoredChannelVolume;
        public PlaybackBbsSession? BbsSession => _bbsSession;
        public bool BbsCommentOverlayEnabled => _host.BbsCommentOverlayEnabled;
        public BbsNgFilter BbsNgFilter => _host.CurrentBbsNgFilter;
        public event Action<LibMpvPlaybackAudioState>? AudioStateChanged;
        public event Action<LibMpvLoudnessNormalizationMode>? LoudnessNormalizationChanged;
        public event Action? ScreenshotRequested;
        public event Action<bool>? PauseChanged;
        public event Action<double>? SpeedChanged;
        public event Action? ReloadRequested;
        public event Action<double>? SeekRequested;
        public event Action<double>? SeekAbsoluteRequested;
        public event Action? SeekToStartRequested;
        public event Action? JumpToLiveRequested;
        public event Action<TimeSpan, TimeSpan>? ClipExportRequested;
        public event Action<string>? AudioDeviceSelected;
        public Func<(IReadOnlyList<LibMpvAudioDevice> Devices, string? CurrentDevice)>? AudioDevicesProvider
        {
            get => _host.AudioDevicesProvider;
            set => _host.AudioDevicesProvider = value;
        }
        public event Action<LibMpvVideoAdjustment, string>? VideoAdjustmentChanged;
        public event Action<double>? AudioDelayChanged;
        public event Action<LibMpvVideoTransform, string>? VideoTransformChanged;
        public event Action<LibMpvHardwareDecodeMode>? HardwareDecodeModeChanged;
        public event Action? ScreenshotClipboardRequested;
        public event Action<bool>? EffectiveMuteChanged;
        public event Action<string, int>? OsdMessageRequested;
        public Task Closed => _host.Closed;

        public void UpdateStatusStats(string? statsText) => _host.UpdateStatusStats(statsText);

        public void UpdateVideoStats(LibMpvPlaybackStats stats) => _host.UpdateVideoStats(stats);

        public void UpdateTimeshiftProgress(
            double positionSeconds,
            double durationSeconds,
            double? cacheEndSeconds,
            bool isRecordingActive,
            bool? isPaused) =>
            _host.UpdateTimeshiftProgress(positionSeconds, durationSeconds, cacheEndSeconds, isRecordingActive, isPaused);

        public void SetClipExportInProgress(bool inProgress) => _host.SetClipExportInProgress(inProgress);

        public async ValueTask DisposeAsync()
        {
            GenesisGuiNextDesign.ThemeChanged -= OnDesignThemeChanged;
            _host.AudioStateChanged -= OnAudioStateChanged;
            _host.LoudnessNormalizationChanged -= OnLoudnessNormalizationChanged;
            _host.ScreenshotRequested -= OnScreenshotRequested;
            _host.PauseChanged -= OnPauseChanged;
            _host.SpeedChanged -= OnSpeedChanged;
            _host.ReloadRequested -= OnReloadRequested;
            _host.SeekRequested -= OnSeekRequested;
            _host.SeekAbsoluteRequested -= OnSeekAbsoluteRequested;
            _host.SeekToStartRequested -= OnSeekToStartRequested;
            _host.JumpToLiveRequested -= OnJumpToLiveRequested;
            _host.ClipExportRequested -= OnClipExportRequested;
            _host.AudioDeviceSelected -= OnAudioDeviceSelected;
            _host.VideoAdjustmentChanged -= OnVideoAdjustmentChanged;
            _host.AudioDelayChanged -= OnAudioDelayChanged;
            _host.VideoTransformChanged -= OnVideoTransformChanged;
            _host.HardwareDecodeModeChanged -= OnHardwareDecodeModeChanged;
            _host.ScreenshotClipboardRequested -= OnScreenshotClipboardRequested;
            _host.EffectiveMuteChanged -= OnEffectiveMuteChanged;
            _host.OsdMessageRequested -= OnOsdMessageRequested;
            _host.AudioDevicesProvider = null;
            _host.RememberedChannelVolumeCountProvider = null;
            if (_applyWindowStateMutation is not null)
            {
                _host.WindowStateMutationRequested -= _applyWindowStateMutation;
            }

            if (_windowStateStore is not null)
            {
                var last = _host.WindowState;
                _ = _windowStateStore.Update(s => s with
                {
                    Left = last.Left,
                    Top = last.Top,
                    VideoWidth = last.VideoWidth,
                    VideoHeight = last.VideoHeight,
                });
            }

            await _host.DisposeAsync().ConfigureAwait(false);
            if (_bbsSession is not null)
            {
                await _bbsSession.DisposeAsync().ConfigureAwait(false);
            }
        }

        private void OnAudioStateChanged(LibMpvPlaybackAudioState state) =>
            AudioStateChanged?.Invoke(state);

        private void OnLoudnessNormalizationChanged(LibMpvLoudnessNormalizationMode mode) =>
            LoudnessNormalizationChanged?.Invoke(mode);

        private void OnScreenshotRequested() =>
            ScreenshotRequested?.Invoke();

        private void OnPauseChanged(bool paused) =>
            PauseChanged?.Invoke(paused);

        private void OnSpeedChanged(double speed) =>
            SpeedChanged?.Invoke(speed);

        private void OnReloadRequested() =>
            ReloadRequested?.Invoke();

        private void OnSeekRequested(double seconds) =>
            SeekRequested?.Invoke(seconds);

        private void OnSeekAbsoluteRequested(double seconds) =>
            SeekAbsoluteRequested?.Invoke(seconds);

        private void OnSeekToStartRequested() =>
            SeekToStartRequested?.Invoke();

        private void OnJumpToLiveRequested() =>
            JumpToLiveRequested?.Invoke();

        private void OnClipExportRequested(TimeSpan start, TimeSpan end) =>
            ClipExportRequested?.Invoke(start, end);

        private void OnAudioDeviceSelected(string deviceName) =>
            AudioDeviceSelected?.Invoke(deviceName);

        private void OnVideoAdjustmentChanged(LibMpvVideoAdjustment adjustment, string summary) =>
            VideoAdjustmentChanged?.Invoke(adjustment, summary);

        private void OnAudioDelayChanged(double seconds) =>
            AudioDelayChanged?.Invoke(seconds);

        private void OnVideoTransformChanged(LibMpvVideoTransform transform, string summary) =>
            VideoTransformChanged?.Invoke(transform, summary);

        private void OnHardwareDecodeModeChanged(LibMpvHardwareDecodeMode mode) =>
            HardwareDecodeModeChanged?.Invoke(mode);

        private void OnScreenshotClipboardRequested() =>
            ScreenshotClipboardRequested?.Invoke();

        private void OnEffectiveMuteChanged(bool muted) =>
            EffectiveMuteChanged?.Invoke(muted);

        private void OnOsdMessageRequested(string text, int durationMs) =>
            OsdMessageRequested?.Invoke(text, durationMs);

        private void OnDesignThemeChanged() =>
            _host.SetLightTheme(GenesisGuiNextDesign.IsLightTheme);
    }
}
