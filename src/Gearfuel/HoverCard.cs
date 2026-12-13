using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Gearfuel;

/// <summary>Every device on a tile of its own, shown while the pointer rests on the tray icon.</summary>
sealed partial class HoverCard : Form
{
    // Windows 11 rounds its popups' corners and draws their border; Windows 10's are square, with a drawn border.
    static readonly bool RoundsCorners = Environment.OSVersion.Version.Build >= 22000;

    // Layout in pixels at 100% scaling. Each tile: the device's ring, its name beside it, and below the name a column
    // for each of its battery, use left and days until empty.
    const int Outer100 = 6, TileGap100 = 6, TilePadding100 = 14, Corner100 = 8;
    const int Ring100 = 52, RingGap100 = 14, ColumnGap100 = 16, ValueGap100 = 7;
    // The text beside the ring is at least this wide, so the columns spread out, and names longer than the widest are
    // cut short.
    const int MinText100 = 236, MaxText100 = 320;
    const int NameSize100 = 15, ValueSize100 = 15, LabelSize100 = 12;
    const string NoDevices = "No devices with a battery found";
    // Beyond this, how long a device lasts no longer matters for when to charge it.
    static readonly TimeSpan MaxPace = TimeSpan.FromDays(12 * 7);

    const TextFormatFlags Line = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    IReadOnlyList<DeviceStatus> _devices = [];
    Tiles _layout = new(Size.Empty, 0, 0, 0, []);

    /// <summary>The card's size and where each column starts beside the ring, in pixels for the card's monitor.</summary>
    internal sealed record Tiles(Size Size, int TileWidth, int TileHeight, int TextWidth, int[] ColumnX);

    /// <summary>What a tile's text is drawn in.</summary>
    internal enum Kind { Name, Value, Label }

    internal sealed class Fonts(Func<int, int> scale) : IDisposable
    {
        public readonly Font Name = new("Segoe UI Semibold", scale(NameSize100), GraphicsUnit.Pixel);
        public readonly Font Value = new("Segoe UI Semibold", scale(ValueSize100), GraphicsUnit.Pixel);
        public readonly Font Label = new("Segoe UI", scale(LabelSize100), GraphicsUnit.Pixel);

        public Font For(Kind kind) => kind switch { Kind.Name => Name, Kind.Value => Value, _ => Label };

        public int Measure(string text, Kind kind) => TextRenderer.MeasureText(text, For(kind), Size.Empty, Line).Width;

        public void Dispose()
        {
            Name.Dispose();
            Value.Dispose();
            Label.Dispose();
        }
    }

    public HoverCard()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
    }

    // Shown on top without taking focus from the app in use.
    protected override bool ShowWithoutActivation => true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!RoundsCorners) return;
        const int cornerPreference = 33, round = 2;
        var preference = round;
        DwmSetWindowAttribute(Handle, cornerPreference, ref preference, sizeof(int));
    }

    protected override CreateParams CreateParams
    {
        get
        {
            const int toolWindow = 0x80, topmost = 0x8, noActivate = 0x8000000;
            var createParams = base.CreateParams;
            createParams.ExStyle |= toolWindow | topmost | noActivate;
            return createParams;
        }
    }

    /// <summary>Shows the devices next to the pointer, on the side of the taskbar facing the screen.</summary>
    /// <param name="showsPace">Whether to show how long each device lasts at its usual use.</param>
    public void ShowNear(Point pointer, IReadOnlyList<DeviceStatus> devices, bool showsPace)
    {
        _devices = devices;
        using (var fonts = new Fonts(Scale))
            _layout = Arrange(devices, showsPace, Scale, fonts.Measure);
        var size = _layout.Size;
        var area = Screen.FromPoint(pointer).WorkingArea;
        var margin = Scale(8);
        var x = Math.Clamp(pointer.X - size.Width / 2, area.Left + margin, area.Right - size.Width - margin);
        var y = Math.Clamp(pointer.Y - size.Height / 2, area.Top + margin, area.Bottom - size.Height - margin);
        Bounds = new Rectangle(new Point(x, y), size);
        if (!Visible) Show();
        // Windows shows a hidden window where it last was in the stack of windows, which can be behind windows
        // activated since, topmost or not; so it's put on top each time.
        const nint top = -1;
        const uint noSize = 0x1, noMove = 0x2, noActivate = 0x10;
        SetWindowPos(Handle, top, 0, 0, 0, 0, noSize | noMove | noActivate);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Background);
        if (!RoundsCorners)
        {
            using var border = new Pen(Theme.Border);
            g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        }

        using var fonts = new Fonts(Scale);
        var outer = Scale(Outer100);
        if (_devices.Count == 0)
        {
            var padding = Scale(TilePadding100);
            TextRenderer.DrawText(g, NoDevices, fonts.Label, new Point(padding, padding), Theme.SecondaryText, Line);
            return;
        }
        for (var i = 0; i < _devices.Count; i++)
        {
            var tile = new Rectangle(outer, outer + i * (_layout.TileHeight + Scale(TileGap100)), _layout.TileWidth, _layout.TileHeight);
            DrawTile(g, _devices[i], tile, _layout, fonts, Scale);
        }
    }

    /// <summary>
    /// Sizes the card to what it shows: the text beside each ring fits the longest name, up to a limit, and every
    /// column's widest label or value. The columns spread out evenly and start at the same place on every tile.
    /// </summary>
    /// <param name="scale">From pixels at 100% to pixels on the card's monitor.</param>
    /// <param name="measure">A text's width in the font it's drawn in.</param>
    internal static Tiles Arrange(IReadOnlyList<DeviceStatus> devices, bool showsPace, Func<int, int> scale, Func<string, Kind, int> measure)
    {
        var padding = scale(TilePadding100);
        if (devices.Count == 0)
            return new(new(padding + measure(NoDevices, Kind.Label) + padding, 2 * padding + scale(LabelSize100 + 4)), 0, 0, 0, []);

        var columns = Columns(showsPace && devices.Any(d => d.AtYourPace is not null));
        var widths = columns.Select(column => devices.Max(d => column(d) is { } cell ? Math.Max(measure(cell.Label, Kind.Label), measure(cell.Value, Kind.Value)) : 0)).ToArray();
        var gap = scale(ColumnGap100);
        var name = Math.Min(devices.Max(d => measure(d.Name, Kind.Name)), scale(MaxText100));
        var text = Math.Max(scale(MinText100), Math.Max(name, widths.Sum() + gap * (widths.Length - 1)));
        var x = new int[widths.Length];
        for (var i = 1; i < x.Length; i++) x[i] = Math.Max(text * i / x.Length, x[i - 1] + widths[i - 1] + gap);
        text = Math.Max(text, x[^1] + widths[^1]);

        var tileWidth = padding + scale(Ring100) + scale(RingGap100) + text + padding;
        var tileHeight = padding + scale(Ring100) + padding;
        var outer = scale(Outer100);
        var height = outer + devices.Count * tileHeight + (devices.Count - 1) * scale(TileGap100) + outer;
        return new(new(outer + tileWidth + outer, height), tileWidth, tileHeight, text, x);
    }

    /// <summary>
    /// Draws a device's tile. The ring is the one in the tray icon. The name's top and the labels' bottom are on the
    /// ring's top and bottom edges, to the pixel: text is placed by where it really draws, not by its line height.
    /// </summary>
    internal static void DrawTile(Graphics g, DeviceStatus device, Rectangle tile, Tiles layout, Fonts fonts, Func<int, int> scale)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var shape = Rounded(tile, scale(Corner100)))
        using (var fill = new SolidBrush(Theme.Tile))
            g.FillPath(fill, shape);

        var padding = scale(TilePadding100);
        var ring = new Rectangle(tile.X + padding, tile.Y + padding, scale(Ring100), scale(Ring100));
        DrawRing(g, device, ring, scale(100) / 100f);

        var x = ring.Right + scale(RingGap100);
        var color = device.Unreachable ? Theme.SecondaryText : Theme.Text;
        TextRenderer.DrawText(g, device.Name, fonts.Name, new Rectangle(x, ring.Top - Ink(device.Name, fonts.Name).Top, layout.TextWidth, 2 * fonts.Name.Height),
            color, Line | TextFormatFlags.EndEllipsis);

        // Every tile's labels and values share the same lines, whatever their letters: the labels end where "Battery",
        // on every tile, does, and the values stand on a digit's baseline.
        var cells = Columns(layout.ColumnX.Length == 3).Select(column => column(device)).ToArray();
        var label = Ink("Battery", fonts.Label);
        var labelY = ring.Bottom - 1 - label.Bottom;
        var valueY = labelY + label.Top - scale(ValueGap100) - 1 - Ink("0", fonts.Value).Bottom;
        for (var i = 0; i < cells.Length; i++)
        {
            if (cells[i] is not { } cell) continue;
            // The ring says a device is low; red says why: its level, its use left, or both.
            var valueColor = i switch
            {
                0 when device.LowLevel => Theme.For(Tone.Low),
                1 when device.Charging => Theme.For(Tone.Charging),
                1 when device.LowTime => Theme.For(Tone.Low),
                _ => color,
            };
            TextRenderer.DrawText(g, cell.Value, fonts.Value, new Point(x + layout.ColumnX[i], valueY), valueColor, Line);
            TextRenderer.DrawText(g, cell.Label, fonts.Label, new Point(x + layout.ColumnX[i], labelY), Theme.SecondaryText, Line);
        }
    }

    static Func<DeviceStatus, (string Label, string Value)?>[] Columns(bool showsPace) =>
        showsPace ? [Battery, UseColumn, PaceColumn] : [Battery, UseColumn];

    static (string, string)? Battery(DeviceStatus device) => ("Battery", device.Level);

    /// <summary>Hours of use left, or while charging, the time until full.</summary>
    internal static (string Label, string Value)? UseColumn(DeviceStatus device) => device switch
    {
        { Charging: true, Percent: >= 100 } => ("Charging", "Full"),
        { Charging: true, TimeLeft: { } left } => ("Until full", TimeText.Short(left.Duration)),
        { Charging: true } => ("Until full", "Learning…"),
        { TimeLeft: null } => ("Use left", "Learning…"), // until the forecast has enough history
        // A floor only says "plenty" beyond a point, and stays short that way.
        { TimeLeft: { AtLeast: true } left } => ("Use left", $"{TimeText.Hours(TimeSpan.FromHours(Math.Min(left.Duration.TotalHours, 100)))}+"),
        { TimeLeft: { } left } => ("Use left", TimeText.Hours(left.Duration)),
    };

    /// <summary>How long the use left lasts at the device's usual use; none while charging, or before it was used on a whole day.</summary>
    internal static (string Label, string Value)? PaceColumn(DeviceStatus device) => device.AtYourPace switch
    {
        { } pace when pace.Duration > MaxPace => ("Until empty", $"{TimeText.Long(MaxPace)}+"),
        { AtLeast: true } pace => ("Until empty", $"{TimeText.Long(pace.Duration)}+"),
        { } pace => ("Until empty", TimeText.Long(pace.Duration)),
        null => null,
    };

    // The tray icon's ring, as wide as the given square: the icon leaves a margin around its ring.
    static void DrawRing(Graphics g, DeviceStatus device, Rectangle ring, float scale)
    {
        const float iconToRing = 0.94f;
        var icon = ring.Width / iconToRing;
        var margin = (icon - ring.Width) / 2;
        RingIcon.Draw(g, new RectangleF(ring.X - margin, ring.Y - margin, icon, icon), RingIcon.For(device), inner: null);
        if (!device.Charging) return;

        // A bolt on top of the ring, cut out of it by an outline in the tile's color.
        var stroke = icon * 0.15f;
        var height = ring.Width * 0.3f;
        var unit = height / 16;
        var center = new PointF(ring.X + ring.Width / 2f, ring.Y + stroke / 2);
        PointF[] corners = [new(7.2f, 0), new(1.6f, 9), new(5.1f, 9), new(2.9f, 16), new(8.6f, 6.4f), new(5.2f, 6.4f)];
        using var bolt = new GraphicsPath();
        bolt.AddPolygon(corners.Select(p => new PointF(center.X + (p.X - 5.1f) * unit, center.Y + (p.Y - 8) * unit)).ToArray());
        using var outline = new Pen(Theme.Tile, Math.Max(1.8f * scale, stroke * 0.45f)) { LineJoin = LineJoin.Round };
        using var fill = new SolidBrush(Theme.For(Tone.Charging));
        g.DrawPath(outline, bolt);
        g.FillPath(fill, bolt);
    }

    static GraphicsPath Rounded(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        var corner = new Size(2 * radius, 2 * radius);
        path.AddArc(new Rectangle(bounds.Location, corner), 180, 90);
        path.AddArc(new Rectangle(new Point(bounds.Right - corner.Width, bounds.Top), corner), 270, 90);
        path.AddArc(new Rectangle(new Point(bounds.Right - corner.Width, bounds.Bottom - corner.Height), corner), 0, 90);
        path.AddArc(new Rectangle(new Point(bounds.Left, bounds.Bottom - corner.Height), corner), 90, 90);
        path.CloseFigure();
        return path;
    }

    static readonly Dictionary<(string, string, float, FontStyle), (int Top, int Bottom)> Inked = [];

    /// <summary>
    /// The first and last rows of pixels a text draws, at least half covered, below where it's drawn. A line's
    /// height includes room for accents and descenders it may not have, so placing text by it leaves gaps.
    /// </summary>
    internal static (int Top, int Bottom) Ink(string text, Font font)
    {
        var key = (text, font.Name, font.Size, font.Style);
        if (Inked.TryGetValue(key, out var ink)) return ink;

        var size = TextRenderer.MeasureText(text, font, Size.Empty, Line);
        using var bitmap = new Bitmap(Math.Max(1, size.Width), Math.Max(1, size.Height));
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.White);
            TextRenderer.DrawText(g, text, font, Point.Empty, Color.Black, Line);
        }
        int top = -1, bottom = -1;
        for (var y = 0; y < bitmap.Height; y++)
            for (var x = 0; x < bitmap.Width; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (Math.Min(pixel.R, Math.Min(pixel.G, pixel.B)) >= 128) continue;
                if (top < 0) top = y;
                bottom = y;
                break;
            }
        return Inked[key] = top < 0 ? (0, size.Height - 1) : (top, bottom);
    }

    int Scale(int pixels) => (int)Math.Round(pixels * DeviceDpi / 96f);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
