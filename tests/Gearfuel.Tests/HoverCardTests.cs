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
        Assert.Equal("40h+ use", HoverCard.TimeColumn(Device(left: new(TimeSpan.FromHours(40), OfUse: true, AtLeast: true))));
        Assert.Equal("100h+ use", HoverCard.TimeColumn(Device(left: new(TimeSpan.FromHours(600), OfUse: true, AtLeast: true)))); // capped
        Assert.Equal("~40h use", HoverCard.TimeColumn(Device(left: new(TimeSpan.FromHours(40), OfUse: true))));
        Assert.Equal("full in 1h", HoverCard.TimeColumn(Device(charging: true, left: new(TimeSpan.FromMinutes(90), OfUse: false))));
        Assert.Equal("5d", HoverCard.TimeColumn(Device(left: new(TimeSpan.FromDays(5), OfUse: false))));
        // Asleep for an hour: still its time left, not how long ago it answered.
        Assert.Equal("5d", HoverCard.TimeColumn(Device(left: new(TimeSpan.FromDays(5), OfUse: false), minutesSinceSeen: 59)));
    }
}
