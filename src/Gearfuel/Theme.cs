using Microsoft.Win32;

namespace Gearfuel;

enum Tone { Normal, Charging, Low, Unreachable }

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
        (Tone.Low, true) => Color.FromArgb(0xC4, 0x2B, 0x1C),
        (Tone.Low, false) => Color.FromArgb(0xFF, 0x6B, 0x6B),
        (Tone.Unreachable, _) => Color.Gray,
        _ => RingColor switch
        {
            RingColor.Accent when Accent() is { } accent => accent,
            RingColor.Blue => IsLight ? Color.FromArgb(0x00, 0x5F, 0xB8) : Color.FromArgb(0x60, 0xCD, 0xFF),
            RingColor.Purple => IsLight ? Color.FromArgb(0x6B, 0x3F, 0xC4) : Color.FromArgb(0xC4, 0xA3, 0xFF),
            RingColor.Pink => IsLight ? Color.FromArgb(0xB4, 0x00, 0x9E) : Color.FromArgb(0xFF, 0x8A, 0xD8),
            RingColor.Yellow => IsLight ? Color.FromArgb(0x8A, 0x64, 0x00) : Color.FromArgb(0xFF, 0xD5, 0x4A),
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

    /// <summary>Whether a color can't be mistaken for low (red), charging (green) or unreachable (gray).</summary>
    internal static bool StandsApart(Color color) =>
        color.GetSaturation() >= 0.25f && color.GetHue() is >= 40 and < 330 and not (>= 70 and <= 175);

    public static Color Text => IsLight ? Color.FromArgb(0x1A, 0x1A, 0x1A) : Color.White;
    public static Color SecondaryText => IsLight ? Color.FromArgb(0x5F, 0x5F, 0x5F) : Color.FromArgb(0xA6, 0xA6, 0xA6);

    /// <summary>
    /// Labels on the card's boxes. Windows 10's dark boxes are lighter than the menu, so their labels are too, to stay
    /// as easy to read.
    /// </summary>
    public static Color LabelText => !Windows11 && !IsLight ? Color.FromArgb(0xC8, 0xC8, 0xC8) : SecondaryText;
    // Menu and card colors follow the Windows 10 taskbar menu.
    public static Color Background => IsLight ? Color.FromArgb(0xF2, 0xF2, 0xF2) : Color.FromArgb(0x2A, 0x2A, 0x2A);
    /// <summary>Windows 11 rounds its popups and puts their content on cards; Windows 10 on square boxes.</summary>
    public static readonly bool Windows11 = Environment.OSVersion.Version.Build >= 22000;

    /// <summary>
    /// Behind the device boxes on the card: Windows 11's flyout color, or Windows 10's Action Center's, which is see-through
    /// and blurred with this tint while transparency effects are on.
    /// </summary>
    public static Color Card => (Windows11, IsLight) switch
    {
        (true, true) => Color.FromArgb(0xF9, 0xF9, 0xF9),
        (true, false) => Color.FromArgb(0x2C, 0x2C, 0x2C),
        (false, true) => Color.FromArgb(0xDA, 0xDA, 0xDA),
        (false, false) => Color.FromArgb(0x1F, 0x1F, 0x1F),
    };

    /// <summary>A device's box: a card on Windows 11; on Windows 10, a box like Action Center's, lighter than what's behind.</summary>
    public static Color Tile => (Windows11, IsLight) switch
    {
        (true, true) => Color.FromArgb(0xFD, 0xFD, 0xFD),
        (true, false) => Color.FromArgb(0x38, 0x38, 0x38),
        _ => Over(TileOverlay, Card),
    };

    /// <summary>
    /// On Windows 10, how a box lightens what's behind it, as Action Center's do: white, a fifth of the way in the dark
    /// theme, measured from Action Center's own.
    /// </summary>
    public static Color TileOverlay => IsLight ? Color.FromArgb(0xA6, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF);

    /// <summary>A see-through color over a solid one.</summary>
    public static Color Over(Color top, Color below)
    {
        int Mix(int a, int b) => b + (a - b) * top.A / 255;
        return Color.FromArgb(Mix(top.R, below.R), Mix(top.G, below.G), Mix(top.B, below.B));
    }

    /// <summary>Windows' "Transparency effects" setting; on, if it can't be read.</summary>
    public static bool Transparency => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1) is not 0;

    /// <summary>The edge of a card on Windows 11; Windows 10's boxes have none.</summary>
    public static Color TileEdge => IsLight ? Color.FromArgb(0xE5, 0xE5, 0xE5) : Color.FromArgb(0x24, 0x24, 0x24);
    public static Color Hover => IsLight ? Color.FromArgb(0xDA, 0xDA, 0xDA) : Color.FromArgb(0x41, 0x41, 0x41);
    public static Color Separator => IsLight ? Color.FromArgb(0xC4, 0xC4, 0xC4) : Color.FromArgb(0x4F, 0x4F, 0x4F);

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
