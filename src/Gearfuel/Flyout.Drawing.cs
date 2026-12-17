using System.Drawing.Drawing2D;

namespace Gearfuel;

// The card's layout and drawing: where each box, column and chart goes, and how each is drawn, the same for the card on
// screen, its tests and its screenshots.
sealed partial class Flyout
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
    const int Chevron100 = 12, ChevronGap100 = 12;
    const int ChartGap100 = 16, Plot100 = 72, AxisGap100 = 6, AxisLabelsGap100 = 8;
    // How far, side to side, the pointer reaches for a reading on a chart.
    const int Snap100 = 12;
    internal const string NoDevices = "No devices with a battery found";
    // After the name of a device that hasn't answered for a while, shown with its last reading.
    const string Asleep = " · Asleep";
    // Beyond this, how long a device lasts no longer matters for when to charge it.
    static readonly TimeSpan MaxPace = TimeSpan.FromDays(12 * 7);

    const TextFormatFlags Line = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    /// <summary>The card's size and where each column starts beside the ring, in pixels for the card's monitor.</summary>
    /// <param name="Expanded">The tile showing its chart, which makes it taller by <paramref name="ChartHeight"/>; -1 for none.</param>
    /// <param name="Chevron">Room for the chevron at the end of each tile; 0 when no device has a history.</param>
    internal sealed record Tiles(Size Size, int TileWidth, int TileHeight, int TextWidth, int[] ColumnX, int Expanded = -1, int ChartHeight = 0, int Chevron = 0);

    /// <summary>How a tile shows: under the pointer, with the keyboard's focus, and with its chart, if open.</summary>
    internal sealed record TileState(bool Hovered = false, bool Focused = false, bool Expandable = false, Chart? Chart = null);

    /// <summary>A device's chart: its history until now, and the reading under the pointer.</summary>
    internal sealed record Chart(Timeline Timeline, DateTimeOffset Now, HistoryChart.OnLine? Pointed = null);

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

    /// <summary>Where a reading's dot is on a chart's plot.</summary>
    internal static PointF Dot(Rectangle plot, DateTimeOffset start, DateTimeOffset now, Reading reading) =>
        new(PlotX(plot, start, now, reading.Time), PlotY(plot, reading.Percent));

    // Across a chart's plot, its days from the start until now; up it, the level from 0 to 100%.
    static float PlotX(Rectangle plot, DateTimeOffset start, DateTimeOffset now, DateTimeOffset time) =>
        plot.Left + (float)((time - start).TotalSeconds / (now - start).TotalSeconds) * plot.Width;

    static float PlotY(Rectangle plot, double percent) => plot.Top + (float)((100 - Math.Clamp(percent, 0, 100)) / 100) * plot.Height;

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
        float X(DateTimeOffset time) => PlotX(plot, start, chart.Now, time);
        float Y(double percent) => PlotY(plot, percent);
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

    // Where the pointer is on the line: a line down to the days, and a dot on it, gray where the device wasn't seen.
    static void DrawPointed(Graphics g, Rectangle plot, DateTimeOffset start, DateTimeOffset now, HistoryChart.OnLine pointed, Func<int, int> scale, Style style)
    {
        var s = scale(100) / 100f;
        var at = Dot(plot, start, now, pointed.At);
        var (x, y) = (at.X, at.Y);
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var guide = new Pen(Color.FromArgb(0x80, Theme.Text), Math.Max(1, s));
        g.DrawLine(guide, x, plot.Top, x, plot.Bottom);
        var r = 4f * s;
        using var dot = new SolidBrush(pointed.Kind switch
        {
            HistoryChart.Kind.Charging => Theme.For(Tone.Charging),
            HistoryChart.Kind.Unwatched => Theme.SecondaryText,
            _ => Theme.For(Tone.Normal),
        });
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

    /// <summary>Hours of use left, read with its label as "42h of use", or while charging, the time until full.</summary>
    internal static (string Label, string Value)? UseColumn(DeviceStatus device) => device switch
    {
        { Charging: true, Percent: >= 100 } => ("Charging", "Full"),
        { Charging: true, TimeLeft: { AtLeast: true } left } => ("Until full", $"{TimeText.Short(left.Duration)}+"),
        { Charging: true, TimeLeft: { } left } => ("Until full", TimeText.Short(left.Duration)),
        { Charging: true } => ("Until full", "Learning…"),
        { TimeLeft: null } => ("Of use", "Learning…"), // until the forecast has enough history
        // A floor only says "plenty" beyond a point, and stays short that way.
        { TimeLeft: { AtLeast: true } left } => ("Of use", $"{TimeText.Hours(TimeSpan.FromHours(Math.Min(left.Duration.TotalHours, 100)))}+"),
        { TimeLeft: { } left } => ("Of use", TimeText.Hours(left.Duration)),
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
}
