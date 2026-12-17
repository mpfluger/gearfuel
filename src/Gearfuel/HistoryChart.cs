using System.Globalization;

namespace Gearfuel;

/// <summary>What a device's chart shows: its battery from a little before its last full cycle until now.</summary>
static class HistoryChart
{
    // A week, so the chart says which day something happened; a month at most, so a step still shows.
    static readonly TimeSpan Shortest = TimeSpan.FromDays(7), Longest = TimeSpan.FromDays(30);
    // A device gets a chart once Gearfuel has known it this long: less is a line too short to say anything.
    static readonly TimeSpan Least = TimeSpan.FromDays(1);
    // Readings further apart than Gearfuel reads mean the device wasn't watched in between.
    static readonly TimeSpan Watched = TimeSpan.FromMinutes(3);
    // Back at the level it fell asleep at, give or take a wobble, it held while asleep, as devices do.
    const double Held = 2;

    internal enum Kind { Use, Charging, Unwatched }

    /// <summary>
    /// Where the pointer is on the line: a reading, with the one before it, if any; or a time between two, with the
    /// level the line has there.
    /// </summary>
    internal readonly record struct OnLine(Reading At, Kind Kind, Reading? From, Reading? To)
    {
        public bool IsReading => To is null;
    }

    /// <summary>Whether a device has history enough for a chart: a day of it.</summary>
    public static bool Charted(Timeline? timeline, DateTimeOffset now) =>
        timeline is { Readings.Count: > 0 } && now - timeline.Readings[0].Time >= Least;

    /// <summary>
    /// Where the chart starts: at the charge before the last, so it shows a whole charge's use and the current one; at
    /// least a week back, and at most a month. Without two charges, as far back as there's history, within those. For a
    /// device known for less than a week, all its history, so it isn't squeezed into a corner of an empty week.
    /// </summary>
    public static DateTimeOffset Start(Timeline timeline, DateTimeOffset now)
    {
        var first = timeline.Readings.Count > 0 ? timeline.Readings[0].Time : now;
        if (first > now - Shortest) return first < now - Least ? first : now - Least;
        var starts = ChargeStarts(timeline);
        var from = starts.Count >= 2 ? starts[^2] : timeline.Readings.Count > 0 ? timeline.Readings[0].Time : now;
        var start = from < now - Shortest ? from : now - Shortest;
        return start < now - Longest ? now - Longest : start;
    }

    /// <summary>When each charge seen began, including one under way.</summary>
    internal static List<DateTimeOffset> ChargeStarts(Timeline timeline)
    {
        var starts = timeline.Charges.Select(c => c.Start).ToList();
        var readings = timeline.Readings;
        if (readings.Count > 0 && readings[^1].Charging)
        {
            var first = readings.Count - 1;
            while (first > 0 && readings[first - 1].Charging) first--;
            starts.Add(readings[first].Time);
        }
        return starts.Distinct().Order().ToList();
    }

    /// <summary>
    /// The lines to draw from a time on, from the reading before it, each in use, charging, or not watched (dashed):
    /// since the device was last seen, or across a gap it came back from at another level, as when used elsewhere. A
    /// level that held while asleep is just that.
    /// </summary>
    public static List<(Reading From, Reading To, Kind Kind)> Lines(Timeline timeline, DateTimeOffset start, DateTimeOffset now)
    {
        var readings = timeline.Readings;
        var lines = new List<(Reading, Reading, Kind)>();
        var first = Math.Max(0, readings.ToList().FindLastIndex(r => r.Time <= start));
        for (var i = first + 1; i < readings.Count; i++)
        {
            var (from, to) = (readings[i - 1], readings[i]);
            lines.Add((from, to, Changed(from, to) ? Kind.Unwatched : from.Charging && to.Charging ? Kind.Charging : Kind.Use));
        }
        // Since it was last seen, asleep or away, the level stays where it was as far as anyone knows.
        if (readings.Count > 0 && now - readings[^1].Time > Watched)
            lines.Add((readings[^1], readings[^1] with { Time = now }, Kind.Unwatched));
        return lines;
    }

    // Back from a gap at another level: what happened in between isn't known.
    static bool Changed(Reading from, Reading to) => to.AfterGap && Math.Abs(to.Percent - from.Percent) >= Held;

    /// <summary>The readings shown from a time on.</summary>
    public static List<Reading> Shown(Timeline timeline, DateTimeOffset start) => timeline.Readings.Where(r => r.Time >= start).ToList();

    /// <summary>
    /// The line where a time is: the reading nearest it, if one is within a given time of it, so a reading's own time
    /// and level can be had; otherwise the line between two readings, as over a long stretch the level held, or one
    /// the device wasn't seen. Before the device was found there's no line, and nothing.
    /// </summary>
    public static OnLine? At(Timeline timeline, DateTimeOffset start, DateTimeOffset now, DateTimeOffset time, TimeSpan snap)
    {
        if (Shown(timeline, start) is { Count: > 0 } shown && shown.MinBy(r => (r.Time - time).Duration()) is var nearest
            && (nearest.Time - time).Duration() <= snap)
            return new(nearest, nearest.Charging ? Kind.Charging : Kind.Use, Before(timeline, nearest), null);
        foreach (var (from, to, kind) in Lines(timeline, start, now))
        {
            if (time < from.Time || time > to.Time) continue;
            var along = to.Time > from.Time ? (time - from.Time) / (to.Time - from.Time) : 1;
            return new(new Reading(time, from.Percent + (to.Percent - from.Percent) * along, kind == Kind.Charging), kind, from, to);
        }
        return null;
    }

    /// <summary>
    /// Each day's name, under the middle of what shows of it: weekdays for up to a week and a day, dates beyond. Only
    /// days mostly shown get one, and only every so many when they're narrow, counted back from the last one.
    /// </summary>
    public static List<(DateTimeOffset At, string Text)> Days(DateTimeOffset start, DateTimeOffset end, int every)
    {
        var weekdays = end - start <= TimeSpan.FromDays(8);
        var labels = new List<(DateTimeOffset, string)>();
        var counted = 0;
        for (var midnight = end.ToLocalTime().Date; ; midnight = midnight.AddDays(-1))
        {
            var dayStart = new DateTimeOffset(midnight);
            var from = dayStart > start ? dayStart : start;
            var dayEnd = new DateTimeOffset(midnight.AddDays(1));
            var to = dayEnd < end ? dayEnd : end;
            if (to <= start) break;
            if (to - from < TimeSpan.FromHours(14)) continue;
            if (counted++ % Math.Max(1, every) != 0) continue;
            labels.Add((from + (to - from) / 2, midnight.ToString(weekdays ? "ddd" : "MMM d", CultureInfo.InvariantCulture)));
        }
        labels.Reverse();
        return labels;
    }

    /// <summary>
    /// A reading as its tooltip says it, e.g. "Sat, Dec 12, 3:22 PM · 32%", then whether it was charging, or changed
    /// while Gearfuel couldn't see it.
    /// </summary>
    /// <param name="before">The reading before it; none for the first.</param>
    public static string Describe(Reading reading, Reading? before, bool approximate)
    {
        var text = $"{When(reading.Time)} · {(approximate ? "~" : "")}{Math.Round(reading.Percent)}%";
        if (reading.Charging) text += "\nCharging";
        else if (before is null) text += "\nFirst reading";
        else if (Changed(before.Value, reading)) text += reading.Percent > before.Value.Percent ? "\nCharged while away" : "\nUsed while away";
        return text;
    }

    /// <summary>
    /// A point on the line as its tooltip says it: a reading as <see cref="Describe(Reading, Reading?, bool)"/> does;
    /// between readings, the time and the line's level there; where the device wasn't seen, the levels either side,
    /// or since when it hasn't been.
    /// </summary>
    public static string Describe(OnLine point, bool approximate)
    {
        if (point is not { From: { } before, To: { } after }) return Describe(point.At, point.From, approximate);
        var when = When(point.At.Time);
        string Level(double percent) => $"{(approximate ? "~" : "")}{Math.Round(percent)}%";
        if (point.Kind != Kind.Unwatched) return $"{when} · {Level(point.At.Percent)}{(point.Kind == Kind.Charging ? "\nCharging" : "")}";
        // Since it was last seen: the line holds its last level up to now.
        if (after.Time > before.Time && after == (before with { Time = after.Time }))
        {
            var seen = before.Time.ToLocalTime();
            return $"{when}\nLast seen {seen.ToString("ddd", CultureInfo.InvariantCulture)} {seen.ToString("t", CultureInfo.CurrentCulture)} · {Level(before.Percent)}";
        }
        return $"{when}\nNot seen, {Level(before.Percent)} to {Level(after.Percent)}";
    }

    static string When(DateTimeOffset time)
    {
        var local = time.ToLocalTime();
        return $"{local.ToString("ddd, MMM d", CultureInfo.InvariantCulture)}, {local.ToString("t", CultureInfo.CurrentCulture)}";
    }

    /// <summary>The reading before one, if any.</summary>
    public static Reading? Before(Timeline timeline, Reading reading) =>
        timeline.Readings.LastOrDefault(r => r.Time < reading.Time) is { Time.Ticks: > 0 } before ? before : null;

    /// <summary>What the chart shows, for screen readers, e.g. "Last 7 days: between 26% and 51%, charged once".</summary>
    public static string Summary(Timeline timeline, DateTimeOffset start, DateTimeOffset now)
    {
        var shown = Shown(timeline, start);
        var days = (int)Math.Round((now - start).TotalDays);
        if (shown.Count == 0) return $"No readings in the last {days} days";
        var charges = ChargeStarts(timeline).Count(s => s >= start);
        var range = $"between {Math.Round(shown.Min(r => r.Percent))}% and {Math.Round(shown.Max(r => r.Percent))}%";
        return $"Last {days} days: {range}, {charges switch { 0 => "not charged", 1 => "charged once", 2 => "charged twice", _ => $"charged {charges} times" }}";
    }
}
