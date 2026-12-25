using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PeerCast.Nova.Playback.Bbs;

/// <summary>
/// スレッド満了（1000 レス）または満了間近時に板一覧から次スレ候補を検出する純粋ロジック。
/// </summary>
public static partial class BbsNextThreadDetector
{
    public const int DefaultNearFullThreshold = 950;
    public const int ThreadFullCount = 1000;
    private const int MinimumMatchScore = 40;

    [GeneratedRegex(@"(?:part|p|その|スレ目?|★|#|【|\()\s*([0-9０-９]{1,4})\s*(?:スレ目?|】|\))?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TrailingPartRegex();

    [GeneratedRegex(@"\b(?:part|vol)\s*([0-9０-９]{1,4})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex EmbeddedPartRegex();

    public static BbsThreadSummary? DetectNextThread(
        string? currentThreadKey,
        string? currentThreadTitle,
        int currentPostCount,
        IReadOnlyList<BbsThreadSummary> threads,
        int nearFullThreshold = DefaultNearFullThreshold)
    {
        if (currentPostCount < nearFullThreshold ||
            string.IsNullOrWhiteSpace(currentThreadKey) ||
            string.IsNullOrWhiteSpace(currentThreadTitle) ||
            threads.Count == 0)
        {
            return null;
        }

        var currentParsed = ParseTitle(currentThreadTitle);
        if (string.IsNullOrEmpty(currentParsed.NormalizedBase))
        {
            return null;
        }

        var hasCurrentKeyNum = long.TryParse(currentThreadKey, NumberStyles.None, CultureInfo.InvariantCulture, out var currentKeyNum);

        BbsThreadSummary? bestCandidate = null;
        var bestScore = -1;
        var bestKeyNum = long.MinValue;

        for (var i = 0; i < threads.Count; i++)
        {
            var candidate = threads[i];
            if (string.IsNullOrWhiteSpace(candidate.Key) ||
                string.Equals(candidate.Key, currentThreadKey, StringComparison.Ordinal) ||
                candidate.PostCount >= ThreadFullCount)
            {
                continue;
            }

            var hasCandidateKeyNum = long.TryParse(candidate.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var candidateKeyNum);
            if (hasCurrentKeyNum && hasCandidateKeyNum && candidateKeyNum <= currentKeyNum)
            {
                continue;
            }

            var candidateParsed = ParseTitle(candidate.Title);
            if (string.IsNullOrEmpty(candidateParsed.NormalizedBase))
            {
                continue;
            }

            var score = ComputeScore(currentParsed, candidateParsed);
            if (score < MinimumMatchScore)
            {
                continue;
            }

            if (score > bestScore ||
                (score == bestScore && hasCandidateKeyNum && candidateKeyNum > bestKeyNum))
            {
                bestScore = score;
                bestCandidate = candidate;
                bestKeyNum = hasCandidateKeyNum ? candidateKeyNum : long.MinValue;
            }
        }

        return bestCandidate;
    }

    private static int ComputeScore(ParsedThreadTitle current, ParsedThreadTitle candidate)
    {
        var isNextPart = current.PartNumber.HasValue &&
                         candidate.PartNumber.HasValue &&
                         candidate.PartNumber.Value == current.PartNumber.Value + 1;
        var isOlderPart = current.PartNumber.HasValue &&
                          candidate.PartNumber.HasValue &&
                          candidate.PartNumber.Value < current.PartNumber.Value;
        if (isOlderPart)
        {
            return 0;
        }

        if (string.Equals(current.NormalizedBase, candidate.NormalizedBase, StringComparison.Ordinal))
        {
            return isNextPart ? 100 : 75;
        }

        if (current.NormalizedBase.Length < 2 || candidate.NormalizedBase.Length < 2)
        {
            return 0;
        }

        var similarity = Math.Max(
            ComputePrefixSimilarity(current.NormalizedBase, candidate.NormalizedBase),
            ComputeBigramSimilarity(current.NormalizedBase, candidate.NormalizedBase));
        if (similarity < 0.45)
        {
            return 0;
        }

        var score = 30 + (int)Math.Round(similarity * 40.0);
        if (isNextPart)
        {
            score += 20;
        }

        return score;
    }

    private static ParsedThreadTitle ParseTitle(string rawTitle)
    {
        var trimmed = rawTitle.Trim();
        int? partNumber = null;
        var withoutPart = trimmed;

        try
        {
            var trailingMatch = TrailingPartRegex().Match(trimmed);
            if (trailingMatch.Success &&
                TryParseAsciiDigits(trailingMatch.Groups[1].Value, out var trailingPart))
            {
                partNumber = trailingPart;
                withoutPart = trimmed[..trailingMatch.Index];
            }
            else
            {
                var embeddedMatch = EmbeddedPartRegex().Match(trimmed);
                if (embeddedMatch.Success &&
                    TryParseAsciiDigits(embeddedMatch.Groups[1].Value, out var embeddedPart))
                {
                    partNumber = embeddedPart;
                    withoutPart = string.Concat(
                        trimmed.AsSpan(0, embeddedMatch.Index),
                        trimmed.AsSpan(embeddedMatch.Index + embeddedMatch.Length));
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return new ParsedThreadTitle(NormalizeBaseTitle(trimmed), null);
        }

        return new ParsedThreadTitle(NormalizeBaseTitle(withoutPart), partNumber);
    }

    private static string NormalizeBaseTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(title.Length);
        foreach (var ch in title)
        {
            if (char.IsWhiteSpace(ch) ||
                ch is '★' or '☆' or '#' or '【' or '】' or '(' or ')' or '[' or ']' or '（' or '）' or '-' or '－' or '_' or '・' or '〜' or '~')
            {
                continue;
            }

            if (ch is >= '０' and <= '９')
            {
                builder.Append((char)('0' + (ch - '０')));
                continue;
            }

            builder.Append(char.ToLowerInvariant(ch));
        }

        return builder.ToString();
    }

    private static bool TryParseAsciiDigits(string raw, out int value)
    {
        Span<char> buffer = stackalloc char[Math.Min(raw.Length, 8)];
        var len = 0;
        foreach (var ch in raw)
        {
            if (len >= buffer.Length)
            {
                break;
            }

            if (ch is >= '0' and <= '9')
            {
                buffer[len++] = ch;
            }
            else if (ch is >= '０' and <= '９')
            {
                buffer[len++] = (char)('0' + (ch - '０'));
            }
        }

        return int.TryParse(buffer[..len], NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static double ComputePrefixSimilarity(string left, string right)
    {
        var minLen = Math.Min(left.Length, right.Length);
        var maxLen = Math.Max(left.Length, right.Length);
        if (maxLen == 0)
        {
            return 0;
        }

        var prefix = 0;
        while (prefix < minLen && left[prefix] == right[prefix])
        {
            prefix++;
        }

        return (double)prefix / maxLen;
    }

    private static double ComputeBigramSimilarity(string left, string right)
    {
        if (left.Length < 2 || right.Length < 2)
        {
            return 0;
        }

        var leftBigrams = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < left.Length - 1; i++)
        {
            leftBigrams.Add(left.Substring(i, 2));
        }

        var intersection = 0;
        var rightBigrams = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < right.Length - 1; i++)
        {
            var bigram = right.Substring(i, 2);
            if (rightBigrams.Add(bigram) && leftBigrams.Contains(bigram))
            {
                intersection++;
            }
        }

        var total = leftBigrams.Count + rightBigrams.Count;
        return total == 0 ? 0 : (2.0 * intersection) / total;
    }

    private readonly record struct ParsedThreadTitle(string NormalizedBase, int? PartNumber);
}
