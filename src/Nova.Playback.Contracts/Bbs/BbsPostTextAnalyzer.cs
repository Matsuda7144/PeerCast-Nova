using System.Globalization;
using System.Text.RegularExpressions;

namespace PeerCast.Nova.Playback.Bbs;

/// <summary>
/// 掲示板レス本文からアンカー番号・URL・引用文字列・NG ワード候補を抽出する純粋ヘルパー。
/// </summary>
public static partial class BbsPostTextAnalyzer
{
    public const int MaxPostNumber = 10000;
    private const int MaxRangeExpansion = 5;

    [GeneratedRegex(@"(?:>>|＞＞)\s*([0-9０-９]+(?:\s*(?:[-－]|[,\s，、])\s*[0-9０-９]+)*)", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex AnchorRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])(?:h?ttps?://)[^\s\u3000<>""'「」『』【】（）〈〉《》。、]+", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"^(?:\s*(?:>>|＞＞)\s*[0-9０-９]+(?:\s*(?:[-－]|[,\s，、])\s*[0-9０-９]+)*\s*)+", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LeadingAnchorPrefixRegex();

    public static IReadOnlyList<int> ExtractAnchorNumbers(string? body, int maxCount = 8)
    {
        if (string.IsNullOrWhiteSpace(body) || maxCount <= 0)
        {
            return [];
        }

        var results = new List<int>(Math.Min(maxCount, 8));
        var seen = new HashSet<int>();

        try
        {
            foreach (Match match in AnchorRegex().Matches(body))
            {
                var tokenText = NormalizeAsciiDigits(match.Groups[1].Value);
                var segments = tokenText.Split([',', '，', '、', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                foreach (var segment in segments)
                {
                    var dashIndex = segment.IndexOfAny(['-', '－']);
                    if (dashIndex > 0 && dashIndex < segment.Length - 1)
                    {
                        var leftSpan = segment.AsSpan(0, dashIndex);
                        var rightSpan = segment.AsSpan(dashIndex + 1);
                        if (int.TryParse(leftSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var start) &&
                            int.TryParse(rightSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var end) &&
                            start >= 1 &&
                            end >= start)
                        {
                            var limit = Math.Min(end, start + MaxRangeExpansion - 1);
                            for (var number = start; number <= limit; number++)
                            {
                                if (number <= MaxPostNumber && seen.Add(number))
                                {
                                    results.Add(number);
                                    if (results.Count >= maxCount)
                                    {
                                        return results;
                                    }
                                }
                            }
                        }

                        continue;
                    }

                    if (int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var single) &&
                        single >= 1 &&
                        single <= MaxPostNumber &&
                        seen.Add(single))
                    {
                        results.Add(single);
                        if (results.Count >= maxCount)
                        {
                            return results;
                        }
                    }
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }

        return results;
    }

    public static IReadOnlyList<string> ExtractWebUrls(string? body, int maxCount = 6)
    {
        if (string.IsNullOrWhiteSpace(body) || maxCount <= 0)
        {
            return [];
        }

        var results = new List<string>(Math.Min(maxCount, 6));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (Match match in UrlRegex().Matches(body))
            {
                var raw = match.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}', '」', '』', '】', '）', '〉', '》', '。', '、');
                if (raw.StartsWith("ttps://", StringComparison.OrdinalIgnoreCase))
                {
                    raw = string.Concat("https://", raw.AsSpan("ttps://".Length));
                }
                else if (raw.StartsWith("ttp://", StringComparison.OrdinalIgnoreCase))
                {
                    raw = string.Concat("http://", raw.AsSpan("ttp://".Length));
                }

                if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
                {
                    continue;
                }

                if ((uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                    string.IsNullOrWhiteSpace(uri.Host) ||
                    !string.IsNullOrEmpty(uri.UserInfo))
                {
                    continue;
                }

                var normalized = uri.AbsoluteUri;
                if (seen.Add(normalized))
                {
                    results.Add(normalized);
                    if (results.Count >= maxCount)
                    {
                        break;
                    }
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }

        return results;
    }

    public static string FormatQuoteInsertion(string? currentInput, int postNumber)
    {
        if (postNumber <= 0)
        {
            return currentInput ?? string.Empty;
        }

        var token = string.Create(CultureInfo.InvariantCulture, $">>{postNumber} ");
        if (string.IsNullOrWhiteSpace(currentInput))
        {
            return token;
        }

        var lastChar = currentInput[^1];
        return char.IsWhiteSpace(lastChar)
            ? string.Concat(currentInput, token)
            : string.Concat(currentInput, " ", token);
    }

    public static string? ExtractNgWordSuggestion(string? body, int maxLength = 32)
    {
        if (string.IsNullOrWhiteSpace(body) || maxLength <= 0)
        {
            return null;
        }

        var lines = body.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            string withoutAnchors;
            try
            {
                withoutAnchors = LeadingAnchorPrefixRegex().Replace(line, string.Empty).Trim();
            }
            catch (RegexMatchTimeoutException)
            {
                withoutAnchors = line.Trim();
            }

            if (string.IsNullOrWhiteSpace(withoutAnchors))
            {
                continue;
            }

            return withoutAnchors.Length > maxLength
                ? withoutAnchors[..maxLength].TrimEnd()
                : withoutAnchors;
        }

        return null;
    }

    private static string NormalizeAsciiDigits(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return string.Create(text.Length, text, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
            {
                var ch = source[i];
                span[i] = ch is >= '０' and <= '９'
                    ? (char)('0' + (ch - '０'))
                    : ch;
            }
        });
    }
}
