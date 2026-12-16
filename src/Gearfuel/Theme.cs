using Microsoft.Win32;

namespace Gearfuel;

enum Tone { Normal, Charging, Low, NearlyEmpty, Unreachable }

/// <summary>Colors that match the taskbar's light or dark theme, read fresh on each use.</summary>
static class Theme
{
    /// <summary>The color of rings for devices that are neither low nor charging, as chosen in the menu.</summary>
    public static RingColor RingColor { get; set; }

    public static bool IsLight => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is 1;

    public static Color For(Tone tone) => (tone, IsLight) switch
    {
        (Tone.Charging, true) => Color.FromArgb(0x10, 0x7C, 0x10),
        (Tone.Charging, false) => Color.FromArgb(0x6C, 0xCB, 0x5F),
        // Windows' own red for critical; orange in between, with red a little deeper on dark to stay apart from it.
        (Tone.Low, true) => Color.FromArgb(0xB8, 0x55, 0x00),
        (Tone.Low, false) => Color.FromArgb(0xFF, 0xA0, 0x3C),
        (Tone.NearlyEmpty, true) => Color.FromArgb(0xC4, 0x2B, 0x1C),
        (Tone.NearlyEmpty, false) => Color.FromArgb(0xFF, 0x5A, 0x50),
        (Tone.Unreachable, _) => Color.Gray,
        _ => RingColor switch
        {
            RingColor.Accent when Accent() is { } accent => accent,
            RingColor.Blue => IsLight ? Color.FromArgb(0x00, 0x5F, 0xB8) : Color.FromArgb(0x60, 0xCD, 0xFF),
            RingColor.Purple => IsLight ? Color.FromArgb(0x6B, 0x3F, 0xC4) : Color.FromArgb(0xC4, 0xA3, 0xFF),
            RingColor.Pink => IsLight ? Color.FromArgb(0xB4, 0x00, 0x9E) : Color.FromArgb(0xFF, 0x8A, 0xD8),
            _ => Text,
        },
    };

    // Windows keeps a palette of shades of the accent color: lightest first, the accent itself in the middle.
    // Like Windows, this uses a lighter shade on dark surfaces and a darker one on light surfaces.
    static Color? Accent()
    {
        if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette", null)
            is not byte[] { Length: >= 32 } palette) return null;
        Color Shade(int index) => Color.FromArgb(palette[4 * index], palette[4 * index + 1], palette[4 * index + 2]);
        return StandsApart(Shade(3)) ? Shade(IsLight ? 4 : 1) : null;
    }

    /// <summary>
    /// Whether a color can't be mistaken for nearly empty (red), running low (orange, or yellow, Windows' own color for
    /// a warning on dark), charging (green) or unreachable (gray): blue to pink.
    /// </summary>
    internal static bool StandsApart(Color color) =>
        color.GetSaturation() >= 0.25f && color.GetHue() is > 175 and < 330;

    /// <summary>
    /// Windows' high contrast mode: the card and menu take every color from its theme, nothing is see-through, and boxes
    /// are outlined, as Windows asks of apps.
    /// </summary>
    public static bool HighContrast => SystemInformation.HighContrast;

    public static Color Text => HighContrast ? SystemColors.WindowText : IsLight ? Color.FromArgb(0x1A, 0x1A, 0x1A) : Color.White;
    public static Color SecondaryText => HighContrast ? SystemColors.WindowText : IsLight ? Color.FromArgb(0x5F, 0x5F, 0x5F) : Color.FromArgb(0xA6, 0xA6, 0xA6);
    // The menu's colors, from the taskbar's own menus: measured on each Windows, except Windows 11's hover, which is
    // its design's: white at 6% on dark, black at 3.5% on light.
    public static Color Background => (Windows11, IsLight) switch
    {
        _ when HighContrast => SystemColors.Menu,
        (true, true) => Color.FromArgb(0xF9, 0xF9, 0xF9),
        (true, false) => Color.FromArgb(0x2C, 0x2C, 0x2C),
        (false, true) => Color.FromArgb(0xF2, 0xF2, 0xF2),
        (false, false) => Color.FromArgb(0x2B, 0x2B, 0x2B),
    };
    public static Color Hover => (Windows11, IsLight) switch
    {
        _ when HighContrast => SystemColors.Highlight,
        (true, true) => Color.FromArgb(0xF0, 0xF0, 0xF0),
        (true, false) => Color.FromArgb(0x39, 0x39, 0x39),
        (false, true) => Color.FromArgb(0xDA, 0xDA, 0xDA),
        (false, false) => Color.FromArgb(0x41, 0x41, 0x41),
    };
    /// <summary>Text on a menu item under the pointer.</summary>
    public static Color HoverText => HighContrast ? SystemColors.HighlightText : Text;
    public static Color Separator => (Windows11, IsLight) switch
    {
        _ when HighContrast => SystemColors.GrayText,
        (true, true) => Color.FromArgb(0xEA, 0xEA, 0xEA),
        (true, false) => Color.FromArgb(0x3D, 0x3D, 0x3D),
        (false, true) => Color.FromArgb(0xC4, 0xC4, 0xC4),
        (false, false) => Color.FromArgb(0x4F, 0x4F, 0x4F),
    };

    /// <summary>Windows 11 rounds its popups and puts their content on cards; Windows 10 on square boxes.</summary>
    public static readonly bool Windows11 = Environment.OSVersion.Version.Build >= 22000;

    /// <summary>
    /// The card's background while transparency effects are off: Windows 11's flyout color, or Windows 10's Action
    /// Center's. While they're on, Windows' blur shows there instead, tinted with this on Windows 10.
    /// </summary>
    public static Color Card => (Windows11, IsLight) switch
    {
        _ when HighContrast => SystemColors.Window,
        (true, true) => Color.FromArgb(0xF9, 0xF9, 0xF9),
        (true, false) => Color.FromArgb(0x2C, 0x2C, 0x2C),
        (false, true) => Color.FromArgb(0xDA, 0xDA, 0xDA),
        (false, false) => Color.FromArgb(0x1F, 0x1F, 0x1F),
    };

    /// <summary>
    /// A device's box, over the card's background: on Windows 11 a card, a little white, in Windows' own card colors; on
    /// Windows 10 a notification's box in Action Center, mostly solid, measured from Action Center's own.
    /// </summary>
    public static Color TileOverlay => (Windows11, IsLight) switch
    {
        _ when HighContrast => SystemColors.Window,
        (true, true) => Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF),
        (true, false) => Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF),
        (false, true) => Color.FromArgb(0xCC, 0xF2, 0xF2, 0xF2),
        (false, false) => Color.FromArgb(0xCC, 0x2C, 0x2C, 0x2C),
    };

    /// <summary>A device's box under the pointer, which opens its chart on a click: Windows 11's color for a control
    /// under the pointer; on Windows 10, a notification's box a shade lighter or darker.</summary>
    public static Color TileHoverOverlay => (Windows11, IsLight) switch
    {
        _ when HighContrast => SystemColors.Window,
        (true, true) => Color.FromArgb(0x80, 0xF9, 0xF9, 0xF9),
        (true, false) => Color.FromArgb(0x15, 0xFF, 0xFF, 0xFF),
        (false, true) => Color.FromArgb(0xCC, 0xE6, 0xE6, 0xE6),
        (false, false) => Color.FromArgb(0xCC, 0x3A, 0x3A, 0x3A),
    };

    /// <summary>A device's box over the card's solid background.</summary>
    public static Color Tile => Over(TileOverlay, Card);

    /// <summary>A chart's lines at 0, 50 and 100%: faint, so the battery's line stands out.</summary>
    public static Color Gridline => HighContrast ? SystemColors.GrayText : IsLight ? Color.FromArgb(0x26, 0, 0, 0) : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF);

    /// <summary>The edge of a card on Windows 11, in Windows' own card colors; Windows 10's boxes have none.</summary>
    public static Color TileEdge => HighContrast ? SystemColors.WindowText : IsLight ? Color.FromArgb(0x0F, 0, 0, 0) : Color.FromArgb(0x19, 0, 0, 0);

    /// <summary>A see-through color over a solid one.</summary>
    public static Color Over(Color top, Color below)
    {
        int Mix(int a, int b) => b + (a - b) * top.A / 255;
        return Color.FromArgb(Mix(top.R, below.R), Mix(top.G, below.G), Mix(top.B, below.B));
    }

    /// <summary>Windows' "Transparency effects" setting; on, if it can't be read. Off in high contrast.</summary>
    public static bool Transparency => !HighContrast && Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1) is not 0;

    /// <summary>Windows' icon font: Segoe Fluent Icons on Windows 11, Segoe MDL2 Assets on Windows 10.</summary>
    public static readonly string IconFont = IsInstalled("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    /// <summary>Windows 11's text font, Segoe UI Variable, where it's installed; Segoe UI otherwise.</summary>
    public static readonly string TextFont = IsInstalled("Segoe UI Variable Text") && IsInstalled("Segoe UI Variable Text Semibold") ? "Segoe UI Variable Text" : "Segoe UI";

    static bool IsInstalled(string font)
    {
        using var fonts = new System.Drawing.Text.InstalledFontCollection();
        return fonts.Families.Any(f => f.Name == font);
    }
}
