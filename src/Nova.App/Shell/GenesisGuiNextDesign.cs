using PeerCast.Nova.Foundation.Configuration;
using PeerCast.Nova.Windows;

namespace PeerCast.Nova.App;

// COLORREF (BGR), shared by the Phase 1 Win32 surfaces.
internal static class GenesisGuiNextDesign
{
    private static readonly object Gate = new();
    private static NovaThemeMode _mode = NovaThemeMode.Dark;
    private static GenesisGuiNextEffectiveTheme _effectiveTheme = GenesisGuiNextEffectiveTheme.Dark;
    private static GenesisGuiNextThemePalette _palette = GenesisGuiNextThemePalette.Dark;

    internal static event Action? ThemeChanged;

    internal static NovaThemeMode CurrentMode
    {
        get { lock (Gate) { return _mode; } }
    }

    internal static GenesisGuiNextEffectiveTheme EffectiveTheme
    {
        get { lock (Gate) { return _effectiveTheme; } }
    }

    internal static bool IsLightTheme
    {
        get { lock (Gate) { return _effectiveTheme == GenesisGuiNextEffectiveTheme.Light; } }
    }

    internal static GenesisGuiNextThemePalette Current
    {
        get { lock (Gate) { return _palette; } }
    }

    internal static void SetThemeMode(NovaThemeMode mode, Func<bool?>? readSystemUsesLightTheme = null)
    {
        var effective = GenesisGuiNextTheme.ResolveEffectiveTheme(mode, readSystemUsesLightTheme);
        var changed = false;
        lock (Gate)
        {
            if (_mode != mode || _effectiveTheme != effective)
            {
                _mode = mode;
                _effectiveTheme = effective;
                _palette = GenesisGuiNextTheme.PaletteFor(effective);
                changed = true;
            }
        }

        if (changed)
        {
            ThemeChanged?.Invoke();
        }
    }

    internal static void RefreshSystemTheme(Func<bool?>? readSystemUsesLightTheme = null)
    {
        NovaThemeMode mode;
        lock (Gate)
        {
            mode = _mode;
        }

        if (mode == NovaThemeMode.System)
        {
            SetThemeMode(mode, readSystemUsesLightTheme);
        }
    }

    internal static int Background => Current.Background;
    internal static int Sidebar => Current.Sidebar;
    internal static int Panel => Current.Panel;
    internal static int Input => Current.Input;
    internal static int List => Current.List;
    internal static int Header => Current.Header;
    internal static int Border => Current.Border;
    internal static int Separator => Current.Separator;
    internal static int Selected => Current.Selected;
    internal static int Hover => Current.Hover;
    internal static int Accent => Current.Accent;
    internal static int Text => Current.Text;
    internal static int SecondaryText => Current.SecondaryText;
    internal static int DisabledText => Current.DisabledText;
    internal static int PrimaryButton => Current.PrimaryButton;
    internal static int PrimaryButtonText => Current.PrimaryButtonText;
    internal static int Success => Current.Success;
    internal static int Recording => Current.Recording;
    internal static int Warning => Current.Warning;
    internal static int Special => Current.Special;
    internal static int RelayFull => Current.RelayFull;
    internal static int RelaySelf => Current.RelaySelf;
    internal static int LogError => Current.LogError;
    internal static int LogWarning => Current.LogWarning;
    internal static int LogInfo => Current.LogInfo;
    internal static int WindowBackgroundFallback => Current.WindowBackgroundFallback;

    internal const int BodyFontHeight = 14;
    internal const int RowImageHeight = 26;
    internal const int CardTitleFontHeight = 20;

    internal static (int Background, int Border, int Text) CardButtonColors(
        bool play, bool recording, bool disabled, bool hot, bool pressed) => disabled
        ? (Panel, Separator, DisabledText)
        : IsLightTheme && play && !hot && !pressed
            ? (PrimaryButton, Accent, PrimaryButtonText)
            : (pressed ? Selected : hot ? Hover : play ? Selected : Input,
                recording ? Recording : play ? Accent : Border, Text);

    internal static (int Background, int Border, int Text) TopButtonColors(
        bool primary, bool disabled, bool hot, bool pressed, bool focused) => disabled
        ? (Panel, Separator, DisabledText)
        : (pressed ? Selected : hot ? Hover : primary ? PrimaryButton : Input,
            hot || focused || pressed ? Accent : (IsLightTheme && primary ? Accent : Border),
            IsLightTheme && primary && !hot && !pressed ? PrimaryButtonText : Text);

    internal static (int Background, int Border, int Text) RecordingButtonColors(
        bool selected, bool disabled, bool hot, bool pressed, bool focused) => disabled
        ? (Panel, Separator, DisabledText)
        : (pressed || selected ? Selected : hot ? Hover : Input,
            selected || hot || focused || pressed ? Accent : Border, Text);

    internal static int RecordingStatusColor(bool failed, bool active, bool transitioning) =>
        failed ? Warning : active || transitioning ? Recording : SecondaryText;

    internal static (int Background, int Border, int Text) PublishingButtonColors(
        bool start, bool interrupt, bool disabled, bool hot, bool pressed, bool focused)
    {
        if (IsLightTheme && start && !disabled && !hot && !pressed)
        {
            return (PrimaryButton, Accent, PrimaryButtonText);
        }

        var colors = TopButtonColors(start, disabled, hot, pressed, focused);
        return (start && !disabled && !hot && !pressed ? Selected : colors.Background,
            start && !disabled ? Accent : interrupt && !disabled && !hot && !pressed && !focused ? Warning : colors.Border, colors.Text);
    }

    internal static int PublishingStatusColor(NovaObsPublishingTone tone) => tone switch
    {
        NovaObsPublishingTone.Active => Success,
        NovaObsPublishingTone.Warning => Warning,
        NovaObsPublishingTone.Special => Special,
        _ => SecondaryText,
    };

    internal static int RowBackground(bool selected, bool hot) => selected ? Selected : hot ? Hover : List;
    internal static int NavigationBackground(bool selected, bool hot) => selected ? Selected : hot ? Hover : Sidebar;
}
