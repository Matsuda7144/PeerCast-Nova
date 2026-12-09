using PeerCast.Nova.Foundation.Logging;

namespace PeerCast.Nova.App;

internal enum GenesisChannelNotificationSettingsMutationResult
{
    Changed,
    Unchanged,
    PersistenceFailed,
}

internal enum GenesisChannelNotificationSettingsTestSoundResult
{
    Played,
    Failed,
}

/// <summary>
/// Mutable, thread-safe notification settings shared by Settings UI and channel
/// notification dispatch. Test sound is an explicit action and therefore plays
/// regardless of the current automatic-sound preference.
/// </summary>
internal sealed class GenesisChannelNotificationSettings
{
    private readonly object _sync = new();
    private readonly IGenesisSystemNotificationSoundPlayer _soundPlayer;
    private GenesisChannelNotificationPreferences _preferences;
    private Func<GenesisChannelNotificationPreferences, bool>? _persist;
    private Action<GenesisChannelNotificationSettingsMutationResult>? _feedback;
    private Action<GenesisChannelNotificationSettingsTestSoundResult>? _testSoundFeedback;

    public GenesisChannelNotificationSettings(
        GenesisChannelNotificationPreferences preferences,
        IGenesisSystemNotificationSoundPlayer soundPlayer)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(soundPlayer);
        _preferences = preferences;
        _soundPlayer = soundPlayer;
    }

    public GenesisChannelNotificationPreferences Current
    {
        get
        {
            lock (_sync)
            {
                return _preferences;
            }
        }
    }

    public GenesisChannelNotificationSettingsMutationResult SetNotifyNewChannels(
        bool value) =>
        Update(current => current with { NotifyNewChannels = value });

    public GenesisChannelNotificationSettingsMutationResult SetNotifyFavoriteChannels(
        bool value) =>
        Update(current => current with { NotifyFavoriteChannels = value });

    public GenesisChannelNotificationSettingsMutationResult SetPlaySound(bool value) =>
        Update(current => current with { PlaySound = value });

    public GenesisChannelNotificationSettingsMutationResult SetCustomSoundFilePath(
        string? value)
    {
        var normalized = GenesisNotificationSoundPath.Normalize(value);
        return Update(current => current with { CustomSoundFilePath = normalized });
    }

    internal GenesisChannelNotificationSettingsMutationResult Replace(
        GenesisChannelNotificationPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return Update(_ => preferences);
    }

    public async ValueTask TestSoundAsync(CancellationToken cancellationToken = default) =>
        _ = await TestSoundWithResultAsync(cancellationToken).ConfigureAwait(false);

    internal async ValueTask<GenesisChannelNotificationSettingsTestSoundResult> TestSoundWithResultAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var customSoundFilePath = Current.CustomSoundFilePath;
        GenesisChannelNotificationSettingsTestSoundResult result;
        try
        {
            await _soundPlayer.PlayAsync(customSoundFilePath, cancellationToken)
                .ConfigureAwait(false);
            result = GenesisChannelNotificationSettingsTestSoundResult.Played;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Test sound playback failed.", exception);
            result = GenesisChannelNotificationSettingsTestSoundResult.Failed;
        }

        PublishTestSoundFeedback(result);
        return result;
    }

    internal void BindPersistence(
        Func<GenesisChannelNotificationPreferences, bool> persist)
    {
        ArgumentNullException.ThrowIfNull(persist);
        lock (_sync)
        {
            _persist = persist;
        }
    }

    internal void BindFeedback(
        Action<GenesisChannelNotificationSettingsMutationResult> feedback)
    {
        ArgumentNullException.ThrowIfNull(feedback);
        lock (_sync)
        {
            _feedback = feedback;
        }
    }

    internal void BindTestSoundFeedback(
        Action<GenesisChannelNotificationSettingsTestSoundResult> feedback)
    {
        ArgumentNullException.ThrowIfNull(feedback);
        lock (_sync)
        {
            _testSoundFeedback = feedback;
        }
    }

    private GenesisChannelNotificationSettingsMutationResult Update(
        Func<GenesisChannelNotificationPreferences, GenesisChannelNotificationPreferences>
            update)
    {
        ArgumentNullException.ThrowIfNull(update);
        GenesisChannelNotificationSettingsMutationResult result;
        Action<GenesisChannelNotificationSettingsMutationResult>? feedback;
        lock (_sync)
        {
            var next = update(_preferences);
            if (Equals(next, _preferences))
            {
                result = GenesisChannelNotificationSettingsMutationResult.Unchanged;
            }
            else if (!TryPersist(next))
            {
                result = GenesisChannelNotificationSettingsMutationResult.PersistenceFailed;
            }
            else
            {
                _preferences = next;
                result = GenesisChannelNotificationSettingsMutationResult.Changed;
            }

            feedback = _feedback;
        }

        if (feedback is not null)
        {
            try
            {
                feedback(result);
            }
            catch (Exception exception)
            {
                // Feedback is auxiliary presentation and cannot replace the
                // already-completed notification-settings mutation result.
                FileNovaLogger.Default.Log(LogLevel.Warning, "Notification settings feedback callback failed.", exception);
            }
        }

        return result;
    }

    private void PublishTestSoundFeedback(
        GenesisChannelNotificationSettingsTestSoundResult result)
    {
        Action<GenesisChannelNotificationSettingsTestSoundResult>? feedback;
        lock (_sync)
        {
            feedback = _testSoundFeedback;
        }

        if (feedback is null)
        {
            return;
        }

        try
        {
            feedback(result);
        }
        catch (Exception exception)
        {
            // Test-sound feedback is auxiliary presentation and cannot replace the
            // already-completed sound action result.
            FileNovaLogger.Default.Log(LogLevel.Warning, "Notification test-sound feedback callback failed.", exception);
        }
    }

    private bool TryPersist(GenesisChannelNotificationPreferences next)
    {
        if (_persist is null)
        {
            return true;
        }

        try
        {
            return _persist(next);
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to persist notification preferences.", exception);
            return false;
        }
    }
}
