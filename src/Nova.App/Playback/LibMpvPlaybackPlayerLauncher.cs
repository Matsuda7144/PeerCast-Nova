using System.Globalization;
using PeerCast.Nova.Playback;
using PeerCast.Nova.Playback.Bbs;
using PeerCast.Nova.Windows;

namespace PeerCast.Nova.App;

internal interface ILibMpvPlaybackWindow : IAsyncDisposable
{
    uint WindowId { get; }
    LibMpvPlaybackAudioState AudioState { get; }
    LibMpvLoudnessNormalizationMode LoudnessNormalization => LibMpvLoudnessNormalizationMode.Off;
    bool RestoredChannelVolume => false;
    PlaybackBbsSession? BbsSession => null;
    bool BbsCommentOverlayEnabled => true;
    BbsNgFilter BbsNgFilter => BbsNgFilter.Empty;
    event Action<LibMpvPlaybackAudioState>? AudioStateChanged;
    event Action<LibMpvLoudnessNormalizationMode>? LoudnessNormalizationChanged { add { } remove { } }
    event Action? ScreenshotRequested { add { } remove { } }
    event Action<bool>? PauseChanged { add { } remove { } }
    event Action<double>? SpeedChanged { add { } remove { } }
    event Action? ReloadRequested { add { } remove { } }
    event Action<double>? SeekRequested { add { } remove { } }
    event Action<double>? SeekAbsoluteRequested { add { } remove { } }
    event Action? SeekToStartRequested { add { } remove { } }
    event Action? JumpToLiveRequested { add { } remove { } }
    event Action<TimeSpan, TimeSpan>? ClipExportRequested { add { } remove { } }
    void SetClipExportInProgress(bool inProgress) { }
    Func<(IReadOnlyList<LibMpvAudioDevice> Devices, string? CurrentDevice)>? AudioDevicesProvider { get => null; set { } }
    event Action<string>? AudioDeviceSelected { add { } remove { } }
    event Action<LibMpvVideoAdjustment, string>? VideoAdjustmentChanged { add { } remove { } }
    event Action<string, int>? OsdMessageRequested { add { } remove { } }
    void UpdateStatusStats(string? statsText) { }
    void UpdateVideoStats(LibMpvPlaybackStats stats) { }
    void UpdateTimeshiftProgress(double positionSeconds, double durationSeconds, double? cacheEndSeconds, bool isRecordingActive, bool? isPaused) { }
    Task Closed { get; }
}

internal sealed class LibMpvPlaybackAudioSessionStore
{
    private readonly object _sync = new();
    private LibMpvPlaybackAudioState _state;

    public LibMpvPlaybackAudioSessionStore(LibMpvPlaybackAudioState? initialState = null)
    {
        _state = (initialState ?? LibMpvPlaybackAudioState.Default).Normalized();
    }

    public LibMpvPlaybackAudioState Current
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public void Update(LibMpvPlaybackAudioState state)
    {
        var normalized = state.Normalized();
        lock (_sync)
        {
            _state = normalized;
        }
    }
}

internal sealed class LibMpvPlaybackPlayerLauncher : IDailyPlaybackPlayerLauncher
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
        Path.IsPathFullyQualified(path) &&
        string.Equals(Path.GetExtension(path), ".dll", StringComparison.OrdinalIgnoreCase);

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
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        var ext = Path.GetExtension(path);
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
            _host.OsdMessageRequested += OnOsdMessageRequested;
            GenesisGuiNextDesign.ThemeChanged += OnDesignThemeChanged;
            _host.SetLightTheme(GenesisGuiNextDesign.IsLightTheme);
        }

        public uint WindowId { get; }
        public LibMpvPlaybackAudioState AudioState => _host.AudioState;
        public LibMpvLoudnessNormalizationMode LoudnessNormalization => _host.LoudnessNormalization;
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

        private void OnOsdMessageRequested(string text, int durationMs) =>
            OsdMessageRequested?.Invoke(text, durationMs);

        private void OnDesignThemeChanged() =>
            _host.SetLightTheme(GenesisGuiNextDesign.IsLightTheme);
    }

    private sealed class Lifetime : IDailyPlaybackPlayerLifetime
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly TaskCompletionSource _fileLoaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly LibMpvPlaybackAudioSessionStore _audioStore;
        private readonly bool _lowLatency;
        private int _disposed;

        public Lifetime(
            ILibMpvPlaybackWindow window,
            Func<ILibMpvPlaybackClient> openClient,
            DailyPlaybackPlayerSource source,
            LibMpvPlaybackAudioSessionStore audioStore,
            bool lowLatency)
        {
            _audioStore = audioStore;
            _lowLatency = lowLatency;
            Completion = RunAsync(window, openClient, source);
        }

        public Task Completion { get; }

        public async Task WaitUntilReadyAsync(CancellationToken cancellationToken)
        {
            try
            {
                await Task.WhenAny(_fileLoaded.Task, Completion)
                    .WaitAsync(OpenTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw new LibMpvPlaybackException("libmpv timed out opening the loopback HTTP stream.");
            }

            if (Completion.IsCompleted)
            {
                await Completion.ConfigureAwait(false);
                if (!_fileLoaded.Task.IsCompletedSuccessfully)
                {
                    throw new LibMpvPlaybackException("Embedded playback ended before the loopback HTTP stream opened.");
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            var ownsStop = Interlocked.Exchange(ref _disposed, 1) == 0;
            if (ownsStop)
            {
                _stop.Cancel();
            }
            try
            {
                await Completion.ConfigureAwait(false);
            }
            catch (LibMpvPlaybackException)
            {
                // Startup and playback observers receive this failure from Completion.
            }
            finally
            {
                if (ownsStop)
                {
                    _stop.Dispose();
                }
            }
        }

        private async Task RunAsync(
            ILibMpvPlaybackWindow window, Func<ILibMpvPlaybackClient> openClient, DailyPlaybackPlayerSource source)
        {
            try
            {
                var player = Task.Factory.StartNew(() => RunPlayer(window, openClient, source),
                    CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                if (await Task.WhenAny(player, window.Closed).ConfigureAwait(false) == window.Closed)
                {
                    _stop.Cancel();
                }
                await player.ConfigureAwait(false);
            }
            finally
            {
                await window.DisposeAsync().ConfigureAwait(false);
            }

            await window.Closed.ConfigureAwait(false);
        }

        private void RunPlayer(
            ILibMpvPlaybackWindow window, Func<ILibMpvPlaybackClient> openClient, DailyPlaybackPlayerSource source)
        {
            if (_stop.IsCancellationRequested)
            {
                return;
            }

            using var client = openClient();
            if (_stop.IsCancellationRequested)
            {
                return;
            }

            void OnAudioStateChanged(LibMpvPlaybackAudioState state)
            {
                var normalized = state.Normalized();
                _audioStore.Update(normalized);
                client.SetVolume(normalized.Volume);
                client.SetMuted(normalized.Muted);
            }

            void OnLoudnessNormalizationChanged(LibMpvLoudnessNormalizationMode mode)
            {
                var applied = client.SetLoudnessNormalization(mode);
                var label = LibMpvPlaybackClient.FormatLoudnessNormalizationModeLabel(mode);
                client.ShowOsdText(
                    applied || mode == LibMpvLoudnessNormalizationMode.Off
                        ? $"音量自動調整: {label}"
                        : "音量自動調整: この libmpv では利用できません",
                    1500);
            }

            void OnBbsNewPostsReceived(IReadOnlyList<BbsPost> posts)
            {
                if (SelectBbsPostForOsd(window.BbsCommentOverlayEnabled, posts, window.BbsNgFilter) is { } post)
                {
                    client.ShowOsdText(LibMpvPlaybackClient.FormatLatestPostOsdAss(post), 6000);
                }
            }

            void OnScreenshotRequested()
            {
                try
                {
                    var directory = LibMpvScreenshotPaths.ResolveDefaultDirectory();
                    Directory.CreateDirectory(directory);
                    var filePath = LibMpvScreenshotPaths.CreateFilePath(directory, DateTimeOffset.Now);
                    if (client.SaveScreenshot(filePath))
                    {
                        client.ShowOsdText($"スナップショット保存: {Path.GetFileName(filePath)}", 2500);
                    }
                }
                catch
                {
                }
            }

            void OnVideoAdjustmentChanged(LibMpvVideoAdjustment adjustment, string summary)
            {
                client.SetVideoAdjustment(adjustment);
                client.ShowOsdText(summary, 2500);
            }

            void OnOsdMessageRequested(string text, int durationMs)
            {
                if (!string.IsNullOrWhiteSpace(text))
                {
                    client.ShowOsdText(text, Math.Max(300, durationMs));
                }
            }

            void OnPauseChanged(bool paused)
            {
                client.SetPaused(paused);
                client.ShowOsdText(paused ? "一時停止" : "再生再開", 1500);
            }

            void OnSpeedChanged(double speed)
            {
                var clamped = LibMpvPlaybackClient.ClampSpeed(speed);
                client.SetSpeed(clamped);
                client.ShowOsdText($"再生速度: {LibMpvPlaybackClient.FormatSpeedLabel(clamped)}", 1500);
            }

            void OnReloadRequested()
            {
                client.SetPaused(false);
                client.SetSpeed(1.0);
                client.Reload();
                client.ShowOsdText("ストリームを再読込しました", 1500);
            }

            void OnSeekRequested(double seconds)
            {
                var clamped = LibMpvPlaybackClient.ClampSeekDelta(seconds);
                if (Math.Abs(clamped) < 0.01)
                {
                    return;
                }

                client.SeekRelative(clamped);
                client.ShowOsdText($"シーク: {LibMpvPlaybackClient.FormatSeekOsd(clamped)}", 1500);
            }

            var timeshiftGate = new object();
            var streamBaseSeconds = 0.0;
            double? lastCacheEndSeconds = null;
            double? lastObservedDurationSeconds = null;

            void OnSeekAbsoluteRequested(double targetSeconds)
            {
                if (!double.IsFinite(targetSeconds))
                {
                    return;
                }

                double? observedDuration;
                lock (timeshiftGate)
                {
                    observedDuration = lastObservedDurationSeconds;
                }

                var duration = source.TimeshiftDurationSecondsProvider?.Invoke() ?? observedDuration ?? 0.0;
                var clampedTarget = duration > 0.0
                    ? Math.Clamp(targetSeconds, 0.0, duration)
                    : Math.Max(0.0, targetSeconds);

                bool canSeekInCache;
                lock (timeshiftGate)
                {
                    canSeekInCache = clampedTarget >= streamBaseSeconds &&
                        lastCacheEndSeconds is { } cacheEnd &&
                        clampedTarget <= cacheEnd + 0.5;
                }

                if (canSeekInCache || source.TimeshiftSeekUrlBuilder is null)
                {
                    client.SeekAbsolute(clampedTarget);
                }
                else
                {
                    var targetMs = (uint)Math.Max(0, Math.Round(clampedTarget * 1000.0));
                    var seekUrl = source.TimeshiftSeekUrlBuilder(targetMs);
                    lock (timeshiftGate)
                    {
                        streamBaseSeconds = clampedTarget;
                        lastCacheEndSeconds = null;
                    }

                    client.ReloadUrl(seekUrl);
                }

                client.ShowOsdText($"シーク: {LibMpvPlaybackWindowHost.FormatTimeshiftClock(clampedTarget)}", 1500);
            }

            void OnSeekToStartRequested()
            {
                bool canSeekInCache;
                lock (timeshiftGate)
                {
                    canSeekInCache = streamBaseSeconds <= 0.1 && lastCacheEndSeconds is not null;
                }

                if (canSeekInCache || source.TimeshiftSeekUrlBuilder is null)
                {
                    client.SeekAbsolute(0.0);
                }
                else
                {
                    var startUrl = source.TimeshiftSeekUrlBuilder(0);
                    lock (timeshiftGate)
                    {
                        streamBaseSeconds = 0.0;
                        lastCacheEndSeconds = null;
                    }

                    client.ReloadUrl(startUrl);
                }

                client.ShowOsdText("先頭から再生", 1500);
            }

            void OnJumpToLiveRequested()
            {
                client.SetPaused(false);
                client.SetSpeed(1.0);
                if (source.TimeshiftLiveUrlBuilder is { } buildLiveUrl)
                {
                    var liveUrl = buildLiveUrl();
                    var dur = source.TimeshiftDurationSecondsProvider?.Invoke() ?? 0.0;
                    lock (timeshiftGate)
                    {
                        streamBaseSeconds = Math.Max(0.0, dur - 2.0);
                        lastCacheEndSeconds = null;
                    }

                    client.ReloadUrl(liveUrl);
                }
                else
                {
                    var dur = source.TimeshiftDurationSecondsProvider?.Invoke() ?? 0.0;
                    client.SeekAbsolute(Math.Max(0.0, dur - 1.5));
                }

                client.ShowOsdText("最新位置へ移動", 1500);
            }

            void OnAudioDeviceSelected(string deviceName)
            {
                if (string.IsNullOrWhiteSpace(deviceName))
                {
                    return;
                }

                var trimmed = deviceName.Trim();
                client.SetAudioDevice(trimmed);
                var label = string.Equals(trimmed, "auto", StringComparison.Ordinal)
                    ? "自動選択"
                    : client.GetAudioDevices().FirstOrDefault(d => string.Equals(d.Name, trimmed, StringComparison.Ordinal))?.Description ?? trimmed;
                client.ShowOsdText($"音声出力: {label}", 2000);
            }

            void OnClipExportRequested(TimeSpan start, TimeSpan end)
            {
                if (source.ClipExportHandler is not { } handler)
                {
                    return;
                }

                async Task RunExportAsync()
                {
                    window.SetClipExportInProgress(true);
                    client.ShowOsdText(
                        $"クリップ書き出し中 ({LibMpvPlaybackWindowHost.FormatTimeshiftClock(start.TotalSeconds)} - {LibMpvPlaybackWindowHost.FormatTimeshiftClock(end.TotalSeconds)})...",
                        3000);
                    try
                    {
                        var result = await handler(start, end, _stop.Token).ConfigureAwait(false);
                        if (result.Succeeded && !string.IsNullOrWhiteSpace(result.OutputPath))
                        {
                            client.ShowOsdText(
                                $"クリップ保存: {Path.GetFileName(result.OutputPath)} ({LibMpvPlaybackWindowHost.FormatTimeshiftClock(result.Duration.TotalSeconds)})",
                                4000);
                        }
                        else
                        {
                            client.ShowOsdText($"クリップ失敗: {result.Message ?? "書き出しに失敗しました。"}", 4000);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (Exception exception)
                    {
                        client.ShowOsdText($"クリップ失敗: {exception.Message}", 4000);
                    }
                    finally
                    {
                        window.SetClipExportInProgress(false);
                    }
                }

                PeerCast.Nova.Foundation.Threading.BackgroundTaskRunner.Observe(RunExportAsync(), "LibMpv.ClipExport");
            }

            window.AudioDevicesProvider = () => (client.GetAudioDevices(), client.GetCurrentAudioDevice());
            window.AudioStateChanged += OnAudioStateChanged;
            window.LoudnessNormalizationChanged += OnLoudnessNormalizationChanged;
            window.ScreenshotRequested += OnScreenshotRequested;
            window.PauseChanged += OnPauseChanged;
            window.SpeedChanged += OnSpeedChanged;
            window.ReloadRequested += OnReloadRequested;
            window.SeekRequested += OnSeekRequested;
            window.SeekAbsoluteRequested += OnSeekAbsoluteRequested;
            window.SeekToStartRequested += OnSeekToStartRequested;
            window.JumpToLiveRequested += OnJumpToLiveRequested;
            window.ClipExportRequested += OnClipExportRequested;
            window.AudioDeviceSelected += OnAudioDeviceSelected;
            window.VideoAdjustmentChanged += OnVideoAdjustmentChanged;
            window.OsdMessageRequested += OnOsdMessageRequested;
            if (window.BbsSession is { } bbsSession)
            {
                bbsSession.NewPostsReceived += OnBbsNewPostsReceived;
            }

            using var statsStop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            var statsTask = PollStatsAsync(
                client,
                window,
                source,
                (cacheEnd, observedDuration) =>
                {
                    lock (timeshiftGate)
                    {
                        lastCacheEndSeconds = cacheEnd;
                        if (observedDuration is > 0)
                        {
                            lastObservedDurationSeconds = observedDuration;
                        }
                    }
                },
                statsStop.Token);
            try
            {
                var initialAudio = window.AudioState.Normalized();
                _audioStore.Update(initialAudio);
                if (source.IsTimeshift || source.IsLocalRecordedFile)
                {
                    client.LoadFile(source.StreamUrl, source.Container, window.WindowId, initialAudio, lowLatency: false, isTimeshift: true);
                }
                else
                {
                    client.LoadFile(source.StreamUrl, source.Container, window.WindowId, initialAudio, _lowLatency);
                }
                var currentAudio = window.AudioState.Normalized();
                if (currentAudio != initialAudio)
                {
                    OnAudioStateChanged(currentAudio);
                }

                var initialLoudnessMode = window.LoudnessNormalization;
                if (initialLoudnessMode != LibMpvLoudnessNormalizationMode.Off)
                {
                    _ = client.SetLoudnessNormalization(initialLoudnessMode);
                }

                var showedRestoredChannelVolumeOsd = false;

                // Unregister and join any in-flight wakeup before releasing the mpv handle.
                using var wakeup = _stop.Token.UnsafeRegister(
                    static state => ((ILibMpvPlaybackClient)state!).Wakeup(), client);
                while (!_stop.IsCancellationRequested)
                {
                    var notification = client.WaitForEvent();
                    if (notification == LibMpvPlaybackEvent.Ended)
                    {
                        return;
                    }
                    if (notification == LibMpvPlaybackEvent.FileLoaded)
                    {
                        if (!showedRestoredChannelVolumeOsd && window.RestoredChannelVolume)
                        {
                            showedRestoredChannelVolumeOsd = true;
                            client.ShowOsdText($"チャンネル音量を復元: {window.AudioState.Normalized().FormatVolumeLabel()}", 1500);
                        }

                        _fileLoaded.TrySetResult();
                    }
                }
            }
            finally
            {
                statsStop.Cancel();
                try
                {
                    // 専用プレイヤーウィンドウ終了時のバックグラウンド統計ループ回収（ConfigureAwait(false) 完結のためデッドロックしない）。
                    statsTask.GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                }

                if (window.BbsSession is { } session)
                {
                    session.NewPostsReceived -= OnBbsNewPostsReceived;
                }

                window.OsdMessageRequested -= OnOsdMessageRequested;
                window.VideoAdjustmentChanged -= OnVideoAdjustmentChanged;
                window.AudioDeviceSelected -= OnAudioDeviceSelected;
                window.AudioDevicesProvider = null;
                window.ClipExportRequested -= OnClipExportRequested;
                window.JumpToLiveRequested -= OnJumpToLiveRequested;
                window.SeekToStartRequested -= OnSeekToStartRequested;
                window.SeekAbsoluteRequested -= OnSeekAbsoluteRequested;
                window.SeekRequested -= OnSeekRequested;
                window.ReloadRequested -= OnReloadRequested;
                window.SpeedChanged -= OnSpeedChanged;
                window.PauseChanged -= OnPauseChanged;
                window.ScreenshotRequested -= OnScreenshotRequested;
                window.LoudnessNormalizationChanged -= OnLoudnessNormalizationChanged;
                window.AudioStateChanged -= OnAudioStateChanged;
            }
        }

        private static async Task PollStatsAsync(
            ILibMpvPlaybackClient client,
            ILibMpvPlaybackWindow window,
            DailyPlaybackPlayerSource source,
            Action<double?, double?> updateProgressState,
            CancellationToken cancellationToken)
        {
            static void PublishStats(
                ILibMpvPlaybackWindow targetWindow,
                LibMpvPlaybackStats stats,
                DailyPlaybackPlayerSource playbackSource,
                Action<double?, double?> onProgressState)
            {
                targetWindow.UpdateVideoStats(stats);
                if (!playbackSource.IsTimeshift && !playbackSource.IsLocalRecordedFile)
                {
                    return;
                }

                onProgressState(stats.CacheEndSeconds, stats.DurationSeconds);
                var pos = stats.TimePositionSeconds ?? 0.0;
                var dur = playbackSource.TimeshiftDurationSecondsProvider?.Invoke() ?? stats.DurationSeconds ?? 0.0;
                var active = playbackSource.TimeshiftRecordingActiveProvider?.Invoke() ?? false;
                targetWindow.UpdateTimeshiftProgress(pos, dur, stats.CacheEndSeconds, active, stats.IsPaused);
            }

            // Poll quickly at startup so 100% auto-resize triggers immediately when native video dimensions arrive.
            for (var i = 0; i < 15; i++)
            {
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
                var initialStats = client.TryReadStats();
                if (initialStats is not null)
                {
                    PublishStats(window, initialStats, source, updateProgressState);
                    if (initialStats.VideoWidth > 0 && initialStats.VideoHeight > 0)
                    {
                        break;
                    }
                }
            }

            var interval = (source.IsTimeshift || source.IsLocalRecordedFile) ? TimeSpan.FromMilliseconds(250) : TimeSpan.FromSeconds(1);
            using var timer = new PeriodicTimer(interval);
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                var stats = client.TryReadStats();
                if (stats is not null)
                {
                    PublishStats(window, stats, source, updateProgressState);
                }
                else if (source.IsTimeshift || source.IsLocalRecordedFile)
                {
                    var dur = source.TimeshiftDurationSecondsProvider?.Invoke() ?? 0.0;
                    var active = source.TimeshiftRecordingActiveProvider?.Invoke() ?? false;
                    window.UpdateTimeshiftProgress(0.0, dur, null, active, null);
                }
            }
        }
    }
}
