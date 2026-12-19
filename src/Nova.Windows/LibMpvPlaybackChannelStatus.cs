using System.Globalization;
using System.Text;

namespace PeerCast.Nova.Windows;

/// <summary>
/// 内蔵プレイヤー（libmpv）のステータスバーおよび詳細ツールチップに表示するチャンネル情報。
/// <c>Nova.Windows</c> の層境界を維持するため、<c>Nova.Core</c> / <c>Nova.Network</c> に依存しない。
/// </summary>
internal sealed record LibMpvPlaybackChannelStatus(
    string? ChannelName = null,
    string? Format = null,
    string? Genre = null,
    string? Description = null,
    string? Comment = null,
    string? TrackSummary = null,
    long? Listeners = null,
    long? Relays = null,
    int? LocalRelays = null,
    int? BitrateKbps = null,
    TimeSpan? Uptime = null)
{
    public static LibMpvPlaybackChannelStatus Empty { get; } = new();
}

/// <summary>
/// PCRPlayer 風の下部ステータスバー表示およびツールチップ文字列を組み立てるフォーマッタ。
/// </summary>
internal static class LibMpvPlaybackStatusBarFormatter
{
    public static string FormatLeftText(
        string? fallbackLabel,
        string? modePrefix,
        LibMpvPlaybackChannelStatus? channel,
        LibMpvPlaybackStats? videoStats,
        string? fallbackStatsText,
        LibMpvLoudnessNormalizationMode loudnessNormalization)
    {
        var loudnessBadge = LibMpvPlaybackWindowHost.FormatLoudnessNormalizationBadge(loudnessNormalization);
        if (channel is null)
        {
            var baseLabel = SanitizeInline(fallbackLabel) ?? string.Empty;
            if (!string.IsNullOrEmpty(loudnessBadge))
            {
                baseLabel = string.IsNullOrEmpty(baseLabel) ? loudnessBadge : $"{baseLabel} {loudnessBadge}";
            }

            var compactStats = videoStats?.FormatCompact();
            var stats = !string.IsNullOrWhiteSpace(compactStats)
                ? compactStats
                : SanitizeInline(fallbackStatsText);
            return string.IsNullOrWhiteSpace(stats)
                ? baseLabel
                : string.IsNullOrEmpty(baseLabel) ? stats : $"{baseLabel}  {stats}";
        }

        var builder = new StringBuilder(160);
        var prefix = modePrefix ?? string.Empty;
        var name = SanitizeInline(channel.ChannelName);
        var format = SanitizeInline(channel.Format);
        if (!string.IsNullOrEmpty(name))
        {
            builder.Append(prefix).Append(name);
            if (!string.IsNullOrEmpty(format))
            {
                builder.Append(" (").Append(format).Append(')');
            }
        }
        else if (SanitizeInline(fallbackLabel) is { Length: > 0 } fallback)
        {
            builder.Append(fallback);
        }

        var detailsBlock = BuildDetailsBlock(channel);
        if (!string.IsNullOrEmpty(detailsBlock))
        {
            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(detailsBlock);
        }

        if (channel.Listeners is >= 0 || channel.Relays is >= 0)
        {
            var listenersText = channel.Listeners is >= 0
                ? channel.Listeners.Value.ToString(CultureInfo.InvariantCulture)
                : "?";
            var relaysText = channel.Relays is >= 0
                ? channel.Relays.Value.ToString(CultureInfo.InvariantCulture)
                : "?";
            if (builder.Length > 0 && builder[^1] != ']')
            {
                builder.Append(' ');
            }

            builder.Append('[').Append(listenersText).Append('/').Append(relaysText).Append(']');
        }

        if (!string.IsNullOrEmpty(loudnessBadge))
        {
            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(loudnessBadge);
        }

        var streamStats = FormatStreamStats(channel, videoStats, fallbackStatsText);
        if (!string.IsNullOrEmpty(streamStats))
        {
            if (builder.Length > 0)
            {
                builder.Append("  ");
            }

            builder.Append(streamStats);
        }

        return builder.ToString();
    }

    public static string FormatUptime(TimeSpan uptime)
    {
        var clamped = uptime < TimeSpan.Zero ? TimeSpan.Zero : uptime;
        var totalHours = (long)Math.Floor(clamped.TotalHours);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{totalHours:00}:{clamped.Minutes:00}:{clamped.Seconds:00}");
    }

    public static string FormatRightTimeText(
        LibMpvPlaybackChannelStatus? channel,
        bool preferClock,
        DateTime now)
    {
        if (!preferClock && channel?.Uptime is { } uptime)
        {
            return FormatUptime(uptime);
        }

        return now.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    public static string FormatTooltipText(
        string? fallbackLabel,
        LibMpvPlaybackChannelStatus? channel,
        LibMpvPlaybackStats? videoStats)
    {
        var lines = new List<string>(8);
        var name = SanitizeInline(channel?.ChannelName);
        var format = SanitizeInline(channel?.Format);
        if (!string.IsNullOrEmpty(name))
        {
            lines.Add(string.IsNullOrEmpty(format) ? name : $"{name} ({format})");
        }
        else if (SanitizeInline(fallbackLabel) is { Length: > 0 } fallback)
        {
            lines.Add(fallback);
        }

        if (channel is not null)
        {
            if (SanitizeInline(channel.Genre) is { Length: > 0 } genre)
            {
                lines.Add($"ジャンル: {genre}");
            }

            if (SanitizeInline(channel.Description) is { Length: > 0 } description)
            {
                lines.Add($"詳細: {description}");
            }

            if (SanitizeInline(channel.Comment) is { Length: > 0 } comment)
            {
                lines.Add($"コメント: {comment}");
            }

            if (SanitizeInline(channel.TrackSummary) is { Length: > 0 } track)
            {
                lines.Add($"トラック: {track}");
            }

            if (channel.Listeners is >= 0 || channel.Relays is >= 0)
            {
                var listenersText = channel.Listeners is >= 0
                    ? channel.Listeners.Value.ToString(CultureInfo.InvariantCulture)
                    : "?";
                var relaysText = channel.Relays is >= 0
                    ? channel.Relays.Value.ToString(CultureInfo.InvariantCulture)
                    : "?";
                var localSuffix = channel.LocalRelays is > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"（ローカルリレー: {channel.LocalRelays.Value}）")
                    : string.Empty;
                lines.Add($"リスナー / リレー: {listenersText} / {relaysText}{localSuffix}");
            }
        }

        var hasResolution = videoStats is { VideoWidth: > 0, VideoHeight: > 0 };
        var hasNominalBitrate = channel?.BitrateKbps is > 0;
        if (hasResolution || hasNominalBitrate)
        {
            var mediaParts = new List<string>(2);
            if (hasResolution)
            {
                mediaParts.Add(string.Create(CultureInfo.InvariantCulture, $"{videoStats!.VideoWidth}x{videoStats.VideoHeight}"));
            }

            if (hasNominalBitrate)
            {
                mediaParts.Add(string.Create(CultureInfo.InvariantCulture, $"{channel!.BitrateKbps!.Value} kbps"));
            }

            lines.Add($"映像 / ビットレート: {string.Join(" / ", mediaParts)}");
        }

        if (channel?.Uptime is not null)
        {
            lines.Add("時間表示をクリックすると配信経過時間と現在時刻を切り替えられます");
        }

        return string.Join("\r\n", lines);
    }

    private static string BuildDetailsBlock(LibMpvPlaybackChannelStatus channel)
    {
        var genre = SanitizeInline(channel.Genre);
        var description = SanitizeInline(channel.Description);
        var comment = SanitizeInline(channel.Comment);

        string? mainBlock = null;
        if (!string.IsNullOrEmpty(genre) && !string.IsNullOrEmpty(description))
        {
            mainBlock = IsBracketed(description)
                ? description
                : $"[{genre} - {description}]";
        }
        else if (!string.IsNullOrEmpty(genre))
        {
            mainBlock = $"[{genre}]";
        }
        else if (!string.IsNullOrEmpty(description))
        {
            mainBlock = IsBracketed(description)
                ? description
                : $"[{description}]";
        }

        if (string.IsNullOrEmpty(comment) ||
            string.Equals(comment, description, StringComparison.Ordinal))
        {
            return mainBlock ?? string.Empty;
        }

        return string.IsNullOrEmpty(mainBlock)
            ? $"[{comment}]"
            : $"{mainBlock} {comment}";
    }

    private static string FormatStreamStats(
        LibMpvPlaybackChannelStatus channel,
        LibMpvPlaybackStats? videoStats,
        string? fallbackStatsText)
    {
        if (videoStats is null)
        {
            var parts = new List<string>(2);
            if (channel.BitrateKbps is > 0)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{channel.BitrateKbps.Value} kbps"));
            }

            var fallback = SanitizeInline(fallbackStatsText);
            if (!string.IsNullOrEmpty(fallback))
            {
                parts.Add(fallback);
            }

            return string.Join(' ', parts);
        }

        var items = new List<string>(3);
        int? bitrateKbps = null;
        if (videoStats.TotalBitrateBps is > 0)
        {
            var rounded = (int)Math.Round(videoStats.TotalBitrateBps.Value / 1000.0);
            if (rounded > 0)
            {
                bitrateKbps = rounded;
            }
        }

        bitrateKbps ??= channel.BitrateKbps is > 0 ? channel.BitrateKbps : null;
        if (bitrateKbps is > 0)
        {
            items.Add(string.Create(CultureInfo.InvariantCulture, $"{bitrateKbps.Value} kbps"));
        }

        if (videoStats.VideoFps is > 0.5)
        {
            var fps = (int)Math.Round(videoStats.VideoFps.Value);
            items.Add(string.Create(CultureInfo.InvariantCulture, $"({fps})"));
        }

        if (videoStats.VideoWidth > 0 && videoStats.VideoHeight > 0)
        {
            items.Add(string.Create(CultureInfo.InvariantCulture, $"{videoStats.VideoWidth}x{videoStats.VideoHeight}"));
        }

        return string.Join(' ', items);
    }

    private static bool IsBracketed(string text) =>
        text.Length >= 2 && text[0] == '[' && text[^1] == ']';

    private static string? SanitizeInline(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var builder = new StringBuilder(value.Length);
        var pendingSpace = false;
        foreach (var ch in value)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
            {
                if (builder.Length > 0)
                {
                    pendingSpace = true;
                }

                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(ch);
        }

        return builder.Length == 0 ? null : builder.ToString();
    }
}
