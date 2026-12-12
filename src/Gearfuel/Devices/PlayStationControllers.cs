namespace Gearfuel.Devices;

/// <summary>
/// DualShock 4 and DualSense controllers over USB or Bluetooth, read from their input reports
/// (layouts as in the Linux hid-playstation driver; the DualShock 4's levels as DS4Windows reads them).
/// </summary>
sealed class PlayStationControllers : IBatterySource
{
    const ushort Sony = 0x054C;

    static readonly Dictionary<ushort, string> Models = new()
    {
        [0x05C4] = "DualShock 4",
        [0x09CC] = "DualShock 4",
        [0x0CE6] = "DualSense",
        [0x0DF2] = "DualSense Edge",
    };

    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);

    public async Task<IReadOnlyList<BatteryReading>> ReadAsync(IReadOnlyList<HidDevice> hidDevices)
    {
        var readings = new List<BatteryReading>();
        foreach (var device in hidDevices)
        {
            if (device.VendorId != Sony || !Models.TryGetValue(device.ProductId, out var model)) continue;

            if (await ReadBatteryAsync(device, isDualSense: model.StartsWith("DualSense")) is (var percent, var charging, var step))
                readings.Add(new(device.Path, model, percent, charging) { Step = step, Connection = device.Path });
        }
        return readings;
    }

    static async Task<(int Percent, bool Charging, double Step)?> ReadBatteryAsync(HidDevice device, bool isDualSense)
    {
        // Paths of Bluetooth HID devices contain the HID service UUID.
        var bluetooth = device.Path.Contains("{00001124-", StringComparison.OrdinalIgnoreCase);
        await using var stream = device.OpenStream();

        // Over Bluetooth, controllers report their battery only in their full mode, which Steam, DS4Windows and some
        // games switch them to. Gearfuel doesn't switch them itself (reading the calibration report would): games
        // that read the controller through DirectInput then no longer see it until it's turned off and on.

        using var timeout = new CancellationTokenSource(Timeout);
        var report = new byte[device.InputReportLength];
        try
        {
            while (true)
            {
                await stream.ReadExactlyAsync(report, timeout.Token);
                if (ParseBattery(report, bluetooth, isDualSense) is { } battery) return battery;
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// <returns>Null for reports that carry no battery status; otherwise also how far apart the levels are.</returns>
    internal static (int Percent, bool Charging, double Step)? ParseBattery(ReadOnlySpan<byte> report, bool bluetooth, bool isDualSense)
    {
        int? statusOffset = (report[0], bluetooth, isDualSense) switch
        {
            (0x01, false, false) => 30,
            (0x11, true, false) => 32,
            (0x01, false, true) => 53,
            (0x31, true, true) => 54,
            _ => null,
        };
        if (statusOffset is not int offset) return null;

        // Charging includes full while still on the cable, as Linux reads it.
        var status = report[offset];
        var level = status & 0x0F;
        if (isDualSense)
        {
            // Tenths, and a state: 1 charging, 2 full.
            var state = status >> 4;
            return (state == 2 ? 100 : Math.Min(level * 10 + 5, 100), state is 1 or 2, 10);
        }
        // The DualShock 4 counts elevenths on the cable and eighths on battery: a full controller reports 11 while on
        // the cable and 8 once unplugged, so it reads full either way.
        var cable = (status & 0x10) != 0;
        var levels = cable ? 11 : 8;
        return (Math.Min(level * 100 / levels, 100), cable, 100.0 / levels);
    }
}
