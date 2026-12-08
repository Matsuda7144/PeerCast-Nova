using System.Runtime.InteropServices;

using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

internal sealed record GenesisChannelNotificationRuntime(
    IGenesisChannelPresenceNotificationPublisher Publisher,
    IAsyncDisposable Lifetime)
{
    public static GenesisChannelNotificationRuntime Empty { get; } =
        new(
            EmptyGenesisChannelPresenceNotificationPublisher.Instance,
            NoopLifetime.Instance);

    private sealed class NoopLifetime : IAsyncDisposable
    {
        public static NoopLifetime Instance { get; } = new();

        private NoopLifetime()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

internal static class SystemGenesisChannelNotificationRuntime
{
    public static GenesisChannelNotificationRuntime Create(long windowToken) =>
        Create(
            windowToken,
            new GenesisFavoriteChannelCollection(),
            static () => GenesisChannelNotificationPreferences.Default);

    internal static GenesisChannelNotificationRuntime Create(
        long windowToken,
        GenesisFavoriteChannelCollection favorites,
        Func<GenesisChannelNotificationPreferences> preferencesProvider,
        GenesisNgChannelCollection? ngChannels = null,
        GenesisChannelFilterCollection? channelFilters = null)
    {
        ArgumentNullException.ThrowIfNull(favorites);
        ArgumentNullException.ThrowIfNull(preferencesProvider);

        var presenter = SystemGenesisChannelNotificationPresenter.TryCreate(windowToken);
        if (presenter is null)
        {
            return GenesisChannelNotificationRuntime.Empty;
        }

        var dispatcher = new GenesisChannelNotificationDispatcher(
            presenter,
            SystemGenesisSystemNotificationSoundPlayer.Instance);
        return new(
            new GenesisChannelNotificationPublisher(
                favorites,
                preferencesProvider,
                dispatcher,
                ngChannels,
                channelFilters),
            presenter);
    }
}

/// <summary>
/// Shows a bounded Windows notification-area balloon for one channel activation.
/// The notification-area icon exists only while notifications are being shown and
/// is removed automatically or when the Genesis GUI lifetime ends.
/// </summary>
internal sealed class SystemGenesisChannelNotificationPresenter :
    IGenesisChannelNotificationPresenter,
    IAsyncDisposable
{
    private const uint NotifyIconAdd = 0x00000000;
    private const uint NotifyIconModify = 0x00000001;
    private const uint NotifyIconDelete = 0x00000002;
    private const uint NotifyIconFlagIcon = 0x00000002;
    private const uint NotifyIconFlagTip = 0x00000004;
    private const uint NotifyIconFlagInfo = 0x00000010;
    private const uint NotifyIconInfo = 0x00000001;
    private const uint NotifyIconNoSound = 0x00000010;
    private const uint NotifyIconRespectQuietTime = 0x00000080;
    private const uint NotificationIconId = 7144;
    private const int MaximumToolTipCharacters = 127;
    private const int MaximumInfoCharacters = 255;
    private const int MaximumInfoTitleCharacters = 63;
    private static readonly TimeSpan IconRetention = TimeSpan.FromSeconds(15);

    private readonly object _sync = new();
    private readonly nint _window;
    private readonly nint _icon;
    private nint _ownedIcon;
    private Timer? _cleanupTimer;
    private bool _iconAdded;
    private int _disposed;

    private SystemGenesisChannelNotificationPresenter(nint window, nint icon, bool ownsIcon)
    {
        _window = window;
        _icon = icon;
        _ownedIcon = ownsIcon ? icon : 0;
    }

    public static SystemGenesisChannelNotificationPresenter? TryCreate(long windowToken)
    {
        if (!OperatingSystem.IsWindows() || windowToken == 0)
        {
            return null;
        }

        var window = (nint)windowToken;
        if (!IsWindow(window))
        {
            return null;
        }

        var icon = GenesisSystemTrayBridge.LoadTrayIcon(out var ownsIcon);
        return icon == 0 ? null : new(window, icon, ownsIcon);
    }

    public ValueTask PresentAsync(
        GenesisChannelNotification notification,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            var data = CreateNotificationData(_window, _icon, notification);
            var succeeded = _iconAdded
                ? Shell_NotifyIconW(NotifyIconModify, ref data)
                : Shell_NotifyIconW(NotifyIconAdd, ref data);
            if (!succeeded && _iconAdded)
            {
                _iconAdded = false;
                succeeded = Shell_NotifyIconW(NotifyIconAdd, ref data);
            }

            if (!succeeded)
            {
                throw new InvalidOperationException(
                    "Windows channel notification could not be presented.");
            }

            _iconAdded = true;
            ScheduleIconRemovalLocked();
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        Timer? cleanupTimer;
        lock (_sync)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return ValueTask.CompletedTask;
            }

            cleanupTimer = _cleanupTimer;
            _cleanupTimer = null;
            RemoveIconLocked();
            var ownedIcon = Interlocked.Exchange(ref _ownedIcon, 0);
            if (ownedIcon != 0)
            {
                _ = DestroyIcon(ownedIcon);
            }
        }

        cleanupTimer?.Dispose();
        return ValueTask.CompletedTask;
    }

    internal static string BuildNotificationTitle(
        GenesisChannelNotificationReason reasons)
    {
        var title = (reasons & GenesisChannelNotificationReason.FavoriteChannel) != 0
            ? "Favorite channel is live"
            : "New channel is live";
        return Truncate(title, MaximumInfoTitleCharacters);
    }

    internal static string BuildNotificationBody(GenesisChannelNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        var text = string.IsNullOrWhiteSpace(notification.Channel.Name)
            ? notification.Channel.Source
            : notification.Channel.Name;
        return Truncate(text, MaximumInfoCharacters);
    }

    internal static Win32NotifyIconData CreateNotificationData(
        nint window,
        nint icon,
        GenesisChannelNotification notification) =>
        new()
        {
            Size = (uint)Marshal.SizeOf<Win32NotifyIconData>(),
            Window = window,
            Id = NotificationIconId,
            Flags = NotifyIconFlagIcon | NotifyIconFlagTip | NotifyIconFlagInfo,
            Icon = icon,
            ToolTip = Truncate("PeerCast Nova", MaximumToolTipCharacters),
            Info = BuildNotificationBody(notification),
            InfoTitle = BuildNotificationTitle(notification.Reasons),
            // The shared sound player owns optional audio, including Test Sound.
            // Do not let the Shell add sound outside that preference boundary.
            InfoFlags = NotifyIconInfo | NotifyIconNoSound | NotifyIconRespectQuietTime,
        };

    private void ScheduleIconRemovalLocked()
    {
        _cleanupTimer ??= new Timer(
            static state =>
                ((SystemGenesisChannelNotificationPresenter)state!).RemoveIconFromTimer(),
            this,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan);
        _ = _cleanupTimer.Change(IconRetention, Timeout.InfiniteTimeSpan);
    }

    private void RemoveIconFromTimer()
    {
        lock (_sync)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            RemoveIconLocked();
        }
    }

    private void RemoveIconLocked()
    {
        if (!_iconAdded)
        {
            return;
        }

        var data = new Win32NotifyIconData
        {
            Size = (uint)Marshal.SizeOf<Win32NotifyIconData>(),
            Window = _window,
            Id = NotificationIconId,
        };
        _ = Shell_NotifyIconW(NotifyIconDelete, ref data);
        _iconAdded = false;
    }

    private static string Truncate(string value, int maximumCharacters) =>
        value.Length <= maximumCharacters
            ? value
            : value[..maximumCharacters];
}

internal sealed class SystemGenesisSystemNotificationSoundPlayer :
    IGenesisSystemNotificationSoundPlayer
{
    private const uint SoundAsync = 0x00000001;
    private const uint SoundNoDefault = 0x00000002;
    private const uint SoundAlias = 0x00010000;
    private const uint SoundFilename = 0x00020000;
    private const uint SoundSystem = 0x00200000;
    private const string MciAlias = "peercast_nova_notify";

    private static readonly Lazy<MciNotificationSoundRunner> MciRunner =
        new(static () => new MciNotificationSoundRunner(), LazyThreadSafetyMode.ExecutionAndPublication);

    public static SystemGenesisSystemNotificationSoundPlayer Instance { get; } = new();

    private SystemGenesisSystemNotificationSoundPlayer()
    {
    }

    public ValueTask PlayAsync(CancellationToken cancellationToken = default) =>
        PlayAsync(customSoundFilePath: null, cancellationToken);

    public ValueTask PlayAsync(
        string? customSoundFilePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            return ValueTask.CompletedTask;
        }

        return PlayCoreAsync(
            customSoundFilePath,
            static (sound, flags) => PlaySoundW(sound, 0, flags),
            static path => WindowsMediaFoundationNotificationSoundPlayer.TryStartPlayback(path, out _),
            WindowsMediaFoundationNotificationSoundPlayer.Stop,
            static command => MciRunner.Value.Send(command),
            ResolveMciPath,
            File.Exists,
            Directory.Exists,
            cancellationToken);
    }

    internal static ValueTask PlayCoreAsync(
        string? customSoundFilePath,
        Func<string?, uint, bool> playSound,
        Func<string, bool> tryPlayMediaFoundation,
        Action stopMediaFoundation,
        Func<string, uint> sendMciCommand,
        Func<string, string> resolveMciPath,
        Func<string, bool> fileExists,
        Func<string, bool> directoryExists,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (normalizedPath, errorMessage) = GenesisNotificationSoundPath.Validate(
            customSoundFilePath,
            fileExists,
            directoryExists);
        if (errorMessage is not null)
        {
            throw new InvalidOperationException(errorMessage);
        }

        if (normalizedPath is null)
        {
            stopMediaFoundation();
            _ = sendMciCommand($"close {MciAlias}");
            if (!playSound("SystemAsterisk", SoundAlias | SoundAsync | SoundSystem))
            {
                throw new InvalidOperationException(
                    "Windows system notification sound could not be played.");
            }

            return ValueTask.CompletedTask;
        }

        if (string.Equals(Path.GetExtension(normalizedPath), ".wav", StringComparison.OrdinalIgnoreCase))
        {
            stopMediaFoundation();
            _ = sendMciCommand($"close {MciAlias}");
            if (playSound(normalizedPath, SoundFilename | SoundAsync | SoundNoDefault))
            {
                return ValueTask.CompletedTask;
            }
        }

        _ = playSound(null, 0);
        _ = sendMciCommand($"close {MciAlias}");
        if (tryPlayMediaFoundation(normalizedPath))
        {
            return ValueTask.CompletedTask;
        }

        stopMediaFoundation();
        var mciPath = resolveMciPath(normalizedPath).Replace("\"", string.Empty, StringComparison.Ordinal);
        var openError = sendMciCommand($"open \"{mciPath}\" type mpegvideo alias {MciAlias}");
        if (openError != 0)
        {
            openError = sendMciCommand($"open \"{mciPath}\" alias {MciAlias}");
            if (openError != 0)
            {
                throw new InvalidOperationException(
                    $"Notification audio file could not be opened (MCI error {openError}).");
            }
        }

        var playError = sendMciCommand($"play {MciAlias} from 0");
        if (playError != 0)
        {
            _ = sendMciCommand($"close {MciAlias}");
            throw new InvalidOperationException(
                $"Notification audio file could not be played (MCI error {playError}).");
        }

        return ValueTask.CompletedTask;
    }

    private static string ResolveMciPath(string fullPath)
    {
        if (fullPath.Length < 120)
        {
            return fullPath;
        }

        var buffer = new char[260];
        var length = GetShortPathNameW(fullPath, buffer, (uint)buffer.Length);
        return length > 0 && length < buffer.Length
            ? new string(buffer, 0, (int)length)
            : fullPath;
    }

    internal static Thread CreateMciWorkerThread(ThreadStart start)
    {
        var thread = new Thread(start)
        {
            IsBackground = true,
            Name = "PeerCastNova.MciNotificationSound",
        };
        if (OperatingSystem.IsWindows())
        {
            thread.SetApartmentState(ApartmentState.STA);
        }

        return thread;
    }

    // MCI エイリアスはオープンしたスレッドに紐づくため、専用 STA スレッドで直列実行する。
    private sealed class MciNotificationSoundRunner
    {
        private readonly object _callGate = new();
        private readonly object _workGate = new();
        private readonly Thread _thread;
        private string? _pendingCommand;
        private uint _pendingResult;
        private bool _hasWork;

        public MciNotificationSoundRunner()
        {
            _thread = CreateMciWorkerThread(RunLoop);
            _thread.Start();
        }

        public uint Send(string command)
        {
            lock (_callGate)
            {
                lock (_workGate)
                {
                    _pendingCommand = command;
                    _hasWork = true;
                    Monitor.Pulse(_workGate);
                    while (_hasWork)
                    {
                        Monitor.Wait(_workGate);
                    }

                    return _pendingResult;
                }
            }
        }

        private void RunLoop()
        {
            lock (_workGate)
            {
                while (true)
                {
                    while (!_hasWork)
                    {
                        Monitor.Wait(_workGate);
                    }

                    _pendingResult = mciSendStringW(_pendingCommand!, 0, 0, 0);
                    _pendingCommand = null;
                    _hasWork = false;
                    Monitor.Pulse(_workGate);
                }
            }
        }
    }
}
