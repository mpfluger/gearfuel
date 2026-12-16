using System.Drawing;

namespace Gearfuel.Tests;

public class FlyoutTests
{
    static readonly DeviceStatus Mouse = new("mouse", "Razer DeathAdder V3 HyperSpeed", 34, false, new(TimeSpan.FromHours(42)), TimeSpan.Zero);

    [Fact]
    public void UseColumn_ShowsWhatIsKnownAboutTheBattery()
    {
        static (string, string)? Use(int percent = 60, bool charging = false, TimeLeft? left = null, int minutesSinceSeen = 0) =>
            Flyout.UseColumn(new("id", "Device", percent, charging, left, TimeSpan.FromMinutes(minutesSinceSeen)));

        Assert.Equal(("Charging", "Full"), Use(100, charging: true));
        Assert.Equal(("Remaining", "Learning…"), Use());
        Assert.Equal(("Remaining", "40h+"), Use(left: new(TimeSpan.FromHours(40), AtLeast: true)));
        Assert.Equal(("Remaining", "100h+"), Use(left: new(TimeSpan.FromHours(600), AtLeast: true))); // capped
        Assert.Equal(("Remaining", "40h"), Use(left: new(TimeSpan.FromHours(40))));
        Assert.Equal(("Remaining", "150h"), Use(left: new(TimeSpan.FromHours(150)))); // in hours, not days
        Assert.Equal(("Remaining", "45m"), Use(left: new(TimeSpan.FromMinutes(45))));
        Assert.Equal(("Until full", "1h"), Use(charging: true, left: new(TimeSpan.FromMinutes(90))));
        Assert.Equal(("Until full", "Learning…"), Use(charging: true));
        // Asleep for an hour: still its time left, not how long ago it answered.
        Assert.Equal(("Remaining", "40h"), Use(left: new(TimeSpan.FromHours(40)), minutesSinceSeen: 59));
    }

    [Fact]
    public void PaceColumn_ShowsHowLongTheUseLeftLasts_AtTheUsualUse()
    {
        static string? Pace(TimeLeft? pace) => Flyout.PaceColumn(Mouse with { AtYourPace = pace })?.Value;

        Assert.Null(Pace(null)); // not used on a whole day yet, or charging
        Assert.Equal("18h", Pace(new(TimeSpan.FromHours(18))));
        Assert.Equal("9 days", Pace(new(TimeSpan.FromDays(9))));
        Assert.Equal("3 weeks", Pace(new(TimeSpan.FromDays(21))));
        Assert.Equal("3 weeks+", Pace(new(TimeSpan.FromDays(21), AtLeast: true)));
        Assert.Equal("12 weeks+", Pace(new(TimeSpan.FromDays(200)))); // capped
    }

    [Fact]
    public void Card_FitsTheLongestName_UpToALimit_AndLinesUpTheColumnsOnEveryTile()
    {
        static int Measure(string text, Flyout.Kind kind) => text.Length * 9;
        DeviceStatus keys = new("keys", "PRO X TKL", 48, false, new(TimeSpan.FromHours(65)), TimeSpan.Zero);
        var paced = Mouse with { AtYourPace = new(TimeSpan.FromDays(9)) };

        var learning = Flyout.Arrange([keys, Mouse], scale: px => px, Measure);
        var withPace = Flyout.Arrange([keys, paced], scale: px => px, Measure);
        var longName = Flyout.Arrange([Mouse with { Name = "Razer DeathAdder V3 HyperSpeed Wireless Gaming Mouse" }], scale: px => px, Measure);

        Assert.Equal(Measure(Mouse.Name, Flyout.Kind.Name), learning.TextWidth); // the name's whole width
        Assert.Equal(2, learning.ColumnX.Length); // no device has a pace yet
        Assert.Equal(3, withPace.ColumnX.Length);
        Assert.Equal(320, longName.TextWidth); // cut short past the limit

        // Each column starts past the widest text of the one before it: "Until empty" is never cut short.
        Assert.True(withPace.ColumnX[1] >= Measure("Battery", Flyout.Kind.Label) + 16);
        Assert.True(withPace.ColumnX[2] >= withPace.ColumnX[1] + Measure("Remaining", Flyout.Kind.Label) + 16);
        Assert.True(withPace.ColumnX[2] + Measure("Until empty", Flyout.Kind.Label) <= withPace.TextWidth);
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(125, true)]
    [InlineData(150, true)]
    [InlineData(200, true)]
    [InlineData(100, false)]
    [InlineData(125, false)]
    [InlineData(150, false)]
    [InlineData(200, false)]
    public void Tile_TextStartsAndEndsWhereTheRingDoes(int scaling, bool windows11)
    {
        int Scale(int pixels) => (int)Math.Round(pixels * scaling / 100f);
        var style = windows11 ? Flyout.Style.Windows11 : Flyout.Style.Windows10;
        // Full, so the ring's own color reaches its bottom, rather than its faint track.
        var device = Mouse with { Percent = 100, AtYourPace = new(TimeSpan.FromDays(9)) };
        using var fonts = new Flyout.Fonts(Scale, style);
        var layout = Flyout.Arrange([device], Scale, fonts.Measure);
        var tile = new Rectangle(0, 0, layout.TileWidth, layout.TileHeight);
        using var bitmap = new Bitmap(tile.Width, tile.Height);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(style.Background);
            Flyout.DrawTile(g, device, tile, layout, fonts, Scale, style);
        }

        var ringRight = Scale(14) + Scale(52);
        var ring = Rows(bitmap, 0, ringRight, Theme.For(Tone.Normal), style.Background);
        var text = Rows(bitmap, ringRight + Scale(14) / 2, tile.Width, Theme.SecondaryText, style.Background);

        Assert.Equal(ring, text);
    }

    [Fact]
    public void Card_ShowsEachDevice_OnABoxOfItsOwn_OnBothWindows()
    {
        int Scale(int pixels) => pixels;
        var devices = new[] { Mouse, Mouse with { Name = "Keyboard" } };
        foreach (var style in new[] { Flyout.Style.Windows11, Flyout.Style.Windows10 })
        {
            using var fonts = new Flyout.Fonts(Scale, style);
            var layout = Flyout.Arrange(devices, Scale, fonts.Measure);
            using var bitmap = new Bitmap(layout.Size.Width, layout.Size.Height);
            using (var g = Graphics.FromImage(bitmap))
                Flyout.DrawCard(g, layout.Size, devices, layout, fonts, Scale, style);

            var boxes = Flyout.Boxes(layout, devices.Length, Scale).ToList();
            Assert.Equal(2, boxes.Count);
            // Between the boxes, the card's background; inside one, right of its text, the box.
            var between = bitmap.GetPixel(layout.Size.Width / 3, boxes[0].Bottom + (boxes[1].Top - boxes[0].Bottom) / 2);
            var inside = bitmap.GetPixel(boxes[0].Right - 4, boxes[0].Top + boxes[0].Height / 2);
            Assert.Equal(Theme.Card.ToArgb(), between.ToArgb());
            Assert.Equal(Theme.Tile.ToArgb(), inside.ToArgb());
        }
    }

    [Fact]
    public void AnOpenTile_GrowsByItsChart_AndTilesThatOpen_GetRoomForAChevron()
    {
        int Scale(int pixels) => pixels;
        var devices = new[] { Mouse, Mouse with { Id = "keyboard", Name = "Keyboard" } };
        using var fonts = new Flyout.Fonts(Scale, Flyout.Style.Windows11);
        var closed = Flyout.Arrange(devices, Scale, fonts.Measure);
        var withChevrons = Flyout.Arrange(devices, Scale, fonts.Measure, chevrons: true);
        var open = Flyout.Arrange(devices, Scale, fonts.Measure, expanded: 0, chevrons: true);

        Assert.True(withChevrons.TileWidth > closed.TileWidth);
        Assert.Equal(closed.TextWidth, withChevrons.TextWidth);
        Assert.Equal(closed.Size.Height + open.ChartHeight, open.Size.Height);
        var boxes = Flyout.Boxes(open, devices.Length, Scale).ToList();
        Assert.Equal(open.TileHeight + open.ChartHeight, boxes[0].Height);
        Assert.Equal(open.TileHeight, boxes[1].Height);
        Assert.Equal(open.Size.Height - 12, boxes[1].Bottom);
    }

    [Fact]
    public void AClickOnAnOpenTilesChart_FindsThatTile_SoItCloses()
    {
        int Scale(int pixels) => pixels;
        var devices = new[] { Mouse, Mouse with { Id = "keyboard", Name = "Keyboard" } };
        using var fonts = new Flyout.Fonts(Scale, Flyout.Style.Windows11);
        var open = Flyout.Arrange(devices, Scale, fonts.Measure, expanded: 0, chevrons: true);
        var boxes = Flyout.Boxes(open, devices.Length, Scale).ToList();
        var tile = boxes[0];
        var chart = Flyout.Plot(Flyout.ChartArea(tile, Scale), fonts, Scale);

        Assert.Equal(0, Flyout.TileAt(open, devices.Length, Scale, new(chart.Left + chart.Width / 2, chart.Top + chart.Height / 2)));
        Assert.Equal(0, Flyout.TileAt(open, devices.Length, Scale, new(tile.Left + 4, tile.Bottom - 2)));
        Assert.Equal(1, Flyout.TileAt(open, devices.Length, Scale, new(tile.Left + 4, boxes[1].Top + 2)));
        // Between tiles: none.
        Assert.True(boxes[1].Top > tile.Bottom);
        Assert.Equal(-1, Flyout.TileAt(open, devices.Length, Scale, new(tile.Left + 4, tile.Bottom)));
    }

    [Fact]
    public void AReadingsTooltip_IsAboveItsDot_OrBelowIfItWouldCoverTheName()
    {
        var tip = new Size(200, 40);

        // Room above: centered over the dot, clear of it.
        Assert.Equal(new Point(400, 150), Flyout.TipAt(new PointF(500, 200), tip, top: 100, gap: 10));
        // A reading near the top of the chart: below its dot instead, rather than over the device's name.
        Assert.Equal(new Point(400, 130), Flyout.TipAt(new PointF(500, 120), tip, top: 100, gap: 10));
    }

    [Fact]
    public void AReadingsDot_IsWhereItsTimeAndLevelAre()
    {
        var plot = new Rectangle(100, 50, 700, 100);
        var start = new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);
        var now = start.AddDays(7);

        Assert.Equal(new PointF(100, 50), Flyout.Dot(plot, start, now, new Reading(start, 100, false)));
        Assert.Equal(new PointF(450, 100), Flyout.Dot(plot, start, now, new Reading(start.AddDays(3.5), 50, false)));
        Assert.Equal(new PointF(800, 150), Flyout.Dot(plot, start, now, new Reading(now, 0, false)));
    }

    [Theory]
    [InlineData(-1, 1, true, 0)] // no tile yet: the first
    [InlineData(-1, -1, true, 2)] // or the last, backwards
    [InlineData(0, 1, false, 0)] // the first key shows the focus where it is, on the first tile as the card opens
    [InlineData(0, 1, true, 1)]
    [InlineData(2, 1, true, 0)] // round from the last to the first
    [InlineData(0, -1, true, 2)]
    public void TheFocus_MovesBetweenTiles(int from, int by, bool shown, int to) =>
        Assert.Equal(to, Flyout.NextFocus(from, count: 3, by, shown));

    [Fact]
    public void AnOpenTile_DrawsItsChart_InTheRingsColor()
    {
        int Scale(int pixels) => pixels;
        var now = DateTimeOffset.Now;
        var timeline = new Timeline(
        [
            new Reading(now.AddDays(-3), 90, false, AfterGap: true),
            new Reading(now.AddDays(-1), 40, false),
            new Reading(now, 34, false),
        ], []);
        var style = Flyout.Style.Windows11;
        using var fonts = new Flyout.Fonts(Scale, style);
        var layout = Flyout.Arrange([Mouse], Scale, fonts.Measure, expanded: 0, chevrons: true);
        using var bitmap = new Bitmap(layout.Size.Width, layout.Size.Height);
        using (var g = Graphics.FromImage(bitmap))
            Flyout.DrawCard(g, layout.Size, [Mouse], layout, fonts, Scale, style, [new(Expandable: true, Chart: new(timeline, now))]);

        var plot = Flyout.Plot(Flyout.ChartArea(Flyout.Boxes(layout, 1, Scale).Single(), Scale), fonts, Scale);
        var line = Theme.For(Tone.Normal);
        // Where the line is in a column: its row, and how near its color is to the ring's.
        (int Row, int Distance) LineAt(int x) => Enumerable.Range(plot.Top, plot.Height + 1)
            .Select(y => (y, Distance(bitmap.GetPixel(x, y), line))).MinBy(p => p.Item2);
        int Distance(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

        // At the last day, the line is about a third of the way up: near 34%.
        var end = Enumerable.Range(plot.Right - 6, 5).Select(LineAt).MinBy(p => p.Distance);
        Assert.True(end.Distance < 60, $"no line near the end: {end}");
        Assert.InRange(end.Row, plot.Bottom - plot.Height * 0.40, plot.Bottom - plot.Height * 0.28);
        // Known for three days, the chart spans those: the line starts at its left edge, near 90%.
        var first = Enumerable.Range(plot.Left + 2, 5).Select(LineAt).MinBy(p => p.Distance);
        Assert.True(first.Distance < 60, $"no line at the start: {first}");
        Assert.InRange(first.Row, plot.Top, plot.Top + plot.Height * 0.2);
    }

    static bool Near(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) < 60;

    [Fact]
    public void SeeThroughBox_KeepsHowMuchShowsThrough_AndSolidTextStaysSolid()
    {
        var overlay = Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF);
        using var overBlack = new Bitmap(2, 1, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using var overWhite = new Bitmap(2, 1, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        overBlack.SetPixel(0, 0, Theme.Over(overlay, Color.Black)); // the box
        overWhite.SetPixel(0, 0, Theme.Over(overlay, Color.White));
        overBlack.SetPixel(1, 0, Color.FromArgb(200, 200, 200)); // its text
        overWhite.SetPixel(1, 0, Color.FromArgb(200, 200, 200));
        using var canvas = new Bitmap(3, 1);

        Flyout.Combine(canvas, new Point(1, 0), overBlack, overWhite);

        Assert.Equal(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF).ToArgb(), canvas.GetPixel(1, 0).ToArgb());
        Assert.Equal(Color.FromArgb(255, 200, 200, 200).ToArgb(), canvas.GetPixel(2, 0).ToArgb());
    }

    [Fact]
    public void Card_WithoutDevices_SaysSo_OnABox()
    {
        int Scale(int pixels) => pixels;
        using var fonts = new Flyout.Fonts(Scale, Flyout.Style.Windows10);
        var layout = Flyout.Arrange([], Scale, fonts.Measure);

        var box = Assert.Single(Flyout.Boxes(layout, 0, Scale));
        Assert.Equal(layout.Size, new Size(box.Right + 12, box.Bottom + 12));
    }

    [Theory]
    [InlineData(0, 0, 1920, 1040, "Bottom")]
    [InlineData(0, 40, 1920, 1040, "Top")]
    [InlineData(60, 0, 1860, 1080, "Left")]
    [InlineData(0, 0, 1860, 1080, "Right")]
    public void TaskbarEdge_IsWhereTheScreenIsntFree(int left, int top, int width, int height, string edge)
    {
        Assert.Equal(edge, Flyout.TaskbarEdge(new Rectangle(0, 0, 1920, 1080), new Rectangle(left, top, width, height)).ToString());
    }

    [Theory]
    [InlineData(0, 0, 1920, 1040, 0, 1520, 740)] // taskbar at the bottom: in the bottom right corner, on it
    [InlineData(0, 40, 1920, 1040, 0, 1520, 40)] // at the top: top right
    [InlineData(60, 0, 1860, 1080, 0, 60, 780)] // on the left: bottom left
    [InlineData(0, 0, 1860, 1080, 0, 1460, 780)] // on the right: bottom right
    [InlineData(0, 0, 1920, 1040, 12, 1508, 728)] // Windows 11: apart from the taskbar and the edge
    [InlineData(0, 0, 1920, 1080, 0, 1500, 780)] // a taskbar that hides itself: by the icon, kept on the screen
    public void Card_SitsInTheTaskbarsCorner_LikeWindowsFlyouts(int left, int top, int width, int height, int gap, int x, int y)
    {
        var placed = Flyout.Place(new Size(400, 300), icon: new Point(1700, 1060), new Rectangle(0, 0, 1920, 1080), new Rectangle(left, top, width, height), gap);

        Assert.Equal(new Point(x, y), placed.Location);
    }

    [Fact]
    public void DeviceLine_ReadsWhatTheCardShows()
    {
        var left = new TimeLeft(TimeSpan.FromHours(1));
        DeviceStatus pad = new("pad", "DualShock 4", 37, false, left, TimeSpan.Zero) { AtYourPace = new(TimeSpan.FromDays(21)) };

        Assert.Equal("DualShock 4: 37%, 1h of use, 3 weeks until empty", Flyout.DeviceLine(pad));
        Assert.Equal("DualShock 4: 37%, 100h+ of use", Flyout.DeviceLine(pad with { TimeLeft = new(TimeSpan.FromHours(150), AtLeast: true), AtYourPace = null }));
        Assert.Equal("DualShock 4: 37%", Flyout.DeviceLine(pad with { TimeLeft = null, AtYourPace = null })); // still learning
        Assert.Equal("DualShock 4: 60%, 40m until full", Flyout.DeviceLine(pad with { Percent = 60, Charging = true, TimeLeft = new(TimeSpan.FromMinutes(40)) }));
        Assert.Equal("DualShock 4: 60%, charging", Flyout.DeviceLine(pad with { Percent = 60, Charging = true, TimeLeft = null }));
        Assert.Equal("DualShock 4: 81%, at least 23m until full", Flyout.DeviceLine(pad with { Percent = 81, Charging = true, TimeLeft = new(TimeSpan.FromMinutes(23), AtLeast: true) }));
        Assert.Equal(("Until full", "23m+"), Flyout.UseColumn(pad with { Percent = 81, Charging = true, TimeLeft = new(TimeSpan.FromMinutes(23), AtLeast: true) }));
        Assert.Equal("DualShock 4: 100%, full", Flyout.DeviceLine(pad with { Percent = 100, Charging = true }));
    }

    // The first and last rows with a pixel at least halfway from the tile's color to the given one.
    static (int Top, int Bottom) Rows(Bitmap bitmap, int fromX, int toX, Color ink, Color background)
    {
        static int Distance(Color a, Color b) => Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));
        var half = Distance(ink, background) / 2.0;
        int top = -1, bottom = -1;
        for (var y = 0; y < bitmap.Height; y++)
            for (var x = fromX; x < toX; x++)
            {
                if (Distance(bitmap.GetPixel(x, y), background) < half) continue;
                if (top < 0) top = y;
                bottom = y;
                break;
            }
        return (top, bottom);
    }

    [Fact]
    public void ADeviceWithoutALevel_SaysWhy_AndFitsOnTheCard()
    {
        var pad = new DeviceStatus("pad", "DualShock 4", 0, false, null, TimeSpan.Zero) { NoLevel = "Battery shows once Steam or a game uses it" };

        Assert.Equal("DualShock 4: battery shows once Steam or a game uses it", Flyout.DeviceLine(pad));
        // Labels are smaller than names: about 6 px a letter at 100%.
        static int Measure(string text, Flyout.Kind kind) => text.Length * (kind == Flyout.Kind.Label ? 6 : 9);
        var alone = Flyout.Arrange([pad], scale: px => px, Measure);
        Assert.True(alone.TextWidth >= Measure(pad.NoLevel, Flyout.Kind.Label));
    }
}
