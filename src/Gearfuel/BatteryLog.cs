using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Gearfuel;

/// <param name="AfterGap">
/// The first reading after Gearfuel couldn't see the device for a while: it slept, the PC was off, or it was used
/// elsewhere, so what happened in between isn't known.
/// </param>
readonly record struct Reading(DateTimeOffset Time, double Percent, bool Charging, bool AfterGap = false);

/// <param name="UseHours">Hours in use since the charge before, as far as Gearfuel saw.</param>
/// <param name="Elsewhere">Charged while Gearfuel couldn't see it, e.g. on another PC: only that its level rose is known.</param>
sealed record Charge(DateTimeOffset Start, DateTimeOffset End, double From, double To, double UseHours, bool Elsewhere = false);

/// <summary>A device's readings and charges, oldest first.</summary>
sealed record Timeline(IReadOnlyList<Reading> Readings, IReadOnlyList<Charge> Charges);

/// <summary>
/// Each device's battery over time, for its chart: a reading each time its level moves, rather than every minute, and
/// one for each charge, kept longer, for how its battery holds up. A file per device that only grows by a line at a
/// time, so saving costs next to nothing. It stays on this PC; it says when each device was in use.
/// </summary>
sealed class BatteryLog(string? folder)
{
    public static string DefaultFolder => Path.Combine(AppInfo.DataDirectory, "history");

    // Gearfuel reads every minute, so readings further apart mean the device slept, or the PC did, in between.
    static readonly TimeSpan MaxGap = TimeSpan.FromMinutes(3);
    internal static readonly TimeSpan KeepReadings = TimeSpan.FromDays(90);
    internal static readonly TimeSpan KeepCharges = TimeSpan.FromDays(2 * 365);
    // A level that held this long gets a reading where it last held, so the chart shows it level until it moved.
    static readonly TimeSpan HoldAfter = TimeSpan.FromMinutes(10);
    static readonly TimeSpan PruneEvery = TimeSpan.FromDays(1);
    // Readings wobble by a point or two, or by a step on devices that report in steps; a move the other way than the
    // device is going counts once it's bigger than that.
    const double Jitter = 2;
    // A rise this big while unseen means it was charged elsewhere.
    const double ChargedElsewhere = 10;
    const string Name = "Battery history";

    sealed class Device(string id)
    {
        public string Id = id;
        public readonly List<Reading> Readings = [];
        public readonly List<Charge> Charges = [];
        // The latest reading, saved or not; none until the device answers in this run.
        public Reading? Last;
        public DateTimeOffset Pruned;
    }

    readonly Dictionary<string, Device> _devices = Load(folder);

    /// <summary>Forgets readings and charges past keeping, once a day.</summary>
    public void Watch(DateTimeOffset now)
    {
        foreach (var device in _devices.Values.ToList()) Prune(device, now);
    }

    /// <param name="step">How far apart the levels the device reports are.</param>
    public void Observe(string id, double percent, bool charging, DateTimeOffset now, double step = 1)
    {
        if (!_devices.TryGetValue(id, out var device)) _devices[id] = device = new(id);
        Reading? saved = device.Readings.Count > 0 ? device.Readings[^1] : null;
        var before = device.Last ?? saved;
        if (before is { } b && now <= b.Time) return;

        var gap = device.Last is not { } seen || now - seen.Time > MaxGap;
        var turned = saved is { } s && charging != s.Charging;
        var save = gap || turned || saved is null || Moved(saved.Value.Percent, percent, charging, step);
        // Where the level last held, so the line stays level until it moved, and ends where the device was last seen.
        if (save && device.Last is { } last && saved is { } held && last.Time > held.Time
            && (gap || turned || last.Time - held.Time >= HoldAfter))
            Add(device, new Reading(last.Time, held.Percent, held.Charging));

        if (before is { Charging: true } wasCharging && !charging)
            EndCharge(device, gap ? wasCharging.Time : now, wasCharging.Percent);
        else if (gap && before is { Charging: false } unseen && !charging && percent - unseen.Percent >= Math.Max(ChargedElsewhere, 2 * step))
            Add(device, new Charge(unseen.Time, now, unseen.Percent, percent, UseSince(device, unseen.Time), Elsewhere: true));

        var reading = new Reading(now, percent, charging, gap);
        if (save) Add(device, reading);
        device.Last = reading;
        Prune(device, now);
    }

    // Further on the way it's going, by a step or a point; or back, by more than a wobble.
    static bool Moved(double from, double to, bool charging, double step)
    {
        const double rounding = 1e-6;
        var onward = charging ? to - from : from - to;
        return onward >= Math.Max(1, step) - rounding || -onward >= Math.Max(Jitter, 2 * step) - rounding;
    }

    void EndCharge(Device device, DateTimeOffset end, double to)
    {
        var readings = device.Readings;
        var first = readings.FindLastIndex(r => r.Charging);
        if (first < 0) return;
        while (first > 0 && readings[first - 1].Charging) first--;
        var start = readings[first];
        Add(device, new Charge(start.Time, end, start.Percent, to, UseSince(device, start.Time)));
    }

    // Hours in use, read after read without a break, from the last charge until a time.
    static double UseSince(Device device, DateTimeOffset until)
    {
        var since = device.Charges.Count > 0 ? device.Charges[^1].End : DateTimeOffset.MinValue;
        var hours = 0.0;
        var readings = device.Readings;
        for (var i = 1; i < readings.Count; i++)
        {
            var (from, to) = (readings[i - 1], readings[i]);
            if (from.Time >= since && to.Time <= until && !to.AfterGap && !from.Charging && !to.Charging)
                hours += (to.Time - from.Time).TotalHours;
        }
        return hours;
    }

    /// <summary>Moves a device's history to a new id, unless that id has one already: then it's a stray copy, dropped.</summary>
    public void Adopt(string formerId, string id)
    {
        if (formerId == id || !_devices.Remove(formerId, out var device)) return;
        Delete(formerId);
        if (_devices.ContainsKey(id)) return;
        device.Id = id;
        _devices[id] = device;
        Rewrite(device);
    }

    /// <summary>A device's history, with where it was last seen; null if it has none.</summary>
    public Timeline? Timeline(string id)
    {
        if (!_devices.TryGetValue(id, out var device) || device.Readings.Count == 0) return null;
        var readings = device.Readings.ToList();
        if (device.Last is { } last && last.Time > readings[^1].Time)
            readings.Add(new Reading(last.Time, readings[^1].Percent, readings[^1].Charging));
        return new(readings, device.Charges.ToList());
    }

    /// <summary>Saves where each device was last seen, as Gearfuel exits.</summary>
    public void Flush()
    {
        foreach (var device in _devices.Values)
            if (device.Last is { } last && device.Readings.Count > 0 && last.Time > device.Readings[^1].Time)
                Add(device, new Reading(last.Time, device.Readings[^1].Percent, device.Readings[^1].Charging));
    }

    void Prune(Device device, DateTimeOffset now)
    {
        if (now - device.Pruned < PruneEvery) return;
        device.Pruned = now;
        var dropped = device.Readings.RemoveAll(r => now - r.Time > KeepReadings) + device.Charges.RemoveAll(c => now - c.End > KeepCharges);
        if (dropped == 0) return;
        if (device.Readings.Count > 0 || device.Charges.Count > 0)
        {
            Rewrite(device);
            return;
        }
        _devices.Remove(device.Id);
        Delete(device.Id);
    }

    void Add(Device device, Reading reading)
    {
        device.Readings.Add(reading);
        Append(device, Line(reading));
    }

    void Add(Device device, Charge charge)
    {
        device.Charges.Add(charge);
        Append(device, Line(charge));
    }

    // Lines: "R <time> <percent> <flags>" for a reading, c for charging, g after a gap, - for neither; and
    // "C <start> <end> <from> <to> <hours of use> <e if elsewhere, else ->" for a charge. Times in seconds since 1970, UTC.
    static string Line(Reading r) =>
        Invariant($"R {r.Time.ToUnixTimeSeconds()} {r.Percent:0.##} {(r.Charging ? "c" : "")}{(r.AfterGap ? "g" : "")}{(r.Charging || r.AfterGap ? "" : "-")}");

    static string Line(Charge c) =>
        Invariant($"C {c.Start.ToUnixTimeSeconds()} {c.End.ToUnixTimeSeconds()} {c.From:0.##} {c.To:0.##} {c.UseHours:0.###} {(c.Elsewhere ? "e" : "-")}");

    static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    static string Header(string id) => $"# Gearfuel battery history for {id}";

    static string FileName(string id) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..16] + ".txt";

    void Append(Device device, string line)
    {
        if (folder is null) return;
        Try(() =>
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, FileName(device.Id));
            File.AppendAllText(path, (File.Exists(path) ? "" : Header(device.Id) + "\n") + line + "\n");
        });
    }

    void Rewrite(Device device)
    {
        if (folder is null) return;
        var lines = device.Readings.Select(Line).Concat(device.Charges.Select(Line));
        Try(() => WholeFile.Write(Path.Combine(folder, FileName(device.Id)), string.Join("\n", [Header(device.Id), .. lines]) + "\n"));
    }

    void Delete(string id)
    {
        if (folder is null) return;
        Try(() => File.Delete(Path.Combine(folder, FileName(id))));
    }

    static void Try(Action write)
    {
        try
        {
            write();
            Diagnostics.Cleared(Name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Diagnostics.ReportFailure(Name, $"Couldn't save the battery history: {e.Message}");
        }
    }

    static Dictionary<string, Device> Load(string? folder)
    {
        var devices = new Dictionary<string, Device>();
        if (folder is null || !Directory.Exists(folder)) return devices;
        foreach (var path in Directory.EnumerateFiles(folder, "*.txt"))
        {
            try
            {
                var lines = File.ReadAllLines(path);
                if (lines.Length == 0 || !lines[0].StartsWith(Header(""), StringComparison.Ordinal)) continue;
                var device = new Device(lines[0][Header("").Length..]);
                // A line cut short, as by losing power mid-save, is skipped.
                foreach (var line in lines.Skip(1))
                {
                    if (Parse(line) is Reading reading) device.Readings.Add(reading);
                    else if (Parse(line) is Charge charge) device.Charges.Add(charge);
                }
                device.Readings.Sort((a, b) => a.Time.CompareTo(b.Time));
                devices[device.Id] = device;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Diagnostics.Report($"Couldn't read the battery history: {e.Message}");
            }
        }
        return devices;
    }

    internal static object? Parse(string line)
    {
        var parts = line.Split(' ');
        var culture = CultureInfo.InvariantCulture;
        static DateTimeOffset? Time(string text) => long.TryParse(text, CultureInfo.InvariantCulture, out var seconds) ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
        switch (parts)
        {
            case ["R", var time, var percent, var flags] when Time(time) is { } at && double.TryParse(percent, culture, out var level):
                return new Reading(at, level, flags.Contains('c'), flags.Contains('g'));
            case ["C", var start, var end, var from, var to, var hours, var elsewhere]
                when Time(start) is { } began && Time(end) is { } ended && double.TryParse(from, culture, out var low)
                    && double.TryParse(to, culture, out var high) && double.TryParse(hours, culture, out var use):
                return new Charge(began, ended, low, high, use, elsewhere == "e");
            default:
                return null;
        }
    }
}
