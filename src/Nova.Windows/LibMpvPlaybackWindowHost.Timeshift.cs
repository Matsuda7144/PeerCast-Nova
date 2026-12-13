using System.Diagnostics;
using static PeerCast.Nova.Windows.Win32WindowNativeMethods;

namespace PeerCast.Nova.Windows;

internal sealed partial class LibMpvPlaybackWindowHost
{
    internal readonly record struct TimeshiftBarLayout(
        WindowRectangle StartButton,
        WindowRectangle PauseButton,
        WindowRectangle SpeedButton,
        WindowRectangle SeekTrack,
        WindowRectangle TimeLabel,
        WindowRectangle LiveButton)
    {
        public static TimeshiftBarLayout Compute(int clientWidth, int barTop)
        {
            var top = barTop + 4;
            var bottom = barTop + TimeshiftBarHeight - 4;
            var start = new WindowRectangle { Left = 6, Top = top, Right = 32, Bottom = bottom };
            var pause = new WindowRectangle { Left = 36, Top = top, Right = 62, Bottom = bottom };
            var speed = new WindowRectangle { Left = 66, Top = top, Right = 112, Bottom = bottom };

            var liveRight = Math.Max(120, clientWidth - 6);
            var liveLeft = Math.Max(speed.Right + 8, liveRight - 46);
            var live = new WindowRectangle { Left = liveLeft, Top = top, Right = liveRight, Bottom = bottom };

            var timeRight = Math.Max(speed.Right + 6, liveLeft - 6);
            var timeLeft = Math.Max(speed.Right + 6, timeRight - 92);
            var time = new WindowRectangle { Left = timeLeft, Top = top, Right = timeRight, Bottom = bottom };

            var trackLeft = speed.Right + 8;
            var trackRight = Math.Max(trackLeft, timeLeft - 8);
            var track = new WindowRectangle { Left = trackLeft, Top = barTop + 10, Right = trackRight, Bottom = barTop + TimeshiftBarHeight - 10 };

            return new(start, pause, speed, track, time, live);
        }
    }

    internal static string FormatTimeshiftClock(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0)
        {
            return "0:00";
        }

        var totalSeconds = (long)Math.Floor(seconds);
        var hours = totalSeconds / 3600;
        var minutes = (totalSeconds % 3600) / 60;
        var secs = totalSeconds % 60;
        return hours > 0
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{hours}:{minutes:D2}:{secs:D2}")
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{minutes}:{secs:D2}");
    }

    internal static double CalculateSeekSecondsFromX(int x, int trackLeft, int trackRight, double durationSeconds)
    {
        if (!double.IsFinite(durationSeconds) || durationSeconds <= 0 || trackRight <= trackLeft)
        {
            return 0.0;
        }

        var ratio = Math.Clamp((double)(x - trackLeft) / (trackRight - trackLeft), 0.0, 1.0);
        return ratio * durationSeconds;
    }

    private void PaintTimeshiftBar(nint hdc, int clientWidth, int barTop)
    {
        if (_separatorBrush != 0)
        {
            var sep = new WindowRectangle { Left = 0, Top = barTop, Right = clientWidth, Bottom = barTop + 1 };
            _ = FillRect(hdc, ref sep, _separatorBrush);
        }

        double pos, dur;
        double? cacheEnd, clipStart, clipEnd;
        bool isRec, dragging;
        double dragSec;
        lock (_timeshiftSync)
        {
            pos = _timeshiftPositionSeconds;
            dur = _timeshiftDurationSeconds;
            cacheEnd = _timeshiftCacheEndSeconds;
            clipStart = _clipStartSeconds;
            clipEnd = _clipEndSeconds;
            isRec = _timeshiftRecordingActive;
            dragging = _timeshiftDragging;
            dragSec = _timeshiftDragSeconds;
        }

        var displayPos = dragging ? dragSec : pos;
        var effectiveDur = Math.Max(dur, displayPos);
        var layout = TimeshiftBarLayout.Compute(clientWidth, barTop);

        var font = GetStockObject(StockDefaultGuiFont);
        var previousFont = font != 0 ? SelectObject(hdc, font) : 0;
        try
        {
            _ = SetBkMode(hdc, BkModeTransparent);

            void DrawBtn(WindowRectangle r, string label, nint brush, int textColor)
            {
                if (brush != 0)
                {
                    _ = FillRect(hdc, ref r, brush);
                }

                _ = SetTextColor(hdc, textColor);
                _ = DrawTextW(hdc, label, label.Length, ref r, DrawTextSingleLineCenter);
            }

            DrawBtn(layout.StartButton, "|<", _inputBrush, ColorText);
            DrawBtn(layout.PauseButton, _paused ? "▶" : "||", _inputBrush, ColorText);
            DrawBtn(layout.SpeedButton, LibMpvPlaybackClient.FormatSpeedLabel(_playbackSpeed), _inputBrush, ColorText);
            DrawBtn(layout.LiveButton, isRec ? "LIVE" : "末尾", isRec ? _selectedBrush : _inputBrush, ColorText);

            if (layout.SeekTrack.Right - layout.SeekTrack.Left >= 24)
            {
                var track = layout.SeekTrack;
                if (_inputBrush != 0)
                {
                    _ = FillRect(hdc, ref track, _inputBrush);
                }

                if (effectiveDur > 0.01)
                {
                    var trackWidth = track.Right - track.Left;
                    if (cacheEnd is { } cEnd && cEnd > 0 && _hoverBrush != 0)
                    {
                        var cacheRatio = Math.Clamp(cEnd / effectiveDur, 0.0, 1.0);
                        var cacheRect = new WindowRectangle
                        {
                            Left = track.Left,
                            Top = track.Top,
                            Right = track.Left + (int)Math.Round(trackWidth * cacheRatio),
                            Bottom = track.Bottom,
                        };
                        _ = FillRect(hdc, ref cacheRect, _hoverBrush);
                    }

                    var posRatio = Math.Clamp(displayPos / effectiveDur, 0.0, 1.0);
                    var fillRight = track.Left + (int)Math.Round(trackWidth * posRatio);
                    if (_accentBrush != 0 && fillRight > track.Left)
                    {
                        var fillRect = new WindowRectangle
                        {
                            Left = track.Left,
                            Top = track.Top,
                            Right = fillRight,
                            Bottom = track.Bottom,
                        };
                        _ = FillRect(hdc, ref fillRect, _accentBrush);
                    }

                    var thumbX = Math.Clamp(fillRight, track.Left + 2, track.Right - 2);
                    var thumbRect = new WindowRectangle
                    {
                        Left = thumbX - 2,
                        Top = track.Top - 3,
                        Right = thumbX + 2,
                        Bottom = track.Bottom + 3,
                    };
                    if (_accentBrush != 0)
                    {
                        _ = FillRect(hdc, ref thumbRect, _accentBrush);
                    }

                    if (clipStart is { } cs && clipEnd is { } ce && ce > cs && _selectedBrush != 0)
                    {
                        var startRatio = Math.Clamp(cs / effectiveDur, 0.0, 1.0);
                        var endRatio = Math.Clamp(ce / effectiveDur, 0.0, 1.0);
                        var clipRect = new WindowRectangle
                        {
                            Left = track.Left + (int)Math.Round(trackWidth * startRatio),
                            Top = track.Top - 1,
                            Right = Math.Max(track.Left + (int)Math.Round(trackWidth * startRatio) + 2, track.Left + (int)Math.Round(trackWidth * endRatio)),
                            Bottom = track.Bottom + 1,
                        };
                        _ = FillRect(hdc, ref clipRect, _selectedBrush);
                    }

                    if (clipStart is { } startSec && _accentBrush != 0)
                    {
                        var markerX = track.Left + (int)Math.Round(trackWidth * Math.Clamp(startSec / effectiveDur, 0.0, 1.0));
                        var markerRect = new WindowRectangle
                        {
                            Left = markerX - 1,
                            Top = track.Top - 4,
                            Right = markerX + 1,
                            Bottom = track.Bottom + 4,
                        };
                        _ = FillRect(hdc, ref markerRect, _accentBrush);
                    }

                    if (clipEnd is { } endSec && _accentBrush != 0)
                    {
                        var markerX = track.Left + (int)Math.Round(trackWidth * Math.Clamp(endSec / effectiveDur, 0.0, 1.0));
                        var markerRect = new WindowRectangle
                        {
                            Left = markerX - 1,
                            Top = track.Top - 4,
                            Right = markerX + 1,
                            Bottom = track.Bottom + 4,
                        };
                        _ = FillRect(hdc, ref markerRect, _accentBrush);
                    }
                }
            }

            if (layout.TimeLabel.Right - layout.TimeLabel.Left >= 40)
            {
                var timeRect = layout.TimeLabel;
                var timeText = $"{FormatTimeshiftClock(displayPos)} / {FormatTimeshiftClock(effectiveDur)}";
                _ = SetTextColor(hdc, ColorSecondaryText);
                _ = DrawTextW(hdc, timeText, timeText.Length, ref timeRect, DrawTextSingleLineCenter);
            }
        }
        finally
        {
            if (previousFont != 0)
            {
                _ = SelectObject(hdc, previousFont);
            }
        }
    }

    private bool TryHandleTimeshiftLeftButtonDown(nint window, nint lParam)
    {
        if (!GetClientRect(window, out var client))
        {
            return false;
        }

        var x = unchecked((short)(lParam.ToInt64() & 0xFFFF));
        var y = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
        var statusTop = Math.Max(0, client.Bottom - StatusBarHeight);
        var timeshiftTop = Math.Max(0, statusTop - TimeshiftBarHeight);
        if (y < timeshiftTop || y >= statusTop)
        {
            return false;
        }

        var layout = GetCurrentLayout(client.Right - client.Left, client.Bottom - client.Top);
        var timeshiftWidth = IsBbsSidePanelActive ? layout.VideoRect.Right : client.Right;
        if (x < 0 || x >= timeshiftWidth)
        {
            return false;
        }

        var tsLayout = TimeshiftBarLayout.Compute(timeshiftWidth, timeshiftTop);

        static bool Hit(WindowRectangle r, int px, int py) =>
            px >= r.Left && px < r.Right && py >= r.Top && py < r.Bottom;

        if (Hit(tsLayout.StartButton, x, y))
        {
            SeekToStartRequested?.Invoke();
            return true;
        }

        if (Hit(tsLayout.PauseButton, x, y))
        {
            TogglePause();
            _ = InvalidateRect(window, 0, false);
            return true;
        }

        if (Hit(tsLayout.SpeedButton, x, y))
        {
            var nextIndex = 0;
            for (var i = 0; i < TimeshiftSpeedCycle.Length; i++)
            {
                if (Math.Abs(_playbackSpeed - TimeshiftSpeedCycle[i]) < 0.01)
                {
                    nextIndex = (i + 1) % TimeshiftSpeedCycle.Length;
                    break;
                }
            }

            ApplyPlaybackSpeed(TimeshiftSpeedCycle[nextIndex]);
            _ = InvalidateRect(window, 0, false);
            return true;
        }

        if (Hit(tsLayout.LiveButton, x, y))
        {
            JumpToLiveRequested?.Invoke();
            return true;
        }

        var hitTrack = new WindowRectangle
        {
            Left = tsLayout.SeekTrack.Left,
            Top = timeshiftTop,
            Right = tsLayout.SeekTrack.Right,
            Bottom = statusTop,
        };
        if (tsLayout.SeekTrack.Right - tsLayout.SeekTrack.Left >= 24 && Hit(hitTrack, x, y))
        {
            double dur;
            lock (_timeshiftSync)
            {
                dur = Math.Max(_timeshiftDurationSeconds, _timeshiftPositionSeconds);
                _timeshiftDragging = true;
                _timeshiftDragSeconds = CalculateSeekSecondsFromX(x, tsLayout.SeekTrack.Left, tsLayout.SeekTrack.Right, dur);
            }

            _ = SetCapture(window);
            _ = InvalidateRect(window, 0, false);
            return true;
        }

        return true;
    }

    private void UpdateTimeshiftDragFromX(nint window, int x)
    {
        if (!GetClientRect(window, out var client))
        {
            return;
        }

        var statusTop = Math.Max(0, client.Bottom - StatusBarHeight);
        var timeshiftTop = Math.Max(0, statusTop - TimeshiftBarHeight);
        var layout = GetCurrentLayout(client.Right - client.Left, client.Bottom - client.Top);
        var timeshiftWidth = IsBbsSidePanelActive ? layout.VideoRect.Right : client.Right;
        var tsLayout = TimeshiftBarLayout.Compute(timeshiftWidth, timeshiftTop);

        lock (_timeshiftSync)
        {
            var dur = Math.Max(_timeshiftDurationSeconds, _timeshiftPositionSeconds);
            _timeshiftDragSeconds = CalculateSeekSecondsFromX(x, tsLayout.SeekTrack.Left, tsLayout.SeekTrack.Right, dur);
        }

        _ = InvalidateRect(window, 0, false);
    }

    internal static (double? Start, double? End, string OsdText) ApplyClipStartPoint(
        double currentSeconds,
        double? currentEnd)
    {
        var start = double.IsFinite(currentSeconds) ? Math.Max(0.0, currentSeconds) : 0.0;
        double? nextEnd = currentEnd is { } e && e > start ? e : null;
        var text = nextEnd is { } endSec
            ? $"クリップ開始点: {FormatTimeshiftClock(start)} (長さ {FormatTimeshiftClock(endSec - start)})"
            : $"クリップ開始点: {FormatTimeshiftClock(start)}";
        return (start, nextEnd, text);
    }

    internal static (double? Start, double? End, string OsdText) ApplyClipEndPoint(
        double currentSeconds,
        double? currentStart,
        double? currentEnd = null)
    {
        var end = double.IsFinite(currentSeconds) ? Math.Max(0.0, currentSeconds) : 0.0;
        if (currentStart is null)
        {
            if (end <= 0.0)
            {
                return (null, currentEnd, "終了点は 0:00 より後を指定してください");
            }

            return (0.0, end, $"クリップ終了点: {FormatTimeshiftClock(end)} (長さ {FormatTimeshiftClock(end)})");
        }

        var start = currentStart.Value;
        if (end <= start)
        {
            return (start, currentEnd, $"終了点は開始点 ({FormatTimeshiftClock(start)}) より後を指定してください");
        }

        return (start, end, $"クリップ終了点: {FormatTimeshiftClock(end)} (長さ {FormatTimeshiftClock(end - start)})");
    }

    private void SetClipStartAtCurrentPosition(nint window)
    {
        string osd;
        lock (_timeshiftSync)
        {
            var pos = _timeshiftDragging ? _timeshiftDragSeconds : _timeshiftPositionSeconds;
            (_clipStartSeconds, _clipEndSeconds, osd) = ApplyClipStartPoint(pos, _clipEndSeconds);
        }

        _ = InvalidateRect(window, 0, false);
        OsdMessageRequested?.Invoke(osd, 2000);
    }

    private void SetClipEndAtCurrentPosition(nint window)
    {
        string osd;
        lock (_timeshiftSync)
        {
            var pos = _timeshiftDragging ? _timeshiftDragSeconds : _timeshiftPositionSeconds;
            (_clipStartSeconds, _clipEndSeconds, osd) = ApplyClipEndPoint(pos, _clipStartSeconds, _clipEndSeconds);
        }

        _ = InvalidateRect(window, 0, false);
        OsdMessageRequested?.Invoke(osd, 2000);
    }

    private void ClearClipSelection(nint window)
    {
        lock (_timeshiftSync)
        {
            _clipStartSeconds = null;
            _clipEndSeconds = null;
        }

        _ = InvalidateRect(window, 0, false);
        OsdMessageRequested?.Invoke("クリップ選択区間をクリアしました", 1500);
    }

    private void RequestClipExport(nint window)
    {
        double? start;
        double? end;
        bool exporting;
        lock (_timeshiftSync)
        {
            start = _clipStartSeconds;
            end = _clipEndSeconds;
            exporting = _clipExportInProgress;
        }

        if (exporting)
        {
            OsdMessageRequested?.Invoke("クリップを書き出し中です…", 2000);
            return;
        }

        if (start is not { } s || end is not { } e || e <= s)
        {
            OsdMessageRequested?.Invoke("I キーで開始点、O キーで終了点を設定してください", 2500);
            return;
        }

        _ = InvalidateRect(window, 0, false);
        ClipExportRequested?.Invoke(TimeSpan.FromSeconds(s), TimeSpan.FromSeconds(e));
    }

    private void OpenClipOutputFolder()
    {
        var dir = _options.ClipOutputDirectory;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            OsdMessageRequested?.Invoke("クリップ保存先フォルダーが見つかりません", 2500);
            return;
        }

        try
        {
            var startInfo = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
            startInfo.ArgumentList.Add(dir);
            _ = Process.Start(startInfo);
        }
        catch
        {
            OsdMessageRequested?.Invoke("クリップ保存先フォルダーを開けませんでした", 2500);
        }
    }
}
