using PeerCast.Nova.Foundation.Configuration;

namespace PeerCast.Nova.App;

internal sealed class GenesisAppearanceSettings
{
    internal const string NextStartNotice = "画面のデザインを選択します。保存すると再起動なしで切り替わります。";
    private readonly NovaSettingsStore _store;
    private readonly object _gate = new();
    private Task _pendingSave = Task.CompletedTask;
    private volatile NovaGuiMode _currentRuntimeMode;
    private NovaGuiMode _configuredMode = NovaGuiMode.Modern;
    private string? _error;

    internal event Action<NovaGuiMode>? ModeSwitchRequested;

    internal GenesisAppearanceSettings(NovaSettingsStore store)
    {
        _store = store;
        try
        {
            _configuredMode = Normalize(store.Load().GuiMode);
        }
        catch (Exception exception) when (IsSettingsFailure(exception))
        {
            _configuredMode = NovaGuiMode.Modern;
            _error = "設定を読み込めませんでした。今回はモダン表示を使用します。設定ファイルを確認してください。";
        }
        _currentRuntimeMode = _configuredMode;
    }

    internal NovaGuiMode CurrentRuntimeMode => _currentRuntimeMode;
    internal NovaGuiMode ConfiguredMode
    {
        get { lock (_gate) return _configuredMode; }
    }
    internal string? Error
    {
        get { lock (_gate) return _error; }
    }
    internal bool HasLiveSwitchHandler => ModeSwitchRequested is not null;
    internal static NovaGuiMode Normalize(NovaGuiMode mode) =>
        mode == NovaGuiMode.Classic ? NovaGuiMode.Classic : NovaGuiMode.Modern;

    internal void ApplyPendingRuntimeMode() => _currentRuntimeMode = ConfiguredMode;

    internal void ReloadConfiguredModeFromStore()
    {
        try
        {
            var mode = Normalize(_store.Load().GuiMode);
            lock (_gate)
            {
                _configuredMode = mode;
                _error = null;
            }
        }
        catch (Exception exception) when (IsSettingsFailure(exception))
        {
            lock (_gate)
            {
                _error = "設定を読み込めませんでした。設定ファイルを確認してください。";
            }
        }
    }

    // 同期 API は従来ウィンドウ・テスト向けの互換ラッパー。UI スレッドからは SaveAsync を使う。
    internal bool Save(NovaGuiMode mode) => SaveAsync(mode).GetAwaiter().GetResult();

    /// <summary>
    /// 表示モードを永続化する。成功時のみ構成値を更新し、必要ならモード切替を要求する。
    /// <see cref="ModeSwitchRequested"/> の購読側はスレッド非依存であること（任意スレッドから通知される）。
    /// </summary>
    internal Task<bool> SaveAsync(NovaGuiMode mode)
    {
        if (!Enum.IsDefined(mode)) return Task.FromResult(false);
        lock (_gate)
        {
            var pending = PersistAfterAsync(_pendingSave, mode);
            _pendingSave = pending;
            return pending;
        }
    }

    private async Task<bool> PersistAfterAsync(Task previous, NovaGuiMode mode)
    {
        try
        {
            await previous.ConfigureAwait(false);
        }
        catch
        {
            // 先行保存の例外で後続の直列保存を止めない。
        }

        try
        {
            await _store.UpdateAsync(current => current with { GuiMode = mode }).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsSettingsFailure(exception))
        {
            lock (_gate)
            {
                _error = "設定を保存できませんでした。表示モードの設定は変更されていません。";
            }
            return false;
        }

        lock (_gate)
        {
            _configuredMode = mode;
            _error = null;
        }

        if (mode != CurrentRuntimeMode)
        {
            ModeSwitchRequested?.Invoke(mode);
        }

        return true;
    }

    private static bool IsSettingsFailure(Exception exception) =>
        exception is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or
            NotSupportedException or ArgumentException;
}
