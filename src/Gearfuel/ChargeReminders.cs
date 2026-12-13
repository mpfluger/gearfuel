namespace Gearfuel;

readonly record struct Reminder(string Title, string Text);

/// <summary>
/// Decides when to remind about charging: once per discharge, when a device that's running low pauses (falls
/// asleep, or is switched off and disappears), so the reminder doesn't interrupt a game; again whenever it wakes after
/// a break, or is switched on, as someone sits down to play and before a game holds notifications back; and once per
/// charge, when it's full.
/// </summary>
sealed class ChargeReminders
{
    // Mice and keyboards fall asleep a few idle minutes after the last use; a reading is a minute old at most otherwise.
    static readonly TimeSpan Paused = TimeSpan.FromMinutes(2);
    // Nearly empty is worth a reminder even mid-use.
    const int NearlyEmpty = 5;
    // A rise this large without being seen charging means the device was charged elsewhere.
    const int Recharged = 10;
    // Longer than a mouse dozes between games: a meal, a night.
    static readonly TimeSpan Break = TimeSpan.FromMinutes(30);

    readonly Dictionary<string, int> _remindedAt = []; // percent at the reminder, by device ID
    readonly HashSet<string> _charging = [];
    readonly Dictionary<string, DateTimeOffset> _lastAnswered = [];
    IReadOnlyList<DeviceStatus> _previous = [];
    bool _started;

    public IReadOnlyList<Reminder> Update(IReadOnlyList<DeviceStatus> devices) => Update(devices, DateTimeOffset.UtcNow);

    public IReadOnlyList<Reminder> Update(IReadOnlyList<DeviceStatus> devices, DateTimeOffset now)
    {
        var low = new List<DeviceStatus>();
        var full = new List<Reminder>();
        // A device that disappeared since the last update, e.g. a controller switched off, has paused for good.
        var vanished = _previous.Where(p => devices.All(d => d.Id != p.Id)).ToList();
        _previous = devices;
        foreach (var device in devices.Concat(vanished))
        {
            var woke = !vanished.Contains(device) && Woke(device, now);
            // Listed from the last run, before it wakes: it was reminded about then, when it fell asleep.
            // Or with no level to remind about.
            if (device.Remembered || device.NoLevel is not null) continue;
            var paused = device.SinceSeen >= Paused || vanished.Contains(device);
            if (device.Charging)
            {
                _remindedAt.Remove(device.Id);
                // Only a charge that was seen below full ends in a reminder, not a device that's always plugged in.
                if (device.Percent < 100) _charging.Add(device.Id);
                else if (_charging.Remove(device.Id)) full.Add(new($"{device.Name} is charged", "It's full, so you can unplug it."));
                continue;
            }
            _charging.Remove(device.Id);
            if (_remindedAt.TryGetValue(device.Id, out var at) && device.Percent >= at + Recharged) _remindedAt.Remove(device.Id);

            if (device.Low && woke)
            {
                _remindedAt[device.Id] = device.Percent;
                low.Add(device);
            }
            else if (device.Low && (paused || device.Percent <= NearlyEmpty) && _remindedAt.TryAdd(device.Id, device.Percent))
                low.Add(device);
        }
        _started = true;

        // Several devices running low at once make one reminder, not a stack of them.
        return low switch
        {
            [] => full,
            [var device] => [new($"Charge your {device.Name}", $"{device.Level} left{Outlook(device)}."), .. full],
            _ => [new($"Charge {low.Count} devices", string.Join(", ", low.Select(d => $"{d.Name} ({d.Level})"))), .. full],
        };
    }

    /// <summary>
    /// Whether a device answers again after a break, or for the first time since Gearfuel started, e.g. a controller
    /// switched on. A device listed from the last run counts from when it was last seen then, so Gearfuel restarting,
    /// say for an update, isn't a break. Every device answering at the first update is just Gearfuel starting.
    /// </summary>
    bool Woke(DeviceStatus device, DateTimeOffset now)
    {
        var answered = now - device.SinceSeen;
        var known = _lastAnswered.TryGetValue(device.Id, out var last);
        if (!known || answered > last) _lastAnswered[device.Id] = answered;
        if (device.Remembered || device.NoLevel is not null || device.SinceSeen >= Paused) return false;
        return known ? answered - last >= Break : _started;
    }

    static string Outlook(DeviceStatus device) => device.TimeLeft switch
    {
        { AtLeast: true } left => $", at least {TimeText.Hours(left.Duration)} of use",
        { } left => $", {TimeText.Hours(left.Duration)} of use",
        null => "",
    };
}
