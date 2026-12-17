using System.Globalization;
using System.Text.RegularExpressions;

namespace Gearfuel.Tests;

public class HistoryChartTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 15, 18, 0, 0, TimeSpan.Zero);

    static Timeline With(double firstDaysAgo, params double[] chargesDaysAgo) => new(
        [new Reading(Now.AddDays(-firstDaysAgo), 80, false, AfterGap: true), new Reading(Now, 50, false)],
        chargesDaysAgo.Select(d => new Charge(Now.AddDays(-d), Now.AddDays(-d).AddHours(2), 10, 100, 20)).ToList());

    [Theory]
    [InlineData(new[] { 3.0, 1.0 }, 7)] // a controller: a week, which holds both charges
    [InlineData(new[] { 20.0, 5.0 }, 20)] // a mouse: back to the charge before the last
    [InlineData(new[] { 40.0, 35.0 }, 30)] // at most a month
    [InlineData(new double[0], 30)] // no charges: all the history, up to a month
    public void Start_IsTheChargeBeforeTheLast_BetweenAWeekAndAMonthBack(double[] charges, double days)
    {
        Assert.Equal(Now.AddDays(-days), HistoryChart.Start(With(60, charges), Now));
    }

    [Theory]
    [InlineData(2, 2)] // known for two days: those two days, not an empty week
    [InlineData(0.5, 1)] // at least a day
    [InlineData(6.9, 6.9)]
    public void Start_IsTheFirstReading_ForADeviceKnownLessThanAWeek(double knownDays, double days) =>
        Assert.Equal(Now.AddDays(-days), HistoryChart.Start(With(knownDays), Now));

    [Theory]
    [InlineData(0.9, false)]
    [InlineData(1, true)]
    [InlineData(30, true)]
    public void ADevice_GetsAChart_OnceKnownForADay(double knownDays, bool charted)
    {
        Assert.Equal(charted, HistoryChart.Charted(With(knownDays), Now));
        Assert.False(HistoryChart.Charted(null, Now));
    }

    [Fact]
    public void ThePointer_FollowsTheLine_AndTakesAReadingNearIt()
    {
        var timeline = new Timeline([new Reading(Now.AddDays(-3), 80, false), new Reading(Now.AddDays(-2), 70, false)], []);
        var start = Now.AddDays(-7);
        var snap = TimeSpan.FromHours(2);

        // A reading near the pointer, side to side, with its own time and level.
        var reading = HistoryChart.At(timeline, start, Now, Now.AddDays(-2).AddHours(1), snap);
        Assert.Equal((Now.AddDays(-2), 70.0, true), (reading?.At.Time, reading?.At.Percent, reading?.IsReading));
        // Between readings, the line's level where the pointer is.
        var between = HistoryChart.At(timeline, start, Now, Now.AddDays(-2.5), snap);
        Assert.Equal((Now.AddDays(-2.5), 75.0, HistoryChart.Kind.Use, false), (between?.At.Time, between?.At.Percent, between?.Kind, between?.IsReading));
        // Since it was last seen, the level it was last seen at, not known to hold.
        var since = HistoryChart.At(timeline, start, Now, Now.AddDays(-1), snap);
        Assert.Equal((70.0, HistoryChart.Kind.Unwatched), (since?.At.Percent, since?.Kind));
        // Before the device was found, there's no line.
        Assert.Null(HistoryChart.At(timeline, start, Now, Now.AddDays(-6), snap));
    }

    [Fact]
    public void Describe_BetweenReadings_SaysTheLinesLevel_OrThatTheDeviceWasntSeen()
    {
        var at = new DateTimeOffset(new DateTime(2026, 12, 12, 15, 22, 0, DateTimeKind.Local));
        string T(DateTimeOffset t) => t.ToString("t", CultureInfo.CurrentCulture);
        var (before, after) = (new Reading(at.AddHours(-9), 40, false), new Reading(at.AddHours(9), 20, false));

        Assert.Equal($"Sat, Dec 12, {T(at)} · 30%", HistoryChart.Describe(new(new Reading(at, 30.2, false), HistoryChart.Kind.Use, before, after), approximate: false));
        Assert.Equal($"Sat, Dec 12, {T(at)} · ~60%\nCharging", HistoryChart.Describe(new(new Reading(at, 60, true), HistoryChart.Kind.Charging, before, after), approximate: true));
        Assert.Equal($"Sat, Dec 12, {T(at)}\nNot seen, 40% to 90%", HistoryChart.Describe(new(new Reading(at, 65, false), HistoryChart.Kind.Unwatched, before, after with { Percent = 90, AfterGap = true }), false));
        Assert.Equal($"Sat, Dec 12, {T(at)}\nLast seen Sat {T(before.Time)} · 40%", HistoryChart.Describe(new(new Reading(at, 40, false), HistoryChart.Kind.Unwatched, before, before with { Time = at.AddHours(9) }), false));
        // A reading itself, as before.
        Assert.EndsWith("\nFirst reading", HistoryChart.Describe(new(before, HistoryChart.Kind.Use, null, null), false));
    }

    [Fact]
    public void Lines_AreDashedWhereTheDeviceWasntSeen_AndGreenWhileCharging()
    {
        var timeline = new Timeline(
        [
            new Reading(Now.AddHours(-10), 30, false, AfterGap: true),
            new Reading(Now.AddHours(-9), 28, false),
            new Reading(Now.AddHours(-8), 28, false, AfterGap: true), // held while asleep
            new Reading(Now.AddHours(-5), 20, true, AfterGap: true),
            new Reading(Now.AddHours(-4), 60, true),
            new Reading(Now.AddHours(-3), 60, false),
        ], []);

        var kinds = HistoryChart.Lines(timeline, Now.AddDays(-7), Now).Select(l => l.Kind);

        // Use, asleep, a gap it came back from lower, charging, use, and since it was last seen.
        Assert.Equal([HistoryChart.Kind.Use, HistoryChart.Kind.Use, HistoryChart.Kind.Unwatched, HistoryChart.Kind.Charging, HistoryChart.Kind.Use, HistoryChart.Kind.Unwatched], kinds);
    }

    [Fact]
    public void Days_AreWeekdays_ForAWeek_AndDates_BeyondIt()
    {
        var end = new DateTimeOffset(new DateTime(2026, 12, 15, 18, 0, 0, DateTimeKind.Local));

        var week = HistoryChart.Days(end.AddDays(-7), end, every: 1);
        var month = HistoryChart.Days(end.AddDays(-20), end, every: 3);

        // Today shows for 18 hours, a week ago for 6, which isn't enough for a name.
        Assert.Equal(["Wed", "Thu", "Fri", "Sat", "Sun", "Mon", "Tue"], week.Select(d => d.Text));
        Assert.All(month, d => Assert.Matches(new Regex(@"^[A-Z][a-z]{2} \d{1,2}$"), d.Text));
        Assert.Equal("Dec 15", month[^1].Text);
        Assert.Equal("Dec 12", month[^2].Text);
    }

    [Fact]
    public void Describe_SaysWhenAndHowFull()
    {
        var at = new DateTimeOffset(new DateTime(2026, 12, 12, 15, 22, 0, DateTimeKind.Local));
        var time = at.ToString("t", CultureInfo.CurrentCulture);

        var before = new Reading(at.AddHours(-9), 40, false);

        Assert.Equal($"Sat, Dec 12, {time} · 32%", HistoryChart.Describe(new Reading(at, 32.1, false), before, approximate: false));
        Assert.Equal($"Sat, Dec 12, {time} · ~60%\nCharging", HistoryChart.Describe(new Reading(at, 60, true), before, approximate: true));
        Assert.EndsWith("\nCharged while away", HistoryChart.Describe(new Reading(at, 90, false, AfterGap: true), before, false));
        Assert.Equal($"Sat, Dec 12, {time} · 40%", HistoryChart.Describe(new Reading(at, 40, false, AfterGap: true), before, false)); // held asleep
        Assert.EndsWith("\nFirst reading", HistoryChart.Describe(before, null, false));
    }

    [Fact]
    public void Summary_SaysTheRangeAndTheCharges() =>
        Assert.Equal("Last 7 days: between 50% and 80%, charged once", HistoryChart.Summary(With(3, 2), Now.AddDays(-7), Now));
}
