using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using PeerCast.Nova.Playback;
using PeerCast.Nova.Playback.Bbs;

namespace PeerCast.Nova.Windows;

internal sealed record LibMpvAudioDevice(string Name, string Description);

internal enum LibMpvPlaybackEvent
{
    Other,
    FileLoaded,
    Ended,
}

internal interface ILibMpvPlaybackClient : IDisposable
{
    void LoadFile(string streamUrl, PlaybackMediaContainer container, uint windowId, LibMpvPlaybackAudioState initialAudio, bool lowLatency);
    void LoadFile(string streamUrl, PlaybackMediaContainer container, uint windowId, LibMpvPlaybackAudioState initialAudio, bool lowLatency, bool isTimeshift) =>
        LoadFile(streamUrl, container, windowId, initialAudio, lowLatency);
    void SetVolume(int volume);
    void SetMuted(bool muted);
    bool SetLoudnessNormalization(LibMpvLoudnessNormalizationMode mode) => false;
    void SetPaused(bool paused);
    void SetSpeed(double speed);
    void Reload() { }
    void ReloadUrl(string streamUrl) { }
    void SeekRelative(double seconds) { }
    void SeekAbsolute(double seconds) { }
    IReadOnlyList<LibMpvAudioDevice> GetAudioDevices() => [];
    string? GetCurrentAudioDevice() => null;
    void SetAudioDevice(string deviceName) { }
    void ShowOsdText(string text, int durationMs);
    bool SaveScreenshot(string filePath);
    void SetVideoAdjustment(LibMpvVideoAdjustment adjustment);
    LibMpvPlaybackStats? TryReadStats();
    LibMpvPlaybackEvent WaitForEvent();
    void Wakeup();
}

internal sealed class LibMpvPlaybackException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);

internal sealed class LibMpvPlaybackClient : ILibMpvPlaybackClient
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
    };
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
        string streamUrl, PlaybackMediaContainer container, uint windowId, LibMpvPlaybackAudioState initialAudio, bool lowLatency, bool isTimeshift)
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
            SetStartupOptions(SetOption, container, windowId, normalized, lowLatency, isTimeshift, forceDemuxerFormat);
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
        Action<string, string> setOption, PlaybackMediaContainer container, uint windowId, LibMpvPlaybackAudioState audio, bool lowLatency, bool isTimeshift, bool forceDemuxerFormat = true)
    {
        setOption("config", "no");
        setOption("load-scripts", "no");
        setOption("input-default-bindings", "no");
        setOption("wid", windowId.ToString(CultureInfo.InvariantCulture));
        setOption("hwdec", "auto-safe");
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

    public void SetVolume(int volume)
    {
        var clamped = LibMpvPlaybackAudioState.ClampVolume(volume);
        lock (_clientGate)
        {
            _desiredAudio = _desiredAudio with { Volume = clamped };
            if (_disposed || !_initialized)
            {
                return;
            }

            double value = clamped;
            _ = _setPropertyDoubleAsync(_client, 0, "volume", FormatDouble, ref value);
        }
    }

    public void SetMuted(bool muted)
    {
        lock (_clientGate)
        {
            _desiredAudio = _desiredAudio with { Muted = muted };
            if (_disposed || !_initialized)
            {
                return;
            }

            int value = muted ? 1 : 0;
            _ = _setPropertyFlagAsync(_client, 0, "mute", FormatFlag, ref value);
        }
    }

    internal static string? GetLoudnessNormalizationFilterSpec(LibMpvLoudnessNormalizationMode mode) => mode switch
    {
        LibMpvLoudnessNormalizationMode.Standard => $"@{LoudnessNormalizationFilterLabel}:lavfi=[dynaudnorm=f=150:g=15:p=0.9:m=10:s=12]",
        LibMpvLoudnessNormalizationMode.Strong => $"@{LoudnessNormalizationFilterLabel}:lavfi=[dynaudnorm=f=100:g=11:p=0.85:m=15:s=20]",
        _ => null,
    };

    internal static IReadOnlyList<string[]> BuildLoudnessNormalizationCommands(LibMpvLoudnessNormalizationMode mode)
    {
        string[] removeCommand = ["af", "remove", $"@{LoudnessNormalizationFilterLabel}"];
        var spec = GetLoudnessNormalizationFilterSpec(mode);
        return spec is null
            ? [removeCommand]
            : [removeCommand, ["af", "add", spec]];
    }

    internal static string FormatLoudnessNormalizationModeLabel(LibMpvLoudnessNormalizationMode mode) => mode switch
    {
        LibMpvLoudnessNormalizationMode.Standard => "標準",
        LibMpvLoudnessNormalizationMode.Strong => "強め",
        _ => "オフ",
    };

    /// <summary>リアルタイム音量自動調整（ラウドネス正規化）を切り替える。</summary>
    public bool SetLoudnessNormalization(LibMpvLoudnessNormalizationMode mode)
    {
        var commands = BuildLoudnessNormalizationCommands(mode);
        lock (_clientGate)
        {
            if (_disposed || !_initialized)
            {
                return false;
            }

            var allSucceeded = true;
            foreach (var commandArgs in commands)
            {
                var replyUserdata = commandArgs.Length >= 2 && string.Equals(commandArgs[1], "add", StringComparison.Ordinal)
                    ? LoudnessNormalizationReply
                    : 0;
                var arguments = new nint[commandArgs.Length + 1];
                try
                {
                    for (var i = 0; i < commandArgs.Length; i++)
                    {
                        arguments[i] = Marshal.StringToCoTaskMemUTF8(commandArgs[i]);
                    }

                    if (_command(_client, replyUserdata, arguments) < 0)
                    {
                        allSucceeded = false;
                    }
                }
                finally
                {
                    for (var i = commandArgs.Length - 1; i >= 0; i--)
                    {
                        if (arguments[i] != 0)
                        {
                            Marshal.FreeCoTaskMem(arguments[i]);
                        }
                    }
                }
            }

            return allSucceeded;
        }
    }

    internal static double ClampSpeed(double speed) =>
        double.IsFinite(speed) ? Math.Clamp(speed, MinSpeed, MaxSpeed) : 1.0;

    internal static double StepSpeed(double currentSpeed, int direction)
    {
        var current = ClampSpeed(currentSpeed);
        if (direction > 0)
        {
            foreach (var preset in SpeedPresets)
            {
                if (preset > current + 0.001)
                {
                    return preset;
                }
            }

            return SpeedPresets[^1];
        }

        if (direction < 0)
        {
            for (var i = SpeedPresets.Length - 1; i >= 0; i--)
            {
                if (SpeedPresets[i] < current - 0.001)
                {
                    return SpeedPresets[i];
                }
            }

            return SpeedPresets[0];
        }

        return current;
    }

    internal static string FormatSpeedLabel(double speed) =>
        string.Create(CultureInfo.InvariantCulture, $"{ClampSpeed(speed):0.##}x");

    public void SetPaused(bool paused)
    {
        lock (_clientGate)
        {
            if (_disposed || !_initialized)
            {
                return;
            }

            int value = paused ? 1 : 0;
            _ = _setPropertyFlagAsync(_client, 0, "pause", FormatFlag, ref value);
        }
    }

    public void SetSpeed(double speed)
    {
        var clamped = ClampSpeed(speed);
        lock (_clientGate)
        {
            if (_disposed || !_initialized)
            {
                return;
            }

            double value = clamped;
            _ = _setPropertyDoubleAsync(_client, 0, "speed", FormatDouble, ref value);
        }
    }

    /// <summary>現在視聴中のストリームを再度読み込み直し、再生位置を最新付近へ復帰させる。</summary>
    public void Reload()
    {
        lock (_clientGate)
        {
            if (_disposed || !_initialized || string.IsNullOrEmpty(_currentStreamUrl))
            {
                return;
            }

            var arguments = new nint[4];
            try
            {
                arguments[0] = Marshal.StringToCoTaskMemUTF8("loadfile");
                arguments[1] = Marshal.StringToCoTaskMemUTF8(_currentStreamUrl);
                arguments[2] = Marshal.StringToCoTaskMemUTF8("replace");
                _pendingReloadEndFiles++;
                if (_command(_client, ReloadFileReply, arguments) < 0)
                {
                    _pendingReloadEndFiles--;
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(arguments[2]);
                Marshal.FreeCoTaskMem(arguments[1]);
                Marshal.FreeCoTaskMem(arguments[0]);
            }
        }
    }

    internal static bool ShouldSuppressEndFileForReload(int reason, ref int pendingReloadEndFiles)
    {
        if (pendingReloadEndFiles <= 0 || reason is EndFileError or EndFileQuit)
        {
            return false;
        }

        pendingReloadEndFiles--;
        return true;
    }

    /// <summary>再生位置を指定した URL に差し替えて再読込する。</summary>
    public void ReloadUrl(string streamUrl)
    {
        if (string.IsNullOrWhiteSpace(streamUrl))
        {
            return;
        }

        lock (_clientGate)
        {
            if (_disposed || !_initialized)
            {
                return;
            }

            _currentStreamUrl = streamUrl;
            var arguments = new nint[4];
            try
            {
                arguments[0] = Marshal.StringToCoTaskMemUTF8("loadfile");
                arguments[1] = Marshal.StringToCoTaskMemUTF8(streamUrl);
                arguments[2] = Marshal.StringToCoTaskMemUTF8("replace");
                _pendingReloadEndFiles++;
                if (_command(_client, ReloadFileReply, arguments) < 0)
                {
                    _pendingReloadEndFiles--;
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(arguments[2]);
                Marshal.FreeCoTaskMem(arguments[1]);
                Marshal.FreeCoTaskMem(arguments[0]);
            }
        }
    }

    /// <summary>再生位置を指定秒数（絶対位置）へシークする。</summary>
    public void SeekAbsolute(double seconds)
    {
        if (!double.IsFinite(seconds))
        {
            return;
        }

        var clamped = Math.Max(0.0, seconds);
        lock (_clientGate)
        {
            if (_disposed || !_initialized)
            {
                return;
            }

            var arguments = new nint[4];
            try
            {
                arguments[0] = Marshal.StringToCoTaskMemUTF8("seek");
                arguments[1] = Marshal.StringToCoTaskMemUTF8(clamped.ToString("0.###", CultureInfo.InvariantCulture));
                arguments[2] = Marshal.StringToCoTaskMemUTF8("absolute");
                _ = _command(_client, 0, arguments);
            }
            finally
            {
                Marshal.FreeCoTaskMem(arguments[2]);
                Marshal.FreeCoTaskMem(arguments[1]);
                Marshal.FreeCoTaskMem(arguments[0]);
            }
        }
    }

    internal static double ClampSeekDelta(double seconds) =>
        double.IsFinite(seconds) ? Math.Clamp(seconds, -MaxRelativeSeekSeconds, MaxRelativeSeekSeconds) : 0.0;

    internal static string FormatSeekOsd(double seconds)
    {
        var clamped = ClampSeekDelta(seconds);
        return clamped >= 0
            ? string.Create(CultureInfo.InvariantCulture, $"+{clamped:0.##}秒")
            : string.Create(CultureInfo.InvariantCulture, $"{clamped:0.##}秒");
    }

    /// <summary>再生位置を現在の位置から指定秒数だけ相対シークする。</summary>
    public void SeekRelative(double seconds)
    {
        var clamped = ClampSeekDelta(seconds);
        if (Math.Abs(clamped) < 0.01)
        {
            return;
        }

        lock (_clientGate)
        {
            if (_disposed || !_initialized)
            {
                return;
            }

            var arguments = new nint[4];
            try
            {
                arguments[0] = Marshal.StringToCoTaskMemUTF8("seek");
                arguments[1] = Marshal.StringToCoTaskMemUTF8(clamped.ToString("0.##", CultureInfo.InvariantCulture));
                arguments[2] = Marshal.StringToCoTaskMemUTF8("relative");
                _ = _command(_client, 0, arguments);
            }
            finally
            {
                Marshal.FreeCoTaskMem(arguments[2]);
                Marshal.FreeCoTaskMem(arguments[1]);
                Marshal.FreeCoTaskMem(arguments[0]);
            }
        }
    }

    internal static string[] BuildShowOsdTextCommandArguments(string text, int clampedDuration)
    {
        var durationText = clampedDuration.ToString(CultureInfo.InvariantCulture);
        return text.Contains("${osd-ass-cc/", StringComparison.Ordinal)
            ? ["expand-properties", "show-text", text, durationText]
            : ["show-text", text, durationText];
    }

    public void ShowOsdText(string text, int durationMs)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var clampedDuration = Math.Clamp(durationMs, 500, 30_000);
        var commandArgs = BuildShowOsdTextCommandArguments(text, clampedDuration);
        lock (_clientGate)
        {
            if (_disposed || !_initialized)
            {
                return;
            }

            var arguments = new nint[commandArgs.Length + 1];
            try
            {
                for (var i = 0; i < commandArgs.Length; i++)
                {
                    arguments[i] = Marshal.StringToCoTaskMemUTF8(commandArgs[i]);
                }

                _ = _command(_client, 0, arguments);
            }
            finally
            {
                for (var i = commandArgs.Length - 1; i >= 0; i--)
                {
                    if (arguments[i] != 0)
                    {
                        Marshal.FreeCoTaskMem(arguments[i]);
                    }
                }
            }
        }
    }

    public bool SaveScreenshot(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        lock (_clientGate)
        {
            if (_disposed || !_initialized)
            {
                return false;
            }

            var arguments = new nint[4];
            try
            {
                arguments[0] = Marshal.StringToCoTaskMemUTF8("screenshot-to-file");
                arguments[1] = Marshal.StringToCoTaskMemUTF8(filePath);
                arguments[2] = Marshal.StringToCoTaskMemUTF8("video");
                return _command(_client, 0, arguments) >= 0;
            }
            finally
            {
                Marshal.FreeCoTaskMem(arguments[2]);
                Marshal.FreeCoTaskMem(arguments[1]);
                Marshal.FreeCoTaskMem(arguments[0]);
            }
        }
    }

    public void SetVideoAdjustment(LibMpvVideoAdjustment adjustment)
    {
        var clamped = adjustment.Clamped();
        lock (_clientGate)
        {
            if (_disposed || !_initialized)
            {
                return;
            }

            double brightness = clamped.Brightness;
            double contrast = clamped.Contrast;
            double saturation = clamped.Saturation;
            double gamma = clamped.Gamma;
            _ = _setPropertyDoubleAsync(_client, 0, "brightness", FormatDouble, ref brightness);
            _ = _setPropertyDoubleAsync(_client, 0, "contrast", FormatDouble, ref contrast);
            _ = _setPropertyDoubleAsync(_client, 0, "saturation", FormatDouble, ref saturation);
            _ = _setPropertyDoubleAsync(_client, 0, "gamma", FormatDouble, ref gamma);
        }
    }

    public LibMpvPlaybackStats? TryReadStats()
    {
        lock (_clientGate)
        {
            if (_disposed || !_initialized)
            {
                return null;
            }

            var width = _getPropertyInt64(_client, "video-params/w", FormatInt64, out var w) == 0 ? (int)w : 0;
            var height = _getPropertyInt64(_client, "video-params/h", FormatInt64, out var h) == 0 ? (int)h : 0;
            double? fps = _getPropertyDouble(_client, "estimated-vf-fps", FormatDouble, out var estFps) == 0 && estFps > 0.5
                ? estFps
                : _getPropertyDouble(_client, "container-fps", FormatDouble, out var containerFps) == 0 && containerFps > 0.5
                    ? containerFps
                    : null;
            var videoBitrate = _getPropertyDouble(_client, "video-bitrate", FormatDouble, out var vb) == 0 && vb > 0 ? vb : 0;
            var audioBitrate = _getPropertyDouble(_client, "audio-bitrate", FormatDouble, out var ab) == 0 && ab > 0 ? ab : 0;
            double? totalBitrate = videoBitrate + audioBitrate > 0 ? videoBitrate + audioBitrate : null;
            double? cacheSecs = _getPropertyDouble(_client, "demuxer-cache-duration", FormatDouble, out var cache) == 0 && cache >= 0
                ? cache
                : null;
            double? timePos = _getPropertyDouble(_client, "time-pos", FormatDouble, out var pos) == 0 && pos >= 0
                ? pos
                : null;
            double? cacheEnd = _getPropertyDouble(_client, "demuxer-cache-time", FormatDouble, out var end) == 0 && end >= 0
                ? end
                : null;
            bool? isPaused = _getPropertyInt64(_client, "pause", FormatFlag, out var pauseFlag) == 0
                ? pauseFlag != 0
                : null;
            double? duration = _getPropertyDouble(_client, "duration", FormatDouble, out var dur) == 0 && dur > 0
                ? dur
                : null;

            return new LibMpvPlaybackStats(width, height, fps, totalBitrate, cacheSecs, timePos, cacheEnd, isPaused, duration);
        }
    }

    public IReadOnlyList<LibMpvAudioDevice> GetAudioDevices() =>
        ParseAudioDeviceList(ReadPropertyString("audio-device-list"));

    public string? GetCurrentAudioDevice()
    {
        var current = ReadPropertyString("audio-device");
        return string.IsNullOrWhiteSpace(current) ? null : current.Trim();
    }

    /// <summary>音声出力デバイスを切り替える。</summary>
    public void SetAudioDevice(string deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return;
        }

        lock (_clientGate)
        {
            if (_disposed || !_initialized)
            {
                return;
            }

            _ = _setPropertyString(_client, "audio-device", deviceName.Trim());
        }
    }

    internal static IReadOnlyList<LibMpvAudioDevice> ParseAudioDeviceList(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var devices = new List<LibMpvAudioDevice>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in doc.RootElement.EnumerateArray())
            {
                if (devices.Count >= MaxAudioDeviceEntries)
                {
                    break;
                }

                if (element.ValueKind != JsonValueKind.Object ||
                    !element.TryGetProperty("name", out var nameProp) ||
                    nameProp.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var name = nameProp.GetString()?.Trim();
                if (string.IsNullOrEmpty(name) || !seen.Add(name))
                {
                    continue;
                }

                var description = element.TryGetProperty("description", out var descProp) &&
                    descProp.ValueKind == JsonValueKind.String
                    ? descProp.GetString()?.Trim()
                    : null;
                devices.Add(new(name, string.IsNullOrEmpty(description) ? name : description));
            }

            return devices;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private string? ReadPropertyString(string name)
    {
        lock (_clientGate)
        {
            if (_disposed || !_initialized)
            {
                return null;
            }

            var ptr = _getPropertyString(_client, name);
            if (ptr == 0)
            {
                return null;
            }

            try
            {
                return Marshal.PtrToStringUTF8(ptr);
            }
            finally
            {
                _free(ptr);
            }
        }
    }

    internal static string FormatLatestPostOsdAss(BbsPost post)
    {
        var compact = post.FormatCompactSingleLine(maxBodyLength: 90);
        var escaped = compact
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("{", "\\{", StringComparison.Ordinal)
            .Replace("}", "\\}", StringComparison.Ordinal);
        return $"${{osd-ass-cc/0}}{{\\an1\\fs22\\b1\\bord2\\shad1\\c&HFFFFFF&\\3c&H000000&}}{escaped}";
    }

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
        lock (_clientGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _destroy(_client);
            NativeLibrary.Free(_library);
        }
    }

    private void SetOption(string name, string value) =>
        Check(_setOption(_client, name, value), $"set the {name} option");

    private void TrySetUserOption(string name, string value) =>
        _ = _setOption(_client, name, value);

    internal static string ResolveUserConfigPath(string? localAppData = null)
    {
        var baseDir = localAppData;
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }

        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = AppContext.BaseDirectory;
        }

        return Path.Combine(baseDir, "PeerCast Nova", "mpv.conf");
    }

    internal static IReadOnlyList<(string Name, string Value)> ParseUserConfig(string content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return [];
        }

        var entries = new List<(string Name, string Value)>();
        using var reader = new StringReader(content);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            if (entries.Count >= MaxUserConfigEntries)
            {
                break;
            }

            var line = StripCommentsAndTrim(rawLine);
            if (line.Length == 0 || (line[0] == '[' && line[^1] == ']'))
            {
                continue;
            }

            if (line.StartsWith("--", StringComparison.Ordinal))
            {
                line = line[2..].TrimStart();
            }

            if (line.Length == 0)
            {
                continue;
            }

            string key;
            string value;
            var equalsIndex = line.IndexOf('=');
            if (equalsIndex >= 0)
            {
                key = line[..equalsIndex].Trim();
                value = Unquote(line[(equalsIndex + 1)..].Trim());
            }
            else if (line.StartsWith("no-", StringComparison.OrdinalIgnoreCase) && line.Length > 3)
            {
                key = line[3..].Trim();
                value = "no";
            }
            else
            {
                key = line;
                value = "yes";
            }

            if (key.Length == 0 ||
                ContainsControlCharacter(key) ||
                ContainsControlCharacter(value) ||
                ReservedHostOptions.Contains(key))
            {
                continue;
            }

            entries.Add((key, value));
        }

        return entries;
    }

    internal static int ApplyUserConfigIfPresent(Action<string, string> trySetOption, string? configPath = null)
    {
        ArgumentNullException.ThrowIfNull(trySetOption);
        var path = configPath ?? ResolveUserConfigPath();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return 0;
        }

        string content;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[MaxUserConfigBytes];
            var totalRead = 0;
            while (totalRead < buffer.Length)
            {
                var read = stream.Read(buffer, totalRead, buffer.Length - totalRead);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
            }

            content = System.Text.Encoding.UTF8.GetString(buffer, 0, totalRead);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }

        var entries = ParseUserConfig(content);
        foreach (var (name, value) in entries)
        {
            trySetOption(name, value);
        }

        return entries.Count;
    }

    private static string StripCommentsAndTrim(string line)
    {
        var trimmed = line.TrimStart('\uFEFF').TrimStart();
        if (trimmed.Length == 0 || trimmed[0] == '#')
        {
            return string.Empty;
        }

        char quote = '\0';
        for (var i = 0; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            if (quote == '\0')
            {
                if (c is '"' or '\'')
                {
                    quote = c;
                }
                else if (c == '#' && (i == 0 || char.IsWhiteSpace(trimmed[i - 1])))
                {
                    return trimmed[..i].Trim();
                }
            }
            else if (c == quote)
            {
                quote = '\0';
            }
        }

        return trimmed.Trim();
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2 &&
            ((value[0] == '"' && value[^1] == '"') ||
             (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1];
        }

        return value;
    }

    private static bool ContainsControlCharacter(string value)
    {
        foreach (var c in value)
        {
            if (char.IsControl(c))
            {
                return true;
            }
        }

        return false;
    }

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
