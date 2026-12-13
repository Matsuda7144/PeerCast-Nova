using PeerCast.Nova.Foundation.Threading;
using PeerCast.Nova.Playback.Bbs;

namespace PeerCast.Nova.App;

/// <summary>
/// 配信設定のコンタクト URL に応じて BBS セッションを自動追従し、
/// オーバーレイ表示向けに NG フィルタ済みの最新レスを提供するトラッカー。
/// </summary>
internal sealed class PublishingOverlayBbsTracker : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly Func<BbsTarget, PlaybackBbsSession> _sessionFactory;
    private BbsTarget? _currentTarget;
    private PlaybackBbsSession? _session;
    private bool _disposed;

    internal PublishingOverlayBbsTracker(Func<BbsTarget, PlaybackBbsSession>? sessionFactory = null)
    {
        _sessionFactory = sessionFactory ?? (static target => new PlaybackBbsSession(target));
    }

    internal event Action? Updated;

    internal void UpdateContactUrl(string? contactUrl)
    {
        BbsTarget? parsedTarget = BbsUrlParser.TryParse(contactUrl, out var candidate) ? candidate : null;
        PlaybackBbsSession? oldSession = null;
        PlaybackBbsSession? newSession = null;

        lock (_gate)
        {
            if (_disposed || Equals(_currentTarget, parsedTarget))
            {
                return;
            }

            oldSession = _session;
            if (oldSession is not null)
            {
                oldSession.StateChanged -= OnSessionStateChanged;
            }

            _currentTarget = parsedTarget;
            if (parsedTarget is not null)
            {
                newSession = _sessionFactory(parsedTarget);
                newSession.StateChanged += OnSessionStateChanged;
            }

            _session = newSession;
        }

        if (oldSession is not null)
        {
            BackgroundTaskRunner.Run(
                () => oldSession.DisposeAsync().AsTask(),
                "PublishingOverlayBbsTracker.DisposePreviousSession");
        }

        newSession?.Start();
        Updated?.Invoke();
    }

    internal PublishingOverlayBbsSnapshot ReadSnapshot(BbsNgFilter ngFilter, int maxPosts = 30)
    {
        PlaybackBbsSession? session;
        lock (_gate)
        {
            if (_disposed)
            {
                return new PublishingOverlayBbsSnapshot(false, string.Empty, 0, []);
            }

            session = _session;
        }

        if (session is null)
        {
            return new PublishingOverlayBbsSnapshot(false, string.Empty, 0, []);
        }

        var snapshot = session.Snapshot;
        var effectiveFilter = ngFilter ?? BbsNgFilter.Empty;
        var filtered = effectiveFilter.FilterPosts(snapshot.Posts, out _);
        var takeCount = Math.Clamp(maxPosts, 1, 50);
        var startIndex = Math.Max(0, filtered.Count - takeCount);
        var posts = new List<PublishingOverlayBbsPost>(filtered.Count - startIndex);
        for (var i = startIndex; i < filtered.Count; i++)
        {
            var post = filtered[i];
            posts.Add(new PublishingOverlayBbsPost(
                post.Number,
                post.Name,
                post.Timestamp,
                post.Id,
                post.Body));
        }

        return new PublishingOverlayBbsSnapshot(
            Connected: true,
            ThreadTitle: snapshot.ThreadTitle,
            PostCount: snapshot.PostCount,
            Posts: posts);
    }

    public async ValueTask DisposeAsync()
    {
        PlaybackBbsSession? session;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            session = _session;
            _session = null;
            _currentTarget = null;
            if (session is not null)
            {
                session.StateChanged -= OnSessionStateChanged;
            }
        }

        if (session is not null)
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void OnSessionStateChanged(BbsSessionSnapshot _) => Updated?.Invoke();
}
