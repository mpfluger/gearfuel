using System.Text.Json;

namespace Gearfuel;

/// <param name="Duration">Hours of use until empty, or the time until full while charging.</param>
/// <param name="AtLeast">A floor: the device has barely drained, or charged, yet, so it takes at least this long.</param>
readonly record struct TimeLeft(TimeSpan Duration, bool AtLeast = false);

/// <summary>
/// Estimates how many hours of use each device's battery has left, from how fast its level drops while the device is
/// in use, and how long it takes to charge; and how long those hours last at the device's usual hours of use a day. A
/// device counts as in use while it answers: idle mice and keyboards fall asleep, and controllers are switched off, so
/// neither the time asleep nor what's lost asleep counts. Recent use counts most; charging resets nothing.
/// </summary>
sealed class Forecast(string? path)
{
    public static string DefaultPath => Path.Combine(AppInfo.DataDirectory, "forecast.json");

    // Gearfuel reads every minute, so readings further apart mean the device slept (or the PC did) in between.
    static readonly TimeSpan MaxGap = TimeSpan.FromMinutes(3);
    // What was learned weighs half as much four days later, so the pace follows a change in how fast the device
    // drains, e.g. with its lighting turned up, within a few days.
    static readonly TimeSpan HalfLife = TimeSpan.FromDays(4);
    const int DaysKept = 14;
    // A device unseen this long is gone, or relearned soon enough; its history would otherwise stay for good.
    static readonly TimeSpan ForgetAfter = TimeSpan.FromDays(90);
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
        public DateTimeOffset FirstSeen { get; set; }
        public DateTimeOffset LastSeen { get; set; }
        public double Percent { get; set; }
        public bool Charging { get; set; }

        /// <summary>How far apart the levels the device reports are, e.g. 10 points for a DualShock 4.</summary>
        public double Step { get; set; } = 1;

        // What the device is called and where it was last read, so it can be listed after a restart before it wakes.
        // Missing in files from before version 1.12, until the device answers again.
        public string? Name { get; set; }
        public string? Connection { get; set; }
        public bool Approximate { get; set; }

        // Points lost and hours in use (not charging), and points gained and hours charging. These sums fade over
        // time; their ratios are the paces.
        public double Drained { get; set; }
        public double UseHours { get; set; }
        public double Charged { get; set; }
        public double ChargeHours { get; set; }

        /// <summary>Hours in use (not charging) on each of the last two weeks' days, counted in 24 hours from <see cref="FirstSeen"/>.</summary>
        public Dictionary<int, double> DailyUse { get; set; } = [];

        /// <summary>The last two weeks' days Gearfuel was running, whether or not the device was used.</summary>
        public HashSet<int> DaysWatched { get; set; } = [];

        public int Day(DateTimeOffset time) => (int)((time - FirstSeen) / TimeSpan.FromDays(1));

        public double MinChange => Math.Max(Forecast.MinChange, 2 * Step);
    }

    readonly Dictionary<string, History> _devices = Load(path);
    DateTimeOffset _lastSave;

    /// <summary>
    /// Notes that Gearfuel is running today, so a day a device isn't used counts as a day without use; and forgets
    /// devices not seen for months.
    /// </summary>
    public void Watch(DateTimeOffset now)
    {
        foreach (var id in _devices.Where(d => now - d.Value.LastSeen > ForgetAfter).Select(d => d.Key).ToList())
            _devices.Remove(id);
        foreach (var device in _devices.Values)
            Watch(device, device.Day(now));
    }

    static void Watch(History device, int today)
    {
        if (!device.DaysWatched.Add(today)) return;
        device.DaysWatched.RemoveWhere(day => day <= today - DaysKept);
        foreach (var day in device.DailyUse.Keys.Where(day => day <= today - DaysKept).ToList())
            device.DailyUse.Remove(day);
    }

    /// <summary>Moves what's known about a device to a new id, unless that id has a history already.</summary>
    public void Adopt(string formerId, string id)
    {
        // With history under both, the former one is a stray copy of the same device's, e.g. from a reading that
        // once had to fall back to its connection for an id; it's dropped rather than listed as a second device.
        if (formerId != id && _devices.Remove(formerId, out var history)) _devices.TryAdd(id, history);
    }

    /// <summary>A device's last reading, kept from an earlier run.</summary>
    public sealed record Memory(string Id, string Name, double Percent, bool Charging, bool Approximate, string? Connection, DateTimeOffset LastSeen);

    /// <summary>The devices whose last reading is known, with what they're called.</summary>
    public IEnumerable<Memory> Remembered() => _devices
        .Where(d => d.Value.Name is not null)
        .Select(d => new Memory(d.Key, d.Value.Name!, d.Value.Percent, d.Value.Charging, d.Value.Approximate, d.Value.Connection, d.Value.LastSeen));

    /// <summary>Notes what a device is called and where it was read, so it can be listed after a restart.</summary>
    public void Describe(string id, string name, string? connection, bool approximate, DateTimeOffset now)
    {
        if (!_devices.TryGetValue(id, out var device)) return;
        var changed = device.Name != name || device.Connection != connection;
        device.Name = name;
        device.Connection = connection;
        device.Approximate = approximate;
        // Saved right away, so a device that falls asleep soon after is still listed after a restart.
        if (changed) Save(now);
    }

    /// <param name="step">How far apart the levels the device reports are.</param>
    public void Observe(string id, double percent, bool charging, DateTimeOffset now, double step = 1)
    {
        if (!_devices.TryGetValue(id, out var device))
        {
            _devices[id] = device = new History { FirstSeen = now, LastSeen = now, Percent = percent, Charging = charging, Step = step };
            Watch(device, 0);
            Save(now);
            return;
        }
        var elapsed = now - device.LastSeen;
        if (elapsed <= TimeSpan.Zero) return;

        device.Step = step;
        var today = device.Day(now);
        Watch(device, today);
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
            // Time on the cable once full charges nothing, and would make the next charge look slower.
            if (charging)
            {
                if (device.Percent < 100)
                {
                    device.Charged += change;
                    device.ChargeHours += elapsed.TotalHours;
                }
            }
            // A small rise is a wobble, and cancels the drop before it.
            else if (change <= Math.Max(Jitter, step))
            {
                device.Drained -= change;
                device.UseHours += elapsed.TotalHours;
                device.DailyUse[today] = device.DailyUse.GetValueOrDefault(today) + elapsed.TotalHours;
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
            if (!Reached(device.ChargeHours, MinCharging.TotalHours)) return null;
            // Too little gained yet for a pace, as near full, where charging slows down, or on a device that reports
            // in big steps. But it gained less than another step on top of what shows, so filling up takes at least this
            // long.
            return Reached(device.Charged, device.MinChange)
                ? new(TimeSpan.FromHours((100 - percent) * device.ChargeHours / device.Charged))
                : new(TimeSpan.FromHours((100 - percent) * device.ChargeHours / (Math.Max(device.Charged, 0) + device.Step)), AtLeast: true);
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

    /// <summary>
    /// How long the hours of use left last at the device's usual use: its hours of use a day over the last two weeks'
    /// whole days that Gearfuel ran, recent days counting most. Days the device wasn't used count as days without use,
    /// so a device asleep for days shows the same as once it wakes; days the PC was off don't count.
    /// </summary>
    /// <returns>Null until the device has been used on a whole day.</returns>
    public TimeLeft? AtYourPace(string id, TimeLeft useLeft, DateTimeOffset now)
    {
        if (!_devices.TryGetValue(id, out var device)) return null;
        var today = device.Day(now);
        double used = 0, weights = 0;
        foreach (var day in device.DaysWatched.Where(day => day < today && day >= today - DaysKept))
        {
            var weight = Math.Pow(0.5, (today - day) / HalfLife.TotalDays);
            used += weight * device.DailyUse.GetValueOrDefault(day);
            weights += weight;
        }
        return used > 0 ? new(TimeSpan.FromDays(useLeft.Duration.TotalHours * weights / used), useLeft.AtLeast) : null;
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
                // Those from before version 1.8 also hold the points lost each day, which are left out; those from
                // 1.8.0 and 1.8.1 don't say when a device was first seen, so its days count from when it was last seen.
                var devices = JsonSerializer.Deserialize<Dictionary<string, History>>(File.ReadAllText(path)) ?? [];
                foreach (var device in devices.Values.Where(d => d.FirstSeen == default))
                    device.FirstSeen = device.LastSeen;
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
