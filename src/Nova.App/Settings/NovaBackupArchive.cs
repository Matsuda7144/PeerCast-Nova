using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using PeerCast.Nova.Core.Recording;
using PeerCast.Nova.Foundation.Configuration;
using PeerCast.Nova.Foundation.Logging;
using PeerCast.Nova.Windows;

namespace PeerCast.Nova.App;

internal sealed record NovaBackupManifest(
    int FormatVersion,
    string AppVersion,
    DateTimeOffset CreatedAtUtc,
    IReadOnlyList<string> Entries);

internal sealed record NovaBackupSummary(
    int YellowPageCount,
    int FavoriteCount,
    int NgChannelCount,
    int ChannelFilterCount,
    int RecordingRuleCount,
    int RememberedChannelVolumeCount,
    int PublishingPresetCount = 0);

internal sealed record NovaBackupInspection(
    NovaBackupManifest Manifest,
    NovaBackupSummary Summary,
    IReadOnlyList<string> Warnings);

internal sealed record NovaBackupBundle(
    NovaBackupManifest Manifest,
    NovaOptions Settings,
    IReadOnlyList<GenesisYellowPageDefinition> YellowPages,
    IReadOnlyList<GenesisFavoriteChannel> Favorites,
    IReadOnlyList<GenesisNgChannel> NgChannels,
    IReadOnlyList<GenesisChannelFilterRule> ChannelFilters,
    RecordingRuleSet RecordingRules,
    GenesisChannelNotificationPreferences Notifications,
    GenesisGuiNextPlaybackPreferences Playback,
    GenesisGuiNextConnectionPreferences Connection,
    PublishingSettingsSnapshot Publishing,
    LibMpvPlaybackWindowState EmbeddedPlayerWindow,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<PublishingPreset>? PublishingPresets = null)
{
    internal IReadOnlyList<PublishingPreset> ResolvedPublishingPresets =>
        PublishingPresets ?? Array.Empty<PublishingPreset>();

    internal NovaBackupSummary CreateSummary() => new(
        YellowPages.Count,
        Favorites.Count,
        NgChannels.Count,
        ChannelFilters.Count,
        RecordingRules.Rules.Count,
        EmbeddedPlayerWindow.RememberedChannelVolumeCount,
        ResolvedPublishingPresets.Count);
}

/// <summary>
/// PeerCast Nova 設定バックアップ ZIP の読み書きと厳格検証を担当する。
/// </summary>
internal static class NovaBackupArchive
{
    internal const int CurrentFormatVersion = 1;
    internal const string ManifestEntryName = "manifest.json";
    internal const int MaximumEntryCount = 32;
    internal const int MaximumSingleEntryBytes = 4 * 1024 * 1024;
    internal const int MaximumTotalExtractedBytes = 16 * 1024 * 1024;

    internal const string SettingsEntryName = "settings.json";
    internal const string YellowPagesEntryName = "yellow-pages.json";
    internal const string FavoritesEntryName = "favorites.json";
    internal const string NgChannelsEntryName = "ng-channels.json";
    internal const string ChannelFiltersEntryName = "channel-filters.json";
    internal const string RecordingRulesEntryName = "recording-rules.json";
    internal const string NotificationsEntryName = "notification-preferences.json";
    internal const string PlaybackEntryName = "playback-preferences.json";
    internal const string ConnectionEntryName = "connection-preferences.json";
    internal const string PublishingEntryName = "publishing-preferences.json";
    internal const string PublishingPresetsEntryName = "publishing-presets.json";
    internal const string EmbeddedPlayerWindowEntryName = "embedded-player-window.json";

    internal static readonly string[] SupportedDataEntries =
    [
        SettingsEntryName,
        YellowPagesEntryName,
        FavoritesEntryName,
        NgChannelsEntryName,
        ChannelFiltersEntryName,
        RecordingRulesEntryName,
        NotificationsEntryName,
        PlaybackEntryName,
        ConnectionEntryName,
        PublishingEntryName,
        PublishingPresetsEntryName,
        EmbeddedPlayerWindowEntryName,
    ];

    private static readonly HashSet<string> AllowedDataEntrySet = new(SupportedDataEntries, StringComparer.Ordinal);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    internal static async ValueTask WriteAsync(
        string destinationZipPath,
        NovaBackupBundle bundle,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationZipPath);
        ArgumentNullException.ThrowIfNull(bundle);
        cancellationToken.ThrowIfCancellationRequested();

        var fullPath = Path.GetFullPath(destinationZipPath);
        var directory = Path.GetDirectoryName(fullPath)
            ?? throw new ArgumentException("出力先ディレクトリを解決できません。", nameof(destinationZipPath));
        Directory.CreateDirectory(directory);

        var stagingDirectory = CreateStagingDirectory();
        var temporaryZipPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await WriteStagingFilesAsync(stagingDirectory, bundle, cancellationToken).ConfigureAwait(false);
            var manifest = bundle.Manifest with
            {
                FormatVersion = CurrentFormatVersion,
                Entries = SupportedDataEntries,
            };
            var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions);

            await using (var fileStream = new FileStream(
                temporaryZipPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 16 * 1024,
                FileOptions.Asynchronous))
            {
                using var archive = new ZipArchive(fileStream, ZipArchiveMode.Create, leaveOpen: true);
                var manifestEntry = archive.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
                await using (var entryStream = manifestEntry.Open())
                {
                    await entryStream.WriteAsync(manifestBytes, cancellationToken).ConfigureAwait(false);
                }

                foreach (var entryName in SupportedDataEntries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var stagedFilePath = Path.Combine(stagingDirectory, entryName);
                    var dataEntry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                    await using var entryStream = dataEntry.Open();
                    await using var sourceStream = new FileStream(
                        stagedFilePath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read,
                        bufferSize: 16 * 1024,
                        FileOptions.Asynchronous | FileOptions.SequentialScan);
                    await sourceStream.CopyToAsync(entryStream, cancellationToken).ConfigureAwait(false);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryZipPath, fullPath, overwrite: true);
        }
        finally
        {
            TryDeleteFile(temporaryZipPath);
            TryDeleteDirectory(stagingDirectory);
        }
    }

    internal static async ValueTask<NovaBackupBundle> ReadAndValidateAsync(
        string sourceZipPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceZipPath);
        cancellationToken.ThrowIfCancellationRequested();

        var fullPath = Path.GetFullPath(sourceZipPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("バックアップ ZIP ファイルが見つかりません。", fullPath);
        }

        var stagingDirectory = CreateStagingDirectory();
        try
        {
            var extractedEntries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            await using (var fileStream = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 16 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                using var archive = new ZipArchive(fileStream, ZipArchiveMode.Read, leaveOpen: false);
                if (archive.Entries.Count == 0)
                {
                    throw new InvalidDataException("バックアップ ZIP が空です。");
                }

                if (archive.Entries.Count > MaximumEntryCount)
                {
                    throw new InvalidDataException($"バックアップ ZIP のエントリ数が上限 ({MaximumEntryCount}) を超えています。");
                }

                long totalBytes = 0;
                foreach (var entry in archive.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var name = ValidateEntryName(entry.FullName);
                    if (extractedEntries.ContainsKey(name))
                    {
                        throw new InvalidDataException($"バックアップ ZIP に重複エントリ '{name}' が含まれています。");
                    }

                    var bytes = await ReadBoundedEntryAsync(entry, name, cancellationToken).ConfigureAwait(false);
                    totalBytes = checked(totalBytes + bytes.Length);
                    if (totalBytes > MaximumTotalExtractedBytes)
                    {
                        throw new InvalidDataException(
                            $"バックアップ ZIP の展開合計サイズが上限 ({MaximumTotalExtractedBytes / (1024 * 1024)} MiB) を超えています。");
                    }

                    extractedEntries[name] = bytes;
                }
            }

            if (!extractedEntries.TryGetValue(ManifestEntryName, out var manifestBytes))
            {
                throw new InvalidDataException("バックアップ ZIP に manifest.json が含まれていません。");
            }

            var manifest = JsonSerializer.Deserialize<NovaBackupManifest>(manifestBytes, JsonOptions)
                ?? throw new InvalidDataException("manifest.json の内容が空です。");
            ValidateManifest(manifest, extractedEntries);

            foreach (var entryName in manifest.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await File.WriteAllBytesAsync(
                    Path.Combine(stagingDirectory, entryName),
                    extractedEntries[entryName],
                    cancellationToken).ConfigureAwait(false);
            }

            return await LoadAndValidateBundleFromStagingAsync(manifest, stagingDirectory, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            TryDeleteDirectory(stagingDirectory);
        }
    }

    private static string ValidateEntryName(string fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName) ||
            fullName.Contains('/') ||
            fullName.Contains('\\') ||
            fullName.Contains("..", StringComparison.Ordinal) ||
            fullName.Contains(':') ||
            Path.IsPathRooted(fullName))
        {
            throw new InvalidDataException($"バックアップ ZIP に不正なエントリ名 '{fullName}' が含まれています。");
        }

        if (!string.Equals(fullName, ManifestEntryName, StringComparison.Ordinal) &&
            !AllowedDataEntrySet.Contains(fullName))
        {
            throw new InvalidDataException($"バックアップ ZIP に対象外のエントリ '{fullName}' が含まれています。");
        }

        return fullName;
    }

    private static async ValueTask<byte[]> ReadBoundedEntryAsync(
        ZipArchiveEntry entry,
        string entryName,
        CancellationToken cancellationToken)
    {
        await using var stream = entry.Open();
        using var memory = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (memory.Length + read > MaximumSingleEntryBytes)
            {
                throw new InvalidDataException(
                    $"エントリ '{entryName}' のサイズが上限 ({MaximumSingleEntryBytes / (1024 * 1024)} MiB) を超えています。");
            }

            memory.Write(buffer, 0, read);
        }

        return memory.ToArray();
    }

    private static void ValidateManifest(
        NovaBackupManifest manifest,
        IReadOnlyDictionary<string, byte[]> extractedEntries)
    {
        if (manifest.FormatVersion != CurrentFormatVersion)
        {
            throw new InvalidDataException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"未対応のバックアップ形式バージョン ({manifest.FormatVersion}) です。"));
        }

        if (manifest.Entries is null)
        {
            throw new InvalidDataException("manifest.json にエントリ一覧が含まれていません。");
        }

        var manifestSet = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entryName in manifest.Entries)
        {
            if (string.IsNullOrWhiteSpace(entryName) || !AllowedDataEntrySet.Contains(entryName))
            {
                throw new InvalidDataException($"manifest.json に対象外のエントリ '{entryName}' が記載されています。");
            }

            if (!manifestSet.Add(entryName))
            {
                throw new InvalidDataException($"manifest.json に重複エントリ '{entryName}' が記載されています。");
            }

            if (!extractedEntries.ContainsKey(entryName))
            {
                throw new InvalidDataException($"manifest.json に記載された '{entryName}' が ZIP 内に存在しません。");
            }
        }

        foreach (var actualEntry in extractedEntries.Keys)
        {
            if (!string.Equals(actualEntry, ManifestEntryName, StringComparison.Ordinal) &&
                !manifestSet.Contains(actualEntry))
            {
                throw new InvalidDataException($"ZIP 内の '{actualEntry}' が manifest.json に記載されていません。");
            }
        }
    }

    private static async ValueTask WriteStagingFilesAsync(
        string stagingDirectory,
        NovaBackupBundle bundle,
        CancellationToken cancellationToken)
    {
        var settingsStore = new NovaSettingsStore(Path.Combine(stagingDirectory, SettingsEntryName));
        await settingsStore.SaveAsync(bundle.Settings).ConfigureAwait(false);

        var ypStore = new JsonGenesisYellowPageConfigurationStore(Path.Combine(stagingDirectory, YellowPagesEntryName));
        await ypStore.SaveAsync(bundle.YellowPages, cancellationToken).ConfigureAwait(false);

        var favStore = new JsonGenesisFavoriteChannelStore(Path.Combine(stagingDirectory, FavoritesEntryName));
        await favStore.SaveAsync(bundle.Favorites, cancellationToken).ConfigureAwait(false);

        var ngStore = new JsonGenesisNgChannelStore(Path.Combine(stagingDirectory, NgChannelsEntryName));
        await ngStore.SaveAsync(bundle.NgChannels, cancellationToken).ConfigureAwait(false);

        var filterStore = new JsonGenesisChannelFilterStore(Path.Combine(stagingDirectory, ChannelFiltersEntryName));
        await filterStore.SaveAsync(bundle.ChannelFilters, cancellationToken).ConfigureAwait(false);

        await RecordingRuleFileStore.SaveAsync(
            Path.Combine(stagingDirectory, RecordingRulesEntryName),
            bundle.RecordingRules,
            cancellationToken).ConfigureAwait(false);

        var notificationStore = new JsonGenesisChannelNotificationPreferenceStore(
            Path.Combine(stagingDirectory, NotificationsEntryName));
        await notificationStore.SaveAsync(bundle.Notifications, cancellationToken).ConfigureAwait(false);

        var playbackStore = new JsonGenesisGuiNextPlaybackPreferencesStore(
            Path.Combine(stagingDirectory, PlaybackEntryName));
        await playbackStore.SaveAsync(bundle.Playback, cancellationToken).ConfigureAwait(false);

        var connectionStore = new JsonGenesisGuiNextConnectionPreferencesStore(
            Path.Combine(stagingDirectory, ConnectionEntryName));
        await connectionStore.SaveAsync(bundle.Connection, cancellationToken).ConfigureAwait(false);

        var publishingStore = new JsonPublishingPreferencesStore(
            Path.Combine(stagingDirectory, PublishingEntryName));
        await publishingStore.SaveAsync(bundle.Publishing, cancellationToken).ConfigureAwait(false);

        var publishingPresetStore = new PublishingPresetStore(
            Path.Combine(stagingDirectory, PublishingPresetsEntryName));
        publishingPresetStore.SaveAll(bundle.ResolvedPublishingPresets);

        var windowStateBytes = JsonSerializer.SerializeToUtf8Bytes(
            bundle.EmbeddedPlayerWindow.Normalized(),
            JsonOptions);
        await File.WriteAllBytesAsync(
            Path.Combine(stagingDirectory, EmbeddedPlayerWindowEntryName),
            windowStateBytes,
            cancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask<NovaBackupBundle> LoadAndValidateBundleFromStagingAsync(
        NovaBackupManifest manifest,
        string stagingDirectory,
        CancellationToken cancellationToken)
    {
        var included = new HashSet<string>(manifest.Entries, StringComparer.Ordinal);

        NovaOptions settings;
        var settingsPath = Path.Combine(stagingDirectory, SettingsEntryName);
        if (included.Contains(SettingsEntryName))
        {
            var bytes = await File.ReadAllBytesAsync(settingsPath, cancellationToken).ConfigureAwait(false);
            settings = JsonSerializer.Deserialize<NovaOptions>(bytes, JsonOptions)
                ?? throw new InvalidDataException("settings.json の内容が空です。");
        }
        else
        {
            settings = new NovaOptions();
        }

        IReadOnlyList<GenesisYellowPageDefinition> yellowPages;
        if (included.Contains(YellowPagesEntryName))
        {
            var store = new JsonGenesisYellowPageConfigurationStore(Path.Combine(stagingDirectory, YellowPagesEntryName));
            var loaded = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            yellowPages = new GenesisYellowPageConfiguration(loaded).Definitions;
        }
        else
        {
            yellowPages = GenesisYellowPageConfiguration.CreateDefault().Definitions;
        }

        IReadOnlyList<GenesisFavoriteChannel> favorites;
        if (included.Contains(FavoritesEntryName))
        {
            var store = new JsonGenesisFavoriteChannelStore(Path.Combine(stagingDirectory, FavoritesEntryName));
            var loaded = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            favorites = new GenesisFavoriteChannelCollection(loaded).Snapshot;
        }
        else
        {
            favorites = Array.Empty<GenesisFavoriteChannel>();
        }

        IReadOnlyList<GenesisNgChannel> ngChannels;
        if (included.Contains(NgChannelsEntryName))
        {
            var store = new JsonGenesisNgChannelStore(Path.Combine(stagingDirectory, NgChannelsEntryName));
            var loaded = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            ngChannels = new GenesisNgChannelCollection(loaded).Snapshot;
        }
        else
        {
            ngChannels = Array.Empty<GenesisNgChannel>();
        }

        IReadOnlyList<GenesisChannelFilterRule> channelFilters;
        if (included.Contains(ChannelFiltersEntryName))
        {
            var store = new JsonGenesisChannelFilterStore(Path.Combine(stagingDirectory, ChannelFiltersEntryName));
            var loaded = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            var collection = new GenesisChannelFilterCollection();
            if (!collection.ReplaceAll(loaded))
            {
                throw new InvalidDataException("channel-filters.json の検証に失敗しました。");
            }

            channelFilters = collection.Snapshot;
        }
        else
        {
            channelFilters = Array.Empty<GenesisChannelFilterRule>();
        }

        var recordingRules = included.Contains(RecordingRulesEntryName)
            ? await RecordingRuleFileStore.LoadAsync(
                Path.Combine(stagingDirectory, RecordingRulesEntryName),
                cancellationToken).ConfigureAwait(false)
            : new RecordingRuleSet([]);

        var notifications = included.Contains(NotificationsEntryName)
            ? await new JsonGenesisChannelNotificationPreferenceStore(
                Path.Combine(stagingDirectory, NotificationsEntryName)).LoadAsync(cancellationToken).ConfigureAwait(false)
            : GenesisChannelNotificationPreferences.Default;

        var playback = included.Contains(PlaybackEntryName)
            ? await new JsonGenesisGuiNextPlaybackPreferencesStore(
                Path.Combine(stagingDirectory, PlaybackEntryName)).LoadAsync(cancellationToken).ConfigureAwait(false)
            : GenesisGuiNextPlaybackPreferences.Default;

        GenesisGuiNextConnectionPreferences connection;
        if (included.Contains(ConnectionEntryName))
        {
            connection = await new JsonGenesisGuiNextConnectionPreferencesStore(
                Path.Combine(stagingDirectory, ConnectionEntryName)).LoadAsync(cancellationToken).ConfigureAwait(false);
            connection.Validate();
        }
        else
        {
            connection = GenesisGuiNextConnectionPreferences.Default;
        }

        var publishing = included.Contains(PublishingEntryName)
            ? await new JsonPublishingPreferencesStore(
                Path.Combine(stagingDirectory, PublishingEntryName)).LoadAsync(cancellationToken).ConfigureAwait(false)
            : PublishingSettingsSnapshot.Default;

        var publishingPresets = included.Contains(PublishingPresetsEntryName)
            ? new PublishingPresetStore(
                Path.Combine(stagingDirectory, PublishingPresetsEntryName)).LoadStrict()
            : Array.Empty<PublishingPreset>();

        LibMpvPlaybackWindowState windowState;
        if (included.Contains(EmbeddedPlayerWindowEntryName))
        {
            var bytes = await File.ReadAllBytesAsync(
                Path.Combine(stagingDirectory, EmbeddedPlayerWindowEntryName),
                cancellationToken).ConfigureAwait(false);
            var loaded = JsonSerializer.Deserialize<LibMpvPlaybackWindowState>(bytes, JsonOptions)
                ?? throw new InvalidDataException("embedded-player-window.json の内容が空です。");
            if (PeerCast.Nova.Windows.LibMpvScreenshotPaths.IsUnsafeDirectoryPath(loaded.ScreenshotOutputDirectory))
            {
                throw new InvalidDataException("embedded-player-window.json のスナップショット保存先フォルダーに不正なパス（UNC・デバイスパス等）が含まれています。");
            }

            windowState = loaded.Normalized();
        }
        else
        {
            windowState = LibMpvPlaybackWindowState.Default;
        }

        ValidateRestoredPaths(settings, playback, notifications, favorites);
        var warnings = CollectPathWarnings(settings, playback, notifications, windowState);
        return new NovaBackupBundle(
            manifest,
            settings,
            yellowPages,
            favorites,
            ngChannels,
            channelFilters,
            recordingRules,
            notifications,
            playback,
            connection,
            publishing,
            windowState,
            warnings,
            publishingPresets);
    }

    private static void ValidateRestoredPaths(
        NovaOptions settings,
        GenesisGuiNextPlaybackPreferences playback,
        GenesisChannelNotificationPreferences notifications,
        IReadOnlyList<GenesisFavoriteChannel> favorites)
    {
        if (!string.IsNullOrWhiteSpace(settings.RecordingOutputDirectory))
        {
            var dir = settings.RecordingOutputDirectory.Trim();
            var colonIndex = dir.IndexOf(':', StringComparison.Ordinal);
            var hasInvalidColon = colonIndex >= 0 &&
                (colonIndex != 1 || !char.IsAsciiLetter(dir[0]) || dir.IndexOf(':', 2) >= 0);
            if (dir.Any(char.IsControl) ||
                hasInvalidColon ||
                GenesisGuiNextPlaybackSettings.IsUncOrDevicePath(dir) ||
                !Path.IsPathFullyQualified(dir))
            {
                throw new InvalidDataException("settings.json の録画保存先フォルダーに不正なパス（UNC・デバイスパス・相対パス・ADS 等）が含まれています。");
            }
        }

        var playerPath = GenesisGuiNextPlaybackSettings.NormalizePath(playback.PcrPlayerExecutablePath);
        if (playerPath is not null &&
            !string.Equals(playerPath, PcrPlayerExternalPlayerLauncher.ExecutableFileName, StringComparison.OrdinalIgnoreCase) &&
            !GenesisGuiNextPlaybackSettings.IsSafeLocalBinaryPath(playerPath, ".exe"))
        {
            throw new InvalidDataException("playback-preferences.json の外部プレイヤーパスが不正です（ローカルの .exe パスのみ許可されます）。");
        }

        var libMpvPath = GenesisGuiNextPlaybackSettings.NormalizePath(playback.LibMpvLibraryPath);
        if (libMpvPath is not null &&
            !GenesisGuiNextPlaybackSettings.IsSafeLocalBinaryPath(libMpvPath, ".dll"))
        {
            throw new InvalidDataException("playback-preferences.json の libmpv DLL パスが不正です（ローカルの .dll パスのみ許可されます）。");
        }

        var soundPath = GenesisNotificationSoundPath.Normalize(notifications.CustomSoundFilePath);
        if (soundPath is not null && !IsSafeRestoredSoundPath(soundPath))
        {
            throw new InvalidDataException("notification-preferences.json のカスタム通知音パスに不正なパスが含まれています。");
        }

        foreach (var favorite in favorites)
        {
            var favoriteSound = GenesisNotificationSoundPath.Normalize(favorite.CustomNotificationSoundPath);
            if (favoriteSound is not null && !IsSafeRestoredSoundPath(favoriteSound))
            {
                throw new InvalidDataException("favorites.json のカスタム通知音パスに不正なパスが含まれています。");
            }
        }
    }

    private static bool IsSafeRestoredSoundPath(string normalizedPath)
    {
        var fileName = Path.GetFileName(normalizedPath);
        var colonIndex = normalizedPath.IndexOf(':', StringComparison.Ordinal);
        var hasInvalidColon = colonIndex >= 0 &&
            (colonIndex != 1 || !char.IsAsciiLetter(normalizedPath[0]) || normalizedPath.IndexOf(':', 2) >= 0);
        return !normalizedPath.Any(char.IsControl) &&
               !hasInvalidColon &&
               !GenesisGuiNextPlaybackSettings.IsUncOrDevicePath(normalizedPath) &&
               Path.IsPathFullyQualified(normalizedPath) &&
               !string.IsNullOrEmpty(fileName) &&
               !fileName.Contains(':', StringComparison.Ordinal);
    }

    private static System.Collections.ObjectModel.ReadOnlyCollection<string> CollectPathWarnings(
        NovaOptions settings,
        GenesisGuiNextPlaybackPreferences playback,
        GenesisChannelNotificationPreferences notifications,
        LibMpvPlaybackWindowState windowState)
    {
        var warnings = new List<string>();
        var recordingDir = string.IsNullOrWhiteSpace(settings.RecordingOutputDirectory)
            ? null
            : settings.RecordingOutputDirectory.Trim();
        if (recordingDir is not null && !Directory.Exists(recordingDir))
        {
            warnings.Add($"録画保存先フォルダーが見つかりません: {recordingDir}");
        }

        var playerPath = GenesisGuiNextPlaybackSettings.NormalizePath(playback.PcrPlayerExecutablePath);
        if (!string.IsNullOrWhiteSpace(playerPath))
        {
            warnings.Add($"外部プレイヤー実行ファイルが設定されています（信頼できるバックアップのみ復元してください）: {playerPath}");
            if (!string.Equals(playerPath, PcrPlayerExternalPlayerLauncher.ExecutableFileName, StringComparison.OrdinalIgnoreCase) &&
                !File.Exists(playerPath))
            {
                warnings.Add($"外部プレイヤーが見つかりません: {playerPath}");
            }
        }

        if (!string.IsNullOrWhiteSpace(playback.ExternalPlayerArguments))
        {
            warnings.Add($"外部プレイヤー起動引数が設定されています（内容を確認してください）: {playback.ExternalPlayerArguments}");
        }

        var libMpvPath = GenesisGuiNextPlaybackSettings.NormalizePath(playback.LibMpvLibraryPath);
        if (!string.IsNullOrWhiteSpace(libMpvPath))
        {
            warnings.Add($"libmpv DLL パスが設定されています（信頼できるバックアップのみ復元してください）: {libMpvPath}");
            if (!File.Exists(libMpvPath))
            {
                warnings.Add($"libmpv DLL が見つかりません: {libMpvPath}");
            }
        }

        var soundPath = GenesisNotificationSoundPath.Normalize(notifications.CustomSoundFilePath);
        if (!string.IsNullOrWhiteSpace(soundPath) && !File.Exists(soundPath))
        {
            warnings.Add($"カスタム通知音ファイルが見つかりません: {soundPath}");
        }

        if (!string.IsNullOrWhiteSpace(windowState.ScreenshotOutputDirectory) &&
            !Directory.Exists(windowState.ScreenshotOutputDirectory))
        {
            warnings.Add($"スナップショット保存先フォルダーが見つかりません: {windowState.ScreenshotOutputDirectory}");
        }

        return Array.AsReadOnly(warnings.ToArray());
    }

    private static string CreateStagingDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"peercast-nova-backup-stage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            FileNovaLogger.Default.Log(LogLevel.Debug, $"Failed to delete temporary backup file '{path}'.", exception);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            FileNovaLogger.Default.Log(LogLevel.Debug, $"Failed to delete temporary backup directory '{path}'.", exception);
        }
    }
}
