using System.Text.Json;

namespace Gearfuel;

/// <param name="Duration">Hours of use until empty, or the time until full while charging.</param>
/// <param name="AtLeast">A floor: the device has barely drained yet, so it lasts at least this long.</param>
readonly record struct TimeLeft(TimeSpan Duration, bool AtLeast = false);

/// <summary>
/// Estimates how many hours of use each device's battery has left, from how fast its level drops while the device is
/// in use, and how long it takes to charge. A device counts as in use while it answers: idle mice and keyboards fall
/// asleep, and controllers are switched off, so neither the time asleep nor what's lost asleep counts. Recent use
/// counts most; charging resets nothing.
/// </summary>
sealed class Forecast(string? path)
{
    public static string DefaultPath => Path.Combine(AppInfo.DataDirectory, "forecast.json");

    // Gearfuel reads every minute, so readings further apart mean the device slept (or the PC did) in between.
    static readonly TimeSpan MaxGap = TimeSpan.FromMinutes(3);
    // What was learned weighs half as much four days later, so the pace follows a change in how fast the device
    // drains, e.g. with its lighting turned up, within a few days.
    static readonly TimeSpan HalfLife = TimeSpan.FromDays(4);
    // Readings wobble by a point or two, or by a step on devices that report in steps; a bigger rise without
    // charging means the device was charged elsewhere.
    const int Jitter = 2;
    // Enough change for a first, rough pace (two steps, on devices that report in steps); estimates sharpen as more
    // is lost.
    const double MinChange = 2;
    static readonly TimeSpan MinUse = TimeSpan.FromHours(1), MinCharging = TimeSpan.FromMinutes(10);
    static readonly TimeSpan SaveEvery = TimeSpan.FromMinutes(10);

    /// <summary>What's known about one device.</summary>
    internal sealed class History
    {
        public DateTimeOffset LastSeen { get; set; }
        public double Percent { get; set; }
        public bool Charging { get; set; }

        /// <summary>How far apart the levels the device reports are, e.g. 10 points for a DualShock 4.</summary>
        public double Step { get; set; } = 1;

        // Points lost and hours in use (not charging), and points gained and hours charging. These sums fade over
        // time; their ratios are the paces.
        public double Drained { get; set; }
        public double UseHours { get; set; }
        public double Charged { get; set; }
        public double ChargeHours { get; set; }

        public double MinChange => Math.Max(Forecast.MinChange, 2 * Step);
    }

    readonly Dictionary<string, History> _devices = Load(path);
    DateTimeOffset _lastSave;

    /// <param name="step">How far apart the levels the device reports are.</param>
    public void Observe(string id, double percent, bool charging, DateTimeOffset now, double step = 1)
    {
        if (!_devices.TryGetValue(id, out var device))
        {
            _devices[id] = new History { LastSeen = now, Percent = percent, Charging = charging, Step = step };
            Save(now);
            return;
        }
        var elapsed = now - device.LastSeen;
        if (elapsed <= TimeSpan.Zero) return;

        device.Step = step;
        var keep = Math.Pow(0.5, elapsed / HalfLife);
        var keepUse = Fading(keep, device.Drained, device.UseHours, device.MinChange, MinUse.TotalHours);
        device.Drained *= keepUse;
        device.UseHours *= keepUse;
        var keepCharge = Fading(keep, device.Charged, device.ChargeHours, device.MinChange, MinCharging.TotalHours);
        device.Charged *= keepCharge;
        device.ChargeHours *= keepCharge;

        // The paces only count changes between consecutive readings: across a gap, the device may have been used
        // elsewhere, for however long, or lost charge asleep.
        var change = percent - device.Percent;
        if (elapsed <= MaxGap && charging == device.Charging)
        {
            if (charging)
            {
                device.Charged += change;
                device.ChargeHours += elapsed.TotalHours;
            }
            // A small rise is a wobble, and cancels the drop before it.
            else if (change <= Math.Max(Jitter, step))
            {
                device.Drained -= change;
                device.UseHours += elapsed.TotalHours;
            }
        }
        device.LastSeen = now;
        device.Percent = percent;
        device.Charging = charging;
        if (now - _lastSave >= SaveEvery) Save(now);
    }

    // What was learned fades, but no further than an estimate needs: after a break, the pace from before still counts
    // until new use outweighs it, rather than the first few minutes back deciding it, or the device learning anew.
    static double Fading(double keep, double change, double hours, double minChange, double minHours) =>
        Reached(change, minChange) && Reached(hours, minHours) ? Math.Clamp(Math.Max(minChange / change, minHours / hours), keep, 1) : 1;

    /// <returns>Hours of use until empty, or the time until full while charging; null until there's enough history.</returns>
    public TimeLeft? Estimate(string id, double percent, bool charging)
    {
        if (!_devices.TryGetValue(id, out var device)) return null;

        if (charging)
        {
            return Reached(device.Charged, device.MinChange) && Reached(device.ChargeHours, MinCharging.TotalHours)
                ? new(TimeSpan.FromHours((100 - percent) * device.ChargeHours / device.Charged))
                : null;
        }
        if (!Reached(device.UseHours, MinUse.TotalHours)) return null;
        if (!Reached(device.Drained, device.MinChange))
        {
            // Too little lost yet for a pace. But it lost less than another step on top of what shows, so in this many
            // hours of use it loses at most that much, and the level lasts at least this long.
            return new(TimeSpan.FromHours(percent * device.UseHours / (Math.Max(device.Drained, 0) + device.Step)), AtLeast: true);
        }
        return new(TimeSpan.FromHours(percent * device.UseHours / device.Drained));
    }

    // Readings a minute apart add up to a hair under an hour, and once enough is learned, it fades no further than
    // the threshold.
    static bool Reached(double sum, double threshold) => sum >= threshold * 0.95;

    static Dictionary<string, History> Load(string? path)
    {
        try
        {
            if (path is not null && File.Exists(path))
            {
                // Files from before version 1.6 hold a different record, which reads as never seen; those start over.
                // Those from before version 1.8 also hold the points lost each day, which are left out.
                var devices = JsonSerializer.Deserialize<Dictionary<string, History>>(File.ReadAllText(path)) ?? [];
                return devices.Where(d => d.Value.LastSeen != default).ToDictionary();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Diagnostics.Report($"Starting without battery history: {e.Message}");
        }
        return [];
    }

    /// <summary>Saves what was learned since the last save, which happens every few minutes on its own.</summary>
    public void Save() => Save(DateTimeOffset.Now);

    void Save(DateTimeOffset now)
    {
        _lastSave = now;
        if (path is null) return;
        try
        {
            WholeFile.Write(path, JsonSerializer.Serialize(_devices));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Report($"Couldn't save battery history: {e.Message}");
        }
    }
}
