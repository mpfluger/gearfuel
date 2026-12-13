namespace Gearfuel.Tests;

public class TrayAppTests
{
    [Fact]
    public void Summary_NamesEachDevice_ForScreenReaders()
    {
        IReadOnlyList<DeviceStatus> devices =
        [
            new("pad", "DualShock 4", 18, false, null, TimeSpan.Zero),
            new("mouse", "DeathAdder", 85, false, null, TimeSpan.Zero),
            new("headset", "Arctis Nova 7", 60, true, null, TimeSpan.Zero),
            new("xbox", "Xbox controller", 60, false, null, TimeSpan.Zero) { Approximate = true },
        ];

        Assert.Equal("Gearfuel: DualShock 4 18%, low; DeathAdder 85%; Arctis Nova 7 60%, charging; Xbox controller about 60%", TrayApp.Summary(devices));
    }

    [Fact]
    public void MenuLine_TellsWhatTheCardShows()
    {
        var left = new TimeLeft(TimeSpan.FromHours(1));
        DeviceStatus pad = new("pad", "DualShock 4", 37, false, left, TimeSpan.Zero) { AtYourPace = new(TimeSpan.FromDays(21)) };

        Assert.Equal("DualShock 4: 37%, 1h of use, 3 weeks until empty", TrayApp.MenuLine(pad, showsPace: true));
        Assert.Equal("DualShock 4: 37%, 1h of use", TrayApp.MenuLine(pad, showsPace: false));
        Assert.Equal("DualShock 4: 37%, 100h+ of use", TrayApp.MenuLine(pad with { TimeLeft = new(TimeSpan.FromHours(150), AtLeast: true), AtYourPace = null }, showsPace: true));
        Assert.Equal("DualShock 4: 37%", TrayApp.MenuLine(pad with { TimeLeft = null, AtYourPace = null }, showsPace: true)); // still learning
        Assert.Equal("DualShock 4: 60%, 40m until full", TrayApp.MenuLine(pad with { Percent = 60, Charging = true, TimeLeft = new(TimeSpan.FromMinutes(40)) }, showsPace: true));
        Assert.Equal("DualShock 4: 60%, charging", TrayApp.MenuLine(pad with { Percent = 60, Charging = true, TimeLeft = null }, showsPace: true));
        Assert.Equal("DualShock 4: 100%, full", TrayApp.MenuLine(pad with { Percent = 100, Charging = true }, showsPace: true));
    }

    [Fact]
    public void Summary_WithoutDevices_SaysSo() =>
        Assert.Equal("Gearfuel: no devices with a battery found", TrayApp.Summary([]));
}
