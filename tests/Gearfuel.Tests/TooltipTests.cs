namespace Gearfuel.Tests;

public class TooltipTests
{
    static readonly DeviceStatus Pad = new("pad", "DualShock 4", 25, false, new(TimeSpan.FromMinutes(58)), TimeSpan.Zero);
    static readonly DeviceStatus Mouse = new("mouse", "Razer DeathAdder V3 HyperSpeed", 34, false, new(TimeSpan.FromHours(42)), TimeSpan.Zero);
    static readonly DeviceStatus Keys = new("keys", "PRO X TKL", 48, false, new(TimeSpan.FromHours(65)), TimeSpan.FromHours(2));
    static readonly DeviceStatus Headset = new("headset", "Arctis Nova 7", 60, true, new(TimeSpan.FromMinutes(40)), TimeSpan.Zero);
    static readonly DeviceStatus Sense = new("sense", "DualSense", 0, false, null, TimeSpan.Zero) { NoLevel = "Battery shows once Steam or a game uses it" };

    [Fact]
    public void ListsEveryDevice_AsOnTheCard() =>
        Assert.Equal("Gearfuel\nDualShock 4: 25%, 58m\nPRO X TKL: 48%, asleep\nArctis Nova 7: 60%, full in 40m\nDualSense: no level yet",
            TrayApp.Tooltip([Pad, Keys, Headset, Sense]));

    [Fact]
    public void WhenNotAllFit_SaysHowManyMore()
    {
        var tooltip = TrayApp.Tooltip([Pad, Mouse, Keys, Headset, Sense]);
        Assert.True(tooltip.Length <= TrayIcon.TooltipLength, tooltip);
        Assert.StartsWith("Gearfuel\nDualShock 4: 25%, 58m\nRazer DeathAdder V3 HyperSpeed: 34%, 42h\n", tooltip);
        Assert.Matches(@"\nand \d more$", tooltip);
    }

    [Fact]
    public void WithoutDevices_SaysSo() => Assert.Equal("Gearfuel\nNo devices with a battery found", TrayApp.Tooltip([]));
}
