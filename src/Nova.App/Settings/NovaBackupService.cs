using System.Globalization;
using System.Text;
using System.Text.Json;
using PeerCast.Nova.Core.Recording;
using PeerCast.Nova.Foundation.Configuration;
using PeerCast.Nova.Foundation.Logging;

namespace PeerCast.Nova.App;

internal sealed record NovaBackupOperationResult(
    bool Succeeded,
    string Message,
    string? DetailPath = null,
    IReadOnlyList<string>? RestartRequiredItems = null,
    IReadOnlyList<string>? Warnings = null,
    GenesisRecordingRuleRepositorySnapshot? RestoredRecordingRulesSnapshot = null);

internal sealed record NovaBackupInspectResult(
    bool Succeeded,
    string Message,
    NovaBackupInspection? Inspection = null);

/// <summary>
/// アプリケーション実行中の設定・YP・お気に入り・NG・フィルタ・録画ルール・
/// チャンネル別音量記憶の一括バックアップおよび復元を制御する。
/// </summary>
internal sealed class NovaBackupService
{
    private int _activeOperation;
    private readonly NovaSettingsStore _settingsStore;
    private readonly GenesisGuiNextApplicationState _applicationState;
    private readonly LibMpvPlaybackWindowStateStore _windowStateStore;
    private readonly PublishingSettingsController? _publishingSettings;
    private readonly IPublishingPreferencesStore? _publishingStore;
    private readonly PublishingPresetStore? _publishingPresetStore;
    private readonly GenesisRecordingOutputDirectorySettings? _recordingOutputSettings;
    private readonly string _autoBackupDirectory;
    private readonly INovaLogger _logger;
    private readonly Action<PeerCast.Nova.Foundation.Configuration.NovaThemeMode> _applyRestoredTheme;

    internal NovaBackupService(
        NovaSettingsStore settingsStore,
        GenesisGuiNextApplicationState applicationState,
        LibMpvPlaybackWindowStateStore windowStateStore,
        PublishingSettingsController? publishingSettings = null,
        IPublishingPreferencesStore? publishingStore = null,
        GenesisRecordingOutputDirectorySettings? recordingOutputSettings = null,
        string? autoBackupDirectory = null,
        INovaLogger? logger = null,
        PublishingPresetStore? publishingPresetStore = null,
        Action<PeerCast.Nova.Foundation.Configuration.NovaThemeMode>? applyRestoredTheme = null)
    {
        ArgumentNullException.ThrowIfNull(settingsStore);
        ArgumentNullException.ThrowIfNull(applicationState);
        ArgumentNullException.ThrowIfNull(windowStateStore);
        _settingsStore = settingsStore;
        _applicationState = applicationState;
        _windowStateStore = windowStateStore;
        _publishingSettings = publishingSettings;
        _publishingStore = publishingStore;
        _publishingPresetStore = publishingPresetStore;
        _recordingOutputSettings = recordingOutputSettings;
        _autoBackupDirectory = string.IsNullOrWhiteSpace(autoBackupDirectory)
            ? Path.Combine(NovaAppDataPaths.GetPrimaryDataDirectory(), "backups")
            : Path.GetFullPath(autoBackupDirectory);
        _logger = logger ?? FileNovaLogger.Default;
        _applyRestoredTheme = applyRestoredTheme ?? (static mode => GenesisGuiNextDesign.SetThemeMode(mode));
    }

    internal NovaBackupSummary GetCurrentSummary()
    {
        var rulesCount = _applicationState.Tabs.RecordingRulesSnapshot?.Rules?.Rules.Count ?? 0;
        var presetCount = _publishingPresetStore?.Load().Count ?? 0;
        return new NovaBackupSummary(
            _applicationState.YellowPages.Definitions.Count,
            _applicationState.Favorites.Snapshot.Count,
            _applicationState.NgChannels.Snapshot.Count,
            _applicationState.ChannelFilters.Snapshot.Count,
            rulesCount,
            _windowStateStore.Current.RememberedChannelVolumeCount,
            presetCount);
    }

    internal async ValueTask<NovaBackupOperationResult> ExportAsync(
        string destinationZipPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(destinationZipPath))
        {
            return new(false, "保存先のファイルパスを指定してください。");
        }

        if (Interlocked.Exchange(ref _activeOperation, 1) != 0)
        {
            return new(false, "別のバックアップ／復元処理を実行中です。");
        }

        try
        {
            var bundle = await CaptureCurrentBundleAsync(cancellationToken).ConfigureAwait(false);
            await NovaBackupArchive.WriteAsync(destinationZipPath, bundle, cancellationToken).ConfigureAwait(false);
            var fullPath = Path.GetFullPath(destinationZipPath);
            var summary = bundle.CreateSummary();
            return new(
                true,
                FormatExportSuccessMessage(fullPath, summary),
                DetailPath: fullPath);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.Log(LogLevel.Warning, "Failed to export backup ZIP.", exception);
            return new(false, $"バックアップに失敗しました: {exception.Message}");
        }
        finally
        {
            Volatile.Write(ref _activeOperation, 0);
        }
    }

    internal async ValueTask<NovaBackupOperationResult> CreatePreImportBackupAsync(
        CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _activeOperation, 1) != 0)
        {
            return new(false, "別のバックアップ／復元処理を実行中です。");
        }

        try
        {
            var bundle = await CaptureCurrentBundleAsync(cancellationToken).ConfigureAwait(false);
            var backupPath = CreateAutoBackupFilePath("auto-before-pecarecorder-import");
            await NovaBackupArchive.WriteAsync(backupPath, bundle, cancellationToken).ConfigureAwait(false);
            return new(true, $"インポート前バックアップを作成しました: {backupPath}", DetailPath: backupPath);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.Log(LogLevel.Warning, "Failed to create pre-import automatic backup.", exception);
            return new(false, $"インポート前バックアップの作成に失敗しました: {exception.Message}");
        }
        finally
        {
            Volatile.Write(ref _activeOperation, 0);
        }
    }

    internal NovaPeCaRecorderImportTarget CreatePeCaRecorderImportTarget() =>
        new(_settingsStore, _applicationState, this, _recordingOutputSettings);

    internal static ValueTask<NovaBackupInspectResult> InspectAsync(
        string sourceZipPath,
        CancellationToken cancellationToken = default) =>
        InspectAsync(sourceZipPath, logger: null, cancellationToken);

    internal static async ValueTask<NovaBackupInspectResult> InspectAsync(
        string sourceZipPath,
        INovaLogger? logger,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceZipPath))
        {
            return new(false, "復元元の ZIP ファイルパスを指定してください。");
        }

        try
        {
            var bundle = await NovaBackupArchive.ReadAndValidateAsync(sourceZipPath, cancellationToken)
                .ConfigureAwait(false);
            var inspection = new NovaBackupInspection(
                bundle.Manifest,
                bundle.CreateSummary(),
                bundle.Warnings);
            return new(true, "バックアップファイルを検証しました。", inspection);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException or FormatException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            (logger ?? FileNovaLogger.Default).Log(LogLevel.Debug, $"Failed to inspect backup ZIP '{sourceZipPath}'.", exception);
            return new(false, $"バックアップファイルを読み込めません: {exception.Message}");
        }
    }

    internal async ValueTask<NovaBackupOperationResult> RestoreAsync(
        string sourceZipPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceZipPath))
        {
            return new(false, "復元元の ZIP ファイルパスを指定してください。");
        }

        if (Interlocked.Exchange(ref _activeOperation, 1) != 0)
        {
            return new(false, "別のバックアップ／復元処理を実行中です。");
        }

        try
        {
            NovaBackupBundle targetBundle;
            try
            {
                targetBundle = await NovaBackupArchive.ReadAndValidateAsync(sourceZipPath, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _logger.Log(LogLevel.Debug, $"Failed to validate backup ZIP '{sourceZipPath}' before restore.", exception);
                return new(false, $"バックアップファイルの検証に失敗しました。現在の設定は変更されていません。\r\n詳細: {exception.Message}");
            }

            NovaBackupBundle previousBundle;
            string autoBackupPath;
            try
            {
                previousBundle = await CaptureCurrentBundleAsync(cancellationToken).ConfigureAwait(false);
                autoBackupPath = CreateAutoBackupFilePath();
                await NovaBackupArchive.WriteAsync(autoBackupPath, previousBundle, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _logger.Log(LogLevel.Warning, "Failed to create pre-restore automatic backup.", exception);
                return new(false, $"復元前の自動退避に失敗したため、復元を中止しました。\r\n詳細: {exception.Message}");
            }

            try
            {
                var ruleSnapshot = await ApplyBundleAsync(targetBundle, cancellationToken).ConfigureAwait(false);
                var restartItems = ResolveRestartRequiredItems(previousBundle, targetBundle);
                var summary = targetBundle.CreateSummary();
                var message = FormatRestoreSuccessMessage(
                    autoBackupPath,
                    summary,
                    restartItems,
                    targetBundle.Warnings);
                return new(
                    true,
                    message,
                    DetailPath: autoBackupPath,
                    RestartRequiredItems: restartItems,
                    Warnings: targetBundle.Warnings,
                    RestoredRecordingRulesSnapshot: ruleSnapshot);
            }
            catch (Exception exception)
            {
                _logger.Log(LogLevel.Warning, "Failed while applying backup bundle; rolling back.", exception);
                var rollbackSucceeded = await TryRollbackAsync(previousBundle, autoBackupPath).ConfigureAwait(false);
                var rollbackNote = rollbackSucceeded
                    ? "直前の状態へロールバックしました。"
                    : $"ロールバックにも一部失敗しました。退避ファイル ({autoBackupPath}) から手動で復元してください。";
                return new(
                    false,
                    $"復元の適用中にエラーが発生しました: {exception.Message}\r\n{rollbackNote}",
                    DetailPath: autoBackupPath);
            }
        }
        finally
        {
            Volatile.Write(ref _activeOperation, 0);
        }
    }

    private async ValueTask<NovaBackupBundle> CaptureCurrentBundleAsync(CancellationToken cancellationToken)
    {
        var settings = _settingsStore.Load();
        var ruleSnapshot = await _applicationState.RecordingRuleRepository
            .GetSnapshotAsync(cancellationToken)
            .ConfigureAwait(false);
        var rules = ruleSnapshot.IsAvailable && ruleSnapshot.Rules is { } loadedRules
            ? loadedRules
            : new RecordingRuleSet([]);

        PublishingSettingsSnapshot publishing;
        if (_publishingSettings is not null)
        {
            publishing = _publishingSettings.Saved;
        }
        else if (_publishingStore is not null)
        {
            try
            {
                publishing = await _publishingStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                publishing = PublishingSettingsSnapshot.Default;
            }
        }
        else
        {
            publishing = PublishingSettingsSnapshot.Default;
        }

        var publishingPresets = _publishingPresetStore?.Load() ?? Array.Empty<PublishingPreset>();

        var manifest = new NovaBackupManifest(
            NovaBackupArchive.CurrentFormatVersion,
            NovaReleaseUpdateChecker.GetCurrentVersion().ToTagString(),
            DateTimeOffset.UtcNow,
            NovaBackupArchive.SupportedDataEntries);

        return new NovaBackupBundle(
            manifest,
            settings,
            _applicationState.YellowPages.Definitions,
            _applicationState.Favorites.Snapshot,
            _applicationState.NgChannels.Snapshot,
            _applicationState.ChannelFilters.Snapshot,
            rules,
            _applicationState.Notifications.Current,
            _applicationState.Playback.Preferences,
            _applicationState.Connection.Saved,
            publishing,
            _windowStateStore.Current.Normalized(),
            Array.Empty<string>(),
            publishingPresets);
    }

    private async ValueTask<GenesisRecordingRuleRepositorySnapshot?> ApplyBundleAsync(
        NovaBackupBundle bundle,
        CancellationToken cancellationToken)
    {
        await _settingsStore.SaveAsync(bundle.Settings).ConfigureAwait(false);
        _applyRestoredTheme(
            PeerCast.Nova.Foundation.Configuration.NovaThemeModeParser.Parse(bundle.Settings.ThemeMode));

        if (!_applicationState.YellowPages.ReplaceAll(bundle.YellowPages))
        {
            throw new IOException("Yellow Page 設定の保存に失敗しました。");
        }

        if (!_applicationState.Favorites.ReplaceAll(bundle.Favorites))
        {
            throw new IOException("お気に入りチャンネルの保存に失敗しました。");
        }

        if (!_applicationState.NgChannels.ReplaceAll(bundle.NgChannels))
        {
            throw new IOException("NG チャンネルの保存に失敗しました。");
        }

        if (!_applicationState.ChannelFilters.ReplaceAll(bundle.ChannelFilters))
        {
            throw new IOException("フィルタ設定の保存に失敗しました。");
        }

        if (_applicationState.Notifications.Replace(bundle.Notifications) ==
            GenesisChannelNotificationSettingsMutationResult.PersistenceFailed)
        {
            throw new IOException("通知設定の保存に失敗しました。");
        }

        if (_applicationState.Playback.Restore(bundle.Playback) ==
            GenesisGuiNextPlaybackSettingsUpdateResult.PersistenceFailed)
        {
            throw new IOException("再生設定の保存に失敗しました。");
        }

        await _applicationState.Connection.RestoreFromBackupAsync(bundle.Connection, cancellationToken)
            .ConfigureAwait(false);

        var ruleWrite = await _applicationState.RecordingRuleRepository
            .ForceReplaceAsync(bundle.RecordingRules, cancellationToken)
            .ConfigureAwait(false);
        if (!ruleWrite.Succeeded &&
            ruleWrite.FailureKind != GenesisRecordingRuleRepositoryFailureKind.NoPath)
        {
            throw new IOException("録画ルールの保存に失敗しました。");
        }

        if (_publishingStore is not null)
        {
            await _publishingStore.SaveAsync(bundle.Publishing, cancellationToken).ConfigureAwait(false);
        }

        if (_publishingSettings is not null)
        {
            await _publishingSettings.LoadAsync(cancellationToken).ConfigureAwait(false);
        }

        _publishingPresetStore?.SaveAll(bundle.ResolvedPublishingPresets);

        _windowStateStore.Update(_ => bundle.EmbeddedPlayerWindow);
        _recordingOutputSettings?.ReloadFromStore();

        return ruleWrite.Snapshot;
    }

    private async ValueTask<bool> TryRollbackAsync(NovaBackupBundle previousBundle, string autoBackupPath)
    {
        try
        {
            var rollbackBundle = File.Exists(autoBackupPath)
                ? await NovaBackupArchive.ReadAndValidateAsync(autoBackupPath, CancellationToken.None)
                    .ConfigureAwait(false)
                : previousBundle;
            _ = await ApplyBundleAsync(rollbackBundle, CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception)
        {
            _logger.Log(LogLevel.Warning, "Backup restore rollback failed.", exception);
            return false;
        }
    }

    private System.Collections.ObjectModel.ReadOnlyCollection<string> ResolveRestartRequiredItems(
        NovaBackupBundle previousBundle,
        NovaBackupBundle targetBundle)
    {
        var items = new List<string>();
        if (!string.Equals(previousBundle.Settings.NodeName, targetBundle.Settings.NodeName, StringComparison.Ordinal) ||
            previousBundle.Settings.ListenPort != targetBundle.Settings.ListenPort ||
            previousBundle.Settings.AutoPortMapping != targetBundle.Settings.AutoPortMapping)
        {
            items.Add("ネットワーク基本設定");
        }

        if (_applicationState.Connection.HasPendingRestart)
        {
            items.Add("接続 / 帯域 / リレー数");
        }

        return Array.AsReadOnly(items.ToArray());
    }

    private string CreateAutoBackupFilePath(string prefix = "auto-before-restore")
    {
        var timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var path = Path.Combine(_autoBackupDirectory, $"{prefix}-{timestamp}.zip");
        if (!File.Exists(path))
        {
            return path;
        }

        return Path.Combine(_autoBackupDirectory, $"{prefix}-{timestamp}-{Guid.NewGuid():N}.zip");
    }

    private static string FormatExportSuccessMessage(string fullPath, NovaBackupSummary summary) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"バックアップを保存しました: {fullPath}\r\n" +
            $"内容: YP {summary.YellowPageCount}件 / お気に入り {summary.FavoriteCount}件 / NG {summary.NgChannelCount}件 / " +
            $"フィルタ {summary.ChannelFilterCount}件 / 録画ルール {summary.RecordingRuleCount}件 / チャンネル別音量 {summary.RememberedChannelVolumeCount}件 / 配信プリセット {summary.PublishingPresetCount}件");

    private static string FormatRestoreSuccessMessage(
        string autoBackupPath,
        NovaBackupSummary summary,
        System.Collections.ObjectModel.ReadOnlyCollection<string> restartItems,
        IReadOnlyList<string> warnings)
    {
        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $"バックアップから復元しました（お気に入り {summary.FavoriteCount}件 / NG {summary.NgChannelCount}件 / フィルタ {summary.ChannelFilterCount}件 / YP {summary.YellowPageCount}件 / 録画ルール {summary.RecordingRuleCount}件 / チャンネル別音量 {summary.RememberedChannelVolumeCount}件 / 配信プリセット {summary.PublishingPresetCount}件）。");
        builder.Append(CultureInfo.InvariantCulture, $"\r\n直前の設定を自動退避しました: {autoBackupPath}");
        if (restartItems.Count > 0)
        {
            builder.Append(CultureInfo.InvariantCulture, $"\r\n再起動後に反映される項目: {string.Join("・", restartItems)}（必要に応じてアプリを再起動してください）");
        }

        if (warnings.Count > 0)
        {
            builder.Append(CultureInfo.InvariantCulture, $"\r\n注意: {string.Join(" / ", warnings)}");
        }

        return builder.ToString();
    }
}
