namespace Gearfuel;

/// <param name="Urgent">Nearly empty: shown as a reminder that stays until dismissed, or in a game as a banner.</param>
readonly record struct Reminder(string Title, string Text, bool Urgent = false);

/// <summary>
/// Decides when to remind about charging: once per discharge as a device runs low (orange: 20%, or less than a session
/// of use left), once more as it's nearly empty (red: 10%, or half an hour of use), and once per charge, when it's full.
/// </summary>
sealed class ChargeReminders
{
    // A rise this large without being seen charging means the device was charged elsewhere.
    const int Recharged = 10;

    readonly Dictionary<string, int> _low = [], _nearlyEmpty = []; // percent at the reminder, by device ID
    readonly HashSet<string> _charging = [];

    /// <summary>
    /// Until then, devices that are low count as reminded about without a reminder: Gearfuel restarted after updating,
    /// and reminded about them before it did.
    /// </summary>
    public DateTimeOffset QuietUntil { get; init; }

    public IReadOnlyList<Reminder> Update(IReadOnlyList<DeviceStatus> devices) => Update(devices, DateTimeOffset.UtcNow);

    public IReadOnlyList<Reminder> Update(IReadOnlyList<DeviceStatus> devices, DateTimeOffset now)
    {
        var low = new List<DeviceStatus>();
        var nearlyEmpty = new List<DeviceStatus>();
        var full = new List<Reminder>();
        var quiet = now < QuietUntil;
        foreach (var device in devices)
        {
            // Listed from the last run, before it answers: it may have been charged since. Or with no level to remind about.
            if (device.Remembered || device.NoLevel is not null) continue;
            if (device.Charging)
            {
                _low.Remove(device.Id);
                _nearlyEmpty.Remove(device.Id);
                // Only a charge that was seen below full ends in a reminder, not a device that's always plugged in.
                if (device.Percent < 100) _charging.Add(device.Id);
                else if (_charging.Remove(device.Id) && !quiet) full.Add(new($"{device.Name} is charged", "It's full, so you can unplug it."));
                continue;
            }
            _charging.Remove(device.Id);
            if (_low.TryGetValue(device.Id, out var at) && device.Percent >= at + Recharged)
            {
                _low.Remove(device.Id);
                _nearlyEmpty.Remove(device.Id);
            }
            // Nearly empty takes the place of running low when both come at once.
            if (device.NearlyEmpty && _nearlyEmpty.TryAdd(device.Id, device.Percent))
            {
                _low.TryAdd(device.Id, device.Percent);
                if (!quiet) nearlyEmpty.Add(device);
            }
            else if (device.Low && _low.TryAdd(device.Id, device.Percent) && !quiet)
                low.Add(device);
        }
        // Several devices at once make one reminder each, not a stack of them.
        return [.. Combined(nearlyEmpty, urgent: true), .. Combined(low, urgent: false), .. full];
    }

    static IEnumerable<Reminder> Combined(List<DeviceStatus> devices, bool urgent) => devices switch
    {
        [] => [],
        [var device] => [new(urgent ? $"Charge your {device.Name} now" : $"{device.Name} is running low", $"{device.Level} left{Outlook(device)}.", urgent)],
        _ => [new(urgent ? $"Charge {devices.Count} devices now" : $"{devices.Count} devices are running low", string.Join(", ", devices.Select(d => $"{d.Name} ({d.Level})")), urgent)],
    };

    static string Outlook(DeviceStatus device) => device.TimeLeft switch
    {
        { AtLeast: true } left => $", at least {TimeText.Hours(left.Duration)} of use",
        { } left => $", {TimeText.Hours(left.Duration)} of use",
        null => "",
    };
}
