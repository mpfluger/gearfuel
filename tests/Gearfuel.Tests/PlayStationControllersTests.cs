using Gearfuel.Devices;

namespace Gearfuel.Tests;

public class PlayStationControllersTests
{
    [Fact]
    public void DualShock4OverBluetooth_ReadsCapturedReport()
    {
        // Status byte captured from a DualShock 4 on battery: level 8, no cable.
        var report = Report(0x11, statusOffset: 32, status: 0x08);

        Assert.Equal((100, false, 12.5), PlayStationControllers.ParseBattery(report, bluetooth: true, isDualSense: false));
    }

    [Theory]
    [InlineData(0x15, 45, true)] // cable, level 5 of 11: charging
    [InlineData(0x1A, 90, true)] // cable, level 10: nearly full, still charging
    [InlineData(0x1B, 100, true)] // cable, level 11: full, still on the cable
    [InlineData(0x08, 100, false)] // battery, level 8 of 8: full, just unplugged
    [InlineData(0x04, 50, false)] // battery, level 4
    [InlineData(0x00, 0, false)] // battery, empty
    public void DualShock4OverUsb_DecodesLevelAndCable(byte status, int percent, bool charging)
    {
        var (actualPercent, actualCharging, _) = PlayStationControllers.ParseBattery(Report(0x01, statusOffset: 30, status), bluetooth: false, isDualSense: false)!.Value;

        Assert.Equal((percent, charging), (actualPercent, actualCharging));
    }

    [Fact]
    public void DualShock4_LevelsAreElevenths_OnTheCable_AndEighths_OnBattery()
    {
        Assert.Equal(100 / 11.0, PlayStationControllers.ParseBattery(Report(0x01, statusOffset: 30, 0x15), bluetooth: false, isDualSense: false)!.Value.Step);
        Assert.Equal(12.5, PlayStationControllers.ParseBattery(Report(0x01, statusOffset: 30, 0x05), bluetooth: false, isDualSense: false)!.Value.Step);
    }

    [Theory]
    [InlineData(0x31, true, 54)]
    [InlineData(0x01, false, 53)]
    public void DualSense_DecodesLevelAndChargingState(byte reportId, bool bluetooth, int statusOffset)
    {
        Assert.Equal((65, false, 10), PlayStationControllers.ParseBattery(Report(reportId, statusOffset, 0x06), bluetooth, isDualSense: true));
        Assert.Equal((35, true, 10), PlayStationControllers.ParseBattery(Report(reportId, statusOffset, 0x13), bluetooth, isDualSense: true));
        // Full, still on the cable, whatever level it reports with that.
        Assert.Equal((100, true, 10), PlayStationControllers.ParseBattery(Report(reportId, statusOffset, 0x2A), bluetooth, isDualSense: true));
        Assert.Equal((100, true, 10), PlayStationControllers.ParseBattery(Report(reportId, statusOffset, 0x28), bluetooth, isDualSense: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BluetoothReportsWithoutBattery_AreSkipped(bool isDualSense)
    {
        // Until an app such as Steam switches them to their full mode, Bluetooth controllers send short 0x01 reports.
        Assert.Null(PlayStationControllers.ParseBattery(Report(0x01, statusOffset: 9, status: 0x08), bluetooth: true, isDualSense));
    }

    internal static byte[] Report(byte id, int statusOffset, byte status)
    {
        var report = new byte[78];
        report[0] = id;
        report[statusOffset] = status;
        return report;
    }

    [Fact]
    public void AControllersAddress_IsTheSameOverUsbAndBluetooth()
    {
        // Over USB, lowest byte first after the report's id; over Bluetooth, as Windows writes the serial number.
        byte[] dualShock = [0x12, 0x03, 0x02, 0x01, 0xC8, 0xB2, 0x40, 0x08, 0x25, 0x00];
        byte[] dualSense = [0x09, 0x03, 0x02, 0x01, 0xC8, 0xB2, 0x40, 0x00, 0x00];

        Assert.Equal("40b2c8010203", PlayStationControllers.Address(dualShock, isDualSense: false));
        Assert.Equal("40b2c8010203", PlayStationControllers.Address(dualSense, isDualSense: true));
        Assert.Equal("40b2c8010203", PlayStationControllers.Address("40:B2:C8:01:02:03"));
        Assert.Equal("40b2c8010203", PlayStationControllers.Address("40b2c8010203"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("00:00:00:00:00:00")]
    [InlineData("not an address")]
    public void NoAddress_IsNone(string? serial)
    {
        Assert.Null(PlayStationControllers.Address(serial));
        Assert.Null(PlayStationControllers.Address(new byte[16], isDualSense: false));
        Assert.Null(PlayStationControllers.Address([0x09, 1, 2, 3, 4, 5, 6], isDualSense: false));
    }

    [Fact]
    public void AControllerOnBothConnections_ShowsOnce_WithTheCablesLevel()
    {
        Gearfuel.Devices.BatteryReading bluetooth = new("playstation:40b2c8010203", "DualShock 4", 0, false) { NoLevel = PlayStationControllers.NotInFullMode, Connection = "bt" };
        Gearfuel.Devices.BatteryReading cable = new("playstation:40b2c8010203", "DualShock 4", 60, true) { Connection = "usb" };
        Gearfuel.Devices.BatteryReading other = new("playstation:40b2c8010204", "DualSense", 80, false) { Connection = "other" };

        var once = PlayStationControllers.OnePerController([bluetooth, other, cable]);

        Assert.Equal(["usb", "other"], once.Select(r => r.Connection));
    }
}
