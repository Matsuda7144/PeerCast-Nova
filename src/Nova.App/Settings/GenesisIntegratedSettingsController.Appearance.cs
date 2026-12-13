using PeerCast.Nova.Foundation.Configuration;
using PeerCast.Nova.Foundation.Logging;
using PeerCast.Nova.Foundation.Threading;
using static PeerCast.Nova.App.GenesisGuiNextAppShellBridge;
using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

internal sealed partial class GenesisIntegratedSettingsController
{
    private nint _appearanceCategory;
    private nint _themeDarkChoice;
    private nint _themeLightChoice;
    private nint _themeSystemChoice;
    private nint _appearanceStatus;
    private bool _appearanceError;
    private string _appearanceStatusText = string.Empty;

    private bool AppearanceCategory => _settingsCategory == GenesisIntegratedSettingsCategory.Appearance;

    private nint[] AppearanceButtons =>
    [
        _appearanceCategory,
        _themeDarkChoice,
        _themeLightChoice,
        _themeSystemChoice,
    ];

    private nint[] AppearanceTexts => _settingsPane == 0 ? [] : [_appearanceStatus];

    private void CreateAppearanceSettingsControls(nint instance)
    {
        nint Button(string text, int id) => _host.CreateOwnerDrawButton(text, _settingsPane, id, 0, instance);
        _appearanceCategory = Button("外観", AppearanceCategoryId);
        _themeDarkChoice = Button("ダーク（既定）", ThemeDarkChoiceId);
        _themeLightChoice = Button("ライト", ThemeLightChoiceId);
        _themeSystemChoice = Button("システム設定に追従", ThemeSystemChoiceId);
        _appearanceStatus = CreateWindowExW(
            0,
            "STATIC",
            string.Empty,
            WindowStyleChild | WindowStyleVisible,
            0,
            0,
            1,
            1,
            _settingsPane,
            0,
            instance,
            0);
    }

    private nint ResolveAppearanceInitialFocus() => GenesisGuiNextDesign.CurrentMode switch
    {
        NovaThemeMode.Light => _themeLightChoice,
        NovaThemeMode.System => _themeSystemChoice,
        _ => _themeDarkChoice,
    };

    private void ShowAppearanceSettingsCategory()
    {
        var visible = AppearanceCategory;
        void Show(nint control, bool show) => _ = ShowWindow(control, show ? ShowWindowShowNoActivate : ShowWindowHide);
        Show(_themeDarkChoice, visible);
        Show(_themeLightChoice, visible);
        Show(_themeSystemChoice, visible);
        Show(_appearanceStatus, visible);
    }

    private void PlaceAppearanceSettingsCategory(GenesisGuiNextSettingsLayout layout)
    {
        void MoveControl(nint control, GenesisGuiNextAppShellPlacement.WindowRectangle b) =>
            _ = MoveWindow(control, _host.Scale(b.Left), _host.Scale(b.Top), _host.Scale(b.Width), _host.Scale(b.Height), true);

        MoveControl(_appearanceCategory, GenesisGuiNextSettingsLayout.AppearanceTab);
        if (!AppearanceCategory)
        {
            return;
        }

        MoveControl(_generalNotice, layout.AppearanceNotice);
        MoveControl(_themeDarkChoice, GenesisGuiNextSettingsLayout.ThemeDarkChoice);
        MoveControl(_themeLightChoice, GenesisGuiNextSettingsLayout.ThemeLightChoice);
        MoveControl(_themeSystemChoice, GenesisGuiNextSettingsLayout.ThemeSystemChoice);
        MoveControl(_appearanceStatus, layout.AppearanceStatus);
    }

    private bool ProcessAppearanceSettingsCommand(int id, nint control)
    {
        if (id == AppearanceCategoryId && control == _appearanceCategory)
        {
            SelectSettingsCategory(GenesisIntegratedSettingsCategory.Appearance);
            return true;
        }

        if (!AppearanceCategory)
        {
            return false;
        }

        if (id == ThemeDarkChoiceId && control == _themeDarkChoice)
        {
            SelectThemeMode(NovaThemeMode.Dark);
            return true;
        }

        if (id == ThemeLightChoiceId && control == _themeLightChoice)
        {
            SelectThemeMode(NovaThemeMode.Light);
            return true;
        }

        if (id == ThemeSystemChoiceId && control == _themeSystemChoice)
        {
            SelectThemeMode(NovaThemeMode.System);
            return true;
        }

        return false;
    }

    private void RefreshAppearanceSettings()
    {
        _ = SetWindowTextW(_generalTitle, "外観設定");
        _ = SetWindowTextW(_generalNotice, "ウィンドウや一覧のカラーテーマを選択します。変更は再起動せずに即座に反映され、自動で保存されます。");
        _ = SetWindowTextW(
            _appearanceStatus,
            string.IsNullOrEmpty(_appearanceStatusText)
                ? FormatCurrentThemeStatus(saved: false)
                : _appearanceStatusText);
    }

    private static string FormatCurrentThemeStatus(bool saved)
    {
        var mode = GenesisGuiNextDesign.CurrentMode;
        var effective = GenesisGuiNextDesign.EffectiveTheme == GenesisGuiNextEffectiveTheme.Light ? "ライト" : "ダーク";
        var modeText = mode switch
        {
            NovaThemeMode.Light => "ライト",
            NovaThemeMode.System => $"システム設定に追従（現在: {effective}）",
            _ => "ダーク（既定）",
        };
        return saved
            ? $"現在のテーマ: {modeText}（設定を保存しました）"
            : $"現在のテーマ: {modeText}";
    }

    private void SelectThemeMode(NovaThemeMode mode)
    {
        GenesisGuiNextDesign.SetThemeMode(mode);
        _appearanceError = false;
        _appearanceStatusText = "テーマを適用し、設定を保存しています…";
        Refresh();

        var serialized = NovaThemeModeParser.ToSerializedValue(mode);
        BackgroundTaskRunner.Run(async () =>
        {
            string? errorMessage = null;
            try
            {
                await NovaSettingsStore.CreateDefault()
                    .UpdateAsync(options => options with { ThemeMode = serialized })
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "Failed to persist theme mode setting.", exception);
                errorMessage = $"テーマは適用されましたが、設定ファイルの保存に失敗しました: {exception.Message}";
            }

            _host.EnqueueUiAction(() =>
            {
                if (_settingsPane == 0)
                {
                    return;
                }

                if (errorMessage is not null)
                {
                    _appearanceError = true;
                    _appearanceStatusText = errorMessage;
                }
                else
                {
                    _appearanceError = false;
                    _appearanceStatusText = FormatCurrentThemeStatus(saved: true);
                }

                if (AppearanceCategory)
                {
                    Refresh();
                }
            });
        }, "Settings.SaveThemeMode");
    }
}
