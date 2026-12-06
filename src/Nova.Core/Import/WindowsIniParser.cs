namespace PeerCast.Nova.Core.Import;

/// <summary>
/// Windows INI 形式（<c>[Section]</c>, <c>Key=Value</c>）の読み取り専用パーサー。
/// </summary>
public sealed class WindowsIniDocument
{
    private readonly Dictionary<string, Dictionary<string, string>> _sections;

    internal WindowsIniDocument(Dictionary<string, Dictionary<string, string>> sections)
    {
        _sections = sections;
    }

    public bool HasSection(string sectionName) =>
        _sections.ContainsKey(sectionName);

    public string? GetValue(string sectionName, string key) =>
        _sections.TryGetValue(sectionName, out var section) &&
        section.TryGetValue(key, out var value)
            ? value
            : null;

    public int GetInt32(string sectionName, string key, int defaultValue = 0) =>
        int.TryParse(GetValue(sectionName, key)?.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : defaultValue;

    public bool GetBoolean(string sectionName, string key, bool defaultValue = false)
    {
        var raw = GetValue(sectionName, key)?.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            return defaultValue;
        }

        if (raw == "1" || string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (raw == "0" || string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return defaultValue;
    }

    public static WindowsIniDocument Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string>? currentSection = null;

        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } rawLine)
        {
            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0 || trimmed[0] == ';' || trimmed[0] == '#')
            {
                continue;
            }

            if (trimmed.Length >= 2 && trimmed[0] == '[' && trimmed[^1] == ']')
            {
                var sectionName = trimmed[1..^1].Trim();
                if (!sections.TryGetValue(sectionName, out currentSection))
                {
                    currentSection = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    sections[sectionName] = currentSection;
                }

                continue;
            }

            if (currentSection is null)
            {
                continue;
            }

            var separatorIndex = rawLine.IndexOf('=');
            if (separatorIndex <= 0)
            {
                continue;
            }

            var key = rawLine[..separatorIndex].Trim();
            if (key.Length == 0)
            {
                continue;
            }

            var value = rawLine[(separatorIndex + 1)..].TrimEnd('\r', '\n');
            currentSection[key] = value;
        }

        return new WindowsIniDocument(sections);
    }
}
