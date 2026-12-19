namespace PeerCast.Nova.Windows;

/// <summary>
/// 複数の内蔵プレイヤーウィンドウ間で「アクティブ窓以外を自動ミュート」する排他音声フォーカスを調停する。
/// </summary>
internal sealed class LibMpvExclusiveAudioFocusCoordinator
{
    public static LibMpvExclusiveAudioFocusCoordinator Shared { get; } = new();

    private readonly object _dispatchGate = new();
    private readonly object _gate = new();
    private readonly List<WindowEntry> _windows = [];
    private bool _enabled;
    private Guid? _activeWindowId;

    public bool IsEnabled
    {
        get
        {
            lock (_gate)
            {
                return _enabled;
            }
        }
    }

    public void Register(Guid windowId, Action<bool> setExclusiveMuted, bool initialEnabled)
    {
        ArgumentNullException.ThrowIfNull(setExclusiveMuted);
        lock (_dispatchGate)
        {
            List<(Action<bool> Callback, bool Muted)> notifications;
            lock (_gate)
            {
                _windows.RemoveAll(entry => entry.Id == windowId);
                _windows.Add(new WindowEntry(windowId, setExclusiveMuted));
                if (_windows.Count == 1)
                {
                    _enabled = initialEnabled;
                }
                else if (initialEnabled)
                {
                    _enabled = true;
                }

                _activeWindowId = windowId;
                notifications = CollectMuteUpdatesLocked();
            }

            DispatchNotifications(notifications);
        }
    }

    public void Unregister(Guid windowId)
    {
        lock (_dispatchGate)
        {
            List<(Action<bool> Callback, bool Muted)> notifications;
            lock (_gate)
            {
                var removed = _windows.RemoveAll(entry => entry.Id == windowId);
                if (removed == 0)
                {
                    return;
                }

                if (_activeWindowId == windowId)
                {
                    _activeWindowId = _windows.Count > 0 ? _windows[^1].Id : null;
                }

                notifications = CollectMuteUpdatesLocked();
            }

            DispatchNotifications(notifications);
        }
    }

    public void NotifyActivated(Guid windowId)
    {
        lock (_dispatchGate)
        {
            List<(Action<bool> Callback, bool Muted)> notifications;
            lock (_gate)
            {
                if (!_windows.Any(entry => entry.Id == windowId))
                {
                    return;
                }

                _activeWindowId = windowId;
                notifications = CollectMuteUpdatesLocked();
            }

            DispatchNotifications(notifications);
        }
    }

    public void SetEnabled(bool enabled, Guid? activeWindowId = null)
    {
        lock (_dispatchGate)
        {
            List<(Action<bool> Callback, bool Muted)> notifications;
            lock (_gate)
            {
                _enabled = enabled;
                if (activeWindowId is { } targetId && _windows.Any(entry => entry.Id == targetId))
                {
                    _activeWindowId = targetId;
                }
                else if (_activeWindowId is null && _windows.Count > 0)
                {
                    _activeWindowId = _windows[^1].Id;
                }

                notifications = CollectMuteUpdatesLocked();
            }

            DispatchNotifications(notifications);
        }
    }

    private List<(Action<bool> Callback, bool Muted)> CollectMuteUpdatesLocked()
    {
        var updates = new List<(Action<bool> Callback, bool Muted)>(_windows.Count);
        var activeId = _activeWindowId ?? (_windows.Count > 0 ? _windows[^1].Id : (Guid?)null);
        foreach (var entry in _windows)
        {
            var shouldMute = _enabled && _windows.Count > 1 && activeId is { } id && entry.Id != id;
            if (entry.LastAppliedMuted != shouldMute)
            {
                entry.LastAppliedMuted = shouldMute;
                updates.Add((entry.SetExclusiveMuted, shouldMute));
            }
        }

        return updates;
    }

    private static void DispatchNotifications(List<(Action<bool> Callback, bool Muted)> notifications)
    {
        foreach (var (callback, muted) in notifications)
        {
            try
            {
                callback(muted);
            }
            catch
            {
                // ウィンドウ終了直前などのコールバック失敗で他のウィンドウ更新を止めない。
            }
        }
    }

    private sealed class WindowEntry(Guid id, Action<bool> setExclusiveMuted)
    {
        public Guid Id { get; } = id;
        public Action<bool> SetExclusiveMuted { get; } = setExclusiveMuted;
        public bool LastAppliedMuted { get; set; }
    }
}
