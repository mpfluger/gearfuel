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
    const int Outer100 = 12, TileGap100 = 4, TilePadding100 = 16;
    const int Ring100 = 52, RingGap100 = 14, ColumnGap100 = 16, ValueGap100 = 7;
    // The text beside the ring is at least this wide, so the columns spread out, and names longer than the widest are
    // cut short.
    const int MinText100 = 236, MaxText100 = 320;
    const int LabelSize100 = 12;
    internal const string NoDevices = "No devices with a battery found";
    // After the name of a device that hasn't answered for a while, shown with its last reading.
    const string Asleep = " · Asleep";
    // Beyond this, how long a device lasts no longer matters for when to charge it.
    static readonly TimeSpan MaxPace = TimeSpan.FromDays(12 * 7);

    const TextFormatFlags Line = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    IReadOnlyList<DeviceStatus> _devices = [];
    Tiles _layout = new(Size.Empty, 0, 0, 0, []);
    // The card's image, as Windows takes it: each pixel says how much of the background behind shows through.
    nint _canvas;
    Size _canvasSize;
    Rectangle _target;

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
        // Painted in one go from the card's image, so nothing paints a background first.
        SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        Text = "Gearfuel";
    }

    /// <summary>Open, or coming in.</summary>
    public bool IsOpen => Visible;

    /// <summary>When it was last closed, in <see cref="Environment.TickCount64"/>'s milliseconds.</summary>
    public long DismissedAt { get; private set; }

    protected override void Dispose(bool disposing)
    {
        if (_canvas != 0) DeleteObject(_canvas);
        base.Dispose(disposing);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Windows' background shows through the card wherever its pixels let it.
        var whole = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(Handle, ref whole);
        if (!Style.Current.Rounded) return;
        const int cornerPreference = 33, round = 2;
        var preference = round;
        DwmSetWindowAttribute(Handle, cornerPreference, ref preference, sizeof(int));
    }

    protected override CreateParams CreateParams
    {
        get
        {
            const int toolWindow = 0x80, topmost = 0x8;
            var createParams = base.CreateParams;
            createParams.ExStyle |= toolWindow | topmost;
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
        var (x, y) = workingArea == screen
            ? (icon.X - size.Width / 2, icon.Y - size.Height / 2) // a taskbar that hides itself
            : TaskbarEdge(screen, workingArea) switch
            {
                Edge.Top => (right, area.Top),
                Edge.Left => (area.Left, bottom),
                _ => (right, bottom),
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
            Render(fonts, style);
        }
        var screen = Screen.FromPoint(icon);
        _target = Place(_layout.Size, icon, screen.Bounds, screen.WorkingArea, Scale(style.Gap100));
        Bounds = _target;
        Invalidate();
        if (Visible) return;

        // Windows animates the card as it opens and closes, as it does any window, and only while its animations are on.
        Show();
        // Painted right away: until then, the card is all see-through.
        Update();
        Activate();
        // Windows shows a hidden window where it last was in the stack of windows, which can be behind windows
        // activated since, topmost or not; so it's put on top each time.
        const nint top = -1;
        const uint noSize = 0x1, noMove = 0x2, noActivate = 0x10;
        SetWindowPos(Handle, top, 0, 0, 0, 0, noSize | noMove | noActivate);
        // Windows lets an app take the focus only right after the user acts on it. Without the focus, a click
        // elsewhere couldn't close the card, so it closes now instead.
        if (GetForegroundWindow() == Handle) return;
        Diagnostics.Note("The card didn't get the focus, so it closed");
        Dismiss();
    }

    /// <summary>Closes the card.</summary>
    public void Dismiss()
    {
        if (!Visible) return;
        DismissedAt = Environment.TickCount64;
        Hide();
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

    internal enum Edge { Bottom, Top, Left, Right }

    /// <summary>Which edge of the screen the taskbar is on, from the part of the screen it leaves free.</summary>
    internal static Edge TaskbarEdge(Rectangle screen, Rectangle workingArea) =>
        workingArea.Top > screen.Top ? Edge.Top
        : workingArea.Left > screen.Left ? Edge.Left
        : workingArea.Right < screen.Right ? Edge.Right
        : Edge.Bottom;

    // Windows 11 has a background of its own for flyouts, see-through and blurred, from version 22H2.
    static readonly bool SystemBackdrop = Environment.OSVersion.Version.Build >= 22621;

    // The card is drawn into an image whose pixels say how much of Windows' blurred background shows through: all of it
    // around the boxes, and a little through the boxes, as in Action Center and Windows 11's flyouts.
    void Render(Fonts fonts, Style style)
    {
        using var canvas = new Bitmap(_layout.Size.Width, _layout.Size.Height, PixelFormat.Format32bppArgb);
        // While transparency effects are off, the background is turned off and the card drawn solid, in Windows' own
        // card colors, rather than in whatever Windows shows instead of its background then.
        var seeThrough = !Theme.HighContrast && Theme.Transparency;
        using (var g = Graphics.FromImage(canvas))
            g.Clear(seeThrough ? Color.Transparent : Theme.Card);
        var i = 0;
        foreach (var tile in Boxes(_layout, _devices.Count, Scale))
        {
            var device = i < _devices.Count ? _devices[i++] : null;
            if (!seeThrough)
            {
                using var box = DrawBox(device, tile.Size, Theme.Card, Theme.Tile, fonts, style, System.Drawing.Text.TextRenderingHint.ClearTypeGridFit);
                using var g = Graphics.FromImage(canvas);
                g.DrawImageUnscaled(box, tile.Location);
                continue;
            }
            // A box that shows through can't be drawn as such with smoothed text; drawn over black and over white
            // instead, how much the two differ says how much of each pixel shows through.
            using var overBlack = DrawBox(device, tile.Size, Color.Black, Theme.Over(Theme.TileOverlay, Color.Black), fonts, style, System.Drawing.Text.TextRenderingHint.AntiAliasGridFit);
            using var overWhite = DrawBox(device, tile.Size, Color.White, Theme.Over(Theme.TileOverlay, Color.White), fonts, style, System.Drawing.Text.TextRenderingHint.AntiAliasGridFit);
            Combine(canvas, tile.Location, overBlack, overWhite);
        }
        if (_canvas != 0) DeleteObject(_canvas);
        // Windows wants each pixel's color already multiplied by how solid it is; this does that.
        _canvas = canvas.GetHbitmap(Color.FromArgb(0));
        _canvasSize = canvas.Size;
        Backdrop(seeThrough);
    }

    // A device's box, drawn on an image of what's behind it: outside its rounded corners, that shows.
    Bitmap DrawBox(DeviceStatus? device, Size size, Color behind, Color color, Fonts fonts, Style style, System.Drawing.Text.TextRenderingHint text)
    {
        var box = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(box);
        g.TextRenderingHint = text;
        g.Clear(behind);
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
                    var alpha = Math.Clamp(255 - shows, 0, 255);
                    for (var c = 0; c < 3; c++) t[c] = alpha == 0 ? (byte)0 : (byte)Math.Min(255, k[c] * 255 / alpha);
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

    // Windows' blurred background behind the card, light or dark with the taskbar: Windows 11's own for flyouts, or on
    // Windows 10 Action Center's, through an undocumented call that's the only way there; acrylic from version 1803, a
    // plain blur before.
    void Backdrop(bool seeThrough)
    {
        const int immersiveDarkMode = 20, systemBackdropType = 38, transientWindow = 3;
        var dark = Theme.IsLight ? 0 : 1;
        DwmSetWindowAttribute(Handle, immersiveDarkMode, ref dark, sizeof(int));
        if (SystemBackdrop)
        {
            const int noBackdrop = 1;
            var type = seeThrough ? transientWindow : noBackdrop;
            DwmSetWindowAttribute(Handle, systemBackdropType, ref type, sizeof(int));
            return;
        }
        const int accentPolicy = 19, blur = 3, acrylic = 4, none = 0;
        var tint = Theme.Card;
        var accent = new AccentPolicy
        {
            State = !seeThrough ? none : Environment.OSVersion.Version.Build >= 17134 ? acrylic : blur,
            // Alpha, blue, green, red: Action Center's tint, mostly covering what's behind.
            Color = 0xDFu << 24 | (uint)tint.B << 16 | (uint)tint.G << 8 | tint.R,
        };
        var data = new CompositionAttribute { Attribute = accentPolicy, Data = (nint)(&accent), Size = sizeof(AccentPolicy) };
        SetWindowCompositionAttribute(Handle, ref data);
    }

    // Nothing to paint first: the image covers the whole card.
    protected override void OnPaintBackground(PaintEventArgs e)
    {
    }

    // Copied as is, with how much shows through each pixel, which drawing on the window otherwise loses.
    protected override void OnPaint(PaintEventArgs e)
    {
        if (_canvas == 0) return;
        var window = e.Graphics.GetHdc();
        var memory = CreateCompatibleDC(window);
        var previous = SelectObject(memory, _canvas);
        try
        {
            const int sourceCopy = 0xCC0020;
            BitBlt(window, 0, 0, _canvasSize.Width, _canvasSize.Height, memory, 0, 0, sourceCopy);
        }
        finally
        {
            SelectObject(memory, previous);
            DeleteDC(memory);
            e.Graphics.ReleaseHdc(window);
        }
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
        TextRenderer.DrawText(g, NoDevices, fonts.Label, new Point(box.X + padding, box.Y + padding), Theme.SecondaryText, Line);
    }

    // A box: on Windows 11 a card with rounded corners and an edge, on Windows 10 square, like a notification.
    static void Fill(Graphics g, Rectangle box, Func<int, int> scale, Style style)
    {
        using var fill = new SolidBrush(style.Background);
        if (!style.Rounded)
        {
            g.FillRectangle(fill, box);
            // High contrast asks for every box's edge to show.
            using var outline = new Pen(Theme.TileEdge);
            if (Theme.HighContrast) g.DrawRectangle(outline, box.X, box.Y, box.Width - 1, box.Height - 1);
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
        var withLevel = devices.Where(d => d.NoLevel is null).ToList();
        var widths = columns.Select(column => withLevel.Select(d => column(d) is { } cell ? Math.Max(measure(cell.Label, Kind.Label), measure(cell.Value, Kind.Value)) : 0).DefaultIfEmpty().Max()).ToArray();
        var gap = scale(ColumnGap100);
        var name = Math.Min(devices.Max(d => Math.Max(measure(d.Name, Kind.Name) + (d.Unreachable ? measure(Asleep, Kind.Name) : 0), d.NoLevel is { } why ? measure(why, Kind.Label) : 0)), scale(MaxText100));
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
        var color = device.Unreachable ? Theme.SecondaryText : Theme.Text;
        // A long name is cut short before "Asleep" is.
        var nameY = ring.Top - Ink(device.Name, fonts.Name).Top;
        var asleep = device.Unreachable ? fonts.Measure(Asleep, Kind.Name) : 0;
        var nameWidth = Math.Min(fonts.Measure(device.Name, Kind.Name), layout.TextWidth - asleep);
        TextRenderer.DrawText(g, device.Name, fonts.Name, new Rectangle(x, nameY, nameWidth, 2 * fonts.Name.Height),
            color, Line | TextFormatFlags.EndEllipsis);
        if (device.Unreachable)
            TextRenderer.DrawText(g, Asleep, fonts.Name, new Point(x + nameWidth, nameY), Theme.SecondaryText, Line);
        var label = Ink("Battery", fonts.Label);
        var labelY = ring.Bottom - 1 - label.Bottom;

        // A device without a level: why, where the labels go.
        if (device.NoLevel is { } why)
        {
            TextRenderer.DrawText(g, why, fonts.Label, new Rectangle(x, labelY, layout.TextWidth, 2 * fonts.Label.Height), Theme.SecondaryText, Line | TextFormatFlags.EndEllipsis);
            return;
        }

        // Every tile's labels and values share the same lines, whatever their letters: the labels end where "Battery",
        // on every tile, does, and the values stand on a digit's baseline.
        var cells = Columns(layout.ColumnX.Length == 3).Select(column => column(device)).ToArray();
        var valueY = labelY + label.Top - scale(ValueGap100) - 1 - Ink("0", fonts.Value).Bottom;
        for (var i = 0; i < cells.Length; i++)
        {
            if (cells[i] is not { } cell) continue;
            // The ring says a device is low; red or orange says why: its level, its time remaining, or both.
            var valueColor = i switch
            {
                0 when device.NearlyEmptyLevel => Theme.For(Tone.NearlyEmpty),
                0 when device.LowLevel => Theme.For(Tone.Low),
                1 when device.Charging => Theme.For(Tone.Charging),
                1 when device.NearlyEmptyTime => Theme.For(Tone.NearlyEmpty),
                1 when device.LowTime => Theme.For(Tone.Low),
                _ => color,
            };
            TextRenderer.DrawText(g, cell.Value, fonts.Value, new Point(x + layout.ColumnX[i], valueY), valueColor, Line);
            TextRenderer.DrawText(g, cell.Label, fonts.Label, new Point(x + layout.ColumnX[i], labelY), Theme.SecondaryText, Line);
        }
    }

    /// <summary>A device as screen readers read the card, in its words, e.g. "DualShock 4: 37%, 1h of use, 3 weeks until empty".</summary>
    internal static string DeviceLine(DeviceStatus device)
    {
        if (device.NoLevel is { } why) return $"{device.Name}: {char.ToLowerInvariant(why[0])}{why[1..]}";
        var details = device switch
        {
            { Charging: true, Percent: >= 100 } => ", full",
            { Charging: true, TimeLeft: { AtLeast: true } left } => $", at least {TimeText.Short(left.Duration)} until full",
            { Charging: true, TimeLeft: { } left } => $", {TimeText.Short(left.Duration)} until full",
            { Charging: true } => ", charging",
            { TimeLeft: not null } => $", {UseColumn(device)?.Value} of use{(PaceColumn(device) is { } pace ? $", {pace.Value} until empty" : "")}",
            _ => "",
        };
        return $"{device.Name}{(device.Unreachable ? " (asleep)" : "")}: {device.Level}{details}";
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
    struct Margins
    {
        public int Left, Right, Top, Bottom;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowCompositionAttribute(nint window, ref CompositionAttribute data);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmExtendFrameIntoClientArea(nint window, ref Margins margins);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BitBlt(nint target, int x, int y, int width, int height, nint source, int sourceX, int sourceY, int operation);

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

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
