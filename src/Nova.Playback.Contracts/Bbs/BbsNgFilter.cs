namespace PeerCast.Nova.Playback.Bbs;

/// <summary>
/// 掲示板レスおよびコメント OSD に適用する簡易 NG ワード／NG ID フィルタ。
/// </summary>
public sealed class BbsNgFilter
{
    public const int MaxEntries = 128;
    public const int MaxEntryLength = 120;

    public static BbsNgFilter Empty { get; } = new([], []);

    private BbsNgFilter(IReadOnlyList<string> words, IReadOnlyList<string> ids)
    {
        Words = words;
        Ids = ids;
    }

    public IReadOnlyList<string> Words { get; }

    public IReadOnlyList<string> Ids { get; }

    public bool IsEmpty => Words.Count == 0 && Ids.Count == 0;

    public static BbsNgFilter Create(IEnumerable<string>? words, IEnumerable<string>? ids)
    {
        var normalizedWords = NormalizeList(words, ignoreCase: true);
        var normalizedIds = NormalizeList(ids, ignoreCase: false);
        if (normalizedWords is null && normalizedIds is null)
        {
            return Empty;
        }

        return new BbsNgFilter(
            normalizedWords ?? (IReadOnlyList<string>)[],
            normalizedIds ?? (IReadOnlyList<string>)[]);
    }

    public static string? NormalizeEntry(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxEntryLength)
        {
            return null;
        }

        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch))
            {
                return null;
            }
        }

        return trimmed;
    }

    public static List<string>? NormalizeList(IEnumerable<string>? entries, bool ignoreCase)
    {
        if (entries is null)
        {
            return null;
        }

        var comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<string>(comparer);
        var list = new List<string>();

        foreach (var raw in entries)
        {
            var normalized = NormalizeEntry(raw);
            if (normalized is null)
            {
                continue;
            }

            if (seen.Add(normalized))
            {
                list.Add(normalized);
            }
        }

        if (list.Count == 0)
        {
            return null;
        }

        if (list.Count > MaxEntries)
        {
            list.RemoveRange(0, list.Count - MaxEntries);
        }

        return list;
    }

    public bool IsBlocked(BbsPost post)
    {
        if (IsEmpty)
        {
            return false;
        }

        if (Ids.Count > 0 &&
            !string.IsNullOrWhiteSpace(post.Id) &&
            !string.Equals(post.Id, "???", StringComparison.Ordinal))
        {
            for (var i = 0; i < Ids.Count; i++)
            {
                if (string.Equals(post.Id, Ids[i], StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        if (Words.Count > 0)
        {
            for (var i = 0; i < Words.Count; i++)
            {
                var word = Words[i];
                if (post.Body.Contains(word, StringComparison.OrdinalIgnoreCase) ||
                    post.Name.Contains(word, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public IReadOnlyList<BbsPost> FilterPosts(IReadOnlyList<BbsPost> posts, out int hiddenCount)
    {
        if (IsEmpty || posts.Count == 0)
        {
            hiddenCount = 0;
            return posts;
        }

        var visible = new List<BbsPost>(posts.Count);
        var hidden = 0;
        for (var i = 0; i < posts.Count; i++)
        {
            var post = posts[i];
            if (IsBlocked(post))
            {
                hidden++;
            }
            else
            {
                visible.Add(post);
            }
        }

        hiddenCount = hidden;
        return hidden == 0 ? posts : visible;
    }

    public BbsPost? FindLatestVisiblePost(IReadOnlyList<BbsPost> posts)
    {
        for (var i = posts.Count - 1; i >= 0; i--)
        {
            var post = posts[i];
            if (!IsBlocked(post))
            {
                return post;
            }
        }

        return null;
    }
}
