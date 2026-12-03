namespace PeerCast.Nova.App;

[Flags]
internal enum GenesisChannelNotificationReason
{
    None = 0,
    NewChannel = 1,
    FavoriteChannel = 2,
}

internal sealed record GenesisChannelNotificationPreferences(
    bool NotifyNewChannels,
    bool NotifyFavoriteChannels,
    bool PlaySound,
    string? CustomSoundFilePath = null)
{
    public static GenesisChannelNotificationPreferences Default { get; } =
        new(
            NotifyNewChannels: true,
            NotifyFavoriteChannels: true,
            PlaySound: true,
            CustomSoundFilePath: null);
}

internal sealed record GenesisChannelNotification(
    GenesisChannelItem Channel,
    GenesisChannelNotificationReason Reasons,
    bool PlaySound,
    string? CustomSoundFilePath = null);

internal static class GenesisNotificationSoundPath
{
    internal static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            trimmed = trimmed[1..^1].Trim();
        }

        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    internal static (string? NormalizedPath, string? ErrorMessage) Validate(
        string? rawPath,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? directoryExists = null)
    {
        var normalized = Normalize(rawPath);
        if (normalized is null)
        {
            return (null, null);
        }

        if (normalized.Any(static ch => ch < ' ' || ch is '"' or '<' or '>' or '|' or '?' or '*'))
        {
            return (null, "使用できない文字がパスに含まれています。");
        }

        if (!Path.IsPathFullyQualified(normalized))
        {
            return (null, "絶対パスを指定してください。");
        }

        if ((directoryExists ?? Directory.Exists)(normalized))
        {
            return (null, "フォルダーではなく音声ファイルを指定してください。");
        }

        if (!(fileExists ?? File.Exists)(normalized))
        {
            return (null, "指定した音声ファイルが見つかりません。");
        }

        return (normalized, null);
    }
}

/// <summary>
/// Projects presence transitions into one application-owned notification per
/// activation. New and favorite reasons are combined so one activation cannot
/// produce duplicate native notifications or duplicate sounds.
/// </summary>
internal static class GenesisChannelNotificationProjection
{
    public static IReadOnlyList<GenesisChannelNotification> Create(
        GenesisChannelPresenceSnapshot presence,
        IReadOnlyList<GenesisFavoriteChannel> favorites,
        GenesisChannelNotificationPreferences preferences,
        IReadOnlyList<GenesisNgChannel>? ngChannels = null,
        IReadOnlyList<GenesisChannelFilterRule>? filters = null)
    {
        ArgumentNullException.ThrowIfNull(presence);
        ArgumentNullException.ThrowIfNull(favorites);
        ArgumentNullException.ThrowIfNull(preferences);

        var favoriteKeys = new HashSet<string>(StringComparer.Ordinal);
        var favoriteNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var favorite in favorites)
        {
            ArgumentNullException.ThrowIfNull(favorite);
            favoriteKeys.Add(favorite.StableKey);
            if (GenesisFavoriteChannel.NormalizeMatchName(favorite.Name) is { } normalizedName)
            {
                favoriteNames.Add(normalizedName);
            }
        }

        var ngKeys = new HashSet<string>(StringComparer.Ordinal);
        var ngNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ngChannels is not null)
        {
            foreach (var ng in ngChannels)
            {
                ArgumentNullException.ThrowIfNull(ng);
                ngKeys.Add(ng.StableKey);
                if (GenesisFavoriteChannel.NormalizeMatchName(ng.Name) is { } normalizedName)
                {
                    ngNames.Add(normalizedName);
                }
            }
        }

        var notifications = new List<GenesisChannelNotification>();
        foreach (var transition in presence.Transitions)
        {
            if (transition.Kind != GenesisChannelPresenceTransitionKind.BecameActive)
            {
                continue;
            }

            var isManualFavorite =
                favoriteKeys.Contains(transition.Entry.StableKey) ||
                (GenesisFavoriteChannel.NormalizeMatchName(transition.Entry.Channel.Name) is { } channelName &&
                    favoriteNames.Contains(channelName));

            var isManualNg =
                ngKeys.Contains(transition.Entry.StableKey) ||
                (GenesisFavoriteChannel.NormalizeMatchName(transition.Entry.Channel.Name) is { } ngChannelName &&
                    ngNames.Contains(ngChannelName));

            var filterEval = filters is { Count: > 0 }
                ? GenesisChannelFilterEvaluator.Evaluate(
                    transition.Entry.Channel,
                    transition.Entry.IsNew,
                    filters,
                    isManualFavorite,
                    isManualNg)
                : new GenesisChannelFilterEvaluationResult(
                    IsFavorite: !isManualNg && isManualFavorite,
                    IsNg: isManualNg,
                    IsMatchedFavoriteFilter: false,
                    IsMatchedNgFilter: false,
                    SuppressNotification: isManualNg,
                    TextColorRef: null,
                    BackgroundColorRef: null,
                    FilterSortRank: null);

            if (filterEval.IsNg || filterEval.SuppressNotification)
            {
                continue;
            }

            var reasons = GenesisChannelNotificationReason.None;
            if (preferences.NotifyNewChannels && transition.Entry.IsNew)
            {
                reasons |= GenesisChannelNotificationReason.NewChannel;
            }

            if (preferences.NotifyFavoriteChannels && filterEval.IsFavorite)
            {
                reasons |= GenesisChannelNotificationReason.FavoriteChannel;
            }

            if (reasons == GenesisChannelNotificationReason.None)
            {
                continue;
            }

            notifications.Add(new(
                transition.Entry.Channel,
                reasons,
                preferences.PlaySound,
                GenesisNotificationSoundPath.Normalize(preferences.CustomSoundFilePath)));
        }

        return Array.AsReadOnly(notifications.ToArray());
    }
}
