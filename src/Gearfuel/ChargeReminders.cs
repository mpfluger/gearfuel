using System.Text.Json;

namespace Gearfuel;

/// <param name="Text">A second line; none if empty.</param>
/// <param name="Urgent">Nearly empty: shown as a reminder that stays until dismissed, or in a game as a banner.</param>
readonly record struct Reminder(string Title, string Text, bool Urgent = false);

/// <summary>
/// Decides when to remind about charging: once per discharge as a device runs low (orange: 20%, or less than a session
/// of use left), once more as it's nearly empty (red: 10%, or half an hour of use), and once per charge, when it's full.
/// What it has reminded about is kept on disk, so starting again, after an update or with Windows, doesn't remind again.
/// </summary>
sealed class ChargeReminders
{
    // A rise this large without being seen charging means the device was charged elsewhere.
    const int Recharged = 10;

    public static string DefaultPath => Path.Combine(AppInfo.DataDirectory, "reminders.json");

    readonly string? _path;
    readonly Dictionary<string, int> _low = [], _nearlyEmpty = []; // percent at the reminder, by device ID
    readonly HashSet<string> _charging = [];

    /// <param name="path">Where what it has reminded about is kept; none keeps it in memory only.</param>
    public ChargeReminders(string? path = null)
    {
        _path = path;
        if (path is null || !File.Exists(path)) return;
        try
        {
            var state = JsonSerializer.Deserialize<State>(File.ReadAllText(path));
            if (state is null) return;
            foreach (var (id, percent) in state.Low ?? []) _low[id] = percent;
            foreach (var (id, percent) in state.NearlyEmpty ?? []) _nearlyEmpty[id] = percent;
            _charging.UnionWith(state.Charging ?? []);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Diagnostics.Report($"Couldn't read which devices were reminded about: {e.Message}");
        }
    }

    sealed record State(Dictionary<string, int>? Low, Dictionary<string, int>? NearlyEmpty, List<string>? Charging);

    public IReadOnlyList<Reminder> Update(IReadOnlyList<DeviceStatus> devices) => Update(devices, DateTimeOffset.UtcNow);

    public IReadOnlyList<Reminder> Update(IReadOnlyList<DeviceStatus> devices, DateTimeOffset now)
    {
        var low = new List<DeviceStatus>();
        var nearlyEmpty = new List<DeviceStatus>();
        var full = new List<Reminder>();
        var before = Saved();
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
                else if (_charging.Remove(device.Id)) full.Add(new($"{device.Name} is fully charged", ""));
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
                nearlyEmpty.Add(device);
            }
            else if (device.Low && _low.TryAdd(device.Id, device.Percent))
                low.Add(device);
        }
        var after = Saved();
        if (_path is not null && after != before)
        {
            try
            {
                WholeFile.Write(_path, after);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Diagnostics.Report($"Couldn't save which devices were reminded about: {e.Message}");
            }
        }
        // Several devices at once make one reminder each, not a stack of them.
        return [.. Combined(nearlyEmpty, urgent: true), .. Combined(low, urgent: false), .. full];
    }

    string Saved() => JsonSerializer.Serialize(new State(
        new(_low.OrderBy(p => p.Key, StringComparer.Ordinal)),
        new(_nearlyEmpty.OrderBy(p => p.Key, StringComparer.Ordinal)),
        [.. _charging.Order(StringComparer.Ordinal)]));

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
