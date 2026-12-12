using System.Text;

namespace Gearfuel.Devices;

/// <summary>
/// Logitech devices that speak HID++ 2.0 (documented by Logitech and the Solaar project):
/// behind a LIGHTSPEED, Bolt or Unifying receiver, or plugged in directly.
/// </summary>
sealed class LogitechDevices : IBatterySource
{
    const ushort Logitech = 0x046D;
    static readonly ushort[] Receivers = [0xC52B, 0xC532, 0xC539, 0xC53A, 0xC53F, 0xC541, 0xC545, 0xC547, 0xC548];
    internal static readonly byte[] ReceiverSlots = [1, 2, 3, 4, 5, 6];
    internal const byte DirectDevice = 0xFF; // device index of a device that isn't behind a receiver

    const byte LongReport = 0x11, ReportLength = 20;
    const byte SoftwareId = 0x0B; // tags our requests, so replies to G HUB's can be told apart
    const ushort DeviceInformationFeature = 0x0003, DeviceNameFeature = 0x0005, BatteryStatusFeature = 0x1000, BatteryVoltageFeature = 0x1001, UnifiedBatteryFeature = 0x1004;
    // A rough level comes in steps of up to 40 points; a voltage dips under load, so it wobbles by a few.
    const int RoughStep = 40, VoltageStep = 3;

    // Linux's curve for the cells in Logitech's mice: the millivolts at 100%, 99% and so on down to 1%.
    static readonly int[] Millivolts =
    [
        4186, 4156, 4143, 4133, 4122, 4113, 4103, 4094, 4086, 4075, 4067, 4059, 4051, 4043, 4035, 4027, 4019, 4011, 4003, 3997,
        3989, 3983, 3976, 3969, 3961, 3955, 3949, 3942, 3935, 3929, 3922, 3916, 3909, 3902, 3896, 3890, 3883, 3877, 3870, 3865,
        3859, 3853, 3848, 3842, 3837, 3833, 3828, 3824, 3819, 3815, 3811, 3808, 3804, 3800, 3797, 3793, 3790, 3787, 3784, 3781,
        3778, 3775, 3772, 3770, 3767, 3764, 3762, 3759, 3757, 3754, 3751, 3748, 3744, 3741, 3737, 3734, 3730, 3726, 3724, 3720,
        3717, 3714, 3710, 3706, 3702, 3697, 3693, 3688, 3683, 3677, 3671, 3666, 3662, 3658, 3654, 3646, 3633, 3612, 3579, 3537,
    ];
    static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(500);

    // Pinging an empty receiver slot costs about 12 ms of CPU in the USB stack, most of a refresh. So only
    // the slots that answered are asked; all are probed again hourly, or while none is known.
    static readonly TimeSpan ReprobeAfter = TimeSpan.FromHours(1);
    readonly Dictionary<string, (byte[] Slots, DateTimeOffset Probed)> _knownSlots = [];

    /// <param name="Step">How far apart the levels the device reports are.</param>
    /// <param name="UnitId">The device's own serial, the same through any receiver, port or cable.</param>
    internal sealed record Battery(byte Device, string? Name, int Percent, bool Charging, int Step = 1, string? UnitId = null)
    {
        public bool Approximate => Step > 1;
    }

    public async Task<IReadOnlyList<BatteryReading>> ReadAsync(IReadOnlyList<HidDevice> hidDevices)
    {
        // HID++ long reports have their own vendor-defined collection.
        var readings = await EachDevice.ReadAsync(hidDevices.Where(hid => hid is { VendorId: Logitech, UsagePage: 0xFF00, Usage: 0x02 }), async hid =>
        {
            var now = DateTimeOffset.Now;
            var receiver = Receivers.Contains(hid.ProductId);
            var known = _knownSlots.GetValueOrDefault(hid.Path);
            var probe = receiver && (known.Slots is not { Length: > 0 } || now - known.Probed > ReprobeAfter);
            byte[] candidates = !receiver ? [DirectDevice] : probe ? ReceiverSlots : known.Slots!;

            await using var stream = hid.OpenStream();
            var batteries = await ReadAsync(stream, candidates);
            if (probe) _knownSlots[hid.Path] = (batteries.Select(b => b.Device).ToArray(), now);
            return batteries.Select(battery =>
            {
                // Receivers have no serial number, so their path changes with the USB port; before version 1.10 it
                // named their devices, whose history the unit ID now takes over.
                var pathId = $"{hid.Path}#{battery.Device}";
                return new BatteryReading(battery.UnitId is { } unit ? $"logitech:{unit}" : pathId, battery.Name ?? hid.ProductName, battery.Percent, battery.Charging)
                {
                    Step = battery.Step,
                    Approximate = battery.Approximate,
                    Connection = hid.Path,
                    FormerId = battery.UnitId is null ? null : pathId,
                };
            });
        });
        // A device on its cable may still answer through its receiver too.
        return readings.DistinctBy(r => r.Id).ToList();
    }

    /// <summary>Reads the devices among <paramref name="candidates"/> that answer on a stream of HID++ long reports.</summary>
    internal static async Task<List<Battery>> ReadAsync(Stream stream, byte[] candidates)
    {
        var batteries = new List<Battery>();
        foreach (var device in await OnlineAsync(stream, candidates))
        {
            if (await ReadBatteryAsync(stream, device) is (var percent, var charging, var step))
                batteries.Add(new(device, await ReadNameAsync(stream, device), percent, charging, step, await ReadUnitIdAsync(stream, device)));
        }
        return batteries;
    }

    // Pings all candidates at once, so absent ones cost a single timeout.
    static async Task<List<byte>> OnlineAsync(Stream stream, byte[] candidates)
    {
        const byte ping = 1; // root feature, getProtocolVersion
        foreach (var device in candidates) await stream.WriteAsync(Request(device, feature: 0, ping));

        var online = new List<byte>();
        await foreach (var reply in RepliesAsync(stream))
        {
            if (reply[2] == 0 && reply[3] == FunctionByte(ping) && candidates.Contains(reply[1])) online.Add(reply[1]);
            if (online.Count == candidates.Length) break;
        }
        return online;
    }

    // Charging includes full while still on power, as Solaar reads it.
    static async Task<(int Percent, bool Charging, int Step)?> ReadBatteryAsync(Stream stream, byte device)
    {
        if (await CallAsync(stream, device, UnifiedBatteryFeature, function: 1) is [var percent, var level, var status, ..])
        {
            var charging = status is 1 or 2 or 3; // charging, charging slowly, full
            if (percent > 0) return (percent, charging, 1);
            // Some devices report only a rough level; these are the percentages Solaar shows for each.
            return level switch
            {
                8 => (90, charging, RoughStep), // full
                4 => (50, charging, RoughStep), // good
                2 => (20, charging, RoughStep), // low
                1 => (5, charging, RoughStep), // critical
                _ => null,
            };
        }
        if (await CallAsync(stream, device, BatteryStatusFeature, function: 0) is [> 0 and var oldLevel, _, var oldStatus, ..])
            return (oldLevel, oldStatus is 1 or 2 or 3 or 4, 1); // recharging, almost full, full, slow recharge
        // The voltage, then flags: on external power, and then charging (0) or full (1), as Linux reads them.
        if (await CallAsync(stream, device, BatteryVoltageFeature, function: 0) is [var high, var low, var flags, ..])
            return (PercentFromVoltage(high << 8 | low), (flags & 0x80) != 0 && (flags & 0x07) is 0 or 1, VoltageStep);
        return null;
    }

    internal static int PercentFromVoltage(int millivolts) =>
        Array.FindIndex(Millivolts, step => millivolts >= step) is >= 0 and var index ? Millivolts.Length - index : 0;

    static async Task<string?> ReadNameAsync(Stream stream, byte device)
    {
        if (await FeatureIndexAsync(stream, device, DeviceNameFeature) is not byte feature
            || await SendAsync(stream, device, feature, function: 0) is not [var length, ..]) return null;

        var name = new StringBuilder();
        while (name.Length < length && await SendAsync(stream, device, feature, function: 1, (byte)name.Length) is { } chunk)
            name.Append(Encoding.ASCII.GetString(chunk, 0, Math.Min(chunk.Length, length - name.Length)));
        return name.ToString();
    }

    // Device information: an entity count, then the four-byte unit ID, as Solaar reads it.
    static async Task<string?> ReadUnitIdAsync(Stream stream, byte device) =>
        await CallAsync(stream, device, DeviceInformationFeature, function: 0) is [_, var a, var b, var c, var d, ..] && (a | b | c | d) != 0
            ? $"{a:X2}{b:X2}{c:X2}{d:X2}"
            : null;

    static async Task<byte[]?> CallAsync(Stream stream, byte device, ushort featureId, byte function) =>
        await FeatureIndexAsync(stream, device, featureId) is byte feature ? await SendAsync(stream, device, feature, function) : null;

    // Features live at device-specific indexes, looked up through the root feature at index 0.
    static async Task<byte?> FeatureIndexAsync(Stream stream, byte device, ushort featureId) =>
        await SendAsync(stream, device, feature: 0, function: 0, (byte)(featureId >> 8), (byte)featureId) is [> 0 and var index, ..] ? index : null;

    /// <returns>The reply's parameters, or null on an error reply or when the device doesn't answer.</returns>
    static async Task<byte[]?> SendAsync(Stream stream, byte device, byte feature, byte function, params byte[] parameters)
    {
        await stream.WriteAsync(Request(device, feature, function, parameters));
        await foreach (var reply in RepliesAsync(stream))
        {
            if (reply[1] != device) continue;
            if (reply[2] == feature && reply[3] == FunctionByte(function)) return reply[4..];
            if (reply[2] == 0xFF && reply[3] == feature && reply[4] == FunctionByte(function)) return null; // error reply
        }
        return null;
    }

    static byte[] Request(byte device, byte feature, byte function, params byte[] parameters)
    {
        var request = new byte[ReportLength];
        request[0] = LongReport;
        request[1] = device;
        request[2] = feature;
        request[3] = FunctionByte(function);
        parameters.CopyTo(request, 4);
        return request;
    }

    static byte FunctionByte(byte function) => (byte)(function << 4 | SoftwareId);

    // Incoming long reports until the timeout.
    static async IAsyncEnumerable<byte[]> RepliesAsync(Stream stream)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        while (true)
        {
            var reply = new byte[ReportLength];
            try
            {
                await stream.ReadExactlyAsync(reply, timeout.Token);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }
            yield return reply;
        }
    }
}
