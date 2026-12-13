namespace Gearfuel.Tests;

public class HoverCardTests
{
    [Fact]
    public void TimeColumn_ShowsWhatIsKnownAboutTheBattery()
    {
        static DeviceStatus Device(int percent = 60, bool charging = false, TimeLeft? left = null, int minutesSinceSeen = 0) =>
            new("id", "Device", percent, charging, left, TimeSpan.FromMinutes(minutesSinceSeen));

        Assert.Equal("full", HoverCard.TimeColumn(Device(100, charging: true)));
        Assert.Equal("learning…", HoverCard.TimeColumn(Device()));
        Assert.Equal("40h+", HoverCard.TimeColumn(Device(left: new(TimeSpan.FromHours(40), AtLeast: true))));
        Assert.Equal("100h+", HoverCard.TimeColumn(Device(left: new(TimeSpan.FromHours(600), AtLeast: true)))); // capped
        Assert.Equal("40h", HoverCard.TimeColumn(Device(left: new(TimeSpan.FromHours(40)))));
        Assert.Equal("150h", HoverCard.TimeColumn(Device(left: new(TimeSpan.FromHours(150))))); // in hours, not days
        Assert.Equal("45m", HoverCard.TimeColumn(Device(left: new(TimeSpan.FromMinutes(45)))));
        Assert.Equal("full in 1h", HoverCard.TimeColumn(Device(charging: true, left: new(TimeSpan.FromMinutes(90)))));
        // Asleep for an hour: still its time left, not how long ago it answered.
        Assert.Equal("40h", HoverCard.TimeColumn(Device(left: new(TimeSpan.FromHours(40)), minutesSinceSeen: 59)));
    }

    [Fact]
    public void PaceColumn_ShowsOnceADeviceHasAPace_IfChosen()
    {
        DeviceStatus learning = new("mouse", "Razer DeathAdder V3 HyperSpeed", 34, false, new(TimeSpan.FromHours(42)), TimeSpan.Zero);
        var known = learning with { AtYourPace = new(TimeSpan.FromDays(9)) };

        Assert.False(HoverCard.ShowsPaceColumn([learning], chosen: true)); // an empty column would only cut the names short
        Assert.True(HoverCard.ShowsPaceColumn([learning, known], chosen: true));
        Assert.False(HoverCard.ShowsPaceColumn([known], chosen: false));
    }

    [Fact]
    public void PaceColumn_ShowsHowLongTheUseLeftLasts_AtTheUsualUse()
    {
        static string Pace(TimeLeft? pace) => HoverCard.PaceColumn(new("id", "Device", 60, false, new(TimeSpan.FromHours(40)), TimeSpan.Zero) { AtYourPace = pace });

        Assert.Equal("", Pace(null)); // not used on a whole day yet, or charging
        Assert.Equal("18h", Pace(new(TimeSpan.FromHours(18))));
        Assert.Equal("9d", Pace(new(TimeSpan.FromDays(9))));
        Assert.Equal("3w", Pace(new(TimeSpan.FromDays(21))));
        Assert.Equal("3w+", Pace(new(TimeSpan.FromDays(21), AtLeast: true)));
        Assert.Equal("12w+", Pace(new(TimeSpan.FromDays(200)))); // capped
    }
}
