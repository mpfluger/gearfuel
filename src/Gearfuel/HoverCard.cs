using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Gearfuel;

/// <summary>Every device on a tile of its own, shown while the pointer rests on the tray icon.</summary>
sealed partial class HoverCard : Form
{
    // Layout in pixels at 100% scaling. Each tile: the device's ring, its name beside it, and below the name a column
    // for each of its battery, time remaining and days until empty.
    const int Outer100 = 6, TileGap100 = 6, TilePadding100 = 14;
    const int Ring100 = 52, RingGap100 = 14, ColumnGap100 = 16, ValueGap100 = 7;
    // The text beside the ring is at least this wide, so the columns spread out, and names longer than the widest are
    // cut short.
    const int MinText100 = 236, MaxText100 = 320;
    const int LabelSize100 = 12;
    const string NoDevices = "No devices with a battery found";
    // After the name of a device that hasn't answered for a while, shown with its last reading.
    const string Asleep = " · Asleep";
    // Beyond this, how long a device lasts no longer matters for when to charge it.
    static readonly TimeSpan MaxPace = TimeSpan.FromDays(12 * 7);

    const TextFormatFlags Line = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    // The card comes in as Windows' flyouts do, fading in while sliding a little away from the taskbar, and fades
    // out; only while Windows' animations are on. Updates while it's shown change it in place.
    static readonly TimeSpan EnterTime = TimeSpan.FromMilliseconds(150), LeaveTime = TimeSpan.FromMilliseconds(100);
    const int Slide100 = 8;

    IReadOnlyList<DeviceStatus> _devices = [];
    Tiles _layout = new(Size.Empty, 0, 0, 0, []);
    readonly System.Windows.Forms.Timer _frames = new() { Interval = 15 };
    readonly Stopwatch _motion = new();
    Rectangle _target, _area;
    Size _slide;
    double _fromOpacity;
    bool _leaving;

    /// <summary>The card's size and where each column starts beside the ring, in pixels for the card's monitor.</summary>
    internal sealed record Tiles(Size Size, int TileWidth, int TileHeight, int TextWidth, int[] ColumnX);

    /// <summary>What a tile's text is drawn in.</summary>
    internal enum Kind { Name, Value, Label }

    /// <summary>
    /// How the card looks on each Windows, like the flyouts of its own notification area. Windows 11 sets them apart
    /// from the taskbar and the screen's edge, puts their content on cards with small rounded corners, and sets text in
    /// Segoe UI Variable at 14 px with names in semibold. Windows 10's sit in the corner, on the taskbar, with no
    /// border, and list their content flat, in Segoe UI at 15 px with names in regular.
    /// </summary>
    /// <param name="Gap100">Between the card and the taskbar, and the screen's edge.</param>
    internal sealed record Style(bool Tiles, int Corner100, int TextSize100, string Font, bool SemiboldNames, int Gap100)
    {
        public static readonly Style Windows11 = new(Tiles: true, Corner100: 4, TextSize100: 14, Theme.TextFont, SemiboldNames: true, Gap100: 12);
        public static readonly Style Windows10 = new(Tiles: false, Corner100: 0, TextSize100: 15, "Segoe UI", SemiboldNames: false, Gap100: 0);
        public static Style Current => Theme.Windows11 ? Windows11 : Windows10;

        /// <summary>What's behind a device's ring and text.</summary>
        public Color Background => Tiles ? Theme.Tile : Theme.Card;
    }

    internal sealed class Fonts(Func<int, int> scale, Style style) : IDisposable
    {
        public readonly Font Name = new(style.SemiboldNames ? $"{style.Font} Semibold" : style.Font, scale(style.TextSize100), GraphicsUnit.Pixel);
        public readonly Font Value = new($"{style.Font} Semibold", scale(style.TextSize100), GraphicsUnit.Pixel);
        public readonly Font Label = new(style.Font, scale(LabelSize100), GraphicsUnit.Pixel);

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
        _frames.Tick += (_, _) => Step();
    }

    /// <summary>Shown, or coming in; not while fading out.</summary>
    public bool IsOpen => Visible && !_leaving;

    protected override void Dispose(bool disposing)
    {
        if (disposing) _frames.Dispose();
        base.Dispose(disposing);
    }

    // Shown on top without taking focus from the app in use.
    protected override bool ShowWithoutActivation => true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!Theme.Windows11) return;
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

    /// <summary>
    /// Whether the pointer is still on its way between the tray icon and the card, or on either: then the card stays.
    /// That's the icon, the card, and the desktop between them; not the rest of the taskbar, like the clock.
    /// </summary>
    internal static bool KeepsOpen(Point pointer, Rectangle icon, Rectangle card, Rectangle workingArea) =>
        icon.Contains(pointer) || card.Contains(pointer) || Rectangle.Union(icon, card).Contains(pointer) && workingArea.Contains(pointer);

    /// <summary>
    /// Where the card goes: in the corner where the taskbar meets the screen's edge, as Windows' flyouts do, at the end
    /// of the taskbar the icon is on, or by the icon itself when the taskbar hides itself.
    /// </summary>
    internal static Rectangle Place(Size size, Point icon, Rectangle screen, Rectangle workingArea, int gap)
    {
        var area = Rectangle.Inflate(workingArea, -gap, -gap);
        var right = area.Right - size.Width;
        var bottom = area.Bottom - size.Height;
        var (x, y) = SlideFrom(screen, workingArea, 1) switch
        {
            _ when workingArea == screen => (icon.X - size.Width / 2, icon.Y - size.Height / 2),
            { Height: < 0 } => (right, area.Top), // taskbar at the top
            { Width: < 0 } => (area.Left, bottom), // on the left
            _ => (right, bottom), // at the bottom, or on the right
        };
        return new Rectangle(Math.Clamp(x, area.Left, Math.Max(area.Left, right)), Math.Clamp(y, area.Top, Math.Max(area.Top, bottom)), size.Width, size.Height);
    }

    /// <summary>Shows the devices next to the tray icon, on the side of the taskbar facing the screen.</summary>
    /// <param name="pointer">The icon's center.</param>
    public void ShowNear(Point pointer, IReadOnlyList<DeviceStatus> devices)
    {
        _devices = devices;
        using (var fonts = new Fonts(Scale, Style.Current))
            _layout = Arrange(devices, Scale, fonts.Measure);
        var size = _layout.Size;
        var screen = Screen.FromPoint(pointer);
        var area = _area = screen.WorkingArea;
        _target = Place(size, pointer, screen.Bounds, area, Scale(Style.Current.Gap100));
        if (!Visible || _leaving)
        {
            // Coming back while fading out fades in again from there, without sliding.
            _slide = Visible ? Size.Empty : SlideFrom(Screen.FromPoint(pointer).Bounds, area, Scale(Slide100));
            _fromOpacity = Visible ? Opacity : 0;
            _leaving = false;
            if (Animates)
            {
                Opacity = _fromOpacity;
                MoveTo(new Rectangle(_target.Location + _slide, _target.Size));
                // The clock starts once the card is drawn, which takes a moment the first time: it measures its text.
                if (!Visible) Show();
                Update();
                _motion.Restart();
                _frames.Start();
            }
            else
            {
                _frames.Stop();
                Opacity = 1;
                MoveTo(_target);
                if (!Visible) Show();
            }
        }
        // Mid-entrance, the next frame goes to the new place.
        else if (!_frames.Enabled) MoveTo(_target);
        // Windows shows a hidden window where it last was in the stack of windows, which can be behind windows
        // activated since, topmost or not; so it's put on top each time.
        const nint top = -1;
        const uint noSize = 0x1, noMove = 0x2, noActivate = 0x10;
        SetWindowPos(Handle, top, 0, 0, 0, 0, noSize | noMove | noActivate);
        Invalidate();
    }

    /// <summary>Fades the card out, then hides it.</summary>
    public void FadeOut()
    {
        if (!Visible || _leaving) return;
        if (!Animates)
        {
            _frames.Stop();
            Hide();
            Opacity = 1;
            return;
        }
        _leaving = true;
        _fromOpacity = Opacity;
        _motion.Restart();
        _frames.Start();
    }

    void Step()
    {
        var progress = Math.Min(1, _motion.Elapsed / (_leaving ? LeaveTime : EnterTime));
        if (_leaving)
        {
            Opacity = _fromOpacity * (1 - progress);
            if (progress < 1) return;
            _frames.Stop();
            Hide();
            _leaving = false;
        }
        else
        {
            var (opacity, offset) = Entrance(progress, _fromOpacity, _slide);
            MoveTo(new Rectangle(_target.Location + offset, _target.Size));
            Opacity = opacity;
            if (progress < 1) return;
            _frames.Stop();
        }
        // At rest the card is an ordinary window again, not a see-through one, which Windows 11 rounds and draws
        // a border around.
        Opacity = 1;
    }

    // While coming in, the part of the card over the taskbar is cut off, so it rises from behind it, as Windows 10's
    // flyouts do.
    void MoveTo(Rectangle bounds)
    {
        Bounds = bounds;
        var shown = Rectangle.Intersect(bounds, _area);
        var cut = Region;
        Region = shown == bounds ? null : new Region(new Rectangle(shown.X - bounds.X, shown.Y - bounds.Y, shown.Width, shown.Height));
        cut?.Dispose();
    }

    /// <summary>
    /// How far in the card is, and how far short of its place, a given way through coming in: quickly at first, then
    /// settling, like Windows' own flyouts.
    /// </summary>
    /// <param name="progress">From 0, as it starts, to 1, in place.</param>
    internal static (double Opacity, Size Offset) Entrance(double progress, double fromOpacity, Size slide)
    {
        var eased = 1 - Math.Pow(1 - progress, 3);
        var left = 1 - eased;
        return (fromOpacity + (1 - fromOpacity) * eased, new((int)Math.Round(slide.Width * left), (int)Math.Round(slide.Height * left)));
    }

    /// <summary>Where the card starts, relative to its place: toward the taskbar, whichever edge it's on.</summary>
    internal static Size SlideFrom(Rectangle screen, Rectangle workingArea, int distance) =>
        workingArea.Bottom < screen.Bottom ? new(0, distance)
        : workingArea.Top > screen.Top ? new(0, -distance)
        : workingArea.Left > screen.Left ? new(-distance, 0)
        : workingArea.Right < screen.Right ? new(distance, 0)
        : new(0, distance); // a taskbar that hides itself, usually at the bottom

    // Windows' "Show animations in Windows" setting; on, if it can't be read.
    static bool Animates
    {
        get
        {
            const uint getClientAreaAnimation = 0x1042;
            var on = 1;
            return !SystemParametersInfo(getClientAreaAnimation, 0, ref on, 0) || on != 0;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        using var fonts = new Fonts(Scale, Style.Current);
        DrawCard(e.Graphics, ClientSize, _devices, _layout, fonts, Scale, Style.Current);
    }

    /// <summary>Draws the card: on Windows 11, a tile for each device; on Windows 10, a row each, between hairlines.</summary>
    internal static void DrawCard(Graphics g, Size size, IReadOnlyList<DeviceStatus> devices, Tiles layout, Fonts fonts, Func<int, int> scale, Style style)
    {
        // Windows 11 draws the border of its rounded popups; Windows 10's flyouts have none.
        g.Clear(Theme.Card);

        var outer = scale(Outer100);
        var padding = scale(TilePadding100);
        if (devices.Count == 0)
        {
            TextRenderer.DrawText(g, NoDevices, fonts.Label, new Point(padding, padding), Theme.SecondaryText, Line);
            return;
        }
        var gap = scale(TileGap100);
        using var separator = new Pen(Theme.Separator);
        for (var i = 0; i < devices.Count; i++)
        {
            var tile = new Rectangle(outer, outer + i * (layout.TileHeight + gap), layout.TileWidth, layout.TileHeight);
            if (!style.Tiles && i > 0)
                g.DrawLine(separator, tile.Left + padding, tile.Top - (gap + 1) / 2, tile.Right - padding, tile.Top - (gap + 1) / 2);
            DrawTile(g, devices[i], tile, layout, fonts, scale, style);
        }
    }

    /// <summary>
    /// Sizes the card to what it shows: the text beside each ring fits the longest name, up to a limit, and every
    /// column's widest label or value. The columns spread out evenly and start at the same place on every tile.
    /// </summary>
    /// <param name="scale">From pixels at 100% to pixels on the card's monitor.</param>
    /// <param name="measure">A text's width in the font it's drawn in.</param>
    internal static Tiles Arrange(IReadOnlyList<DeviceStatus> devices, Func<int, int> scale, Func<string, Kind, int> measure)
    {
        var padding = scale(TilePadding100);
        if (devices.Count == 0)
            return new(new(padding + measure(NoDevices, Kind.Label) + padding, 2 * padding + scale(LabelSize100 + 4)), 0, 0, 0, []);

        var columns = Columns(devices.Any(d => d.AtYourPace is not null));
        var widths = columns.Select(column => devices.Max(d => column(d) is { } cell ? Math.Max(measure(cell.Label, Kind.Label), measure(cell.Value, Kind.Value)) : 0)).ToArray();
        var gap = scale(ColumnGap100);
        var name = Math.Min(devices.Max(d => measure(d.Name, Kind.Name) + (d.Unreachable ? measure(Asleep, Kind.Name) : 0)), scale(MaxText100));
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
    internal static void DrawTile(Graphics g, DeviceStatus device, Rectangle tile, Tiles layout, Fonts fonts, Func<int, int> scale, Style style)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (style.Tiles)
        {
            using var shape = Rounded(new Rectangle(tile.X, tile.Y, tile.Width - 1, tile.Height - 1), scale(style.Corner100));
            using var fill = new SolidBrush(Theme.Tile);
            using var edge = new Pen(Theme.TileEdge);
            g.FillPath(fill, shape);
            g.DrawPath(edge, shape);
        }

        var padding = scale(TilePadding100);
        var ring = new Rectangle(tile.X + padding, tile.Y + padding, scale(Ring100), scale(Ring100));
        DrawRing(g, device, ring, scale(100) / 100f, style.Background);
        g.SmoothingMode = smoothing;

        var x = ring.Right + scale(RingGap100);
        var color = device.Unreachable ? Theme.SecondaryText : Theme.Text;
        // A long name is cut short before "Asleep" is.
        var nameY = ring.Top - Ink(device.Name, fonts.Name).Top;
        var asleep = device.Unreachable ? fonts.Measure(Asleep, Kind.Name) : 0;
        var nameWidth = Math.Min(fonts.Measure(device.Name, Kind.Name), layout.TextWidth - asleep);
        TextRenderer.DrawText(g, device.Name, fonts.Name, new Rectangle(x, nameY, nameWidth, 2 * fonts.Name.Height),
            color, Line | TextFormatFlags.EndEllipsis);
        if (device.Unreachable)
            TextRenderer.DrawText(g, Asleep, fonts.Name, new Point(x + nameWidth, nameY), Theme.SecondaryText, Line);

        // Every tile's labels and values share the same lines, whatever their letters: the labels end where "Battery",
        // on every tile, does, and the values stand on a digit's baseline.
        var cells = Columns(layout.ColumnX.Length == 3).Select(column => column(device)).ToArray();
        var label = Ink("Battery", fonts.Label);
        var labelY = ring.Bottom - 1 - label.Bottom;
        var valueY = labelY + label.Top - scale(ValueGap100) - 1 - Ink("0", fonts.Value).Bottom;
        for (var i = 0; i < cells.Length; i++)
        {
            if (cells[i] is not { } cell) continue;
            // The ring says a device is low; red says why: its level, its time remaining, or both.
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

    static Func<DeviceStatus, (string Label, string Value)?>[] Columns(bool anyPace) =>
        anyPace ? [Battery, UseColumn, PaceColumn] : [Battery, UseColumn];

    static (string, string)? Battery(DeviceStatus device) => ("Battery", device.Level);

    /// <summary>Hours of use remaining, as Windows words a battery's time, or while charging, the time until full.</summary>
    internal static (string Label, string Value)? UseColumn(DeviceStatus device) => device switch
    {
        { Charging: true, Percent: >= 100 } => ("Charging", "Full"),
        { Charging: true, TimeLeft: { } left } => ("Until full", TimeText.Short(left.Duration)),
        { Charging: true } => ("Until full", "Learning…"),
        { TimeLeft: null } => ("Remaining", "Learning…"), // until the forecast has enough history
        // A floor only says "plenty" beyond a point, and stays short that way.
        { TimeLeft: { AtLeast: true } left } => ("Remaining", $"{TimeText.Hours(TimeSpan.FromHours(Math.Min(left.Duration.TotalHours, 100)))}+"),
        { TimeLeft: { } left } => ("Remaining", TimeText.Hours(left.Duration)),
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
    static void DrawRing(Graphics g, DeviceStatus device, Rectangle ring, float scale, Color background)
    {
        const float iconToRing = 0.94f;
        var icon = ring.Width / iconToRing;
        var margin = (icon - ring.Width) / 2;
        RingIcon.Draw(g, new RectangleF(ring.X - margin, ring.Y - margin, icon, icon), RingIcon.For(device), inner: null);
        if (!device.Charging) return;

        // A bolt on top of the ring, cut out of it by an outline in the color behind it.
        var stroke = icon * 0.15f;
        var height = ring.Width * 0.3f;
        var unit = height / 16;
        var center = new PointF(ring.X + ring.Width / 2f, ring.Y + stroke / 2);
        PointF[] corners = [new(7.2f, 0), new(1.6f, 9), new(5.1f, 9), new(2.9f, 16), new(8.6f, 6.4f), new(5.2f, 6.4f)];
        using var bolt = new GraphicsPath();
        bolt.AddPolygon(corners.Select(p => new PointF(center.X + (p.X - 5.1f) * unit, center.Y + (p.Y - 8) * unit)).ToArray());
        using var outline = new Pen(background, Math.Max(1.8f * scale, stroke * 0.45f)) { LineJoin = LineJoin.Round };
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

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint parameter, ref int value, uint update);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
