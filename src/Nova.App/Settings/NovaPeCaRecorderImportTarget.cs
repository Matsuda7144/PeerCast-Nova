using System.Globalization;
using PeerCast.Nova.Core.Import;

namespace PeerCast.Nova.App;

/// <summary>
/// <see cref="ISettingsImportTarget"/> の Nova アプリケーション側アダプタ。
/// 現行設定の読み取り、適用前の ZIP バックアップ作成、選択カテゴリのマージ永続化を行う。
/// </summary>
internal sealed class NovaPeCaRecorderImportTarget : ISettingsImportTarget
{
    private readonly NovaSettingsStore _settingsStore;
    private readonly GenesisGuiNextApplicationState _applicationState;
    private readonly NovaBackupService _backupService;
    private readonly GenesisRecordingOutputDirectorySettings? _recordingOutputSettings;

    internal NovaPeCaRecorderImportTarget(
        NovaSettingsStore settingsStore,
        GenesisGuiNextApplicationState applicationState,
        NovaBackupService backupService,
        GenesisRecordingOutputDirectorySettings? recordingOutputSettings = null)
    {
        ArgumentNullException.ThrowIfNull(settingsStore);
        ArgumentNullException.ThrowIfNull(applicationState);
        ArgumentNullException.ThrowIfNull(backupService);
        _settingsStore = settingsStore;
        _applicationState = applicationState;
        _backupService = backupService;
        _recordingOutputSettings = recordingOutputSettings;
    }

    public ValueTask<CurrentNovaSettingsSnapshot> ReadCurrentAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var options = _settingsStore.Load();

        var yellowPages = _applicationState.YellowPages.Definitions
            .Select(static yp => new ImportYellowPageCandidate(
                yp.Name,
                yp.IndexUri,
                yp.Namespace,
                yp.IsEnabled,
                yp.Id))
            .ToArray();

        var filters = _applicationState.ChannelFilters.Snapshot
            .Select(static rule => new ImportFilterCandidate(
                rule.Name,
                rule.IsEnabled,
                rule.AddToFavorites,
                rule.Ignore,
                ToImportTextCondition(rule.BasicSearch),
                ToImportTextCondition(rule.AndSearch),
                rule.TextColorHex,
                rule.BackgroundColorHex,
                rule.IncludeInFilterSort,
                rule.SuppressNotification,
                ValidatedAlarmSoundPath: null,
                SourceSection: rule.Id.ToString("N")))
            .ToArray();

        var notifications = _applicationState.Notifications.Current;
        var playback = _applicationState.Playback.Preferences;

        var snapshot = new CurrentNovaSettingsSnapshot(
            yellowPages,
            filters,
            options.AutoRefreshAtStart,
            options.AutoRefreshIntervalMinutes,
            notifications.NotifyNewChannels,
            notifications.NotifyFavoriteChannels,
            notifications.PlaySound,
            notifications.CustomSoundFilePath,
            options.RecordingOutputDirectory,
            options.MaxConcurrentRecordings,
            playback.PcrPlayerExecutablePath,
            playback.ExternalPlayerArguments);

        return ValueTask.FromResult(snapshot);
    }

    public async ValueTask<string> CreateBackupAsync(CancellationToken cancellationToken = default)
    {
        var result = await _backupService.CreatePreImportBackupAsync(cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded || string.IsNullOrWhiteSpace(result.DetailPath))
        {
            throw new IOException(result.Message);
        }

        return result.DetailPath;
    }

    public async ValueTask ApplyAsync(
        SettingsImportMutation mutation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        cancellationToken.ThrowIfCancellationRequested();

        if (mutation.YellowPagesToAdd.Count > 0)
        {
            var existing = _applicationState.YellowPages.Definitions.ToList();
            var usedIds = new HashSet<string>(
                existing.Select(static d => d.Id),
                StringComparer.Ordinal);
            var nextIndex = 1;
            foreach (var candidate in mutation.YellowPagesToAdd)
            {
                string id;
                do
                {
                    id = string.Create(CultureInfo.InvariantCulture, $"peca-{nextIndex++}-{Guid.NewGuid():N}")[..18];
                }
                while (!usedIds.Add(id));

                existing.Add(new GenesisYellowPageDefinition(
                    id,
                    candidate.Name,
                    candidate.IndexUri,
                    fallbackTrackerUri: null,
                    isEnabled: candidate.IsEnabled,
                    yellowPageNamespace: candidate.Namespace));
            }

            if (!_applicationState.YellowPages.ReplaceAll(existing))
            {
                throw new IOException("Yellow Page 設定の保存に失敗しました。");
            }
        }

        if (mutation.FiltersToAdd.Count > 0)
        {
            var merged = _applicationState.ChannelFilters.Snapshot.ToList();
            foreach (var candidate in mutation.FiltersToAdd)
            {
                var rule = new GenesisChannelFilterRule(
                    Guid.NewGuid(),
                    candidate.Name,
                    IsEnabled: candidate.IsEnabled,
                    AddToFavorites: candidate.AddToFavorites,
                    Ignore: candidate.IsIgnoreNg,
                    BasicSearch: ToGenesisTextCondition(candidate.BasicSearch),
                    AndSearch: ToGenesisTextCondition(candidate.AndSearch),
                    NotSearch: null,
                    BitrateKbps: null,
                    Listeners: null,
                    Relays: null,
                    UptimeMinutes: null,
                    OnlyNewChannels: false,
                    SuppressNotification: candidate.SuppressNotification,
                    IncludeInFilterSort: candidate.IncludeInFilterSort,
                    TextColorHex: candidate.TextColorHex,
                    BackgroundColorHex: candidate.BackgroundColorHex);

                var (validated, error) = GenesisChannelFilterValidator.Validate(rule);
                if (validated is null)
                {
                    throw new InvalidDataException($"フィルタ「{candidate.Name}」の検証に失敗しました: {error}");
                }

                merged.Add(validated);
            }

            if (!_applicationState.ChannelFilters.ReplaceAll(merged))
            {
                throw new IOException("フィルタ設定の保存に失敗しました。");
            }
        }

        if (mutation.Notifications is { } notify)
        {
            var result = _applicationState.Notifications.Replace(new GenesisChannelNotificationPreferences(
                notify.NotifyNewChannels,
                notify.NotifyFavoriteChannels,
                notify.PlaySound,
                notify.CustomSoundFilePath));
            if (result == GenesisChannelNotificationSettingsMutationResult.PersistenceFailed)
            {
                throw new IOException("通知設定の保存に失敗しました。");
            }
        }

        if (mutation.ExternalPlayer is { } player)
        {
            var currentPlayback = _applicationState.Playback.Preferences;
            var updatedPlayback = currentPlayback with
            {
                PcrPlayerExecutablePath = player.ExecutablePath,
                ExternalPlayerArguments = player.ConvertedArguments ?? currentPlayback.ExternalPlayerArguments,
            };
            var playbackResult = _applicationState.Playback.Restore(updatedPlayback);
            if (playbackResult == GenesisGuiNextPlaybackSettingsUpdateResult.PersistenceFailed)
            {
                throw new IOException("外部プレイヤー設定の保存に失敗しました。");
            }
        }

        if (mutation.AutoRefresh is not null || mutation.Recording is not null)
        {
            await _settingsStore.UpdateAsync(current =>
            {
                var updated = current;
                if (mutation.AutoRefresh is { } refresh)
                {
                    updated = updated with
                    {
                        AutoRefreshAtStart = refresh.AutoRefreshAtStart,
                        AutoRefreshIntervalMinutes = refresh.IntervalMinutes,
                    };
                }

                if (mutation.Recording is { } rec)
                {
                    updated = updated with
                    {
                        RecordingOutputDirectory = rec.OutputDirectory ?? updated.RecordingOutputDirectory,
                        MaxConcurrentRecordings = rec.MaxConcurrentDownloads ?? updated.MaxConcurrentRecordings,
                    };
                }

                return updated;
            }).ConfigureAwait(false);

            if (mutation.Recording is not null)
            {
                _recordingOutputSettings?.ReloadFromStore();
            }
        }
    }

    private static ImportFilterTextCondition? ToImportTextCondition(GenesisChannelFilterTextCondition? condition) =>
        condition is null
            ? null
            : new ImportFilterTextCondition(
                condition.Pattern,
                ToImportFields(condition.Fields),
                condition.UseRegex,
                condition.IgnoreCase);

    private static GenesisChannelFilterTextCondition? ToGenesisTextCondition(ImportFilterTextCondition? condition) =>
        condition is null
            ? null
            : new GenesisChannelFilterTextCondition(
                condition.Pattern,
                ToGenesisFields(condition.Fields),
                condition.UseRegex,
                condition.IgnoreCase);

    internal static ImportFilterFields ToImportFields(GenesisChannelFilterFields fields)
    {
        var result = ImportFilterFields.None;
        if ((fields & GenesisChannelFilterFields.ChannelName) != 0) result |= ImportFilterFields.ChannelName;
        if ((fields & GenesisChannelFilterFields.Genre) != 0) result |= ImportFilterFields.Genre;
        if ((fields & GenesisChannelFilterFields.Detail) != 0) result |= ImportFilterFields.Detail;
        if ((fields & GenesisChannelFilterFields.Comment) != 0) result |= ImportFilterFields.Comment;
        if ((fields & GenesisChannelFilterFields.Artist) != 0) result |= ImportFilterFields.Artist;
        if ((fields & GenesisChannelFilterFields.Title) != 0) result |= ImportFilterFields.Title;
        if ((fields & GenesisChannelFilterFields.Album) != 0) result |= ImportFilterFields.Album;
        if ((fields & GenesisChannelFilterFields.YellowPageName) != 0) result |= ImportFilterFields.YellowPageName;
        if ((fields & GenesisChannelFilterFields.YellowPageUrl) != 0) result |= ImportFilterFields.YellowPageUrl;
        if ((fields & GenesisChannelFilterFields.ContactUrl) != 0) result |= ImportFilterFields.ContactUrl;
        if ((fields & GenesisChannelFilterFields.TrackContactUrl) != 0) result |= ImportFilterFields.TrackContactUrl;
        if ((fields & GenesisChannelFilterFields.Type) != 0) result |= ImportFilterFields.Type;
        if ((fields & GenesisChannelFilterFields.ChannelId) != 0) result |= ImportFilterFields.ChannelId;
        if ((fields & GenesisChannelFilterFields.Status) != 0) result |= ImportFilterFields.Status;
        if ((fields & GenesisChannelFilterFields.TrackerIp) != 0) result |= ImportFilterFields.TrackerIp;
        return result;
    }

    internal static GenesisChannelFilterFields ToGenesisFields(ImportFilterFields fields)
    {
        var result = GenesisChannelFilterFields.None;
        if ((fields & ImportFilterFields.ChannelName) != 0) result |= GenesisChannelFilterFields.ChannelName;
        if ((fields & ImportFilterFields.Genre) != 0) result |= GenesisChannelFilterFields.Genre;
        if ((fields & ImportFilterFields.Detail) != 0) result |= GenesisChannelFilterFields.Detail;
        if ((fields & ImportFilterFields.Comment) != 0) result |= GenesisChannelFilterFields.Comment;
        if ((fields & ImportFilterFields.Artist) != 0) result |= GenesisChannelFilterFields.Artist;
        if ((fields & ImportFilterFields.Title) != 0) result |= GenesisChannelFilterFields.Title;
        if ((fields & ImportFilterFields.Album) != 0) result |= GenesisChannelFilterFields.Album;
        if ((fields & ImportFilterFields.YellowPageName) != 0) result |= GenesisChannelFilterFields.YellowPageName;
        if ((fields & ImportFilterFields.YellowPageUrl) != 0) result |= GenesisChannelFilterFields.YellowPageUrl;
        if ((fields & ImportFilterFields.ContactUrl) != 0) result |= GenesisChannelFilterFields.ContactUrl;
        if ((fields & ImportFilterFields.TrackContactUrl) != 0) result |= GenesisChannelFilterFields.TrackContactUrl;
        if ((fields & ImportFilterFields.Type) != 0) result |= GenesisChannelFilterFields.Type;
        if ((fields & ImportFilterFields.ChannelId) != 0) result |= GenesisChannelFilterFields.ChannelId;
        if ((fields & ImportFilterFields.Status) != 0) result |= GenesisChannelFilterFields.Status;
        if ((fields & ImportFilterFields.TrackerIp) != 0) result |= GenesisChannelFilterFields.TrackerIp;
        return result;
    }
}
