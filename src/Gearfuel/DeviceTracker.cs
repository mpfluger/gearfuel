using Gearfuel.Devices;

namespace Gearfuel;

/// <param name="Id">The reading's, so identical devices stay apart.</param>
/// <param name="TimeLeft">Null while unknown.</param>
/// <param name="SinceSeen">Time awake since the device last answered; the other values are from then.</param>
sealed record DeviceStatus(string Id, string Name, int Percent, bool Charging, TimeLeft? TimeLeft, TimeSpan SinceSeen)
{
    // A pace learned mostly mid-charge overstates what's left near empty, where many devices' levels fall faster; and
    // devices that report only a few levels report "low" as 20%.
    const int LowPercent = 20;
    // Less than a session of use, e.g. an evening's play.
    static readonly TimeSpan Session = TimeSpan.FromHours(2);
    // Devices that stop answering are often just asleep, so their last level stays as is for a while.
    static readonly TimeSpan UnreachableAfter = TimeSpan.FromMinutes(15);

    public bool Unreachable => SinceSeen > UnreachableAfter;

    /// <summary>Nearly empty, or known to last less than a session of use.</summary>
    public bool Low => LowLevel || LowTime;

    /// <summary>At 20% or less, while not charging.</summary>
    public bool LowLevel => !Charging && Percent <= LowPercent;

    /// <summary>Known to last less than a session of use. A floor doesn't count: the device may last much longer.</summary>
    public bool LowTime => !Charging && TimeLeft is { AtLeast: false } left && left.Duration < Session;

    public Tone Tone => Charging ? Tone.Charging : Low ? Tone.Low : Unreachable ? Tone.Unreachable : Tone.Normal;

    /// <summary>The percentage is only roughly known: the device reports a few steps, or a voltage.</summary>
    public bool Approximate { get; init; }

    /// <summary>How long the hours of use left last at the device's usual use; null while charging or unknown.</summary>
    public TimeLeft? AtYourPace { get; init; }

    /// <summary>The percentage as the card and reminders show it, e.g. "~60%" for a rough one.</summary>
    public string Level => Approximate ? $"~{Percent}%" : $"{Percent}%";

    /// <summary>Hours of use left, or at least left, while not charging and once known.</summary>
    public double? HoursLeft => this is { Charging: false, TimeLeft: { } left } ? left.Duration.TotalHours : null;
}

/// <summary>Keeps the last known state of recently seen devices, most urgent first.</summary>
sealed class DeviceTracker(Forecast forecast)
{
    // Devices that stop answering are usually just asleep, so they stay, shown as unreachable, while their connection
    // (e.g. a receiver) is there, and go away as soon as it's gone. Those whose connection can't be seen go away after
    // this long.
    static readonly TimeSpan ForgetAfter = TimeSpan.FromHours(1);
    // Updates come at least every minute while the PC is awake, so a longer gap is the PC asleep, which doesn't count:
    // a device can't answer then.
    static readonly TimeSpan Asleep = TimeSpan.FromMinutes(3);
    // Right after the PC wakes, devices take a few seconds to come back, so one missing then isn't gone yet.
    static readonly TimeSpan WakingUp = TimeSpan.FromSeconds(30);

    readonly Dictionary<string, (BatteryReading Reading, TimeSpan Unanswered)> _devices = [];
    DateTimeOffset? _lastUpdate;
    DateTimeOffset _awakeSince;

    /// <param name="connections">The HID collections present now; null when unknown.</param>
    public IReadOnlyList<DeviceStatus> Update(IReadOnlyList<BatteryReading> readings, DateTimeOffset now, IReadOnlySet<string>? connections = null)
    {
        forecast.Watch(now);
        var elapsed = now - (_lastUpdate ?? now);
        _lastUpdate = now;
        if (elapsed > Asleep || elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
            _awakeSince = now;
        }
        foreach (var id in _devices.Keys.ToList())
            _devices[id] = (_devices[id].Reading, _devices[id].Unanswered + elapsed);

        var answered = readings.Select(r => r.Id).ToHashSet();
        foreach (var reading in readings)
        {
            // A device that switches connection, e.g. plugged in to charge, can show up under a new id
            // while its old one goes quiet: the quiet one with the same name is the same device.
            if (!_devices.ContainsKey(reading.Id))
            {
                foreach (var moved in _devices.Where(d => d.Value.Reading.Name == reading.Name && !answered.Contains(d.Key)).Select(d => d.Key).ToList())
                    _devices.Remove(moved);
            }
            _devices[reading.Id] = (reading, TimeSpan.Zero);
            if (reading.FormerId is { } formerId) forecast.Adopt(formerId, reading.Id);
            forecast.Observe(reading.Id, reading.Level, reading.Charging, now, reading.Step);
        }
        foreach (var id in _devices.Where(d => d.Value.Reading.Connection is null && d.Value.Unanswered > ForgetAfter || IsGone(d.Value.Reading)).Select(d => d.Key).ToList())
            _devices.Remove(id);

        bool IsGone(BatteryReading reading) =>
            now - _awakeSince >= WakingUp && reading.Connection is { } connection && connections?.Contains(connection) == false;

        return _devices.Values
            .Select(d => (d.Reading, d.Unanswered, Left: forecast.Estimate(d.Reading.Id, d.Reading.Level, d.Reading.Charging)))
            .Select(d => new DeviceStatus(d.Reading.Id, d.Reading.Name, d.Reading.Percent, d.Reading.Charging, d.Left, d.Unanswered)
            {
                Approximate = d.Reading.Approximate,
                AtYourPace = d.Left is { } left && !d.Reading.Charging ? forecast.AtYourPace(d.Reading.Id, left, now) : null,
            })
            // Devices that need charging, then the rest, then charging ones. Within each, the one that runs out soonest
            // first: by hours of use left where known, otherwise by level.
            .OrderBy(d => d.Charging ? 2 : d.Low ? 0 : 1)
            .ThenBy(d => d.HoursLeft is null)
            .ThenBy(d => d.HoursLeft ?? d.Percent)
            .ToList();
    }
}
