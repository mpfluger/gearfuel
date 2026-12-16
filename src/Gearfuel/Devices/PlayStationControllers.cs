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

    // Why a controller that's there shows no level, on the card under its name.
    internal const string NotInFullMode = "Battery shows once Steam or a game uses it";
    internal const string HeldByAnotherApp = "Another app has it to itself";
    const int SharingViolation = 32;

    // Each controller's id by connection, read once: its Bluetooth address, the same over USB and Bluetooth, so its
    // history stays one as it's plugged in to charge.
    // Controllers are read at the same time, each on a thread of its own.
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _ids = [];

    public async Task<IReadOnlyList<BatteryReading>> ReadAsync(IReadOnlyList<HidDevice> hidDevices) =>
        OnePerController(await EachDevice.ReadAsync(hidDevices.Where(d => d.VendorId == Sony && Models.ContainsKey(d.ProductId)), async device =>
        {
            var model = Models[device.ProductId];
            var bluetooth = device.Path.Contains("{00001124-", StringComparison.OrdinalIgnoreCase);
            var isDualSense = model.StartsWith("DualSense", StringComparison.Ordinal);
            var id = IdFor(device, bluetooth, isDualSense);
            // Known by its connection before version 1.31.1, so what was learned then moves over.
            var formerId = id == device.Path ? null : device.Path;
            BatteryReading Unread(string why) => new(id, model, 0, Charging: false) { NoLevel = why, Connection = device.Path, FormerId = formerId };
            try
            {
                return await ReadBatteryAsync(device, bluetooth, isDualSense) is (var percent, var charging, var step)
                    ? [new(id, model, percent, charging) { Step = step, Connection = device.Path, FormerId = formerId }]
                    // Over Bluetooth, a controller that's on but in its basic mode; over USB, the battery always shows.
                    : bluetooth ? [Unread(NotInFullMode)] : [];
            }
            catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == SharingViolation)
            {
                // E.g. DS4Windows in its exclusive mode: the controller is there, but can't be opened.
                return [Unread(HeldByAnotherApp)];
            }
        }));

    /// <summary>
    /// A controller on its cable while still connected over Bluetooth shows up on both: the one with a level, charging
    /// first, as the cable's is.
    /// </summary>
    internal static IReadOnlyList<BatteryReading> OnePerController(IEnumerable<BatteryReading> readings) =>
        readings.GroupBy(r => r.Id).Select(same => same.OrderBy(r => r.NoLevel is null ? 0 : 1).ThenByDescending(r => r.Charging).First()).ToList();

    // Its address: over Bluetooth, the serial number Windows gives; over USB, from the report DS4Windows reads it from,
    // which a controller always answers there. Neither switches a controller over Bluetooth to its full mode. Without
    // one, as for some clones, its connection.
    string IdFor(HidDevice device, bool bluetooth, bool isDualSense)
    {
        if (_ids.TryGetValue(device.Path, out var known)) return known;
        string? address = null;
        try
        {
            using var handle = device.OpenForFeatures();
            if (bluetooth) address = Address(HidDevice.SerialNumber(handle));
            else
            {
                var report = new byte[Math.Max(device.FeatureReportLength, 16)];
                report[0] = isDualSense ? DualSenseAddress : DualShockAddress;
                if (HidDevice.GetFeature(handle, report)) address = Address(report, isDualSense);
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
        // Not kept without one: a controller another app holds can be read once it lets go.
        return address is null ? device.Path : _ids[device.Path] = $"playstation:{address}";
    }

    const byte DualShockAddress = 0x12, DualSenseAddress = 0x09;

    /// <summary>The address in a USB feature report: six bytes after the report's id, lowest first.</summary>
    internal static string? Address(ReadOnlySpan<byte> report, bool isDualSense)
    {
        if (report.Length < 7 || report[0] != (isDualSense ? DualSenseAddress : DualShockAddress)) return null;
        var address = report[1..7].ToArray();
        if (address.All(b => b == 0)) return null;
        Array.Reverse(address);
        return Convert.ToHexStringLower(address);
    }

    /// <summary>The address in a Bluetooth serial number, e.g. "40:b2:c8:01:02:03" or "40b2c8010203".</summary>
    internal static string? Address(string? serial)
    {
        var digits = new string((serial ?? "").Where(Uri.IsHexDigit).ToArray()).ToLowerInvariant();
        return digits.Length == 12 && digits.Any(c => c != '0') ? digits : null;
    }

    // Paths of Bluetooth HID devices contain the HID service UUID.
    static async Task<(int Percent, bool Charging, double Step)?> ReadBatteryAsync(HidDevice device, bool bluetooth, bool isDualSense)
    {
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
