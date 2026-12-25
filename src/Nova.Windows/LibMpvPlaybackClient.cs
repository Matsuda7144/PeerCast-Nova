using System.Globalization;
using System.Runtime.InteropServices;
using PeerCast.Nova.Playback;

namespace PeerCast.Nova.Windows;

internal sealed partial class LibMpvPlaybackClient : ILibMpvPlaybackClient
{
    internal const double MinSpeed = 0.5;
    internal const double MaxSpeed = 4.0;
    internal const double MaxRelativeSeekSeconds = 300.0;
    internal const long MaxUserConfigBytes = 64 * 1024;
    internal const int MaxUserConfigEntries = 256;
    internal const int MaxAudioDeviceEntries = 32;
    internal static readonly double[] SpeedPresets = [0.5, 0.75, 1.0, 1.25, 1.5, 2.0];
    private static readonly HashSet<string> ReservedHostOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "wid", "demuxer", "demuxer-lavf-format", "config", "config-dir",
        "load-scripts", "script", "scripts", "script-opts",
        "input-conf", "input-default-bindings", "include", "idle", "keep-open",
        "input-ipc-server", "input-ipc-client", "log-file", "stream-record", "stream-dump",
        "o", "of", "ytdl", "ytdl-path", "ytdl-raw-options", "ao-pcm-file",
        "load-auto-profiles", "load-unsafe-playlists",
    };

    private static readonly string[] ListOptionSuffixes =
    [
        "-append", "-add", "-pre", "-set", "-clr", "-remove", "-toggle", "-del",
    ];
    private const uint ClientApiMajor = 2;
    private const ulong LoadFileReply = 1;
    private const ulong ReloadFileReply = 2;
    private const ulong LoudnessNormalizationReply = 3;
    internal const string LoudnessNormalizationFilterLabel = "nova_loudnorm";
    internal const int EndFileStop = 2;
    internal const int EndFileQuit = 3;
    internal const int EndFileError = 4;
    private const int FormatFlag = 3;
    private const int FormatInt64 = 4;
    private const int FormatDouble = 5;
    private readonly object _clientGate = new();
    private readonly nint _library;
    private readonly nint _client;
    private readonly ClientAction _destroy;
    private readonly InitializeClient _initialize;
    private readonly SetOptionString _setOption;
    private readonly SetPropertyDoubleAsync _setPropertyDoubleAsync;
    private readonly SetPropertyFlagAsync _setPropertyFlagAsync;
    private readonly GetPropertyDouble _getPropertyDouble;
    private readonly GetPropertyInt64 _getPropertyInt64;
    private readonly GetPropertyString _getPropertyString;
    private readonly SetPropertyString _setPropertyString;
    private readonly CommandAsync _command;
    private readonly ReadEvent _waitForEvent;
    private readonly ClientAction _wakeup;
    private readonly FreeMemory _free;
    private bool _initialized;
    private bool _disposed;
    private LibMpvPlaybackAudioState _desiredAudio = LibMpvPlaybackAudioState.Default;
    private string? _currentStreamUrl;
    private int _pendingReloadEndFiles;
    private ulong _nextScreenshotReplyId = 1000;
    private readonly Dictionary<ulong, TaskCompletionSource<bool>> _pendingScreenshotReplies = [];

    private LibMpvPlaybackClient(nint library)
    {
        _library = library;
        var version = Bind<ClientApiVersion>(library, "mpv_client_api_version")();
        if (version >> 16 != ClientApiMajor)
        {
            throw new LibMpvPlaybackException("The configured libmpv DLL does not implement client API 2.");
        }

        _destroy = Bind<ClientAction>(library, "mpv_terminate_destroy");
        _initialize = Bind<InitializeClient>(library, "mpv_initialize");
        _setOption = Bind<SetOptionString>(library, "mpv_set_option_string");
        _setPropertyDoubleAsync = Bind<SetPropertyDoubleAsync>(library, "mpv_set_property_async");
        _setPropertyFlagAsync = Bind<SetPropertyFlagAsync>(library, "mpv_set_property_async");
        _getPropertyDouble = Bind<GetPropertyDouble>(library, "mpv_get_property");
        _getPropertyInt64 = Bind<GetPropertyInt64>(library, "mpv_get_property");
        _getPropertyString = Bind<GetPropertyString>(library, "mpv_get_property_string");
        _setPropertyString = Bind<SetPropertyString>(library, "mpv_set_property_string");
        _command = Bind<CommandAsync>(library, "mpv_command_async");
        _waitForEvent = Bind<ReadEvent>(library, "mpv_wait_event");
        _wakeup = Bind<ClientAction>(library, "mpv_wakeup");
        _free = Bind<FreeMemory>(library, "mpv_free");
        _client = Bind<CreateClient>(library, "mpv_create")();
        if (_client == 0)
        {
            throw new LibMpvPlaybackException("libmpv could not create a playback client.");
        }
    }

    public static LibMpvPlaybackClient Open(string libraryPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new LibMpvPlaybackException("Embedded libmpv playback requires Windows.");
        }

        nint library = 0;
        try
        {
            library = NativeLibrary.Load(libraryPath, typeof(LibMpvPlaybackClient).Assembly,
                DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32);
            var player = new LibMpvPlaybackClient(library);
            library = 0;
            return player;
        }
        catch (Exception exception) when (
            exception is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            throw new LibMpvPlaybackException(
                "The configured libmpv DLL could not be loaded. Check the DLL, its architecture, and its dependencies.");
        }
        finally
        {
            if (library != 0)
            {
                NativeLibrary.Free(library);
            }
        }
    }

    public void LoadFile(
        string streamUrl, PlaybackMediaContainer container, uint windowId, LibMpvPlaybackAudioState initialAudio, bool lowLatency) =>
        LoadFile(streamUrl, container, windowId, initialAudio, lowLatency, isTimeshift: false);

    public void LoadFile(
        string streamUrl, PlaybackMediaContainer container, uint windowId, LibMpvPlaybackAudioState initialAudio, bool lowLatency, bool isTimeshift) =>
        LoadFile(streamUrl, container, windowId, initialAudio, lowLatency, isTimeshift, LibMpvHardwareDecodeMode.AutoSafe);

    public void LoadFile(
        string streamUrl, PlaybackMediaContainer container, uint windowId, LibMpvPlaybackAudioState initialAudio, bool lowLatency, bool isTimeshift, LibMpvHardwareDecodeMode hardwareDecodeMode)
    {
        var normalized = initialAudio.Normalized();
        lock (_clientGate)
        {
            if (_disposed)
            {
                return;
            }

            _desiredAudio = normalized;
            _currentStreamUrl = streamUrl;
            _pendingReloadEndFiles = 0;
            var forceDemuxerFormat = !Path.IsPathFullyQualified(streamUrl) ||
                                     string.Equals(Path.GetExtension(streamUrl), ".flv", StringComparison.OrdinalIgnoreCase);
            SetStartupOptions(SetOption, container, windowId, normalized, lowLatency, isTimeshift, forceDemuxerFormat, hardwareDecodeMode);
            _ = ApplyUserConfigIfPresent(TrySetUserOption);
            Check(_initialize(_client), "initialize playback");
            _initialized = true;

            // libmpv copies the null-terminated UTF-8 command vector during the call.
            var arguments = new nint[3];
            try
            {
                arguments[0] = Marshal.StringToCoTaskMemUTF8("loadfile");
                arguments[1] = Marshal.StringToCoTaskMemUTF8(streamUrl);
                Check(_command(_client, LoadFileReply, arguments), "request the loopback HTTP stream");
            }
            finally
            {
                Marshal.FreeCoTaskMem(arguments[1]);
                Marshal.FreeCoTaskMem(arguments[0]);
            }
        }
    }

    internal static void SetStartupOptions(
        Action<string, string> setOption, PlaybackMediaContainer container, uint windowId, LibMpvPlaybackAudioState audio, bool lowLatency) =>
        SetStartupOptions(setOption, container, windowId, audio, lowLatency, isTimeshift: false);

    internal static void SetStartupOptions(
        Action<string, string> setOption, PlaybackMediaContainer container, uint windowId, LibMpvPlaybackAudioState audio, bool lowLatency, bool isTimeshift, bool forceDemuxerFormat = true, LibMpvHardwareDecodeMode hardwareDecodeMode = LibMpvHardwareDecodeMode.AutoSafe)
    {
        setOption("config", "no");
        setOption("load-scripts", "no");
        setOption("input-default-bindings", "no");
        setOption("wid", windowId.ToString(CultureInfo.InvariantCulture));
        setOption("hwdec", LibMpvHardwareDecodeModes.ToMpvOption(hardwareDecodeMode));
        setOption("demuxer", "lavf");
        if (forceDemuxerFormat)
        {
            setOption("demuxer-lavf-format", DemuxerFormatFor(container));
        }
        setOption("volume", audio.Volume.ToString(CultureInfo.InvariantCulture));
        setOption("mute", audio.Muted ? "yes" : "no");
        if (isTimeshift)
        {
            // 追っかけ再生では十分なバック／先読みキャッシュを確保し、末尾到達時もウィンドウを閉じない。
            setOption("cache", "yes");
            setOption("force-seekable", "yes");
            setOption("demuxer-max-bytes", "256MiB");
            setOption("demuxer-max-back-bytes", "256MiB");
            setOption("demuxer-readahead-secs", "3600");
            setOption("keep-open", "yes");
            return;
        }

        if (!lowLatency)
        {
            return;
        }

        try
        {
            // Network caching can use the larger of the two readahead durations.
            setOption("demuxer-readahead-secs", "0.3");
            setOption("cache-secs", "0.3");
            setOption("cache-pause-wait", "0.15");
            setOption("cache-pause-initial", "no");
            // Keep lavf, stream, audio, and decoder buffering small so readahead caps lower display latency.
            setOption("demuxer-lavf-o", "fflags=+nobuffer");
            setOption("demuxer-lavf-analyzeduration", "0.25");
            setOption("stream-buffer-size", "4k");
            setOption("audio-buffer", "0.05");
            setOption("video-latency-hacks", "yes");
            setOption("vd-lavc-threads", "1");
        }
        catch (LibMpvPlaybackException exception)
        {
            throw new LibMpvPlaybackException(
                "このlibmpvでは低遅延設定を適用できません。標準に切り替えて再生してください。", exception);
        }
    }

    internal static string DemuxerFormatFor(PlaybackMediaContainer container) => container switch
    {
        PlaybackMediaContainer.FlashVideo => "flv",
        PlaybackMediaContainer.FragmentedMp4 => "mov",
        _ => throw new ArgumentOutOfRangeException(nameof(container)),
    };

    public LibMpvPlaybackEvent WaitForEvent()
    {
        var notification = Marshal.PtrToStructure<NativeEvent>(_waitForEvent(_client, -1));
        switch (notification.Id)
        {
            case EventId.FileLoaded:
                lock (_clientGate)
                {
                    _pendingReloadEndFiles = 0;
                }
                return LibMpvPlaybackEvent.FileLoaded;
            case EventId.CommandReply when notification.ReplyUserdata == LoadFileReply:
                Check(notification.Error, "open the loopback HTTP stream");
                break;
            case EventId.CommandReply when notification.ReplyUserdata == ReloadFileReply:
                if (notification.Error < 0)
                {
                    lock (_clientGate)
                    {
                        if (_pendingReloadEndFiles > 0)
                        {
                            _pendingReloadEndFiles--;
                        }
                    }
                }
                break;
            case EventId.CommandReply when notification.ReplyUserdata == LoudnessNormalizationReply:
                if (notification.Error < 0)
                {
                    ShowOsdText("音量自動調整: この libmpv では利用できません", 2500);
                }
                break;
            case EventId.CommandReply:
                TaskCompletionSource<bool>? screenshotTcs = null;
                lock (_clientGate)
                {
                    _ = _pendingScreenshotReplies.Remove(notification.ReplyUserdata, out screenshotTcs);
                }
                screenshotTcs?.TrySetResult(notification.Error >= 0);
                break;
            case EventId.EndFile:
                var reason = notification.Data != 0 ? Marshal.ReadInt32(notification.Data) : 0;
                if (reason == EndFileError)
                {
                    throw new LibMpvPlaybackException(
                        $"libmpv ended loopback playback with error {Marshal.ReadInt32(notification.Data, sizeof(int))}.");
                }

                lock (_clientGate)
                {
                    if (ShouldSuppressEndFileForReload(reason, ref _pendingReloadEndFiles))
                    {
                        return LibMpvPlaybackEvent.Other;
                    }
                }
                return LibMpvPlaybackEvent.Ended;
            case EventId.Shutdown:
                return LibMpvPlaybackEvent.Ended;
            case EventId.QueueOverflow:
                throw new LibMpvPlaybackException("The libmpv playback event queue overflowed.");
        }
        return LibMpvPlaybackEvent.Other;
    }

    public void Wakeup() => _wakeup(_client);

    public void Dispose()
    {
        List<TaskCompletionSource<bool>> pendingScreenshots = [];
        lock (_clientGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_pendingScreenshotReplies.Count > 0)
            {
                pendingScreenshots.AddRange(_pendingScreenshotReplies.Values);
                _pendingScreenshotReplies.Clear();
            }

            _destroy(_client);
            NativeLibrary.Free(_library);
        }

        foreach (var tcs in pendingScreenshots)
        {
            _ = tcs.TrySetResult(false);
        }
    }

    private void SetOption(string name, string value) =>
        Check(_setOption(_client, name, value), $"set the {name} option");

    private void TrySetUserOption(string name, string value) =>
        _ = _setOption(_client, name, value);

    private static void Check(int result, string action)
    {
        if (result < 0)
        {
            throw new LibMpvPlaybackException($"libmpv could not {action} (error {result}).");
        }
    }

    private static T Bind<T>(nint library, string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));

    private enum EventId
    {
        Shutdown = 1,
        CommandReply = 5,
        EndFile = 7,
        FileLoaded = 8,
        QueueOverflow = 24,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeEvent
    {
        public EventId Id;
        public int Error;
        public ulong ReplyUserdata;
        public nint Data;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint ClientApiVersion();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint CreateClient();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int InitializeClient(nint client);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ClientAction(nint client);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetOptionString(nint client,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetPropertyDoubleAsync(nint client, ulong replyUserdata,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, ref double data);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetPropertyFlagAsync(nint client, ulong replyUserdata,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, ref int data);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetPropertyDouble(nint client,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, out double data);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetPropertyInt64(nint client,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, out long data);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint GetPropertyString(nint client,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetPropertyString(nint client,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void FreeMemory(nint data);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CommandAsync(nint client, ulong replyUserdata, [In] nint[] arguments);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint ReadEvent(nint client, double timeoutSeconds);
}
