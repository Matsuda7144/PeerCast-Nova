using System.Globalization;
using System.Text.Json;
using PeerCast.Nova.Foundation.Configuration;
using PeerCast.Nova.Foundation.Storage;

namespace PeerCast.Nova.App;

internal enum PublishingOverlayTheme
{
    Dark = 0,
    Light = 1,
    Compact = 2,
}

internal enum PublishingOverlayKind
{
    Combined = 0,
    Status = 1,
    Comments = 2,
}

internal sealed record PublishingOverlayPreferences(
    bool Enabled = false,
    int Port = PublishingOverlayPreferences.DefaultPort,
    PublishingOverlayTheme Theme = PublishingOverlayTheme.Dark,
    int MaxComments = PublishingOverlayPreferences.DefaultMaxComments,
    int FontSizePx = PublishingOverlayPreferences.DefaultFontSizePx,
    bool HideName = false,
    bool HideMeta = false)
{
    internal const int DefaultPort = 7149;
    internal const int MinPort = 1024;
    internal const int MaxPort = 65535;
    internal const int DefaultMaxComments = 8;
    internal const int MinMaxComments = 1;
    internal const int MaxMaxComments = 30;
    internal const int DefaultFontSizePx = 16;
    internal const int MinFontSizePx = 10;
    internal const int MaxFontSizePx = 36;

    internal static PublishingOverlayPreferences Default { get; } = new();

    internal PublishingOverlayPreferences Normalized() => this with
    {
        Port = Port == 0 || (Port >= MinPort && Port <= MaxPort) ? Port : DefaultPort,
        Theme = Enum.IsDefined(Theme) ? Theme : PublishingOverlayTheme.Dark,
        MaxComments = Math.Clamp(MaxComments, MinMaxComments, MaxMaxComments),
        FontSizePx = Math.Clamp(FontSizePx, MinFontSizePx, MaxFontSizePx),
    };

    internal string BuildOverlayUrl(int activePort, PublishingOverlayKind kind)
    {
        var port = activePort is > 0 and <= MaxPort ? activePort : DefaultPort;
        var path = kind switch
        {
            PublishingOverlayKind.Status => "/overlay/status",
            PublishingOverlayKind.Comments => "/overlay/comments",
            _ => "/overlay/combined",
        };

        var query = new List<string>(5);
        if (Theme != PublishingOverlayTheme.Dark)
        {
            var themeValue = Theme switch
            {
                PublishingOverlayTheme.Light => "light",
                PublishingOverlayTheme.Compact => "compact",
                _ => "dark",
            };
            query.Add($"theme={themeValue}");
        }

        if (MaxComments != DefaultMaxComments)
        {
            query.Add(string.Create(CultureInfo.InvariantCulture, $"maxComments={MaxComments}"));
        }

        if (FontSizePx != DefaultFontSizePx)
        {
            query.Add(string.Create(CultureInfo.InvariantCulture, $"fontSize={FontSizePx}"));
        }

        if (HideName)
        {
            query.Add("hideName=1");
        }

        if (HideMeta)
        {
            query.Add("hideMeta=1");
        }

        var baseUrl = string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{port}{path}");
        return query.Count == 0 ? baseUrl : string.Concat(baseUrl, "?", string.Join('&', query));
    }
}

internal sealed class PublishingOverlayPreferencesStore
{
    private const string FileName = "publishing-overlay.json";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly object _gate = new();
    private readonly string _filePath;
    private PublishingOverlayPreferences _current;

    internal PublishingOverlayPreferencesStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
        _current = LoadOrDefault(filePath);
    }

    internal static PublishingOverlayPreferencesStore CreateSystem()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var root = string.IsNullOrWhiteSpace(localAppData)
            ? AppContext.BaseDirectory
            : Path.Combine(localAppData, NovaAppDataPaths.PrimaryDirectoryName);
        return new PublishingOverlayPreferencesStore(Path.Combine(root, FileName));
    }

    internal PublishingOverlayPreferences Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    internal PublishingOverlayPreferences Update(
        Func<PublishingOverlayPreferences, PublishingOverlayPreferences> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        PublishingOverlayPreferences updated;
        lock (_gate)
        {
            updated = mutate(_current).Normalized();
            if (updated == _current)
            {
                return _current;
            }

            _current = updated;
            try
            {
                var directory = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var json = JsonSerializer.Serialize(updated, JsonOptions);
                AtomicFileWriter.WriteText(_filePath, json);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
            {
            }
        }

        return updated;
    }

    private static PublishingOverlayPreferences LoadOrDefault(string filePath)
    {
        try
        {
            if (!File.Exists(filePath))
            {
                return PublishingOverlayPreferences.Default;
            }

            var json = File.ReadAllText(filePath);
            if (string.IsNullOrWhiteSpace(json))
            {
                return PublishingOverlayPreferences.Default;
            }

            var loaded = JsonSerializer.Deserialize<PublishingOverlayPreferences>(json, JsonOptions);
            return (loaded ?? PublishingOverlayPreferences.Default).Normalized();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return PublishingOverlayPreferences.Default;
        }
    }
}
