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
    // Windows' own low battery warning, and half an hour of play left for a controller.
    const int NearlyEmptyPercent = 10;
    // Less than a session of use, e.g. an evening's play.
    static readonly TimeSpan Session = TimeSpan.FromHours(2);
    // Enough to finish a match.
    static readonly TimeSpan LastMinutes = TimeSpan.FromMinutes(30);
    // Devices that stop answering are often just asleep, so their last level stays as is for a while.
    internal static readonly TimeSpan UnreachableAfter = TimeSpan.FromMinutes(15);

    public bool Unreachable => SinceSeen > UnreachableAfter;

    /// <summary>Running low (orange): at 20% or less, or known to last less than a session of use.</summary>
    public bool Low => LowLevel || LowTime;

    /// <summary>Nearly empty (red): at 10% or less, or known to last less than half an hour of use.</summary>
    public bool NearlyEmpty => NearlyEmptyLevel || NearlyEmptyTime;

    public bool NearlyEmptyLevel => LowLevel && Percent <= NearlyEmptyPercent;

    public bool NearlyEmptyTime => LowTime && TimeLeft!.Value.Duration < LastMinutes;

    /// <summary>At 20% or less, while not charging.</summary>
    public bool LowLevel => !Charging && NoLevel is null && Percent <= LowPercent;

    /// <summary>Known to last less than a session of use. A floor doesn't count: the device may last much longer.</summary>
    public bool LowTime => !Charging && TimeLeft is { AtLeast: false } left && left.Duration < Session;

    public Tone Tone => NoLevel is not null ? Tone.Unreachable : Charging ? Tone.Charging : NearlyEmpty ? Tone.NearlyEmpty : Low ? Tone.Low : Unreachable ? Tone.Unreachable : Tone.Normal;

    /// <summary>The percentage is only roughly known: the device reports a few steps, or a voltage.</summary>
    public bool Approximate { get; init; }

    /// <summary>How long the hours of use left last at the device's usual use; null while charging or unknown.</summary>
    public TimeLeft? AtYourPace { get; init; }

    /// <summary>Why the device, which is there, has no level yet; null once it has one. See <see cref="BatteryReading.NoLevel"/>.</summary>
    public string? NoLevel { get; init; }

    /// <summary>Not heard from since Gearfuel started: listed from what it reported last time, until it wakes.</summary>
    public bool Remembered { get; init; }

    /// <summary>The percentage as the card and reminders show it, e.g. "~60%" for a rough one.</summary>
    public string Level => Approximate ? $"~{Percent}%" : $"{Percent}%";

    /// <summary>Hours of use left, or at least left, while not charging and once known.</summary>
    public double? HoursLeft => this is { Charging: false, TimeLeft: { } left } ? left.Duration.TotalHours : null;
}

/// <summary>Keeps the last known state of recently seen devices, most urgent first, and their history in a log.</summary>
sealed class DeviceTracker(Forecast forecast, BatteryLog? log = null)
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
    // On start, devices asleep behind a receiver that's plugged in are listed from their last reading, unless unused
    // this long: then they're likely paired elsewhere, or put away.
    static readonly TimeSpan RememberFor = TimeSpan.FromDays(30);

    readonly Dictionary<string, (BatteryReading Reading, TimeSpan Unanswered, bool Remembered)> _devices = [];
    DateTimeOffset? _lastUpdate;
    DateTimeOffset _awakeSince;

    /// <param name="connections">The HID collections present now; null when unknown.</param>
    public IReadOnlyList<DeviceStatus> Update(IReadOnlyList<BatteryReading> readings, DateTimeOffset now, IReadOnlySet<string>? connections = null)
    {
        forecast.Watch(now);
        log?.Watch(now);
        if (_lastUpdate is null) Remember(now, connections);
        var elapsed = now - (_lastUpdate ?? now);
        _lastUpdate = now;
        if (elapsed > Asleep || elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
            _awakeSince = now;
        }
        foreach (var id in _devices.Keys.ToList())
            _devices[id] = _devices[id] with { Unanswered = _devices[id].Unanswered + elapsed };

        // A device that's there without a level is listed, unless it has a level under another connection, or had one
        // here: then it keeps that, as when asleep.
        readings = readings.Where(r => r.NoLevel is null
            || !readings.Any(o => o.NoLevel is null && o.Name == r.Name) && _devices.GetValueOrDefault(r.Id).Reading is not { NoLevel: null }).ToList();
        var answered = readings.Where(r => r.NoLevel is null).Select(r => r.Id).ToHashSet();
        foreach (var reading in readings)
        {
            if (reading.NoLevel is not null)
            {
                _devices[reading.Id] = (reading, TimeSpan.Zero, Remembered: false);
                continue;
            }
            // A device that switches connection, e.g. plugged in to charge, can show up under a new id
            // while its old one goes quiet: the quiet one with the same name is the same device.
            if (!_devices.ContainsKey(reading.Id))
            {
                foreach (var moved in _devices.Where(d => d.Value.Reading.Name == reading.Name && !answered.Contains(d.Key)).Select(d => d.Key).ToList())
                    _devices.Remove(moved);
            }
            _devices[reading.Id] = (reading, TimeSpan.Zero, Remembered: false);
            if (reading.FormerId is { } formerId && formerId != reading.Id)
            {
                forecast.Adopt(formerId, reading.Id);
                log?.Adopt(formerId, reading.Id);
                _devices.Remove(formerId);
            }
            forecast.Observe(reading.Id, reading.Level, reading.Charging, now, reading.Step);
            log?.Observe(reading.Id, reading.Level, reading.Charging, now, reading.Step);
            forecast.Describe(reading.Id, reading.Name, reading.Connection, reading.Approximate, now);
        }
        foreach (var id in _devices.Where(d => d.Value.Reading.Connection is null && d.Value.Unanswered > ForgetAfter || IsGone(d.Value.Reading)).Select(d => d.Key).ToList())
            _devices.Remove(id);

        bool IsGone(BatteryReading reading) =>
            now - _awakeSince >= WakingUp && reading.Connection is { } connection && connections?.Contains(connection) == false;

        return _devices.Values
            .Select(d => (d.Reading, d.Unanswered, d.Remembered, Left: d.Reading.NoLevel is null ? forecast.Estimate(d.Reading.Id, d.Reading.Level, d.Reading.Charging) : null))
            .Select(d => new DeviceStatus(d.Reading.Id, d.Reading.Name, d.Reading.Percent, d.Reading.Charging, d.Left, d.Unanswered)
            {
                Approximate = d.Reading.Approximate,
                Remembered = d.Remembered,
                NoLevel = d.Reading.NoLevel,
                AtYourPace = d.Left is { } left && !d.Reading.Charging ? forecast.AtYourPace(d.Reading.Id, left, now) : null,
            })
            // Devices nearly empty (red), then running low (orange), then the rest, then charging ones. Within each, the
            // lowest level first, as that's what the rings show: hours of use left would put a full controller ahead of
            // a mouse at 20%.
            .OrderBy(d => d.NoLevel is not null ? 4 : d.Charging ? 3 : d.NearlyEmpty ? 0 : d.Low ? 1 : 2)
            .ThenBy(d => d.Percent)
            .ToList();
    }

    // Lists the devices that were around when Gearfuel last ran and are likely just asleep now: their receiver is
    // plugged in. One whose connection can't be seen, or that was last charging (and so read through its cable, now
    // likely gone), waits until it answers.
    void Remember(DateTimeOffset now, IReadOnlySet<string>? connections)
    {
        foreach (var device in forecast.Remembered())
        {
            if (device.Charging || now - device.LastSeen > RememberFor) continue;
            if (device.Connection is null || connections?.Contains(device.Connection) != true) continue;
            var reading = new BatteryReading(device.Id, device.Name, (int)Math.Round(device.Percent), Charging: false)
            {
                Level = device.Percent,
                Approximate = device.Approximate,
                Connection = device.Connection,
            };
            // Asleep since it was last seen, as far as anyone can tell, so it's shown as asleep right away.
            var since = now - device.LastSeen;
            _devices[device.Id] = (reading, since > DeviceStatus.UnreachableAfter ? since : DeviceStatus.UnreachableAfter + TimeSpan.FromMinutes(1), Remembered: true);
        }
    }
}
