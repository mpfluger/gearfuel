using System.Drawing;

namespace Gearfuel.Tests;

public class HoverCardTests
{
    static readonly DeviceStatus Mouse = new("mouse", "Razer DeathAdder V3 HyperSpeed", 34, false, new(TimeSpan.FromHours(42)), TimeSpan.Zero);

    [Fact]
    public void UseColumn_ShowsWhatIsKnownAboutTheBattery()
    {
        static (string, string)? Use(int percent = 60, bool charging = false, TimeLeft? left = null, int minutesSinceSeen = 0) =>
            HoverCard.UseColumn(new("id", "Device", percent, charging, left, TimeSpan.FromMinutes(minutesSinceSeen)));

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
        static string? Pace(TimeLeft? pace) => HoverCard.PaceColumn(Mouse with { AtYourPace = pace })?.Value;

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
        static int Measure(string text, HoverCard.Kind kind) => text.Length * 9;
        DeviceStatus keys = new("keys", "PRO X TKL", 48, false, new(TimeSpan.FromHours(65)), TimeSpan.Zero);
        var paced = Mouse with { AtYourPace = new(TimeSpan.FromDays(9)) };

        var learning = HoverCard.Arrange([keys, Mouse], scale: px => px, Measure);
        var withPace = HoverCard.Arrange([keys, paced], scale: px => px, Measure);
        var longName = HoverCard.Arrange([Mouse with { Name = "Razer DeathAdder V3 HyperSpeed Wireless Gaming Mouse" }], scale: px => px, Measure);

        Assert.Equal(Measure(Mouse.Name, HoverCard.Kind.Name), learning.TextWidth); // the name's whole width
        Assert.Equal(2, learning.ColumnX.Length); // no device has a pace yet
        Assert.Equal(3, withPace.ColumnX.Length);
        Assert.Equal(320, longName.TextWidth); // cut short past the limit

        // Each column starts past the widest text of the one before it: "Until empty" is never cut short.
        Assert.True(withPace.ColumnX[1] >= Measure("Battery", HoverCard.Kind.Label) + 16);
        Assert.True(withPace.ColumnX[2] >= withPace.ColumnX[1] + Measure("Remaining", HoverCard.Kind.Label) + 16);
        Assert.True(withPace.ColumnX[2] + Measure("Until empty", HoverCard.Kind.Label) <= withPace.TextWidth);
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
        var style = windows11 ? HoverCard.Style.Windows11 : HoverCard.Style.Windows10;
        // Full, so the ring's own color reaches its bottom, rather than its faint track.
        var device = Mouse with { Percent = 100, AtYourPace = new(TimeSpan.FromDays(9)) };
        using var fonts = new HoverCard.Fonts(Scale, style);
        var layout = HoverCard.Arrange([device], Scale, fonts.Measure);
        var tile = new Rectangle(0, 0, layout.TileWidth, layout.TileHeight);
        using var bitmap = new Bitmap(tile.Width, tile.Height);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(style.Background);
            HoverCard.DrawTile(g, device, tile, layout, fonts, Scale, style);
        }

        var ringRight = Scale(14) + Scale(52);
        var ring = Rows(bitmap, 0, ringRight, Theme.For(Tone.Normal), style.Background);
        var text = Rows(bitmap, ringRight + Scale(14) / 2, tile.Width, Theme.SecondaryText, style.Background);

        Assert.Equal(ring, text);
    }

    [Fact]
    public void Card_IsTilesOnWindows11_AndFlatRowsOnWindows10()
    {
        int Scale(int pixels) => pixels;
        var devices = new[] { Mouse, Mouse with { Name = "Keyboard" } };
        foreach (var style in new[] { HoverCard.Style.Windows11, HoverCard.Style.Windows10 })
        {
            using var fonts = new HoverCard.Fonts(Scale, style);
            var layout = HoverCard.Arrange(devices, Scale, fonts.Measure);
            using var bitmap = new Bitmap(layout.Size.Width, layout.Size.Height);
            using (var g = Graphics.FromImage(bitmap))
                HoverCard.DrawCard(g, layout.Size, devices, layout, fonts, Scale, style);

            // Halfway down the gap between the two devices, and a third of the way across.
            var gap = bitmap.GetPixel(layout.Size.Width / 3, 6 + layout.TileHeight + 6 / 2 - 1);
            // Inside the first device, right of its text.
            var inside = bitmap.GetPixel(layout.Size.Width - 6 - 4, 6 + layout.TileHeight / 2);
            if (style.Tiles)
            {
                Assert.Equal(Theme.Card.ToArgb(), gap.ToArgb());
                Assert.Equal(Theme.Tile.ToArgb(), inside.ToArgb());
            }
            else
            {
                Assert.Equal(Theme.Separator.ToArgb(), gap.ToArgb()); // a hairline between rows
                Assert.Equal(Theme.Card.ToArgb(), inside.ToArgb()); // no tile behind the device
            }
        }
    }

    [Fact]
    public void Entrance_FadesIn_AndSettlesIntoPlace_QuicklyAtFirst()
    {
        var slide = new Size(0, 10);

        Assert.Equal((0.0, slide), HoverCard.Entrance(0, fromOpacity: 0, slide));
        Assert.Equal((1.0, Size.Empty), HoverCard.Entrance(1, fromOpacity: 0, slide));
        var (opacity, offset) = HoverCard.Entrance(0.5, fromOpacity: 0, slide);
        Assert.True(opacity > 0.8 && offset.Height is > 0 and <= 2); // most of the way by halfway

        // Coming back while fading out starts from how far it had faded.
        Assert.Equal(0.6, HoverCard.Entrance(0, fromOpacity: 0.6, Size.Empty).Opacity);
    }

    [Theory]
    [InlineData(0, 0, 1920, 1040, 0, 8)] // taskbar at the bottom: comes up from it
    [InlineData(0, 40, 1920, 1040, 0, -8)] // at the top: comes down
    [InlineData(60, 0, 1860, 1080, -8, 0)] // on the left
    [InlineData(0, 0, 1860, 1080, 8, 0)] // on the right
    [InlineData(0, 0, 1920, 1080, 0, 8)] // hiding itself
    public void Card_SlidesInFromTheTaskbar(int left, int top, int width, int height, int x, int y)
    {
        var screen = new Rectangle(0, 0, 1920, 1080);

        Assert.Equal(new Size(x, y), HoverCard.SlideFrom(screen, new Rectangle(left, top, width, height), distance: 8));
    }

    [Theory]
    // Taskbar at the bottom, 40 px tall: the icon at 1700-1724 x 1048-1072, the card on the taskbar to its right.
    [InlineData(1712, 1060, true)] // on the icon
    [InlineData(1800, 900, true)] // on the card
    [InlineData(1720, 1000, true)] // on the desktop between them
    [InlineData(1712, 700, false)] // above them
    [InlineData(1850, 1060, false)] // on the clock, under the card
    [InlineData(1600, 1060, false)] // on another app's icon
    public void Card_StaysWhileThePointerIsOnTheIcon_TheCard_OrOnItsWayBetween(int x, int y, bool staysOpen)
    {
        var icon = new Rectangle(1700, 1048, 24, 24);
        var card = Rectangle.FromLTRB(1740, 760, 1920, 1040);

        Assert.Equal(staysOpen, HoverCard.KeepsOpen(new Point(x, y), icon, card, new Rectangle(0, 0, 1920, 1040)));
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
        var placed = HoverCard.Place(new Size(400, 300), icon: new Point(1700, 1060), new Rectangle(0, 0, 1920, 1080), new Rectangle(left, top, width, height), gap);

        Assert.Equal(new Point(x, y), placed.Location);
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
}
