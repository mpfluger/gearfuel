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
        Assert.Equal("40h+ use", HoverCard.TimeColumn(Device(left: new(TimeSpan.FromHours(40), AtLeast: true))));
        Assert.Equal("100h+ use", HoverCard.TimeColumn(Device(left: new(TimeSpan.FromHours(600), AtLeast: true)))); // capped
        Assert.Equal("~40h use", HoverCard.TimeColumn(Device(left: new(TimeSpan.FromHours(40)))));
        Assert.Equal("~150h use", HoverCard.TimeColumn(Device(left: new(TimeSpan.FromHours(150))))); // in hours, not days
        Assert.Equal("~45m use", HoverCard.TimeColumn(Device(left: new(TimeSpan.FromMinutes(45)))));
        Assert.Equal("full in 1h", HoverCard.TimeColumn(Device(charging: true, left: new(TimeSpan.FromMinutes(90)))));
        // Asleep for an hour: still its time left, not how long ago it answered.
        Assert.Equal("~40h use", HoverCard.TimeColumn(Device(left: new(TimeSpan.FromHours(40)), minutesSinceSeen: 59)));
    }
}
