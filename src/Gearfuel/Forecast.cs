using System.Text.Json;

namespace Gearfuel;

/// <param name="Duration">Until empty, or until full while charging.</param>
/// <param name="OfUse">Counts hours of use rather than calendar time, as how much the device is used a day isn't known yet.</param>
/// <param name="AtLeast">A floor: the device has barely drained yet, so it lasts at least this long.</param>
readonly record struct TimeLeft(TimeSpan Duration, bool OfUse, bool AtLeast = false);

/// <summary>
/// Estimates how long each device's battery lasts, from two things it learns per device: how fast the level drops
/// while the device is in use, and how many points it loses a day. A device counts as in use while it answers: idle
/// mice and keyboards fall asleep, and controllers are switched off. Recent days count most; charging resets nothing.
/// </summary>
sealed class Forecast(string? path)
{
    public static string DefaultPath => Path.Combine(AppInfo.DataDirectory, "forecast.json");

    // Gearfuel reads every minute, so readings further apart mean the device slept (or the PC did) in between.
    static readonly TimeSpan MaxGap = TimeSpan.FromMinutes(3);
    // What was learned weighs half as much four days later: the forecast follows a change in how a device is used
    // within a few days, yet averages over about two weeks.
    static readonly TimeSpan HalfLife = TimeSpan.FromDays(4);
    const int DaysKept = 14;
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

        // Points lost and hours in use (not charging), and points gained and hours charging. These sums fade over
        // time; their ratios are the paces.
        public double Drained { get; set; }
        public double UseHours { get; set; }
        public double Charged { get; set; }
        public double ChargeHours { get; set; }

        /// <summary>Points lost in each of the last two weeks' days, counted in 24 hours from <see cref="FirstSeen"/>.</summary>
        public Dictionary<int, double> DailyDrain { get; set; } = [];

        /// <summary>The last two weeks' days Gearfuel was running, whether or not the device was used.</summary>
        public HashSet<int> Watched { get; set; } = [];

        public int Day(DateTimeOffset time) => (int)((time - FirstSeen) / TimeSpan.FromDays(1));

        public double MinChange => Math.Max(Forecast.MinChange, 2 * Step);
    }

    readonly Dictionary<string, History> _devices = Load(path);
    DateTimeOffset _lastSave;

    /// <summary>Notes that Gearfuel is running today, so a day a device isn't used counts as a day without drain.</summary>
    public void Watch(DateTimeOffset now)
    {
        foreach (var device in _devices.Values)
            Watch(device, device.Day(now));
    }

    static void Watch(History device, int today)
    {
        if (device.Watched.Add(today))
            device.Watched.RemoveWhere(day => day <= today - DaysKept);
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
        // elsewhere, for however long.
        var inUse = elapsed <= MaxGap;
        var change = percent - device.Percent;
        if (charging == device.Charging)
        {
            if (charging)
            {
                if (inUse)
                {
                    device.Charged += change;
                    device.ChargeHours += elapsed.TotalHours;
                }
            }
            else if (change <= Math.Max(Jitter, step))
            {
                // A small rise is a wobble, and cancels the drop before it.
                if (inUse)
                {
                    device.Drained -= change;
                    device.UseHours += elapsed.TotalHours;
                }
                // The points lost a day also count what was lost asleep, as long as Gearfuel ran every day in between,
                // so the drop doesn't stand for days it didn't see.
                var lastDay = device.Day(device.LastSeen);
                if (inUse || Enumerable.Range(lastDay, today - lastDay + 1).All(device.Watched.Contains))
                {
                    device.DailyDrain[today] = device.DailyDrain.GetValueOrDefault(today) - change;
                    device.DailyDrain.Keys.Where(day => day <= today - DaysKept).ToList().ForEach(day => device.DailyDrain.Remove(day));
                }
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

    /// <param name="now">
    /// Defaults to when the device was last seen. Days since then that Gearfuel ran count as days the device wasn't
    /// used, so a device asleep for days shows the same time left as once it wakes.
    /// </param>
    /// <returns>Null until there's enough history.</returns>
    public TimeLeft? Estimate(string id, double percent, bool charging, DateTimeOffset? now = null)
    {
        if (!_devices.TryGetValue(id, out var device)) return null;

        if (charging)
        {
            return Reached(device.Charged, device.MinChange) && Reached(device.ChargeHours, MinCharging.TotalHours)
                ? new(TimeSpan.FromHours((100 - percent) * device.ChargeHours / device.Charged), OfUse: false)
                : null;
        }
        if (!Reached(device.UseHours, MinUse.TotalHours)) return null;
        if (!Reached(device.Drained, device.MinChange))
        {
            // Too little lost yet for a pace. But it lost less than another step on top of what shows, so in this many
            // hours of use it loses at most that much, and the level lasts at least this long.
            return new(TimeSpan.FromHours(percent * device.UseHours / (Math.Max(device.Drained, 0) + device.Step)), OfUse: true, AtLeast: true);
        }

        // Once there's a whole day, the points lost a day cover both how fast it drains and how much it's used.
        // Only whole days Gearfuel ran count, so a day's estimate doesn't swing with when in the day the device is
        // used, nor do days the PC was off stretch it.
        var today = device.Day(now ?? device.LastSeen);
        double drained = 0, weights = 0;
        foreach (var day in device.Watched.Where(day => day < today && day >= today - DaysKept))
        {
            var weight = Math.Pow(0.5, (today - day) / HalfLife.TotalDays);
            drained += weight * device.DailyDrain.GetValueOrDefault(day);
            weights += weight;
        }
        return drained > 0
            ? new(TimeSpan.FromDays(percent * weights / drained), OfUse: false)
            : new(TimeSpan.FromHours(percent * device.UseHours / device.Drained), OfUse: true);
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
                var devices = JsonSerializer.Deserialize<Dictionary<string, History>>(File.ReadAllText(path)) ?? [];
                // Files from before version 1.7.8 don't say which days Gearfuel ran; those it saw drain at least.
                foreach (var device in devices.Values.Where(d => d.Watched.Count == 0))
                    device.Watched.UnionWith(device.DailyDrain.Keys);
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
