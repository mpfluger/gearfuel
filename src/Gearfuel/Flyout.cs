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
    // A chevron at the end of each tile with a history, as on Windows' own boxes that open; the chart under the ring when
    // open: its plot, then the days below.
    // How far, side to side, the pointer reaches for a reading on a chart.
    const int Snap100 = 12;
    const int Chevron100 = 12, ChevronGap100 = 12;
    const int ChartGap100 = 16, Plot100 = 72, AxisGap100 = 6, AxisLabelsGap100 = 8;
    internal const string NoDevices = "No devices with a battery found";
    // After the name of a device that hasn't answered for a while, shown with its last reading.
    const string Asleep = " · Asleep";
    // Beyond this, how long a device lasts no longer matters for when to charge it.
    static readonly TimeSpan MaxPace = TimeSpan.FromDays(12 * 7);

    const TextFormatFlags Line = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    IReadOnlyList<DeviceStatus> _devices = [];
    Timeline?[] _timelines = [];
    Tiles _layout = new(Size.Empty, 0, 0, 0, []);
    // The card's image, as Windows takes it: each pixel says how much of the background behind shows through.
    nint _canvas;
    Size _canvasSize;
    Rectangle _target;
    Point _icon;
    DateTimeOffset _now;
    // The open tile and the one with the keyboard's focus, by device, as the order can change while the card is open.
    string? _expanded, _focused;
    int _hovered = -1;
    // Focus shows once the keyboard is used, as in Windows, not after a click.
    bool _keyboard;
    Rectangle _plot;
    Reading? _pointed;
    readonly ToolTip _tooltip = new();
    // The card's image as last drawn, so a change to one tile redraws just that tile.
    Bitmap? _image;
    bool _imageSeeThrough;
    long _openedAt;

    /// <summary>Each device's battery history, for its chart.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<string, Timeline?> Timelines { get; set; } = _ => null;

    /// <summary>The card's size and where each column starts beside the ring, in pixels for the card's monitor.</summary>
    /// <param name="Expanded">The tile showing its chart, which makes it taller by <paramref name="ChartHeight"/>; -1 for none.</param>
    /// <param name="Chevron">Room for the chevron at the end of each tile; 0 when no device has a history.</param>
    internal sealed record Tiles(Size Size, int TileWidth, int TileHeight, int TextWidth, int[] ColumnX, int Expanded = -1, int ChartHeight = 0, int Chevron = 0);

    /// <summary>How a tile shows: under the pointer, with the keyboard's focus, and with its chart, if open.</summary>
    internal sealed record TileState(bool Hovered = false, bool Focused = false, bool Expandable = false, Chart? Chart = null);

    /// <summary>A device's chart: its history until now, and the reading under the pointer.</summary>
    internal sealed record Chart(Timeline Timeline, DateTimeOffset Now, Reading? Pointed = null);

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
        if (disposing)
        {
            _tooltip.Dispose();
            _image?.Dispose();
            _chartTile?.Dispose();
        }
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
        // Each time it opens, it opens as it was at first: every tile closed, and the first with the focus, as in
        // Windows' own flyouts; it shows once the keyboard is used.
        if (!Visible)
        {
            _expanded = null;
            _focused = devices.FirstOrDefault()?.Id;
            _hovered = -1;
            _keyboard = false;
            _pointed = null;
            _openedAt = Environment.TickCount64;
        }
        _icon = icon;
        _devices = devices;
        // Screen readers read the window's title as it opens.
        Text = devices.Count == 0 ? $"Gearfuel. {NoDevices}" : "Gearfuel. " + string.Join(". ", devices.Select(DeviceLine));
        Relayout();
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
        _tooltip.Hide(this);
        Hide();
    }

    /// <summary>Opens a device's chart, or closes it if open; one at a time.</summary>
    internal void Expand(string id)
    {
        if (Index(id) is not (>= 0 and var index) || _timelines[index] is null) return;
        _expanded = _expanded == id ? null : id;
        ShowReading(null);
        Relayout();
        AccessibilityNotifyClients(AccessibleEvents.StateChange, index);
        AutomationExpandedChanged(index, _layout.Expanded == index);
    }

    int Index(string? id) => id is null ? -1 : _devices.ToList().FindIndex(d => d.Id == id);

    // Sizes and draws the card anew, as when a tile opens, and puts it in place: it grows away from the taskbar.
    void Relayout()
    {
        _now = DateTimeOffset.Now;
        // A chart for each device with a day of history.
        _timelines = _devices.Select(d => d.NoLevel is null && Timelines(d.Id) is { } timeline && HistoryChart.Charted(timeline, _now) ? timeline : null).ToArray();
        var expanded = Index(_expanded);
        if (expanded < 0 || _timelines[expanded] is null)
        {
            _expanded = null;
            expanded = -1;
        }
        var style = Style.Current;
        using (var fonts = new Fonts(Scale, style))
        {
            _layout = Arrange(_devices, Scale, fonts.Measure, expanded, chevrons: _timelines.Any(t => t is not null));
            _plot = expanded < 0 ? Rectangle.Empty : Plot(ChartArea(Boxes(_layout, _devices.Count, Scale).ElementAt(expanded), Scale), fonts, Scale);
            Render(fonts, style);
        }
        var screen = Screen.FromPoint(_icon);
        _target = Place(_layout.Size, _icon, screen.Bounds, screen.WorkingArea, Scale(style.Gap100));
        Bounds = _target;
        Invalidate();
    }

    // Draws tiles anew as they are now, as when the pointer moves to another one; only those, as drawing the whole card
    // at high scaling takes a tenth of a second.
    void Redraw(params int[] tiles)
    {
        tiles = tiles.Where(i => i >= 0 && i < _devices.Count).Distinct().ToArray();
        if (tiles.Length == 0) return;
        var style = Style.Current;
        using (var fonts = new Fonts(Scale, style)) Render(fonts, style, tiles);
        Invalidate();
    }

    TileState State(int index)
    {
        var timeline = index < _timelines.Length ? _timelines[index] : null;
        return new(Hovered: index == _hovered,
            Focused: _keyboard && Index(_focused) == index,
            Expandable: timeline is not null,
            Chart: index == _layout.Expanded && timeline is not null ? new(timeline, _now, _pointed) : null);
    }

    /// <summary>The device's tile at a point on the card, or -1.</summary>
    internal static int TileAt(Tiles layout, int devices, Func<int, int> scale, Point point)
    {
        var i = 0;
        foreach (var box in Boxes(layout, devices, scale))
        {
            if (i < devices && box.Contains(point)) return i;
            i++;
        }
        return -1;
    }

    int TileAt(Point point) => TileAt(_layout, _devices.Count, Scale, point);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hovered = TileAt(e.Location);
        var pointed = PointedAt(e.Location);
        if (hovered == _hovered && pointed == _pointed) return;
        var changed = new List<int> { _hovered, hovered };
        _hovered = hovered;
        if (pointed != _pointed)
        {
            ShowReading(pointed);
            changed.Add(_layout.Expanded);
        }
        Redraw([.. changed]);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        // The tooltip coming up near the pointer counts as leaving, though the pointer is still over the card.
        if (Bounds.Contains(Cursor.Position)) return;
        var hovered = _hovered;
        _hovered = -1;
        ShowReading(null);
        Redraw(hovered, _layout.Expanded);
    }

    // A click anywhere on a tile opens or closes its chart: opening one grows the card away from the taskbar, which
    // leaves the chart, not the tile's top, under the pointer.
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left || TileAt(e.Location) is not (>= 0 and var index)) return;
        _focused = _devices[index].Id;
        _keyboard = false;
        Expand(_devices[index].Id);
    }

    // The reading nearest the pointer, over the open chart.
    Reading? PointedAt(Point point)
    {
        if (_layout.Expanded < 0 || _timelines[_layout.Expanded] is not { } timeline) return null;
        var area = Rectangle.FromLTRB(_plot.Left - Scale(6), _plot.Top - Scale(6), _plot.Right + Scale(6), _plot.Bottom + Scale(6));
        if (!area.Contains(point) || _plot.Width <= 0) return null;
        var start = HistoryChart.Start(timeline, _now);
        var at = start + (_now - start) * Math.Clamp((point.X - _plot.Left) / (double)_plot.Width, 0, 1);
        // Only a reading close by, side to side: where readings are a few pixels apart, as while a device is in use,
        // the pointer moves smoothly along them; across a stretch without any, it shows none.
        return HistoryChart.Nearest(timeline, start, at, (_now - start) * (Scale(Snap100) / (double)_plot.Width));
    }

    /// <summary>Where a reading's dot is on a chart's plot.</summary>
    internal static PointF Dot(Rectangle plot, DateTimeOffset start, DateTimeOffset now, Reading reading) => new(
        plot.Left + (float)((reading.Time - start).TotalSeconds / (now - start).TotalSeconds) * plot.Width,
        plot.Top + (float)((100 - Math.Clamp(reading.Percent, 0, 100)) / 100) * plot.Height);

    /// <summary>
    /// Where a reading's tooltip goes: centered above its dot, clear of it; below, if it would reach above a given top,
    /// as over the device's name.
    /// </summary>
    internal static Point TipAt(PointF dot, Size tip, int top, int gap)
    {
        var x = (int)Math.Round(dot.X) - tip.Width / 2;
        var above = (int)Math.Round(dot.Y) - gap - tip.Height;
        return new(x, above >= top ? above : (int)Math.Round(dot.Y) + gap);
    }

    // Shows a reading's tooltip by its dot, or hides it.
    void ShowReading(Reading? reading)
    {
        _pointed = reading;
        if (reading is not { } r || _layout.Expanded < 0)
        {
            _tooltip.Hide(this);
            return;
        }
        var device = _devices[_layout.Expanded];
        var before = _timelines[_layout.Expanded] is { } timeline ? HistoryChart.Before(timeline, r) : null;
        var text = HistoryChart.Describe(r, before, device.Approximate);
        // Windows' tooltip: its text, with a few pixels around it and a border.
        var size = TextRenderer.MeasureText(text, SystemFonts.StatusFont) + new Size(Scale(3), Scale(3)) * 2;
        var start = HistoryChart.Start(_timelines[_layout.Expanded]!, _now);
        // Clear of the tile's top row, with the device's name and values.
        var row = Boxes(_layout, _devices.Count, Scale).ElementAt(_layout.Expanded).Top + _layout.TileHeight;
        var place = TipAt(Dot(_plot, start, _now, r), size, row, Scale(10));
        _tooltip.Show(text, this, place.X, place.Y);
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

    // Esc closes the card; Tab and the arrow keys move between tiles, and Enter or Space opens or closes one's chart.
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape:
                Dismiss();
                return true;
            case Keys.Tab or Keys.Down:
                MoveFocus(1);
                return true;
            case Keys.Shift | Keys.Tab or Keys.Up:
                MoveFocus(-1);
                return true;
            // Not the Enter that opened the card from its icon, which can arrive here too.
            case Keys.Enter or Keys.Space when Index(_focused) >= 0 && Environment.TickCount64 - _openedAt > 400:
                _keyboard = true;
                Expand(_focused!);
                return true;
            default:
                return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    void MoveFocus(int by)
    {
        if (_devices.Count == 0) return;
        var before = Index(_focused);
        var index = NextFocus(before, _devices.Count, by, shown: _keyboard);
        _focused = _devices[index].Id;
        _keyboard = true;
        Redraw(before, index);
        AccessibilityNotifyClients(AccessibleEvents.Focus, index);
        AutomationFocusChanged(index);
    }

    /// <summary>
    /// Where the focus goes from a tile, round from the last to the first: the first key shows it where it is, as it
    /// doesn't show until the keyboard is used.
    /// </summary>
    internal static int NextFocus(int index, int count, int by, bool shown) =>
        index < 0 ? (by > 0 ? 0 : count - 1) : !shown ? index : (index + by + count) % count;

    protected override AccessibleObject CreateAccessibilityInstance() => new CardAccessible(this);

    // Screen readers read each tile as an item of the card, with its chart's summary once open.
    sealed class CardAccessible(Flyout card) : ControlAccessibleObject(card)
    {
        // A list of devices, as Windows' own flyouts are read.
        public override AccessibleRole Role => AccessibleRole.List;

        public override int GetChildCount() => card._devices.Count;

        public override AccessibleObject? GetChild(int index) => index >= 0 && index < card._devices.Count ? new TileAccessible(card, index) : null;

        public override AccessibleObject? GetFocused() => card.Index(card._focused) is >= 0 and var index ? GetChild(index) : this;
    }

    sealed class TileAccessible(Flyout card, int index) : AccessibleObject
    {
        bool Valid => index < card._devices.Count;
        bool Expandable => Valid && index < card._timelines.Length && card._timelines[index] is not null;
        bool Expanded => Valid && card._layout.Expanded == index;

        public override string? Name => Valid ? DeviceLine(card._devices[index]) : null;
        public override AccessibleRole Role => AccessibleRole.ListItem;
        public override AccessibleObject? Parent => card.AccessibilityObject;

        public override Rectangle Bounds =>
            Valid ? card.RectangleToScreen(Boxes(card._layout, card._devices.Count, card.Scale).ElementAt(index)) : Rectangle.Empty;

        public override AccessibleStates State =>
            AccessibleStates.Focusable
            | (Valid && card.Index(card._focused) == index ? AccessibleStates.Focused : 0)
            | (Expandable ? Expanded ? AccessibleStates.Expanded : AccessibleStates.Collapsed : 0);

        public override string? DefaultAction => Expandable ? Expanded ? "Collapse" : "Expand" : null;

        public override string? Description =>
            Expanded && card._timelines[index] is { } timeline ? HistoryChart.Summary(timeline, HistoryChart.Start(timeline, card._now), card._now) : null;

        public override void DoDefaultAction()
        {
            if (Expandable) card.Expand(card._devices[index].Id);
        }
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
    // The open tile as drawn without a reading pointed at, so pointing along its chart only draws the reading's guide
    // and dot over it, not the whole tile twice.
    sealed record ChartTile(object Key, Bitmap Whole, Bitmap Over, Bitmap? OverWhite) : IDisposable
    {
        public void Dispose()
        {
            Whole.Dispose();
            if (Over != Whole) Over.Dispose();
            OverWhite?.Dispose();
        }
    }

    ChartTile? _chartTile;

    // The open tile as last put on the canvas, so a move of the pointer only changes the band its chart is in.
    object? _chartTileShown;

    /// <returns>The part of the canvas that changed.</returns>
    Rectangle RenderChartTile(Bitmap canvas, int index, Rectangle tile, DeviceStatus device, TileState state, Chart chart, Color overlay, bool seeThrough, Fonts fonts, Style style)
    {
        var plain = state with { Chart = chart with { Pointed = null } };
        var key = (index, plain, tile.Size, overlay, seeThrough, style);
        if (_chartTile is not { } drawn || !drawn.Key.Equals(key))
        {
            _chartTile?.Dispose();
            if (seeThrough)
            {
                var overBlack = DrawBox(device, plain, tile.Size, Color.Black, Theme.Over(overlay, Color.Black), fonts, style, System.Drawing.Text.TextRenderingHint.AntiAliasGridFit);
                var overWhite = DrawBox(device, plain, tile.Size, Color.White, Theme.Over(overlay, Color.White), fonts, style, System.Drawing.Text.TextRenderingHint.AntiAliasGridFit);
                var whole = new Bitmap(tile.Width, tile.Height, PixelFormat.Format32bppArgb);
                Combine(whole, Point.Empty, overBlack, overWhite);
                drawn = new(key, whole, overBlack, overWhite);
            }
            else
            {
                var box = DrawBox(device, plain, tile.Size, Theme.Card, Theme.Over(overlay, Theme.Card), fonts, style, System.Drawing.Text.TextRenderingHint.ClearTypeGridFit);
                drawn = new(key, box, box, null);
            }
            _chartTile = drawn;
        }
        Copy(canvas, tile.Location, drawn.Whole);
        // Just the band the guide and dot are in changes as the pointer moves.
        var plot = Plot(ChartArea(new Rectangle(Point.Empty, tile.Size), Scale), fonts, Scale);
        var band = Rectangle.Intersect(Rectangle.Inflate(plot, Scale(8), Scale(8)), new Rectangle(Point.Empty, tile.Size));
        var changed = Equals(_chartTileShown, key) ? new Rectangle(tile.X + band.X, tile.Y + band.Y, band.Width, band.Height) : tile;
        _chartTileShown = key;
        if (chart.Pointed is not { } pointed) return changed;

        var start = HistoryChart.Start(chart.Timeline, chart.Now);
        Bitmap Pointed(Bitmap from)
        {
            var part = from.Clone(band, PixelFormat.Format24bppRgb);
            using var g = Graphics.FromImage(part);
            g.TranslateTransform(-band.X, -band.Y);
            DrawPointed(g, plot, start, chart.Now, pointed, Scale, style);
            return part;
        }
        var at = new Point(tile.X + band.X, tile.Y + band.Y);
        using var over = Pointed(drawn.Over);
        if (drawn.OverWhite is null)
        {
            Copy(canvas, at, over);
            return changed;
        }
        using var overWhitePart = Pointed(drawn.OverWhite);
        Combine(canvas, at, over, overWhitePart);
        return changed;
    }

    nint _canvasBits;

    // Hands the canvas to Windows, or the parts of it that changed: in its own bitmap, kept from one drawing to the
    // next, with each pixel's color multiplied by how solid it is, as Windows wants it.
    void Publish(Bitmap canvas, List<Rectangle> changed)
    {
        var whole = new Rectangle(Point.Empty, canvas.Size);
        if (_canvas == 0 || _canvasSize != canvas.Size)
        {
            if (_canvas != 0) DeleteObject(_canvas);
            var header = new BitmapInfoHeader { Size = sizeof(BitmapInfoHeader), Width = canvas.Width, Height = -canvas.Height, Planes = 1, BitCount = 32 };
            _canvas = CreateDIBSection(0, header, 0, out _canvasBits, 0, 0);
            if (_canvas == 0) throw new System.ComponentModel.Win32Exception();
            _canvasSize = canvas.Size;
            changed = [whole];
        }
        GdiFlush();
        foreach (var part in changed.Select(c => Rectangle.Intersect(c, whole)).Where(c => !c.IsEmpty))
        {
            var source = canvas.LockBits(part, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (var y = 0; y < part.Height; y++)
                {
                    var s = (byte*)source.Scan0 + y * source.Stride;
                    var t = (byte*)_canvasBits + ((part.Y + y) * canvas.Width + part.X) * 4;
                    for (var x = 0; x < part.Width; x++, s += 4, t += 4)
                    {
                        var alpha = s[3];
                        t[0] = (byte)((s[0] * alpha + 127) / 255);
                        t[1] = (byte)((s[1] * alpha + 127) / 255);
                        t[2] = (byte)((s[2] * alpha + 127) / 255);
                        t[3] = alpha;
                    }
                }
            }
            finally
            {
                canvas.UnlockBits(source);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfoHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ColorsUsed, ColorsImportant;
    }

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial nint CreateDIBSection(nint dc, in BitmapInfoHeader header, uint usage, out nint bits, nint section, uint offset);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GdiFlush();

    /// <summary>Puts an image into the canvas as it is, pixel for pixel, see-through parts included.</summary>
    internal static void Copy(Bitmap canvas, Point at, Bitmap image)
    {
        var size = image.Size;
        var source = image.LockBits(new(Point.Empty, size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var target = canvas.LockBits(new(at, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (var y = 0; y < size.Height; y++)
                Buffer.MemoryCopy((byte*)source.Scan0 + y * source.Stride, (byte*)target.Scan0 + y * target.Stride, size.Width * 4, size.Width * 4);
        }
        finally
        {
            image.UnlockBits(source);
            canvas.UnlockBits(target);
        }
    }

    // Draws the card, or just the given tiles over it as last drawn.
    void Render(Fonts fonts, Style style, int[]? only = null)
    {
        // While transparency effects are off, the background is turned off and the card drawn solid, in Windows' own
        // card colors, rather than in whatever Windows shows instead of its background then.
        var seeThrough = !Theme.HighContrast && Theme.Transparency;
        var changed = new List<Rectangle>();
        if (only is null || _image is null || _image.Size != _layout.Size || _imageSeeThrough != seeThrough)
        {
            changed.Add(new Rectangle(Point.Empty, _layout.Size));
            _chartTileShown = null;
            only = null;
            _image?.Dispose();
            _image = new Bitmap(_layout.Size.Width, _layout.Size.Height, PixelFormat.Format32bppArgb);
            _imageSeeThrough = seeThrough;
            using var g = Graphics.FromImage(_image);
            g.Clear(seeThrough ? Color.Transparent : Theme.Card);
        }
        var canvas = _image;
        var i = -1;
        foreach (var tile in Boxes(_layout, _devices.Count, Scale))
        {
            i++;
            if (only is not null && !only.Contains(i)) continue;
            var state = i < _devices.Count ? State(i) : null;
            var device = i < _devices.Count ? _devices[i] : null;
            // A tile that opens lights up under the pointer, as Windows' own do.
            var overlay = state is { Hovered: true, Expandable: true } ? Theme.TileHoverOverlay : Theme.TileOverlay;
            if (device is not null && state?.Chart is { } chart)
            {
                changed.Add(RenderChartTile(canvas, i, tile, device, state, chart, overlay, seeThrough, fonts, style));
                continue;
            }
            changed.Add(tile);
            if (!seeThrough)
            {
                using var box = DrawBox(device, state, tile.Size, Theme.Card, Theme.Over(overlay, Theme.Card), fonts, style, System.Drawing.Text.TextRenderingHint.ClearTypeGridFit);
                using var g = Graphics.FromImage(canvas);
                g.DrawImageUnscaled(box, tile.Location);
                continue;
            }
            // A box that shows through can't be drawn as such with smoothed text; drawn over black and over white
            // instead, how much the two differ says how much of each pixel shows through.
            using var overBlack = DrawBox(device, state, tile.Size, Color.Black, Theme.Over(overlay, Color.Black), fonts, style, System.Drawing.Text.TextRenderingHint.AntiAliasGridFit);
            using var overWhite = DrawBox(device, state, tile.Size, Color.White, Theme.Over(overlay, Color.White), fonts, style, System.Drawing.Text.TextRenderingHint.AntiAliasGridFit);
            Combine(canvas, tile.Location, overBlack, overWhite);
        }
        Publish(canvas, changed);
        Backdrop(seeThrough);
    }

    // A device's box, drawn on an image of what's behind it: outside its rounded corners, that shows.
    Bitmap DrawBox(DeviceStatus? device, TileState? state, Size size, Color behind, Color color, Fonts fonts, Style style, System.Drawing.Text.TextRenderingHint text)
    {
        var box = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(box);
        g.TextRenderingHint = text;
        g.Clear(behind);
        DrawBox(g, device, new Rectangle(Point.Empty, size), _layout, fonts, Scale, style with { Box = color }, state);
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
        var y = outer;
        for (var i = 0; i < Math.Max(1, devices); i++)
        {
            var height = layout.TileHeight + (i == layout.Expanded ? layout.ChartHeight : 0);
            yield return new Rectangle(outer, y, layout.TileWidth, height);
            y += height + scale(TileGap100);
        }
    }

    /// <summary>Draws the card: a box for each device on the card's background.</summary>
    /// <param name="states">How each device's tile shows, e.g. with its chart open; as usual if none.</param>
    internal static void DrawCard(Graphics g, Size size, IReadOnlyList<DeviceStatus> devices, Tiles layout, Fonts fonts, Func<int, int> scale, Style style, IReadOnlyList<TileState>? states = null)
    {
        g.Clear(Theme.Card);
        var i = 0;
        foreach (var box in Boxes(layout, devices.Count, scale))
        {
            var state = states is not null && i < states.Count ? states[i] : null;
            DrawBox(g, devices.Count > 0 ? devices[i++] : null, box, layout, fonts, scale, style, state);
        }
    }

    // A device's box, or with none, the box that says no devices were found.
    static void DrawBox(Graphics g, DeviceStatus? device, Rectangle box, Tiles layout, Fonts fonts, Func<int, int> scale, Style style, TileState? state = null)
    {
        if (device is not null)
        {
            DrawTile(g, device, box, layout, fonts, scale, style, state);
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
    /// <param name="expanded">The tile showing its chart, or -1.</param>
    /// <param name="chevrons">Whether any tile opens, so each gets room for a chevron.</param>
    internal static Tiles Arrange(IReadOnlyList<DeviceStatus> devices, Func<int, int> scale, Func<string, Kind, int> measure, int expanded = -1, bool chevrons = false)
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

        var chevron = chevrons ? scale(ChevronGap100) + scale(Chevron100) : 0;
        var tileWidth = padding + scale(Ring100) + scale(RingGap100) + text + chevron + padding;
        var tileHeight = padding + scale(Ring100) + padding;
        expanded = expanded < devices.Count ? expanded : -1;
        var chart = expanded >= 0 ? scale(ChartGap100) + scale(Plot100) + scale(AxisGap100) + scale(LabelSize100 + 4) : 0;
        var height = outer + devices.Count * tileHeight + chart + (devices.Count - 1) * scale(TileGap100) + outer;
        return new(new(outer + tileWidth + outer, height), tileWidth, tileHeight, text, x, expanded, chart, chevron);
    }

    /// <summary>
    /// Draws a device's tile. The ring is the one in the tray icon. The name's top and the labels' bottom are on the
    /// ring's top and bottom edges, to the pixel: text is placed by where it really draws, not by its line height.
    /// </summary>
    internal static void DrawTile(Graphics g, DeviceStatus device, Rectangle tile, Tiles layout, Fonts fonts, Func<int, int> scale, Style style, TileState? state = null)
    {
        Fill(g, tile, scale, style);
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var padding = scale(TilePadding100);
        var ring = new Rectangle(tile.X + padding, tile.Y + padding, scale(Ring100), scale(Ring100));
        DrawRing(g, device, ring, scale(100) / 100f, style.Background);
        if (state?.Focused == true) DrawFocus(g, tile, scale, style);
        g.SmoothingMode = smoothing;
        if (state?.Expandable == true && layout.Chevron > 0) DrawChevron(g, ring, tile, open: state.Chart is not null, scale);
        if (state?.Chart is { } chart) DrawChart(g, ChartArea(tile, scale), chart, device, fonts, scale, style);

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

    // Windows' focus rectangle: two pixels in the text's color, just inside the box.
    static void DrawFocus(Graphics g, Rectangle tile, Func<int, int> scale, Style style)
    {
        var width = Math.Max(2, scale(2));
        var inner = Rectangle.Inflate(tile, -width / 2 - 1, -width / 2 - 1);
        using var pen = new Pen(Theme.Text, width);
        if (!style.Rounded)
        {
            g.DrawRectangle(pen, inner);
            return;
        }
        using var shape = Rounded(inner, scale(style.Corner100));
        g.DrawPath(pen, shape);
    }

    // Windows' chevron, down to open the chart and up to close it, at the tile's end beside the ring.
    static void DrawChevron(Graphics g, Rectangle ring, Rectangle tile, bool open, Func<int, int> scale)
    {
        const string down = "", up = "";
        using var font = new Font(Theme.IconFont, scale(Chevron100), GraphicsUnit.Pixel);
        var glyph = open ? up : down;
        var size = TextRenderer.MeasureText(glyph, font, Size.Empty, Line);
        var ink = Ink(glyph, font);
        var x = tile.Right - scale(TilePadding100) - scale(Chevron100) + (scale(Chevron100) - size.Width) / 2;
        var y = ring.Top + ring.Height / 2 - (ink.Top + ink.Bottom + 1) / 2;
        TextRenderer.DrawText(g, glyph, font, new Point(x, y), Theme.SecondaryText, Line);
    }

    /// <summary>Where an open tile's chart goes: under its ring, across the tile.</summary>
    internal static Rectangle ChartArea(Rectangle tile, Func<int, int> scale)
    {
        var padding = scale(TilePadding100);
        var top = tile.Y + padding + scale(Ring100) + scale(ChartGap100);
        return Rectangle.FromLTRB(tile.X + padding, top, tile.Right - padding, tile.Bottom - padding);
    }

    /// <summary>The chart's plot within its area: right of the levels, above the days.</summary>
    internal static Rectangle Plot(Rectangle area, Fonts fonts, Func<int, int> scale)
    {
        var labels = fonts.Measure("100%", Kind.Label);
        var ink = Ink("100%", fonts.Label);
        // Room above for the top level's text, centered on its line.
        var top = area.Top + (ink.Bottom - ink.Top + 1) / 2;
        return Rectangle.FromLTRB(area.Left + labels + scale(AxisLabelsGap100), top, area.Right, area.Top + scale(Plot100));
    }

    /// <summary>
    /// A device's battery over time: faint lines at 0, 50 and 100%, the days below, its level in the ring's color, green
    /// while charging, and dashed where Gearfuel didn't see it: asleep, the PC off, or away.
    /// </summary>
    static void DrawChart(Graphics g, Rectangle area, Chart chart, DeviceStatus device, Fonts fonts, Func<int, int> scale, Style style)
    {
        var plot = Plot(area, fonts, scale);
        var start = HistoryChart.Start(chart.Timeline, chart.Now);
        var span = (chart.Now - start).TotalSeconds;
        float X(DateTimeOffset time) => plot.Left + (float)((time - start).TotalSeconds / span) * plot.Width;
        float Y(double percent) => plot.Top + (float)((100 - Math.Clamp(percent, 0, 100)) / 100) * plot.Height;
        var s = scale(100) / 100f;

        var ink = Ink("100%", fonts.Label);
        using (var grid = new Pen(Theme.Gridline, Math.Max(1, s)))
        {
            foreach (var level in new[] { 100, 50, 0 })
            {
                var y = Y(level);
                g.DrawLine(grid, plot.Left, y, plot.Right, y);
                var text = $"{level}%";
                TextRenderer.DrawText(g, text, fonts.Label, new Point(plot.Left - scale(AxisLabelsGap100) - fonts.Measure(text, Kind.Label), (int)Math.Round(y) - (ink.Top + ink.Bottom + 1) / 2), Theme.SecondaryText, Line);
            }
        }

        // Every so many days when they're narrow; their names start just under the plot.
        var widest = fonts.Measure(chart.Now - start <= TimeSpan.FromDays(8) ? "Wed" : "Dec 30", Kind.Label) + scale(12);
        var every = (int)Math.Ceiling(widest / (plot.Width / ((chart.Now - start).TotalDays)));
        // Each under the middle of its day, so they're evenly spaced; one that doesn't fit there, at an end, is left out.
        var dayY = plot.Bottom + scale(AxisGap100) - ink.Top;
        var free = plot.Left - scale(4);
        foreach (var (at, text) in HistoryChart.Days(start, chart.Now, every))
        {
            var width = fonts.Measure(text, Kind.Label);
            var x = (int)Math.Round(X(at)) - width / 2;
            if (x < free || x + width > area.Right) continue;
            TextRenderer.DrawText(g, text, fonts.Label, new Point(x, dayY), Theme.SecondaryText, Line);
            free = x + width + scale(12);
        }

        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var clip = g.Clip;
        g.SetClip(Rectangle.FromLTRB(plot.Left, area.Top, plot.Right + scale(4), plot.Bottom + scale(4)));
        var color = Theme.For(Tone.Normal);
        using var use = new Pen(color, 1.75f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var charging = new Pen(Theme.For(Tone.Charging), 2.25f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var unwatched = new Pen(Theme.SecondaryText, 1.25f * s) { DashPattern = [3, 3] };
        var lines = HistoryChart.Lines(chart.Timeline, start, chart.Now);
        foreach (var (from, to, kind) in lines)
        {
            var pen = kind switch { HistoryChart.Kind.Charging => charging, HistoryChart.Kind.Unwatched => unwatched, _ => use };
            g.DrawLine(pen, X(from.Time), Y(from.Percent), X(to.Time), Y(to.Percent));
        }
        // A single reading, as for a device just found, shows as a dot.
        var shown = HistoryChart.Shown(chart.Timeline, start);
        if (shown.Count == 1 && lines.All(l => l.Kind == HistoryChart.Kind.Unwatched))
        {
            var r = 2.5f * s;
            using var dot = new SolidBrush(color);
            g.FillEllipse(dot, X(shown[0].Time) - r, Y(shown[0].Percent) - r, 2 * r, 2 * r);
        }
        g.Clip = clip;

        g.SmoothingMode = smoothing;
        if (chart.Pointed is { } pointed) DrawPointed(g, plot, start, chart.Now, pointed, scale, style);
    }

    // The reading under the pointer: a line down to the days, and a dot on it.
    static void DrawPointed(Graphics g, Rectangle plot, DateTimeOffset start, DateTimeOffset now, Reading pointed, Func<int, int> scale, Style style)
    {
        var s = scale(100) / 100f;
        var at = Dot(plot, start, now, pointed);
        var (x, y) = (at.X, at.Y);
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var guide = new Pen(Color.FromArgb(0x80, Theme.Text), Math.Max(1, s));
        g.DrawLine(guide, x, plot.Top, x, plot.Bottom);
        var r = 4f * s;
        using var dot = new SolidBrush(Theme.For(pointed.Charging ? Tone.Charging : Tone.Normal));
        using var edge = new Pen(style.Background, 1.5f * s);
        g.FillEllipse(dot, x - r, y - r, 2 * r, 2 * r);
        g.DrawEllipse(edge, x - r, y - r, 2 * r, 2 * r);
        g.SmoothingMode = smoothing;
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
