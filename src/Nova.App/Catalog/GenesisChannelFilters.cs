using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;

namespace PeerCast.Nova.App;

[Flags]
internal enum GenesisChannelFilterFields
{
    None = 0,
    ChannelName = 1 << 0,
    Genre = 1 << 1,
    Detail = 1 << 2,
    Comment = 1 << 3,
    Artist = 1 << 4,
    Title = 1 << 5,
    Album = 1 << 6,
    YellowPageName = 1 << 7,
    YellowPageUrl = 1 << 8,
    ContactUrl = 1 << 9,
    TrackContactUrl = 1 << 10,
    Type = 1 << 11,
    ChannelId = 1 << 12,
    Status = 1 << 13,
    TrackerIp = 1 << 14,
    Default = ChannelName,
}

internal sealed record GenesisChannelFilterTextCondition(
    string Pattern,
    GenesisChannelFilterFields Fields = GenesisChannelFilterFields.Default,
    bool UseRegex = true,
    bool IgnoreCase = true)
{
    public bool HasPattern => !string.IsNullOrEmpty(Pattern);
}

internal sealed record GenesisChannelFilterNumericRange(
    int? Min = null,
    int? Max = null)
{
    public bool HasBounds => Min is not null || Max is not null;

    public bool Matches(int? value)
    {
        if (!HasBounds)
        {
            return true;
        }

        if (value is not { } actual)
        {
            return false;
        }

        if (Min is { } min && actual < min)
        {
            return false;
        }

        if (Max is { } max && actual > max)
        {
            return false;
        }

        return true;
    }
}

internal sealed record GenesisChannelFilterRule(
    Guid Id,
    string Name,
    bool IsEnabled = true,
    bool AddToFavorites = false,
    bool Ignore = false,
    GenesisChannelFilterTextCondition? BasicSearch = null,
    GenesisChannelFilterTextCondition? AndSearch = null,
    GenesisChannelFilterTextCondition? NotSearch = null,
    GenesisChannelFilterNumericRange? BitrateKbps = null,
    GenesisChannelFilterNumericRange? Listeners = null,
    GenesisChannelFilterNumericRange? Relays = null,
    GenesisChannelFilterNumericRange? UptimeMinutes = null,
    bool OnlyNewChannels = false,
    bool SuppressNotification = false,
    bool IncludeInFilterSort = true,
    string? TextColorHex = null,
    string? BackgroundColorHex = null)
{
    public static GenesisChannelFilterRule CreateDraftFromChannel(
        GenesisChannelItem channel,
        bool asNg = false)
    {
        ArgumentNullException.ThrowIfNull(channel);
        var name = string.IsNullOrWhiteSpace(channel.Name) ? "新しいフィルタ" : channel.Name.Trim();
        var pattern = string.IsNullOrWhiteSpace(channel.Name) ? string.Empty : Regex.Escape(channel.Name.Trim());
        return new GenesisChannelFilterRule(
            Guid.NewGuid(),
            name,
            IsEnabled: true,
            AddToFavorites: !asNg,
            Ignore: asNg,
            BasicSearch: new GenesisChannelFilterTextCondition(
                pattern,
                GenesisChannelFilterFields.ChannelName,
                UseRegex: true,
                IgnoreCase: true));
    }
}

internal readonly record struct GenesisChannelFilterEvaluationResult(
    bool IsFavorite,
    bool IsNg,
    bool IsMatchedFavoriteFilter,
    bool IsMatchedNgFilter,
    bool SuppressNotification,
    int? TextColorRef,
    int? BackgroundColorRef,
    int? FilterSortRank)
{
    public static GenesisChannelFilterEvaluationResult None => default;
}

internal static class GenesisChannelFilterValidator
{
    internal const int MaximumNameCharacters = 120;
    internal const int MaximumPatternCharacters = 8192;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    public static (GenesisChannelFilterRule? Normalized, string? ErrorMessage) Validate(
        GenesisChannelFilterRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);

        var name = rule.Name?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            return (null, "フィルタ名を入力してください。");
        }

        if (name.Length > MaximumNameCharacters)
        {
            return (null, $"フィルタ名は {MaximumNameCharacters} 文字以内で入力してください。");
        }

        var textColor = NormalizeColorHex(rule.TextColorHex);
        if (rule.TextColorHex is not null && !string.IsNullOrWhiteSpace(rule.TextColorHex) && textColor is null)
        {
            return (null, "文字色は #RRGGBB 形式で指定してください。");
        }

        var backgroundColor = NormalizeColorHex(rule.BackgroundColorHex);
        if (rule.BackgroundColorHex is not null && !string.IsNullOrWhiteSpace(rule.BackgroundColorHex) && backgroundColor is null)
        {
            return (null, "背景色は #RRGGBB 形式で指定してください。");
        }

        if (!rule.AddToFavorites && !rule.Ignore && textColor is null && backgroundColor is null && !rule.SuppressNotification)
        {
            return (null, "処理（お気に入り・NG）または色・通知抑止のいずれかを指定してください。");
        }

        var (basic, basicError) = NormalizeTextCondition(rule.BasicSearch, "基本検索");
        if (basicError is not null)
        {
            return (null, basicError);
        }

        var (and, andError) = NormalizeTextCondition(rule.AndSearch, "AND検索");
        if (andError is not null)
        {
            return (null, andError);
        }

        var (not, notError) = NormalizeTextCondition(rule.NotSearch, "NOT検索");
        if (notError is not null)
        {
            return (null, notError);
        }

        var (bitrate, bitrateError) = NormalizeRange(rule.BitrateKbps, "ビットレート");
        if (bitrateError is not null)
        {
            return (null, bitrateError);
        }

        var (listeners, listenersError) = NormalizeRange(rule.Listeners, "リスナー数");
        if (listenersError is not null)
        {
            return (null, listenersError);
        }

        var (relays, relaysError) = NormalizeRange(rule.Relays, "リレー数");
        if (relaysError is not null)
        {
            return (null, relaysError);
        }

        var (uptime, uptimeError) = NormalizeRange(rule.UptimeMinutes, "配信時間");
        if (uptimeError is not null)
        {
            return (null, uptimeError);
        }

        var id = rule.Id == Guid.Empty ? Guid.NewGuid() : rule.Id;
        return (rule with
        {
            Id = id,
            Name = name,
            BasicSearch = basic,
            AndSearch = and,
            NotSearch = not,
            BitrateKbps = bitrate,
            Listeners = listeners,
            Relays = relays,
            UptimeMinutes = uptime,
            TextColorHex = textColor,
            BackgroundColorHex = backgroundColor,
        }, null);
    }

    public static bool TryParseColorRef(string? hex, out int colorRef)
    {
        colorRef = 0;
        var normalized = NormalizeColorHex(hex);
        if (normalized is null)
        {
            return false;
        }

        if (!byte.TryParse(normalized.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) ||
            !byte.TryParse(normalized.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) ||
            !byte.TryParse(normalized.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            return false;
        }

        // Win32 COLORREF is 0x00BBGGRR.
        colorRef = (b << 16) | (g << 8) | r;
        return true;
    }

    public static string FormatHex(int colorRef)
    {
        var r = colorRef & 0xFF;
        var g = (colorRef >> 8) & 0xFF;
        var b = (colorRef >> 16) & 0xFF;
        return string.Create(CultureInfo.InvariantCulture, $"#{r:X2}{g:X2}{b:X2}");
    }

    public static string? NormalizeColorHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return null;
        }

        var trimmed = hex.Trim();
        if (trimmed.Length == 6 && !trimmed.StartsWith('#'))
        {
            trimmed = "#" + trimmed;
        }

        if (trimmed.Length != 7 || trimmed[0] != '#')
        {
            return null;
        }

        for (var i = 1; i < 7; i++)
        {
            if (!Uri.IsHexDigit(trimmed[i]))
            {
                return null;
            }
        }

        return trimmed.ToUpperInvariant();
    }

    private static (GenesisChannelFilterTextCondition? Condition, string? ErrorMessage) NormalizeTextCondition(
        GenesisChannelFilterTextCondition? condition,
        string label)
    {
        if (condition is null || string.IsNullOrEmpty(condition.Pattern))
        {
            return (null, null);
        }

        if (condition.Pattern.Length > MaximumPatternCharacters)
        {
            return (null, $"{label}の検索文字列は {MaximumPatternCharacters} 文字以内で入力してください。");
        }

        if (condition.UseRegex)
        {
            try
            {
                var options = RegexOptions.CultureInvariant |
                    (condition.IgnoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
                _ = new Regex(condition.Pattern, options, RegexTimeout);
            }
            catch (ArgumentException exception)
            {
                return (null, $"{label}の正規表現が不正です: {exception.Message}");
            }
        }

        return (condition, null);
    }

    private static (GenesisChannelFilterNumericRange? Range, string? ErrorMessage) NormalizeRange(
        GenesisChannelFilterNumericRange? range,
        string label)
    {
        if (range is null || !range.HasBounds)
        {
            return (null, null);
        }

        if (range.Min is < 0 || range.Max is < 0)
        {
            return (null, $"{label}は 0 以上の数値を指定してください。");
        }

        if (range.Min is { } min && range.Max is { } max && min > max)
        {
            return (null, $"{label}は最小値 <= 最大値で指定してください。");
        }

        return (range, null);
    }
}

internal static class GenesisChannelFilterEvaluator
{
    internal const int MaximumRegexCacheEntries = 256;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);
    private static readonly ConcurrentDictionary<RegexCacheKey, Regex?> RegexCache = new();

    private readonly record struct RegexCacheKey(string Pattern, bool IgnoreCase);

    internal static Regex? GetOrCreateRegex(string pattern, bool ignoreCase)
    {
        var key = new RegexCacheKey(pattern, ignoreCase);
        if (RegexCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        Regex? created;
        try
        {
            var options = RegexOptions.CultureInvariant |
                (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
            created = new Regex(pattern, options, RegexTimeout);
        }
        catch (ArgumentException)
        {
            created = null;
        }

        if (RegexCache.Count >= MaximumRegexCacheEntries)
        {
            RegexCache.Clear();
        }

        RegexCache[key] = created;
        return created;
    }

    public static GenesisChannelFilterEvaluationResult Evaluate(
        GenesisChannelItem channel,
        bool isNewChannel,
        IReadOnlyList<GenesisChannelFilterRule> rules,
        bool isManualFavorite,
        bool isManualNg)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(rules);

        bool? filterFavorite = null;
        bool? filterNg = null;
        int? textColorRef = null;
        int? backgroundColorRef = null;
        int? filterSortRank = null;
        var suppressNotification = false;

        for (var index = 0; index < rules.Count; index++)
        {
            var rule = rules[index];
            if (!rule.IsEnabled || !MatchesRule(channel, isNewChannel, rule))
            {
                continue;
            }

            if (filterFavorite is null && filterNg is null)
            {
                if (rule.Ignore)
                {
                    filterNg = true;
                }
                else if (rule.AddToFavorites)
                {
                    filterFavorite = true;
                }
            }

            if (textColorRef is null &&
                GenesisChannelFilterValidator.TryParseColorRef(rule.TextColorHex, out var parsedTextColor))
            {
                textColorRef = parsedTextColor;
            }

            if (backgroundColorRef is null &&
                GenesisChannelFilterValidator.TryParseColorRef(rule.BackgroundColorHex, out var parsedBackgroundColor))
            {
                backgroundColorRef = parsedBackgroundColor;
            }

            if (filterSortRank is null && rule.IncludeInFilterSort)
            {
                filterSortRank = index;
            }

            if (rule.SuppressNotification)
            {
                suppressNotification = true;
            }
        }

        var isMatchedNgFilter = filterNg == true;
        var isMatchedFavoriteFilter = filterFavorite == true;
        var isNg = isManualNg || isMatchedNgFilter;
        var isFavorite = !isNg && (isManualFavorite || isMatchedFavoriteFilter);

        return new GenesisChannelFilterEvaluationResult(
            IsFavorite: isFavorite,
            IsNg: isNg,
            IsMatchedFavoriteFilter: !isManualNg && isMatchedFavoriteFilter,
            IsMatchedNgFilter: isMatchedNgFilter,
            SuppressNotification: suppressNotification || isNg,
            TextColorRef: textColorRef,
            BackgroundColorRef: backgroundColorRef,
            FilterSortRank: filterSortRank);
    }

    public static bool MatchesRule(
        GenesisChannelItem channel,
        bool isNewChannel,
        GenesisChannelFilterRule rule)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(rule);

        if (rule.OnlyNewChannels && !isNewChannel)
        {
            return false;
        }

        if (rule.BitrateKbps is { HasBounds: true } bitrate && !bitrate.Matches(channel.BitrateKbps))
        {
            return false;
        }

        if (rule.Listeners is { HasBounds: true } listeners && !listeners.Matches(channel.Listeners))
        {
            return false;
        }

        if (rule.Relays is { HasBounds: true } relays && !relays.Matches(channel.Relays))
        {
            return false;
        }

        if (rule.UptimeMinutes is { HasBounds: true } uptime)
        {
            int? minutes = channel.Uptime is { } span ? (int)Math.Floor(span.TotalMinutes) : null;
            if (!uptime.Matches(minutes))
            {
                return false;
            }
        }

        if (rule.BasicSearch is { HasPattern: true } basic && !MatchesTextCondition(channel, basic))
        {
            return false;
        }

        if (rule.AndSearch is { HasPattern: true } andCondition && !MatchesTextCondition(channel, andCondition))
        {
            return false;
        }

        if (rule.NotSearch is { HasPattern: true } notCondition && MatchesTextCondition(channel, notCondition))
        {
            return false;
        }

        return true;
    }

    private static bool MatchesTextCondition(
        GenesisChannelItem channel,
        GenesisChannelFilterTextCondition condition)
    {
        if (!condition.HasPattern)
        {
            return true;
        }

        if (condition.Fields == GenesisChannelFilterFields.None)
        {
            return false;
        }

        Regex? regex = null;
        if (condition.UseRegex)
        {
            regex = GetOrCreateRegex(condition.Pattern, condition.IgnoreCase);
            if (regex is null)
            {
                return false;
            }
        }

        var comparison = condition.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return MatchesField(channel.Name, GenesisChannelFilterFields.ChannelName) ||
            MatchesField(channel.Genre, GenesisChannelFilterFields.Genre) ||
            MatchesField(channel.Detail ?? channel.Description, GenesisChannelFilterFields.Detail) ||
            MatchesField(channel.Comment, GenesisChannelFilterFields.Comment) ||
            MatchesField(channel.TrackArtist, GenesisChannelFilterFields.Artist) ||
            MatchesField(channel.TrackTitle, GenesisChannelFilterFields.Title) ||
            MatchesField(channel.TrackAlbum, GenesisChannelFilterFields.Album) ||
            MatchesField(channel.YellowPage, GenesisChannelFilterFields.YellowPageName) ||
            MatchesField(channel.YellowPageUrl, GenesisChannelFilterFields.YellowPageUrl) ||
            MatchesField(channel.ContactUrl, GenesisChannelFilterFields.ContactUrl) ||
            MatchesField(channel.TrackContactUrl, GenesisChannelFilterFields.TrackContactUrl) ||
            MatchesField(channel.Type, GenesisChannelFilterFields.Type) ||
            MatchesField(channel.ChannelId, GenesisChannelFilterFields.ChannelId) ||
            MatchesField(channel.Status, GenesisChannelFilterFields.Status) ||
            MatchesField(channel.TrackerIp, GenesisChannelFilterFields.TrackerIp);

        bool MatchesField(string? value, GenesisChannelFilterFields flag)
        {
            if ((condition.Fields & flag) == 0 || string.IsNullOrEmpty(value))
            {
                return false;
            }

            if (regex is not null)
            {
                try
                {
                    return regex.IsMatch(value);
                }
                catch (RegexMatchTimeoutException)
                {
                    return false;
                }
            }

            return value.Contains(condition.Pattern, comparison);
        }
    }
}

internal interface IGenesisChannelFilterStore
{
    ValueTask<IReadOnlyList<GenesisChannelFilterRule>> LoadAsync(
        CancellationToken cancellationToken = default);

    ValueTask SaveAsync(
        IReadOnlyList<GenesisChannelFilterRule> filters,
        CancellationToken cancellationToken = default);
}

internal sealed class GenesisChannelFilterCollection
{
    private readonly object _sync = new();
    private readonly List<GenesisChannelFilterRule> _filters = [];
    private Func<IReadOnlyList<GenesisChannelFilterRule>, bool>? _persistExplicitMutation;

    public GenesisChannelFilterCollection()
    {
    }

    public GenesisChannelFilterCollection(IEnumerable<GenesisChannelFilterRule> filters)
    {
        ArgumentNullException.ThrowIfNull(filters);
        var seen = new HashSet<Guid>();
        foreach (var filter in filters)
        {
            ArgumentNullException.ThrowIfNull(filter);
            if (!seen.Add(filter.Id))
            {
                throw new ArgumentException("Filter rule IDs must be unique.", nameof(filters));
            }

            _filters.Add(filter);
        }
    }

    public ReadOnlyCollection<GenesisChannelFilterRule> Snapshot
    {
        get
        {
            lock (_sync)
            {
                return Array.AsReadOnly(_filters.ToArray());
            }
        }
    }

    internal void BindPersistence(Func<IReadOnlyList<GenesisChannelFilterRule>, bool> persistExplicitMutation)
    {
        ArgumentNullException.ThrowIfNull(persistExplicitMutation);
        lock (_sync)
        {
            _persistExplicitMutation = persistExplicitMutation;
        }
    }

    public bool Add(GenesisChannelFilterRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        lock (_sync)
        {
            if (FindIndex(rule.Id) >= 0)
            {
                return false;
            }

            var next = new List<GenesisChannelFilterRule>(_filters) { rule };
            if (!TryPersistExplicitMutation(next))
            {
                return false;
            }

            _filters.Add(rule);
            return true;
        }
    }

    public bool Update(GenesisChannelFilterRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        lock (_sync)
        {
            var index = FindIndex(rule.Id);
            if (index < 0)
            {
                return false;
            }

            if (Equals(_filters[index], rule))
            {
                return true;
            }

            var next = new List<GenesisChannelFilterRule>(_filters);
            next[index] = rule;
            if (!TryPersistExplicitMutation(next))
            {
                return false;
            }

            _filters[index] = rule;
            return true;
        }
    }

    public bool Remove(Guid id)
    {
        lock (_sync)
        {
            var index = FindIndex(id);
            if (index < 0)
            {
                return false;
            }

            var next = new List<GenesisChannelFilterRule>(_filters);
            next.RemoveAt(index);
            if (!TryPersistExplicitMutation(next))
            {
                return false;
            }

            _filters.RemoveAt(index);
            return true;
        }
    }

    public bool SetEnabled(Guid id, bool isEnabled)
    {
        lock (_sync)
        {
            var index = FindIndex(id);
            if (index < 0)
            {
                return false;
            }

            var current = _filters[index];
            if (current.IsEnabled == isEnabled)
            {
                return true;
            }

            var next = new List<GenesisChannelFilterRule>(_filters);
            next[index] = current with { IsEnabled = isEnabled };
            if (!TryPersistExplicitMutation(next))
            {
                return false;
            }

            _filters[index] = next[index];
            return true;
        }
    }

    public bool MoveUp(Guid id)
    {
        lock (_sync)
        {
            var index = FindIndex(id);
            if (index <= 0)
            {
                return false;
            }

            var next = new List<GenesisChannelFilterRule>(_filters);
            (next[index - 1], next[index]) = (next[index], next[index - 1]);
            if (!TryPersistExplicitMutation(next))
            {
                return false;
            }

            (_filters[index - 1], _filters[index]) = (_filters[index], _filters[index - 1]);
            return true;
        }
    }

    public bool MoveDown(Guid id)
    {
        lock (_sync)
        {
            var index = FindIndex(id);
            if (index < 0 || index >= _filters.Count - 1)
            {
                return false;
            }

            var next = new List<GenesisChannelFilterRule>(_filters);
            (next[index + 1], next[index]) = (next[index], next[index + 1]);
            if (!TryPersistExplicitMutation(next))
            {
                return false;
            }

            (_filters[index + 1], _filters[index]) = (_filters[index], _filters[index + 1]);
            return true;
        }
    }

    internal bool ReplaceAll(IReadOnlyList<GenesisChannelFilterRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var next = new List<GenesisChannelFilterRule>(rules.Count);
        var seenIds = new HashSet<Guid>();
        foreach (var rule in rules)
        {
            ArgumentNullException.ThrowIfNull(rule);
            var (normalized, errorMessage) = GenesisChannelFilterValidator.Validate(rule);
            if (normalized is null)
            {
                throw new ArgumentException(errorMessage ?? "Invalid channel filter rule.", nameof(rules));
            }

            if (!seenIds.Add(normalized.Id))
            {
                throw new ArgumentException("Channel filter rule ids must be unique.", nameof(rules));
            }

            next.Add(normalized);
        }

        lock (_sync)
        {
            if (!TryPersistExplicitMutation(next))
            {
                return false;
            }

            _filters.Clear();
            _filters.AddRange(next);
            return true;
        }
    }

    private int FindIndex(Guid id)
    {
        for (var i = 0; i < _filters.Count; i++)
        {
            if (_filters[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }

    private bool TryPersistExplicitMutation(IReadOnlyList<GenesisChannelFilterRule> filters)
    {
        if (_persistExplicitMutation is null)
        {
            return true;
        }

        try
        {
            return _persistExplicitMutation(Array.AsReadOnly(filters.ToArray()));
        }
        catch
        {
            return false;
        }
    }
}
