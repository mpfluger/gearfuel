using Gearfuel.Devices;
using Battery = Gearfuel.Devices.LogitechDevices.Battery;

namespace Gearfuel.Tests;

public class LogitechDevicesTests
{
    [Fact]
    public async Task FindsDevicesInAnyReceiverSlot_WithTheirFullNames()
    {
        var receiver = new FakeHidppReceiver(new()
        {
            [2] = new("MX Master 3S for Business", 64), // name longer than one 16-byte reply
            [5] = new("PRO X TKL", 82, ChargingStatus: 1),
        });

        var batteries = await LogitechDevices.ReadAsync(receiver, LogitechDevices.ReceiverSlots);

        Assert.Equal([new Battery(2, "MX Master 3S for Business", 64, false), new Battery(5, "PRO X TKL", 82, true)], batteries);
    }

    [Fact]
    public async Task DeviceWithOlderBatteryFeature_IsRead()
    {
        var receiver = new FakeHidppReceiver(new() { [1] = new("M720", 50, BatteryFeature: 0x1000, ChargingStatus: 0) });

        Assert.Equal([new Battery(1, "M720", 50, false)], await LogitechDevices.ReadAsync(receiver, LogitechDevices.ReceiverSlots));
    }

    [Theory]
    [InlineData(0x1004, 3)] // Unified Battery: full
    [InlineData(0x1000, 3)] // Battery Status: charge complete
    public async Task DeviceFullOnItsCable_CountsAsCharging(ushort feature, byte status)
    {
        var receiver = new FakeHidppReceiver(new() { [1] = new("PRO X TKL", 100, feature, status) });

        Assert.Equal([new Battery(1, "PRO X TKL", 100, true)], await LogitechDevices.ReadAsync(receiver, LogitechDevices.ReceiverSlots));
    }

    [Theory]
    [InlineData(8, 90)] // full
    [InlineData(4, 50)] // good
    [InlineData(2, 20)] // low
    [InlineData(1, 5)] // critical
    public async Task DeviceThatOnlyReportsARoughLevel_ShowsItAsAPercentage(byte level, int percent)
    {
        var receiver = new FakeHidppReceiver(new() { [1] = new("MX Keys", 0, Level: level) });

        Assert.Equal([new Battery(1, "MX Keys", percent, false, Step: 40)], await LogitechDevices.ReadAsync(receiver, LogitechDevices.ReceiverSlots));
    }

    [Theory]
    [InlineData(0x1004)] // no percentage, and no rough level either
    [InlineData(0x1000)]
    public async Task DeviceReportingNoLevel_IsSkipped_RatherThanShownEmpty(ushort feature)
    {
        var receiver = new FakeHidppReceiver(new() { [1] = new("M720", 0, feature, Level: 0) });

        Assert.Empty(await LogitechDevices.ReadAsync(receiver, LogitechDevices.ReceiverSlots));
    }

    [Theory]
    [InlineData(3815, 0x00, 51, false)] // on battery, mid-curve
    [InlineData(3900, 0x80, 66, true)] // on power, charging
    [InlineData(4190, 0x81, 100, true)] // on power, full
    [InlineData(3950, 0x82, 74, false)] // on power, but not charging (e.g. too warm)
    [InlineData(3400, 0x00, 0, false)] // below the curve
    public async Task DeviceThatReportsAVoltage_GoesThroughLinuxsCurve(int millivolts, byte flags, int percent, bool charging)
    {
        var receiver = new FakeHidppReceiver(new() { [1] = new("G502 LIGHTSPEED", 0, BatteryFeature: 0x1001, ChargingStatus: flags, Millivolts: millivolts) });

        Assert.Equal([new Battery(1, "G502 LIGHTSPEED", percent, charging, Step: 3)], await LogitechDevices.ReadAsync(receiver, LogitechDevices.ReceiverSlots));
    }

    [Fact]
    public async Task DeviceWithNoBatteryFeature_IsSkipped()
    {
        var receiver = new FakeHidppReceiver(new() { [1] = new("G703", 70, BatteryFeature: 0x1002) });

        Assert.Empty(await LogitechDevices.ReadAsync(receiver, LogitechDevices.ReceiverSlots));
    }

    [Fact]
    public async Task RepliesToAnotherAppsRequests_AreIgnored()
    {
        var receiver = new FakeHidppReceiver(new() { [1] = new("PRO X TKL", 82) }) { OtherAppActive = true };

        Assert.Equal([new Battery(1, "PRO X TKL", 82, false)], await LogitechDevices.ReadAsync(receiver, LogitechDevices.ReceiverSlots));
    }

    [Fact]
    public async Task UnitId_NamesTheDevice_WhicheverReceiverOrPortItIsOn()
    {
        var receiver = new FakeHidppReceiver(new() { [3] = new("PRO X TKL", 82, UnitId: 0x1A2BDA3E) });

        Assert.Equal([new Battery(3, "PRO X TKL", 82, false, UnitId: "1A2BDA3E")], await LogitechDevices.ReadAsync(receiver, LogitechDevices.ReceiverSlots));
    }

    [Fact]
    public async Task DirectlyConnectedDevice_IsReadAtItsOwnIndex()
    {
        var device = new FakeHidppReceiver(new() { [LogitechDevices.DirectDevice] = new("G502 X PLUS", 31) });

        Assert.Equal([new Battery(LogitechDevices.DirectDevice, "G502 X PLUS", 31, false)], await LogitechDevices.ReadAsync(device, [LogitechDevices.DirectDevice]));
    }
}
