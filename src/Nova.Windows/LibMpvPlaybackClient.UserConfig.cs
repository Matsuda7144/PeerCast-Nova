namespace PeerCast.Nova.Windows;

internal sealed partial class LibMpvPlaybackClient
{
    internal static string ResolveUserConfigPath(string? localAppData = null)
    {
        var baseDir = localAppData;
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }

        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = AppContext.BaseDirectory;
        }

        return Path.Combine(baseDir, "PeerCast Nova", "mpv.conf");
    }

    internal static IReadOnlyList<(string Name, string Value)> ParseUserConfig(string content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return [];
        }

        var entries = new List<(string Name, string Value)>();
        using var reader = new StringReader(content);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            if (entries.Count >= MaxUserConfigEntries)
            {
                break;
            }

            var line = StripCommentsAndTrim(rawLine);
            if (line.Length == 0 || (line[0] == '[' && line[^1] == ']'))
            {
                continue;
            }

            if (line.StartsWith("--", StringComparison.Ordinal))
            {
                line = line[2..].TrimStart();
            }

            if (line.Length == 0)
            {
                continue;
            }

            string key;
            string value;
            var equalsIndex = line.IndexOf('=');
            if (equalsIndex >= 0)
            {
                key = line[..equalsIndex].Trim();
                value = Unquote(line[(equalsIndex + 1)..].Trim());
            }
            else if (line.StartsWith("no-", StringComparison.OrdinalIgnoreCase) && line.Length > 3)
            {
                key = line[3..].Trim();
                value = "no";
            }
            else
            {
                key = line;
                value = "yes";
            }

            if (key.Length == 0 ||
                ContainsControlCharacter(key) ||
                ContainsControlCharacter(value) ||
                IsReservedHostOption(key))
            {
                continue;
            }

            entries.Add((key, value));
        }

        return entries;
    }

    internal static bool IsReservedHostOption(string key)
    {
        if (ReservedHostOptions.Contains(key))
        {
            return true;
        }

        foreach (var suffix in ListOptionSuffixes)
        {
            if (key.Length > suffix.Length &&
                key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                var baseName = key[..^suffix.Length];
                if (ReservedHostOptions.Contains(baseName))
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static int ApplyUserConfigIfPresent(Action<string, string> trySetOption, string? configPath = null)
    {
        ArgumentNullException.ThrowIfNull(trySetOption);
        var path = configPath ?? ResolveUserConfigPath();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return 0;
        }

        string content;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[MaxUserConfigBytes];
            var totalRead = 0;
            while (totalRead < buffer.Length)
            {
                var read = stream.Read(buffer, totalRead, buffer.Length - totalRead);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
            }

            content = System.Text.Encoding.UTF8.GetString(buffer, 0, totalRead);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }

        var entries = ParseUserConfig(content);
        foreach (var (name, value) in entries)
        {
            trySetOption(name, value);
        }

        return entries.Count;
    }

    private static string StripCommentsAndTrim(string line)
    {
        var trimmed = line.TrimStart('\uFEFF').TrimStart();
        if (trimmed.Length == 0 || trimmed[0] == '#')
        {
            return string.Empty;
        }

        char quote = '\0';
        for (var i = 0; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            if (quote == '\0')
            {
                if (c is '"' or '\'')
                {
                    quote = c;
                }
                else if (c == '#' && (i == 0 || char.IsWhiteSpace(trimmed[i - 1])))
                {
                    return trimmed[..i].Trim();
                }
            }
            else if (c == quote)
            {
                quote = '\0';
            }
        }

        return trimmed.Trim();
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2 &&
            ((value[0] == '"' && value[^1] == '"') ||
             (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1];
        }

        return value;
    }

    private static bool ContainsControlCharacter(string value)
    {
        foreach (var c in value)
        {
            if (char.IsControl(c))
            {
                return true;
            }
        }

        return false;
    }
}
