using PeerCast.Nova.Foundation.Threading;
using PeerCast.Nova.Network.Publishing;
using PeerCast.Nova.Playback.Bbs;

namespace PeerCast.Nova.App;

/// <summary>
/// OBS ブラウザソース向けオーバーレイ出力（HTTP/SSE サーバーと BBS トラッカー）のライフサイクルを管理するコントローラー。
/// </summary>
internal sealed class PublishingOverlayController : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly PublishingOverlayPreferencesStore _preferencesStore;
    private readonly Func<ObsPublishOverlaySnapshot?> _readLiveSnapshot;
    private readonly Func<PublishingChannelPreferences?> _readSavedPreferences;
    private readonly Func<BbsNgFilter> _readNgFilter;
    private readonly PublishingOverlayBbsTracker _bbsTracker;
    private readonly bool _allowDynamicFallback;
    private PublishingOverlayHttpServer? _server;
    private string? _lastError;
    private bool _disposed;

    internal PublishingOverlayController(
        PublishingOverlayPreferencesStore preferencesStore,
        Func<ObsPublishOverlaySnapshot?> readLiveSnapshot,
        Func<PublishingChannelPreferences?> readSavedPreferences,
        Func<BbsNgFilter> readNgFilter,
        Func<BbsTarget, PlaybackBbsSession>? bbsSessionFactory = null,
        bool allowDynamicFallback = true)
    {
        _preferencesStore = preferencesStore ?? throw new ArgumentNullException(nameof(preferencesStore));
        _readLiveSnapshot = readLiveSnapshot ?? throw new ArgumentNullException(nameof(readLiveSnapshot));
        _readSavedPreferences = readSavedPreferences ?? throw new ArgumentNullException(nameof(readSavedPreferences));
        _readNgFilter = readNgFilter ?? throw new ArgumentNullException(nameof(readNgFilter));
        _allowDynamicFallback = allowDynamicFallback;
        _bbsTracker = new PublishingOverlayBbsTracker(bbsSessionFactory);
        _bbsTracker.Updated += OnBbsUpdated;
    }

    internal event Action? StateChanged;

    internal PublishingOverlayPreferences Preferences => _preferencesStore.Current;

    internal bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return !_disposed && _server is not null;
            }
        }
    }

    internal int? ActivePort
    {
        get
        {
            lock (_gate)
            {
                if (_disposed || _server is null)
                {
                    return null;
                }

                try
                {
                    return _server.Port;
                }
                catch
                {
                    return null;
                }
            }
        }
    }

    internal string? LastError
    {
        get
        {
            lock (_gate)
            {
                return _lastError;
            }
        }
    }

    internal void StartIfEnabled()
    {
        if (Preferences.Enabled)
        {
            _ = SetEnabled(true);
        }
    }

    internal bool EnsureRunning() => IsRunning || SetEnabled(true);

    internal bool SetEnabled(bool enabled)
    {
        PublishingOverlayHttpServer? serverToStop = null;
        PublishingOverlayHttpServer? serverToStart = null;
        var startedSuccessfully = false;

        lock (_gate)
        {
            if (_disposed)
            {
                return false;
            }

            _ = _preferencesStore.Update(p => p with { Enabled = enabled });
            if (enabled)
            {
                if (_server is not null)
                {
                    _lastError = null;
                    return true;
                }

                var port = _preferencesStore.Current.Port;
                serverToStart = new PublishingOverlayHttpServer(ReadSnapshot, port, _allowDynamicFallback);
                try
                {
                    serverToStart.Start();
                    _server = serverToStart;
                    _lastError = null;
                    startedSuccessfully = true;
                }
                catch (Exception exception)
                {
                    _lastError = $"オーバーレイ待受の開始に失敗しました: {exception.Message}";
                    serverToStop = serverToStart;
                    serverToStart = null;
                }
            }
            else
            {
                serverToStop = _server;
                _server = null;
                _lastError = null;
            }
        }

        if (serverToStop is not null)
        {
            BackgroundTaskRunner.Run(
                () => serverToStop.DisposeAsync().AsTask(),
                "PublishingOverlayController.StopHttpServer");
        }

        if (!enabled)
        {
            _bbsTracker.UpdateContactUrl(null);
        }
        else if (startedSuccessfully)
        {
            var live = _readLiveSnapshot();
            var saved = _readSavedPreferences();
            var contactUrl = ResolveContactUrl(live, saved);
            _bbsTracker.UpdateContactUrl(contactUrl);
        }

        StateChanged?.Invoke();
        return enabled ? startedSuccessfully : true;
    }

    internal void SetTheme(PublishingOverlayTheme theme)
    {
        _ = _preferencesStore.Update(p => p with { Theme = theme });
        StateChanged?.Invoke();
    }

    internal string? GetOverlayUrl(PublishingOverlayKind kind)
    {
        var port = ActivePort;
        return port is { } p ? Preferences.BuildOverlayUrl(p, kind) : null;
    }

    internal void NotifyPublishingChanged()
    {
        PublishingOverlayHttpServer? server;
        lock (_gate)
        {
            if (_disposed || _server is null)
            {
                return;
            }

            server = _server;
        }

        var live = _readLiveSnapshot();
        var saved = _readSavedPreferences();
        _bbsTracker.UpdateContactUrl(ResolveContactUrl(live, saved));
        server.NotifyStateChanged();
    }

    internal PublishingOverlaySnapshot ReadSnapshot()
    {
        var live = _readLiveSnapshot();
        var saved = _readSavedPreferences();
        var contactUrl = ResolveContactUrl(live, saved);
        if (IsRunning)
        {
            _bbsTracker.UpdateContactUrl(contactUrl);
        }

        var stateText = live switch
        {
            { IsLive: true } => "配信中",
            { PublisherConnected: true } => "OBS 接続中",
            { ListenerReady: true } => "OBS 待機中",
            _ => "待機中",
        };

        var channelName = FirstNonEmpty(live?.Metadata.Name, saved?.ChannelName) ?? "PeerCast-Nova";
        var genre = FirstNonEmpty(live?.Metadata.Genre, saved?.Genre) ?? string.Empty;
        var description = FirstNonEmpty(live?.Metadata.Description, saved?.Description) ?? string.Empty;
        var comment = FirstNonEmpty(live?.Metadata.Comment, saved?.Comment) ?? string.Empty;
        var bitrateKbps = live?.EffectiveBitrateKbps ?? saved?.BitrateKbps;

        var ngFilter = _readNgFilter() ?? BbsNgFilter.Empty;
        var bbs = _bbsTracker.ReadSnapshot(ngFilter, Preferences.MaxComments);

        return new PublishingOverlaySnapshot(
            Live: live?.IsLive == true,
            State: stateText,
            ChannelName: channelName,
            Genre: genre,
            Description: description,
            Comment: comment,
            BitrateKbps: bitrateKbps,
            MeasuredBitrateKbps: live?.MeasuredBitrateKbps,
            Listeners: live?.Listeners,
            Relays: live?.Relays,
            LocalRelays: live?.LocalRelays ?? 0,
            Hosts: live?.Hosts ?? 0,
            UptimeSeconds: live?.UptimeSeconds ?? 0,
            Bbs: bbs,
            UpdatedAtUtc: DateTimeOffset.UtcNow);
    }

    public async ValueTask DisposeAsync()
    {
        PublishingOverlayHttpServer? server;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            server = _server;
            _server = null;
        }

        _bbsTracker.Updated -= OnBbsUpdated;
        if (server is not null)
        {
            await server.DisposeAsync().ConfigureAwait(false);
        }

        await _bbsTracker.DisposeAsync().ConfigureAwait(false);
    }

    private void OnBbsUpdated()
    {
        PublishingOverlayHttpServer? server;
        lock (_gate)
        {
            server = _server;
        }

        server?.NotifyStateChanged();
    }

    private static string? ResolveContactUrl(
        ObsPublishOverlaySnapshot? live,
        PublishingChannelPreferences? saved) =>
        FirstNonEmpty(live?.Metadata.ContactUrl, saved?.ContactUrl);

    private static string? FirstNonEmpty(string? primary, string? fallback)
    {
        if (!string.IsNullOrWhiteSpace(primary))
        {
            return primary.Trim();
        }

        if (!string.IsNullOrWhiteSpace(fallback))
        {
            return fallback.Trim();
        }

        return null;
    }
}
