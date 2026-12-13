namespace PeerCast.Nova.Windows;

/// <summary>内蔵プレイヤー BBS パネル・スレッドバー・入力欄のテーマ配色パレット（Win32 COLORREF: 0x00BBGGRR）。</summary>
internal readonly record struct LibMpvPlaybackBbsThemePalette(
    int Background,
    int Border,
    int Separator,
    int HeaderName,
    int HeaderMeta,
    int Body,
    int HoverHeader,
    int PreviewBackground,
    int PreviewBorder,
    int ScrollbarTrack,
    int ScrollbarThumb,
    int BarPanel,
    int BarInput,
    int BarBorder,
    int BarSeparator,
    int BarSelected,
    int BarHover,
    int BarAccent,
    int BarText,
    int BarSecondaryText)
{
    internal static LibMpvPlaybackBbsThemePalette Dark { get; } = new(
        Background: 0x002B1D0B,
        Border: 0x006D4920,
        Separator: 0x00463016,
        HeaderName: 0x00FFBF00,
        HeaderMeta: 0x00CBB69A,
        Body: 0x00FFF7EC,
        HoverHeader: 0x003D2A13,
        PreviewBackground: 0x001E1408,
        PreviewBorder: 0x0000BFFF,
        ScrollbarTrack: 0x00382613,
        ScrollbarThumb: 0x00664D2E,
        BarPanel: 0x0033230D,
        BarInput: 0x00422B10,
        BarBorder: 0x006D4920,
        BarSeparator: 0x00463016,
        BarSelected: 0x00C65B08,
        BarHover: 0x005B3512,
        BarAccent: 0x00FFBF00,
        BarText: 0x00FFF7EC,
        BarSecondaryText: 0x00CBB69A);

    internal static LibMpvPlaybackBbsThemePalette Light { get; } = new(
        Background: 0x00FFFFFF,
        Border: 0x00D8CABC,
        Separator: 0x00EEE5DC,
        HeaderName: 0x00CE630B,
        HeaderMeta: 0x006B5947,
        Body: 0x00302214,
        HoverHeader: 0x00FCF3EA,
        PreviewBackground: 0x00FBF8F5,
        PreviewBorder: 0x00CE630B,
        ScrollbarTrack: 0x00F2ECE6,
        ScrollbarThumb: 0x00C6B4A2,
        BarPanel: 0x00FBF8F5,
        BarInput: 0x00FFFFFF,
        BarBorder: 0x00D8CABC,
        BarSeparator: 0x00EEE5DC,
        BarSelected: 0x00FFEAD8,
        BarHover: 0x00FCF3EA,
        BarAccent: 0x00CE630B,
        BarText: 0x00302214,
        BarSecondaryText: 0x006B5947);

    internal static LibMpvPlaybackBbsThemePalette For(bool isLightTheme) => isLightTheme ? Light : Dark;
}
