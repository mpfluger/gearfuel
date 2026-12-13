namespace Gearfuel.Devices;

/// <param name="Id">Stable for as long as the device stays connected.</param>
record BatteryReading(string Id, string Name, int Percent, bool Charging)
{
    /// <summary>The level as precisely as the device reports it, which helps the forecast notice small drops sooner.</summary>
    public double Level { get; init; } = Percent;

    /// <summary>How far apart the levels the device reports are, e.g. 10 points for a controller that reports tenths.</summary>
    public double Step { get; init; } = 1;

    /// <summary>The percentage is only roughly known: the device reports a few steps, or a voltage.</summary>
    public bool Approximate { get; init; }

    /// <summary>
    /// The HID collection the reading came through, if any. Once it's gone, so is the device (a controller switched
    /// off, a receiver unplugged), unlike a device that's just asleep behind a receiver that's still there.
    /// </summary>
    public string? Connection { get; init; }

    /// <summary>
    /// Why a device that's there reports no level yet, e.g. a controller another app holds; null once it does. Its
    /// percentage is then 0 and means nothing.
    /// </summary>
    public string? NoLevel { get; init; }

    /// <summary>The id an earlier version knew the device by, whose history it takes over.</summary>
    public string? FormerId { get; init; }
}

/// <summary>Finds the devices of one kind and reads the batteries of those that answer.</summary>
interface IBatterySource
{
    /// <param name="hidDevices">The HID collections present now, listed once per refresh for all sources.</param>
    Task<IReadOnlyList<BatteryReading>> ReadAsync(IReadOnlyList<HidDevice> hidDevices);
}
