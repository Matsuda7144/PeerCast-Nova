using System.Globalization;
using System.Text.Json;
using PeerCast.Nova.Foundation.Configuration;
using PeerCast.Nova.Foundation.Logging;
using PeerCast.Nova.Foundation.Storage;
using PeerCast.Nova.Network.Publishing;

namespace PeerCast.Nova.App;

/// <summary>
/// 配信枠ごとに切り替えられる配信チャンネル情報・YP アナウンス設定のプリセット。
/// ネットワーク設定（LAN/WAN の NIC・IP・ポート）は環境依存のため含めず、適用時は現在の設定を維持する。
/// </summary>
internal sealed record PublishingPreset(
    string Name,
    string ChannelName,
    string Genre,
    string Description,
    string Comment,
    string ContactUrl,
    int? BitrateKbps,
    bool AnnounceEnabled = false,
    string AnnounceName = "",
    string AnnounceEndpoint = "",
    IReadOnlyList<PublishingAnnounceTarget>? AdditionalAnnounceTargets = null)
{
    internal const int MaxNameLength = 64;

    internal static string? NormalizeName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxNameLength)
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

    internal static PublishingPreset FromPreferences(string name, PublishingChannelPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var normalizedName = NormalizeName(name)
            ?? throw new ArgumentException("プリセット名は 1〜64 文字（制御文字不可）で入力してください。", nameof(name));
        var additional = preferences.Announce.AdditionalTargets is { Count: > 0 } targets
            ? targets.ToArray()
            : [];
        return new PublishingPreset(
            normalizedName,
            preferences.ChannelName,
            preferences.Genre,
            preferences.Description,
            preferences.Comment,
            preferences.ContactUrl,
            preferences.BitrateKbps,
            preferences.Announce.Enabled,
            preferences.Announce.Name,
            preferences.Announce.Endpoint,
            additional);
    }

    internal static PublishingPreset FromInput(string name, PublishingSettingsInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var normalizedName = NormalizeName(name)
            ?? throw new ArgumentException("プリセット名は 1〜64 文字（制御文字不可）で入力してください。", nameof(name));
        int? bitrate = null;
        if (int.TryParse(input.BitrateKbps, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed >= 1)
        {
            bitrate = parsed;
        }

        var additional = input.AdditionalAnnounceTargets is { Count: > 0 } targets
            ? targets.ToArray()
            : [];
        return new PublishingPreset(
            normalizedName,
            input.ChannelName.Trim(),
            input.Genre,
            GenesisPublishingBasicEditor.NormalizeSingleLineMetadataText(input.Description),
            GenesisPublishingBasicEditor.NormalizeSingleLineMetadataText(input.Comment),
            input.ContactUrl,
            bitrate,
            input.AnnounceEnabled,
            input.AnnounceName,
            input.AnnounceEndpoint,
            additional);
    }

    internal PublishingSettingsInput ApplyTo(PublishingSettingsInput current)
    {
        ArgumentNullException.ThrowIfNull(current);
        return current with
        {
            ChannelName = ChannelName,
            Genre = Genre,
            Description = GenesisPublishingBasicEditor.NormalizeSingleLineMetadataText(Description),
            Comment = GenesisPublishingBasicEditor.NormalizeSingleLineMetadataText(Comment),
            ContactUrl = ContactUrl,
            BitrateKbps = BitrateKbps?.ToString(CultureInfo.InvariantCulture) ?? "",
            // WAN 無効時は AnnounceEnabled を強制 ON にせず安全に false を維持する。
            AnnounceEnabled = current.WanEnabled && AnnounceEnabled,
            AnnounceName = AnnounceName,
            AnnounceEndpoint = AnnounceEndpoint,
            AdditionalAnnounceTargets = AdditionalAnnounceTargets is { Count: > 0 } targets
                ? targets.ToArray()
                : [],
        };
    }

    internal string FormatMenuLabel()
    {
        var channel = string.IsNullOrWhiteSpace(ChannelName) ? "" : ChannelName.Trim();
        if (channel.Length == 0 || string.Equals(channel, Name, StringComparison.OrdinalIgnoreCase))
        {
            return Name;
        }

        const int maxChannelPreview = 28;
        var preview = channel.Length > maxChannelPreview ? channel[..maxChannelPreview] + "…" : channel;
        return $"{Name}（{preview}）";
    }
}

/// <summary>
/// 配信プリセット（<c>publishing-presets.json</c>）の永続化ストア。
/// </summary>
internal sealed class PublishingPresetStore
{
    internal const int SchemaVersion = 1;
    internal const int MaxPresets = 64;
    internal const int MaxFileBytes = 128 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        MaxDepth = 16,
        AllowDuplicateProperties = false,
    };

    private readonly string _path;
    private readonly INovaLogger _logger;

    internal PublishingPresetStore(string path, INovaLogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Preset store path must not be empty.", nameof(path));
        }

        _path = Path.GetFullPath(path);
        _logger = logger ?? FileNovaLogger.Default;
    }

    internal static PublishingPresetStore CreateDefault() =>
        new(NovaAppDataPaths.GetPrimaryFilePath("publishing-presets.json"));

    internal string FilePath => _path;

    internal IReadOnlyList<PublishingPreset> Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return [];
            }

            return LoadStrict();
        }
        catch (Exception exception)
        {
            _logger.Log(LogLevel.Warning, "Failed to load publishing presets.", exception);
            return [];
        }
    }

    internal IReadOnlyList<PublishingPreset> LoadStrict()
    {
        var info = new FileInfo(_path);
        if (info.Length is <= 0 or > MaxFileBytes)
        {
            throw new InvalidDataException("publishing-presets.json のファイルサイズが不正です。");
        }

        var json = File.ReadAllText(_path);
        var document = JsonSerializer.Deserialize<Document>(json, JsonOptions);
        if (document is null || document.SchemaVersion != SchemaVersion || document.Presets is null)
        {
            throw new InvalidDataException("publishing-presets.json の形式またはスキーマバージョンが不正です。");
        }

        return NormalizeDocumentPresets(document.Presets);
    }

    internal void SaveAll(IReadOnlyList<PublishingPreset> presets)
    {
        ArgumentNullException.ThrowIfNull(presets);
        var normalized = new List<PublishingPreset>(Math.Min(presets.Count, MaxPresets));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var preset in presets)
        {
            if (preset is null || normalized.Count >= MaxPresets)
            {
                continue;
            }

            var normalizedName = PublishingPreset.NormalizeName(preset.Name);
            if (normalizedName is null || !seen.Add(normalizedName))
            {
                continue;
            }

            normalized.Add(preset with { Name = normalizedName });
        }

        var document = CreateDocument(normalized);
        var json = JsonSerializer.Serialize(document, JsonOptions);
        AtomicFileWriter.WriteText(_path, json);
    }

    private static List<PublishingPreset> NormalizeDocumentPresets(List<PresetDto> items)
    {
        var result = new List<PublishingPreset>(Math.Min(items.Count, MaxPresets));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (item is null || result.Count >= MaxPresets)
            {
                continue;
            }

            var normalizedName = PublishingPreset.NormalizeName(item.Name);
            if (normalizedName is null || !seen.Add(normalizedName))
            {
                continue;
            }

            var additional = item.AdditionalAnnounceTargets is { Count: > 0 } targets
                ? targets
                    .Where(static t => t is not null && !string.IsNullOrWhiteSpace(t.Endpoint))
                    .Select(static t => new PublishingAnnounceTarget(t.Name ?? "", t.Endpoint ?? ""))
                    .ToArray()
                : [];

            result.Add(new PublishingPreset(
                normalizedName,
                item.ChannelName ?? "",
                item.Genre ?? "",
                GenesisPublishingBasicEditor.NormalizeSingleLineMetadataText(item.Description ?? ""),
                GenesisPublishingBasicEditor.NormalizeSingleLineMetadataText(item.Comment ?? ""),
                item.ContactUrl ?? "",
                item.BitrateKbps is >= 1 ? item.BitrateKbps : null,
                item.AnnounceEnabled,
                item.AnnounceName ?? "",
                item.AnnounceEndpoint ?? "",
                additional));
        }

        return result;
    }

    internal PublishingPreset? TryFind(string name)
    {
        var normalized = PublishingPreset.NormalizeName(name);
        if (normalized is null)
        {
            return null;
        }

        return Load().FirstOrDefault(p => string.Equals(p.Name, normalized, StringComparison.OrdinalIgnoreCase));
    }

    internal (bool Saved, string Message, IReadOnlyList<PublishingPreset> Presets) SavePreset(PublishingPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var normalizedName = PublishingPreset.NormalizeName(preset.Name);
        if (normalizedName is null)
        {
            return (false, "プリセット名は 1〜64 文字（制御文字不可）で入力してください。", Load());
        }

        var normalizedPreset = preset with { Name = normalizedName };
        var existing = Load().ToList();
        var index = existing.FindIndex(p => string.Equals(p.Name, normalizedName, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            existing[index] = normalizedPreset;
        }
        else
        {
            if (existing.Count >= MaxPresets)
            {
                return (false, $"プリセットは最大 {MaxPresets} 件まで保存できます。不要なプリセットを削除してください。", existing);
            }

            existing.Add(normalizedPreset);
        }

        return Persist(existing, index >= 0 ? $"プリセット「{normalizedName}」を上書き保存しました。" : $"プリセット「{normalizedName}」を保存しました。");
    }

    internal (bool Deleted, string Message, IReadOnlyList<PublishingPreset> Presets) DeletePreset(string name)
    {
        var normalizedName = PublishingPreset.NormalizeName(name);
        if (normalizedName is null)
        {
            return (false, "削除対象のプリセット名が無効です。", Load());
        }

        var existing = Load().ToList();
        var removed = existing.RemoveAll(p => string.Equals(p.Name, normalizedName, StringComparison.OrdinalIgnoreCase));
        if (removed == 0)
        {
            return (false, $"プリセット「{normalizedName}」は見つかりませんでした。", existing);
        }

        var (saved, message, presets) = Persist(existing, $"プリセット「{normalizedName}」を削除しました。");
        return (saved, message, presets);
    }

    private (bool Succeeded, string Message, IReadOnlyList<PublishingPreset> Presets) Persist(
        List<PublishingPreset> presets,
        string successMessage)
    {
        try
        {
            var document = CreateDocument(presets);
            var json = JsonSerializer.Serialize(document, JsonOptions);
            AtomicFileWriter.WriteText(_path, json);
            return (true, successMessage, presets);
        }
        catch (Exception exception)
        {
            _logger.Log(LogLevel.Warning, "Failed to save publishing presets.", exception);
            return (false, "プリセットの保存に失敗しました。", Load());
        }
    }

    private static Document CreateDocument(IReadOnlyList<PublishingPreset> presets) =>
        new()
        {
            SchemaVersion = SchemaVersion,
            Presets = presets.Select(static p => new PresetDto
            {
                Name = p.Name,
                ChannelName = p.ChannelName,
                Genre = p.Genre,
                Description = p.Description,
                Comment = p.Comment,
                ContactUrl = p.ContactUrl,
                BitrateKbps = p.BitrateKbps,
                AnnounceEnabled = p.AnnounceEnabled,
                AnnounceName = p.AnnounceName,
                AnnounceEndpoint = p.AnnounceEndpoint,
                AdditionalAnnounceTargets = p.AdditionalAnnounceTargets is { Count: > 0 } targets
                    ? targets.Select(static t => new AnnounceTargetDto { Name = t.Name, Endpoint = t.Endpoint }).ToList()
                    : null,
            }).ToList(),
        };

    private sealed class Document
    {
        public int SchemaVersion { get; init; }
        public List<PresetDto>? Presets { get; init; }
    }

    private sealed class PresetDto
    {
        public string? Name { get; init; }
        public string? ChannelName { get; init; }
        public string? Genre { get; init; }
        public string? Description { get; init; }
        public string? Comment { get; init; }
        public string? ContactUrl { get; init; }
        public int? BitrateKbps { get; init; }
        public bool AnnounceEnabled { get; init; }
        public string? AnnounceName { get; init; }
        public string? AnnounceEndpoint { get; init; }
        public List<AnnounceTargetDto>? AdditionalAnnounceTargets { get; init; }
    }

    private sealed class AnnounceTargetDto
    {
        public string? Name { get; init; }
        public string? Endpoint { get; init; }
    }
}
