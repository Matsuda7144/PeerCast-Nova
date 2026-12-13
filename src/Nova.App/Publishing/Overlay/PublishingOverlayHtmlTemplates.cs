namespace PeerCast.Nova.App;

/// <summary>
/// OBS ブラウザソース向けの背景透過オーバーレイ HTML テンプレート。
/// 外部 CDN に依存せず、すべての動的描画で textContent のみを使用し XSS を防止する。
/// </summary>
internal static class PublishingOverlayHtmlTemplates
{
    private const string HtmlTemplate = """
<!DOCTYPE html>
<html lang="ja">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1.0" />
<title>PeerCast-Nova OBS Overlay</title>
<style>
  :root {
    --font-size: 16px;
    --bg-card: rgba(14, 19, 30, 0.78);
    --bg-item: rgba(255, 255, 255, 0.05);
    --border-card: rgba(255, 255, 255, 0.16);
    --text-primary: #f6f8fc;
    --text-secondary: #b4c0d4;
    --accent: #38bdf8;
    --live-color: #ef4444;
    --shadow: 0 8px 24px rgba(0, 0, 0, 0.36);
  }
  body.theme-light {
    --bg-card: rgba(250, 252, 255, 0.84);
    --bg-item: rgba(15, 23, 42, 0.06);
    --border-card: rgba(15, 23, 42, 0.16);
    --text-primary: #0f172a;
    --text-secondary: #475569;
    --accent: #0284c7;
    --live-color: #dc2626;
    --shadow: 0 8px 24px rgba(15, 23, 42, 0.14);
  }
  body.theme-compact {
    --bg-card: rgba(12, 16, 24, 0.72);
    --bg-item: rgba(255, 255, 255, 0.04);
    --border-card: rgba(255, 255, 255, 0.14);
  }
  * { box-sizing: border-box; }
  html, body {
    margin: 0;
    padding: 0;
    background: transparent;
    color: var(--text-primary);
    font-family: "Yu Gothic UI", "Meiryo", "Segoe UI", sans-serif;
    font-size: var(--font-size);
    overflow: hidden;
  }
  .overlay-root {
    display: flex;
    flex-direction: column;
    gap: 10px;
    padding: 12px;
    max-width: 100%;
  }
  body.align-right .overlay-root {
    align-items: flex-end;
    text-align: right;
  }
  .card {
    background: var(--bg-card);
    border: 1px solid var(--border-card);
    border-radius: 12px;
    padding: 10px 14px;
    box-shadow: var(--shadow);
    backdrop-filter: blur(8px);
    width: 100%;
  }
  .status-header {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 10px;
    flex-wrap: wrap;
  }
  .status-badge-group {
    display: inline-flex;
    align-items: center;
    gap: 8px;
    min-width: 0;
  }
  .live-dot {
    width: 10px;
    height: 10px;
    border-radius: 999px;
    background: #64748b;
    flex: 0 0 auto;
  }
  .live-dot.is-live {
    background: var(--live-color);
    box-shadow: 0 0 10px var(--live-color);
    animation: pulse-live 1.6s ease-in-out infinite;
  }
  @keyframes pulse-live {
    0%, 100% { opacity: 1; transform: scale(1); }
    50% { opacity: 0.55; transform: scale(0.88); }
  }
  .state-label {
    font-weight: 700;
    font-size: 0.85em;
    letter-spacing: 0.04em;
    color: var(--accent);
  }
  .channel-title {
    font-weight: 700;
    font-size: 1.05em;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
    max-width: 520px;
  }
  .channel-meta {
    margin-top: 4px;
    font-size: 0.85em;
    color: var(--text-secondary);
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
  }
  .metrics-row {
    display: flex;
    align-items: center;
    gap: 14px;
    margin-top: 8px;
    font-size: 0.88em;
    color: var(--text-secondary);
    flex-wrap: wrap;
  }
  .metric-value {
    color: var(--text-primary);
    font-weight: 700;
    margin-left: 4px;
  }
  body.theme-compact .card {
    padding: 7px 10px;
    border-radius: 8px;
  }
  body.theme-compact .metrics-row {
    margin-top: 4px;
    gap: 10px;
  }
  .comments-header {
    display: flex;
    align-items: center;
    justify-content: space-between;
    font-size: 0.82em;
    color: var(--text-secondary);
    margin-bottom: 6px;
  }
  .comments-list {
    display: flex;
    flex-direction: column;
    gap: 6px;
  }
  .comment-item {
    background: var(--bg-item);
    border-radius: 8px;
    padding: 6px 10px;
    line-height: 1.38;
    word-break: break-word;
  }
  .comment-item.is-fresh {
    animation: slide-in 0.28s ease-out;
  }
  @keyframes slide-in {
    from { opacity: 0; transform: translateY(6px); }
    to { opacity: 1; transform: translateY(0); }
  }
  .comment-meta {
    font-size: 0.78em;
    color: var(--accent);
    margin-bottom: 2px;
  }
  .comment-body {
    white-space: pre-wrap;
  }
  .empty-note {
    font-size: 0.86em;
    color: var(--text-secondary);
  }
  .is-hidden { display: none !important; }
</style>
</head>
<body data-overlay-kind="__KIND__">
  <div class="overlay-root">
    <section id="statusCard" class="card">
      <div class="status-header">
        <div class="status-badge-group">
          <span id="liveDot" class="live-dot"></span>
          <span id="stateLabel" class="state-label">待機中</span>
          <span id="channelTitle" class="channel-title">PeerCast-Nova</span>
        </div>
        <span id="uptimeText" class="state-label">00:00:00</span>
      </div>
      <div id="channelMeta" class="channel-meta"></div>
      <div class="metrics-row">
        <span>視聴者<strong id="listenersValue" class="metric-value">-</strong></span>
        <span>リレー<strong id="relaysValue" class="metric-value">-</strong></span>
        <span>ビットレート<strong id="bitrateValue" class="metric-value">-</strong></span>
      </div>
    </section>

    <section id="commentsCard" class="card">
      <div class="comments-header">
        <span id="bbsTitle">BBS コメント</span>
        <span id="bbsCount">0</span>
      </div>
      <div id="commentsList" class="comments-list"></div>
    </section>
  </div>

<script>
(function () {
  var bodyEl = document.body;
  var kind = bodyEl.getAttribute("data-overlay-kind") || "combined";
  var params = new URLSearchParams(window.location.search);

  var theme = params.get("theme");
  if (theme === "light" || theme === "compact") {
    bodyEl.classList.add("theme-" + theme);
  } else {
    bodyEl.classList.add("theme-dark");
  }

  if (params.get("align") === "right") {
    bodyEl.classList.add("align-right");
  }

  var parsedFontSize = parseInt(params.get("fontSize") || "16", 10);
  var fontSize = isFinite(parsedFontSize) ? Math.min(36, Math.max(10, parsedFontSize)) : 16;
  document.documentElement.style.setProperty("--font-size", fontSize + "px");

  var parsedMax = parseInt(params.get("maxComments") || "8", 10);
  var maxComments = isFinite(parsedMax) ? Math.min(30, Math.max(1, parsedMax)) : 8;

  var hideName = params.get("hideName") === "1" || params.get("hideName") === "true";
  var hideMeta = params.get("hideMeta") === "1" || params.get("hideMeta") === "true";

  var statusCard = document.getElementById("statusCard");
  var commentsCard = document.getElementById("commentsCard");
  if (kind === "status") {
    commentsCard.classList.add("is-hidden");
  } else if (kind === "comments") {
    statusCard.classList.add("is-hidden");
  }

  var liveDot = document.getElementById("liveDot");
  var stateLabel = document.getElementById("stateLabel");
  var channelTitle = document.getElementById("channelTitle");
  var channelMeta = document.getElementById("channelMeta");
  var uptimeText = document.getElementById("uptimeText");
  var listenersValue = document.getElementById("listenersValue");
  var relaysValue = document.getElementById("relaysValue");
  var bitrateValue = document.getElementById("bitrateValue");
  var bbsTitle = document.getElementById("bbsTitle");
  var bbsCount = document.getElementById("bbsCount");
  var commentsList = document.getElementById("commentsList");

  var lastPostNumber = 0;

  function formatUptime(totalSeconds) {
    var sec = Math.max(0, Number(totalSeconds) || 0);
    var h = Math.floor(sec / 3600);
    var m = Math.floor((sec % 3600) / 60);
    var s = Math.floor(sec % 60);
    return [h, m, s].map(function (v) {
      return v < 10 ? "0" + v : String(v);
    }).join(":");
  }

  function renderSnapshot(snapshot) {
    if (!snapshot) return;

    liveDot.classList.toggle("is-live", Boolean(snapshot.live));
    stateLabel.textContent = snapshot.state || (snapshot.live ? "配信中" : "待機中");
    channelTitle.textContent = snapshot.channelName || "PeerCast-Nova";
    uptimeText.textContent = formatUptime(snapshot.uptimeSeconds);

    if (hideMeta) {
      channelMeta.classList.add("is-hidden");
    } else {
      var metaParts = [];
      if (snapshot.genre) metaParts.push(snapshot.genre);
      if (snapshot.description) metaParts.push(snapshot.description);
      if (snapshot.comment) metaParts.push(snapshot.comment);
      channelMeta.textContent = metaParts.join(" · ");
      channelMeta.classList.toggle("is-hidden", metaParts.length === 0);
    }

    listenersValue.textContent = snapshot.listeners != null ? String(snapshot.listeners) : "0";
    var relayCount = snapshot.relays != null ? snapshot.relays : snapshot.localRelays;
    relaysValue.textContent = relayCount != null ? String(relayCount) : "0";
    var bitrate = snapshot.measuredBitrateKbps != null ? snapshot.measuredBitrateKbps : snapshot.bitrateKbps;
    bitrateValue.textContent = bitrate != null ? (String(bitrate) + " kbps") : "-";

    var bbs = snapshot.bbs || { connected: false, threadTitle: "", postCount: 0, posts: [] };
    bbsTitle.textContent = bbs.threadTitle ? bbs.threadTitle : "BBS コメント";
    bbsCount.textContent = bbs.connected ? String(bbs.postCount || 0) : "未接続";

    var posts = Array.isArray(bbs.posts) ? bbs.posts.slice(-maxComments) : [];
    while (commentsList.firstChild) {
      commentsList.removeChild(commentsList.firstChild);
    }

    if (posts.length === 0) {
      var empty = document.createElement("div");
      empty.className = "empty-note";
      empty.textContent = bbs.connected ? "コメントはまだありません。" : "コンタクト URL に BBS が設定されていません。";
      commentsList.appendChild(empty);
      return;
    }

    var newestSeen = lastPostNumber;
    for (var i = 0; i < posts.length; i++) {
      var post = posts[i];
      var item = document.createElement("div");
      var isFresh = lastPostNumber > 0 && Number(post.number) > lastPostNumber;
      item.className = isFresh ? "comment-item is-fresh" : "comment-item";
      if (Number(post.number) > newestSeen) {
        newestSeen = Number(post.number);
      }

      if (!hideName) {
        var meta = document.createElement("div");
        meta.className = "comment-meta";
        var idPart = post.id ? (" ID:" + post.id) : "";
        meta.textContent = String(post.number) + ": " + (post.name || "") + idPart;
        item.appendChild(meta);
      }

      var text = document.createElement("div");
      text.className = "comment-body";
      text.textContent = (hideName ? (String(post.number) + ": ") : "") + (post.body || "");
      item.appendChild(text);

      commentsList.appendChild(item);
    }

    lastPostNumber = newestSeen;
  }

  function fetchInitialSnapshot() {
    fetch("/api/overlay/snapshot", { cache: "no-store" })
      .then(function (res) { return res.ok ? res.json() : null; })
      .then(function (data) { if (data) renderSnapshot(data); })
      .catch(function () {});
  }

  fetchInitialSnapshot();

  if (typeof EventSource !== "undefined") {
    var source = new EventSource("/api/overlay/events");
    source.addEventListener("snapshot", function (ev) {
      try {
        renderSnapshot(JSON.parse(ev.data));
      } catch (e) {}
    });
  } else {
    setInterval(fetchInitialSnapshot, 2000);
  }
})();
</script>
</body>
</html>
""";

    internal static string RenderPage(PublishingOverlayKind kind)
    {
        var kindToken = kind switch
        {
            PublishingOverlayKind.Status => "status",
            PublishingOverlayKind.Comments => "comments",
            _ => "combined",
        };
        return HtmlTemplate.Replace("__KIND__", kindToken, StringComparison.Ordinal);
    }
}
