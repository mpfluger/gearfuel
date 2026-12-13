using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Gearfuel;

/// <summary>
/// Every device on a box of its own, opened by clicking the tray icon, as Windows' own flyouts are: in the taskbar's
/// corner, closed by another click on the icon, a click elsewhere, or Esc.
/// </summary>
sealed unsafe partial class Flyout : Form
{
    // Layout in pixels at 100% scaling. Each box: the device's ring, its name beside it, and below the name a column
    // for each of its battery, time remaining and days until empty.
    const int Outer100 = 12, TileGap100 = 8, TilePadding100 = 14;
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

    // How the card comes in, while Windows' animations are on: Windows 10's flyouts rise from behind the taskbar,
    // Windows 11's fade in while rising a little. Both go at once, and updates while open change them in place.
    static readonly TimeSpan RiseTime = TimeSpan.FromMilliseconds(200), FadeInTime = TimeSpan.FromMilliseconds(150);
    const int Slide100 = 8;

    // On Windows 10 the card is see-through, like Action Center: a layered window, each of whose pixels says how much
    // shows through, over Windows' blur. On Windows 11 it's an ordinary window, which Windows rounds.
    readonly bool _layered = !Style.Current.Rounded;
    IReadOnlyList<DeviceStatus> _devices = [];
    Tiles _layout = new(Size.Empty, 0, 0, 0, []);
    // The card's image, as Windows takes it, made once each time it changes rather than for every frame.
    nint _canvas;
    Size _canvasSize;
    readonly System.Windows.Forms.Timer _frames = new() { Interval = 15 };
    readonly Stopwatch _motion = new();
    Rectangle _target, _area;
    Size _slide;

    /// <summary>The card's size and where each column starts beside the ring, in pixels for the card's monitor.</summary>
    internal sealed record Tiles(Size Size, int TileWidth, int TileHeight, int TextWidth, int[] ColumnX);

    /// <summary>What a box's text is drawn in.</summary>
    internal enum Kind { Name, Value, Label }

    /// <summary>
    /// How the card looks on each Windows, like the flyouts of its own notification area. Windows 11 sets them apart
    /// from the taskbar and the screen's edge, puts their content on cards with small rounded corners and an edge, and
    /// sets text in Segoe UI Variable at 14 px with names in semibold. Windows 10's sit in the corner, on the taskbar,
    /// see-through, with their content on square boxes like Action Center's notifications, in Segoe UI at 15 px with
    /// names in regular.
    /// </summary>
    /// <param name="Gap100">Between the card and the taskbar, and the screen's edge.</param>
    internal sealed record Style(bool Rounded, int Corner100, int TextSize100, string Font, bool SemiboldNames, int Gap100)
    {
        public static readonly Style Windows11 = new(Rounded: true, Corner100: 4, TextSize100: 14, Theme.TextFont, SemiboldNames: true, Gap100: 12);
        public static readonly Style Windows10 = new(Rounded: false, Corner100: 0, TextSize100: 15, "Segoe UI", SemiboldNames: false, Gap100: 0);
        public static Style Current => Theme.Windows11 ? Windows11 : Windows10;

        /// <summary>A box's color where it isn't <see cref="Theme.Tile"/>: over black or white, to tell how much shows through.</summary>
        public Color? Box { get; init; }

        /// <summary>What's behind a device's ring and text: its box.</summary>
        public Color Background => Box ?? Theme.Tile;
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

    public Flyout()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        Text = "Gearfuel";
        _frames.Tick += (_, _) => Step();
    }

    /// <summary>Open, or coming in.</summary>
    public bool IsOpen => Visible;

    /// <summary>When it was last closed, in <see cref="Environment.TickCount64"/>'s milliseconds.</summary>
    public long DismissedAt { get; private set; }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _frames.Dispose();
        }
        if (_canvas != 0) DeleteObject(_canvas);
        base.Dispose(disposing);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (_layered) return;
        const int cornerPreference = 33, round = 2;
        var preference = round;
        DwmSetWindowAttribute(Handle, cornerPreference, ref preference, sizeof(int));
    }

    protected override CreateParams CreateParams
    {
        get
        {
            const int toolWindow = 0x80, topmost = 0x8, layered = 0x80000;
            var createParams = base.CreateParams;
            createParams.ExStyle |= toolWindow | topmost | (_layered ? layered : 0);
            return createParams;
        }
    }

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

    /// <summary>
    /// Opens the card by the tray icon, or, while it's open, shows the devices anew in place. It takes the focus, so
    /// screen readers read it, and a click elsewhere closes it.
    /// </summary>
    /// <param name="icon">The icon's center.</param>
    public void ShowNear(Point icon, IReadOnlyList<DeviceStatus> devices)
    {
        _devices = devices;
        // Screen readers read the window's title as it opens.
        Text = devices.Count == 0 ? $"Gearfuel. {NoDevices}" : "Gearfuel. " + string.Join(". ", devices.Select(DeviceLine));
        var style = Style.Current;
        using (var fonts = new Fonts(Scale, style))
        {
            _layout = Arrange(devices, Scale, fonts.Measure);
            if (_layered) Render(fonts, style);
        }
        var screen = Screen.FromPoint(icon);
        _area = screen.WorkingArea;
        _target = Place(_layout.Size, icon, screen.Bounds, _area, Scale(style.Gap100));

        if (Visible)
        {
            if (!_frames.Enabled) DrawAt(1);
            Invalidate();
            return;
        }
        // Windows 10's flyouts rise their whole height, from behind the taskbar; Windows 11's a little.
        var distance = !_layered ? Scale(Slide100) : SlideFrom(screen.Bounds, _area, 1).Width != 0 ? _target.Width : _target.Height;
        _slide = SlideFrom(screen.Bounds, _area, distance);
        DrawAt(0);
        Show();
        // Drawn before the clock starts, which takes a moment the first time: the card measures its text.
        if (!_layered) Update();
        Activate();
        if (Animates)
        {
            _motion.Restart();
            _frames.Start();
        }
        else
        {
            DrawAt(1);
        }
        // Windows shows a hidden window where it last was in the stack of windows, which can be behind windows
        // activated since, topmost or not; so it's put on top each time.
        const nint top = -1;
        const uint noSize = 0x1, noMove = 0x2, noActivate = 0x10;
        SetWindowPos(Handle, top, 0, 0, 0, 0, noSize | noMove | noActivate);
    }

    /// <summary>Closes the card at once, as Windows closes its flyouts.</summary>
    public void Dismiss()
    {
        if (!Visible) return;
        DismissedAt = Environment.TickCount64;
        _frames.Stop();
        Hide();
        // At rest the card is an ordinary window again, not a see-through one, which Windows 11 rounds and draws a
        // border around.
        if (!_layered) Opacity = 1;
    }

    // Alt+F4 closes the card as Esc does, rather than destroying it for good.
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.CloseReason != CloseReason.UserClosing) return;
        e.Cancel = true;
        Dismiss();
    }

    // A click elsewhere takes the focus away, which closes the card, as with Windows' flyouts.
    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        Dismiss();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData != Keys.Escape) return base.ProcessCmdKey(ref msg, keyData);
        Dismiss();
        return true;
    }

    void Step()
    {
        var shown = Math.Min(1, _motion.Elapsed / (_layered ? RiseTime : FadeInTime));
        DrawAt(shown);
        if (shown >= 1) _frames.Stop();
    }

    // The card a given way in: short of its place toward the taskbar, the part over the taskbar cut off, so it comes
    // from behind it; on Windows 11 also partly see-through.
    void DrawAt(double shown)
    {
        var (opacity, offset) = Entrance(shown, _slide);
        var placed = new Rectangle(_target.Location + offset, _target.Size);
        var visible = Rectangle.Intersect(placed, _area);
        if (_layered)
        {
            Present(visible.IsEmpty ? placed : visible, visible.IsEmpty ? Point.Empty : (Point)(visible.Location - (Size)placed.Location), visible.IsEmpty ? (byte)0 : (byte)255);
            return;
        }
        Bounds = placed;
        var cut = Region;
        Region = visible == placed ? null : new Region(new Rectangle(visible.X - placed.X, visible.Y - placed.Y, visible.Width, visible.Height));
        cut?.Dispose();
        Opacity = shown >= 1 ? 1 : opacity;
    }

    /// <summary>
    /// How far in the card looks, and how far short of its place it is, a given way in: quickly at first, then settling,
    /// like Windows' own flyouts.
    /// </summary>
    /// <param name="shown">From 0, hidden, to 1, in place.</param>
    internal static (double Opacity, Size Offset) Entrance(double shown, Size slide)
    {
        var eased = 1 - Math.Pow(1 - shown, 3);
        var left = 1 - eased;
        return (eased, new((int)Math.Round(slide.Width * left), (int)Math.Round(slide.Height * left)));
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

    // Windows 10's card is drawn once into an image whose pixels say how much shows through, then shown from it: the
    // background lets Windows' blur through, and the boxes lighten it, as Action Center's do.
    void Render(Fonts fonts, Style style)
    {
        using var canvas = new Bitmap(_layout.Size.Width, _layout.Size.Height, PixelFormat.Format32bppArgb);
        var seeThrough = Theme.Transparency;
        using (var g = Graphics.FromImage(canvas))
            // Nearly clear rather than clear: Windows sends clicks on clear pixels to the window below.
            g.Clear(seeThrough ? Color.FromArgb(1, 0, 0, 0) : Theme.Card);
        var i = 0;
        foreach (var tile in Boxes(_layout, _devices.Count, Scale))
        {
            var device = i < _devices.Count ? _devices[i++] : null;
            if (!seeThrough)
            {
                using var box = DrawBox(device, tile.Size, Theme.Tile, fonts, style, System.Drawing.Text.TextRenderingHint.ClearTypeGridFit);
                using var g = Graphics.FromImage(canvas);
                g.DrawImageUnscaled(box, tile.Location);
                continue;
            }
            // A box that shows through can't be drawn as such with smoothed text; drawn over black and over white
            // instead, how much the two differ says how much of each pixel shows through.
            using var overBlack = DrawBox(device, tile.Size, Theme.Over(Theme.TileOverlay, Color.Black), fonts, style, System.Drawing.Text.TextRenderingHint.AntiAliasGridFit);
            using var overWhite = DrawBox(device, tile.Size, Theme.Over(Theme.TileOverlay, Color.White), fonts, style, System.Drawing.Text.TextRenderingHint.AntiAliasGridFit);
            Combine(canvas, tile.Location, overBlack, overWhite);
        }
        if (_canvas != 0) DeleteObject(_canvas);
        // Windows wants each pixel's color already multiplied by how solid it is; this does that.
        _canvas = canvas.GetHbitmap(Color.FromArgb(0));
        _canvasSize = canvas.Size;
        Backdrop(seeThrough);
    }

    // A device's box drawn on a solid image of the given color.
    Bitmap DrawBox(DeviceStatus? device, Size size, Color color, Fonts fonts, Style style, System.Drawing.Text.TextRenderingHint text)
    {
        var box = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(box);
        g.TextRenderingHint = text;
        g.Clear(color);
        DrawBox(g, device, new Rectangle(Point.Empty, size), _layout, fonts, Scale, style with { Box = color });
        return box;
    }

    /// <summary>
    /// Puts into the canvas, at a given place, an image that shows through: drawn over black, each pixel is its color
    /// times how solid it is; over white, it's lighter by how much shows through.
    /// </summary>
    internal static void Combine(Bitmap canvas, Point at, Bitmap overBlack, Bitmap overWhite)
    {
        var size = overBlack.Size;
        var black = overBlack.LockBits(new(Point.Empty, size), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        var white = overWhite.LockBits(new(Point.Empty, size), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        var target = canvas.LockBits(new(at, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (var y = 0; y < size.Height; y++)
            {
                var k = (byte*)black.Scan0 + y * black.Stride;
                var w = (byte*)white.Scan0 + y * white.Stride;
                var t = (byte*)target.Scan0 + y * target.Stride;
                for (var x = 0; x < size.Width; x++, k += 3, w += 3, t += 4)
                {
                    var shows = (w[0] - k[0] + w[1] - k[1] + w[2] - k[2]) / 3;
                    // Never quite clear, so clicks there still reach the card.
                    var alpha = Math.Clamp(255 - shows, 1, 255);
                    for (var c = 0; c < 3; c++) t[c] = (byte)Math.Min(255, k[c] * 255 / alpha);
                    t[3] = (byte)alpha;
                }
            }
        }
        finally
        {
            overBlack.UnlockBits(black);
            overWhite.UnlockBits(white);
            canvas.UnlockBits(target);
        }
    }

    // Windows 10's blur behind the window, tinted like Action Center; acrylic from version 1803, a plain blur before.
    void Backdrop(bool seeThrough)
    {
        const int accentPolicy = 19, blur = 3, acrylic = 4, none = 0;
        var tint = Theme.Card;
        var accent = new AccentPolicy
        {
            State = !seeThrough ? none : Environment.OSVersion.Version.Build >= 17134 ? acrylic : blur,
            // Alpha, blue, green, red: Action Center's tint, mostly covering what's behind.
            Color = 0xDFu << 24 | (uint)tint.B << 16 | (uint)tint.G << 8 | tint.R,
        };
        unsafe
        {
            var data = new CompositionAttribute { Attribute = accentPolicy, Data = (nint)(&accent), Size = sizeof(AccentPolicy) };
            SetWindowCompositionAttribute(Handle, ref data);
        }
    }

    // Shows part of the card's image at a given place on screen, at a given opacity.
    void Present(Rectangle window, Point source, byte alpha)
    {
        if (_canvas == 0 || window.Width > _canvasSize.Width || window.Height > _canvasSize.Height) return;
        var screen = GetDC(0);
        var memory = CreateCompatibleDC(screen);
        var previous = SelectObject(memory, _canvas);
        try
        {
            var size = new NativeSize { Width = window.Width, Height = window.Height };
            var to = new NativePoint { X = window.X, Y = window.Y };
            var from = new NativePoint { X = source.X, Y = source.Y };
            const byte sourceAlpha = 1;
            var blend = new BlendFunction { SourceConstantAlpha = alpha, AlphaFormat = sourceAlpha };
            const int perPixelAlpha = 2;
            UpdateLayeredWindow(Handle, screen, ref to, ref size, memory, ref from, 0, ref blend, perPixelAlpha);
        }
        finally
        {
            SelectObject(memory, previous);
            DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (!_layered) base.OnPaintBackground(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_layered) return;
        using var fonts = new Fonts(Scale, Style.Current);
        DrawCard(e.Graphics, ClientSize, _devices, _layout, fonts, Scale, Style.Current);
    }

    /// <summary>Where each device's box is on the card; with none, the one box that says so.</summary>
    internal static IEnumerable<Rectangle> Boxes(Tiles layout, int devices, Func<int, int> scale)
    {
        var outer = scale(Outer100);
        for (var i = 0; i < Math.Max(1, devices); i++)
            yield return new Rectangle(outer, outer + i * (layout.TileHeight + scale(TileGap100)), layout.TileWidth, layout.TileHeight);
    }

    /// <summary>Draws the card: a box for each device on the card's background.</summary>
    internal static void DrawCard(Graphics g, Size size, IReadOnlyList<DeviceStatus> devices, Tiles layout, Fonts fonts, Func<int, int> scale, Style style)
    {
        g.Clear(Theme.Card);
        var i = 0;
        foreach (var box in Boxes(layout, devices.Count, scale))
            DrawBox(g, devices.Count > 0 ? devices[i++] : null, box, layout, fonts, scale, style);
    }

    // A device's box, or with none, the box that says no devices were found.
    static void DrawBox(Graphics g, DeviceStatus? device, Rectangle box, Tiles layout, Fonts fonts, Func<int, int> scale, Style style)
    {
        if (device is not null)
        {
            DrawTile(g, device, box, layout, fonts, scale, style);
            return;
        }
        Fill(g, box, scale, style);
        var padding = scale(TilePadding100);
        TextRenderer.DrawText(g, NoDevices, fonts.Label, new Point(box.X + padding, box.Y + padding), Theme.LabelText, Line);
    }

    // A box: on Windows 11 a card with rounded corners and an edge, on Windows 10 square, like a notification.
    static void Fill(Graphics g, Rectangle box, Func<int, int> scale, Style style)
    {
        using var fill = new SolidBrush(style.Background);
        if (!style.Rounded)
        {
            g.FillRectangle(fill, box);
            return;
        }
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var shape = Rounded(new Rectangle(box.X, box.Y, box.Width - 1, box.Height - 1), scale(style.Corner100));
        using var edge = new Pen(Theme.TileEdge);
        g.FillPath(fill, shape);
        g.DrawPath(edge, shape);
        g.SmoothingMode = smoothing;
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
        var outer = scale(Outer100);
        if (devices.Count == 0)
        {
            var box = new Size(padding + measure(NoDevices, Kind.Label) + padding, 2 * padding + scale(LabelSize100 + 4));
            return new(new(outer + box.Width + outer, outer + box.Height + outer), box.Width, box.Height, 0, []);
        }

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
        var height = outer + devices.Count * tileHeight + (devices.Count - 1) * scale(TileGap100) + outer;
        return new(new(outer + tileWidth + outer, height), tileWidth, tileHeight, text, x);
    }

    /// <summary>
    /// Draws a device's tile. The ring is the one in the tray icon. The name's top and the labels' bottom are on the
    /// ring's top and bottom edges, to the pixel: text is placed by where it really draws, not by its line height.
    /// </summary>
    internal static void DrawTile(Graphics g, DeviceStatus device, Rectangle tile, Tiles layout, Fonts fonts, Func<int, int> scale, Style style)
    {
        Fill(g, tile, scale, style);
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var padding = scale(TilePadding100);
        var ring = new Rectangle(tile.X + padding, tile.Y + padding, scale(Ring100), scale(Ring100));
        DrawRing(g, device, ring, scale(100) / 100f, style.Background);
        g.SmoothingMode = smoothing;

        var x = ring.Right + scale(RingGap100);
        var color = device.Unreachable ? Theme.LabelText : Theme.Text;
        // A long name is cut short before "Asleep" is.
        var nameY = ring.Top - Ink(device.Name, fonts.Name).Top;
        var asleep = device.Unreachable ? fonts.Measure(Asleep, Kind.Name) : 0;
        var nameWidth = Math.Min(fonts.Measure(device.Name, Kind.Name), layout.TextWidth - asleep);
        TextRenderer.DrawText(g, device.Name, fonts.Name, new Rectangle(x, nameY, nameWidth, 2 * fonts.Name.Height),
            color, Line | TextFormatFlags.EndEllipsis);
        if (device.Unreachable)
            TextRenderer.DrawText(g, Asleep, fonts.Name, new Point(x + nameWidth, nameY), Theme.LabelText, Line);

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
            TextRenderer.DrawText(g, cell.Label, fonts.Label, new Point(x + layout.ColumnX[i], labelY), Theme.LabelText, Line);
        }
    }

    /// <summary>A device as screen readers read the card, in its words, e.g. "DualShock 4: 37%, 1h of use, 3 weeks until empty".</summary>
    internal static string DeviceLine(DeviceStatus device)
    {
        var details = device switch
        {
            { Charging: true, Percent: >= 100 } => ", full",
            { Charging: true, TimeLeft: { AtLeast: true } left } => $", at least {TimeText.Short(left.Duration)} until full",
            { Charging: true, TimeLeft: { } left } => $", {TimeText.Short(left.Duration)} until full",
            { Charging: true } => ", charging",
            { TimeLeft: not null } => $", {UseColumn(device)?.Value} of use{(PaceColumn(device) is { } pace ? $", {pace.Value} until empty" : "")}",
            _ => "",
        };
        return $"{device.Name}: {device.Level}{details}";
    }

    static Func<DeviceStatus, (string Label, string Value)?>[] Columns(bool anyPace) =>
        anyPace ? [Battery, UseColumn, PaceColumn] : [Battery, UseColumn];

    static (string, string)? Battery(DeviceStatus device) => ("Battery", device.Level);

    /// <summary>Hours of use remaining, as Windows words a battery's time, or while charging, the time until full.</summary>
    internal static (string Label, string Value)? UseColumn(DeviceStatus device) => device switch
    {
        { Charging: true, Percent: >= 100 } => ("Charging", "Full"),
        { Charging: true, TimeLeft: { AtLeast: true } left } => ("Until full", $"{TimeText.Short(left.Duration)}+"),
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

    [StructLayout(LayoutKind.Sequential)]
    struct AccentPolicy
    {
        public int State, Flags;
        public uint Color;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CompositionAttribute
    {
        public int Attribute;
        public nint Data;
        public int Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativePoint
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeSize
    {
        public int Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BlendFunction
    {
        public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowCompositionAttribute(nint window, ref CompositionAttribute data);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateLayeredWindow(nint window, nint screen, ref NativePoint position, ref NativeSize size, nint source, ref NativePoint sourcePosition, int key, ref BlendFunction blend, int flags);

    [LibraryImport("user32.dll")]
    private static partial nint GetDC(nint window);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(nint window, nint dc);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleDC(nint dc);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint dc);

    [LibraryImport("gdi32.dll")]
    private static partial nint SelectObject(nint dc, nint obj);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint obj);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint parameter, ref int value, uint update);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
