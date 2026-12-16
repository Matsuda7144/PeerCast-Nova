using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using PeerCast.Nova.Playback.Bbs;

namespace PeerCast.Nova.Windows;

internal sealed partial class LibMpvPlaybackClient
{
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

    public void SetAudioDelay(double seconds)
    {
        var clamped = LibMpvAudioDelay.Clamp(seconds);
        lock (_clientGate)
        {
            if (_disposed || !_initialized)
            {
                return;
            }

            double value = clamped;
            _ = _setPropertyDoubleAsync(_client, 0, "audio-delay", FormatDouble, ref value);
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

    public async Task<bool> SaveScreenshotAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        ulong replyId;
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_clientGate)
        {
            if (_disposed || !_initialized)
            {
                return false;
            }

            replyId = checked(++_nextScreenshotReplyId);
            _pendingScreenshotReplies[replyId] = tcs;

            var arguments = new nint[4];
            var queued = false;
            try
            {
                arguments[0] = Marshal.StringToCoTaskMemUTF8("screenshot-to-file");
                arguments[1] = Marshal.StringToCoTaskMemUTF8(filePath);
                arguments[2] = Marshal.StringToCoTaskMemUTF8("video");
                queued = _command(_client, replyId, arguments) >= 0;
            }
            finally
            {
                Marshal.FreeCoTaskMem(arguments[2]);
                Marshal.FreeCoTaskMem(arguments[1]);
                Marshal.FreeCoTaskMem(arguments[0]);
            }

            if (!queued)
            {
                _ = _pendingScreenshotReplies.Remove(replyId);
                return false;
            }
        }

        using var registration = cancellationToken.Register(() =>
        {
            TaskCompletionSource<bool>? canceled = null;
            lock (_clientGate)
            {
                _ = _pendingScreenshotReplies.Remove(replyId, out canceled);
            }

            canceled?.TrySetResult(false);
        });

        return await tcs.Task.ConfigureAwait(false);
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

    public void SetVideoTransform(LibMpvVideoTransform transform)
    {
        var clamped = transform.Clamped();
        lock (_clientGate)
        {
            if (_disposed || !_initialized)
            {
                return;
            }

            _ = _setPropertyString(_client, "video-aspect-override", clamped.ToAspectRatioOption());
            double zoom = clamped.Zoom;
            double panscan = clamped.CropBlackBars ? 1.0 : 0.0;
            _ = _setPropertyDoubleAsync(_client, 0, "video-zoom", FormatDouble, ref zoom);
            _ = _setPropertyDoubleAsync(_client, 0, "panscan", FormatDouble, ref panscan);
        }
    }

    public void SetHardwareDecodeMode(LibMpvHardwareDecodeMode mode)
    {
        var option = LibMpvHardwareDecodeModes.ToMpvOption(mode);
        lock (_clientGate)
        {
            if (_disposed || !_initialized)
            {
                return;
            }

            _ = _setPropertyString(_client, "hwdec", option);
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
}
