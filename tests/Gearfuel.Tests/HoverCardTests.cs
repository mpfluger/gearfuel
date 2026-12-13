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
        Assert.Equal(("Use left", "Learning…"), Use());
        Assert.Equal(("Use left", "40h+"), Use(left: new(TimeSpan.FromHours(40), AtLeast: true)));
        Assert.Equal(("Use left", "100h+"), Use(left: new(TimeSpan.FromHours(600), AtLeast: true))); // capped
        Assert.Equal(("Use left", "40h"), Use(left: new(TimeSpan.FromHours(40))));
        Assert.Equal(("Use left", "150h"), Use(left: new(TimeSpan.FromHours(150)))); // in hours, not days
        Assert.Equal(("Use left", "45m"), Use(left: new(TimeSpan.FromMinutes(45))));
        Assert.Equal(("Until full", "1h"), Use(charging: true, left: new(TimeSpan.FromMinutes(90))));
        Assert.Equal(("Until full", "Learning…"), Use(charging: true));
        // Asleep for an hour: still its time left, not how long ago it answered.
        Assert.Equal(("Use left", "40h"), Use(left: new(TimeSpan.FromHours(40)), minutesSinceSeen: 59));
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

        var learning = HoverCard.Arrange([keys, Mouse], showsPace: true, scale: px => px, Measure);
        var withPace = HoverCard.Arrange([keys, paced], showsPace: true, scale: px => px, Measure);
        var longName = HoverCard.Arrange([Mouse with { Name = "Razer DeathAdder V3 HyperSpeed Wireless Gaming Mouse" }], showsPace: true, scale: px => px, Measure);

        Assert.Equal(Measure(Mouse.Name, HoverCard.Kind.Name), learning.TextWidth); // the name's whole width
        Assert.Equal(2, learning.ColumnX.Length); // no device has a pace yet
        Assert.Equal(3, withPace.ColumnX.Length);
        Assert.Equal(2, HoverCard.Arrange([paced], showsPace: false, scale: px => px, Measure).ColumnX.Length);
        Assert.Equal(320, longName.TextWidth); // cut short past the limit

        // Each column starts past the widest text of the one before it: "Until empty" is never cut short.
        var widest = new[] { "Battery", "Use left" }.Max(label => Measure(label, HoverCard.Kind.Label));
        Assert.True(withPace.ColumnX[1] >= widest + 16 && withPace.ColumnX[2] >= withPace.ColumnX[1] + widest + 16);
        Assert.True(withPace.ColumnX[2] + Measure("Until empty", HoverCard.Kind.Label) <= withPace.TextWidth);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(125)]
    [InlineData(150)]
    [InlineData(200)]
    public void Tile_TextStartsAndEndsWhereTheRingDoes(int scaling)
    {
        int Scale(int pixels) => (int)Math.Round(pixels * scaling / 100f);
        // Full, so the ring's own color reaches its bottom, rather than its faint track.
        var device = Mouse with { Percent = 100, AtYourPace = new(TimeSpan.FromDays(9)) };
        using var fonts = new HoverCard.Fonts(Scale);
        var layout = HoverCard.Arrange([device], showsPace: true, Scale, fonts.Measure);
        var tile = new Rectangle(0, 0, layout.TileWidth, layout.TileHeight);
        using var bitmap = new Bitmap(tile.Width, tile.Height);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Theme.Tile);
            HoverCard.DrawTile(g, device, tile, layout, fonts, Scale);
        }

        var ringRight = Scale(14) + Scale(52);
        var ring = Rows(bitmap, 0, ringRight, Theme.For(Tone.Normal));
        var text = Rows(bitmap, ringRight + Scale(14) / 2, tile.Width, Theme.SecondaryText);

        Assert.Equal(ring, text);
    }

    // The first and last rows with a pixel at least halfway from the tile's color to the given one.
    static (int Top, int Bottom) Rows(Bitmap bitmap, int fromX, int toX, Color ink)
    {
        var background = Theme.Tile;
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
