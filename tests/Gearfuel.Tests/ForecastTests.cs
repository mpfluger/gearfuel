namespace Gearfuel.Tests;

public class ForecastTests
{
    static readonly DateTimeOffset Start = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);
    readonly Forecast _forecast = new(path: null);

    [Fact]
    public void NewDevice_ShowsHoursOfUseLeft_AfterAnHourOfUse()
    {
        Use(_forecast, "mouse", Start, TimeSpan.FromMinutes(30), 100, 97);
        Assert.Null(_forecast.Estimate("mouse", 97, charging: false));

        Use(_forecast, "mouse", Start.AddMinutes(30), TimeSpan.FromMinutes(30), 97, 94); // 6 points an hour

        AssertAbout(TimeSpan.FromHours(94 / 6.0), ofUse: true, _forecast.Estimate("mouse", 94, charging: false));
    }

    [Fact]
    public void FirstEstimate_NeedsOnlyTwoPointsLost()
    {
        Use(_forecast, "mouse", Start, TimeSpan.FromHours(1), 100, 98);

        AssertAbout(TimeSpan.FromHours(98 / 2.0), ofUse: true, _forecast.Estimate("mouse", 98, charging: false));
    }

    [Fact]
    public void FinerLevels_ShowDropsSmallerThanAPoint()
    {
        // Razer reports 255 steps: 0.4 points each.
        for (var minute = 0; minute <= 60; minute++)
            _forecast.Observe("mouse", 81 - minute / 12 * 0.4, charging: false, Start.AddMinutes(minute));

        AssertAbout(TimeSpan.FromHours(79 / 2.0), ofUse: true, _forecast.Estimate("mouse", 79, charging: false));
    }

    [Fact]
    public void SlowDevice_ShowsAFloor_InsteadOfLearningForever()
    {
        Use(_forecast, "mouse", Start, TimeSpan.FromMinutes(30), 81, 81);
        Assert.Null(_forecast.Estimate("mouse", 81, charging: false));

        Use(_forecast, "mouse", Start.AddMinutes(30), TimeSpan.FromMinutes(30), 81, 81);
        var left = _forecast.Estimate("mouse", 81, charging: false);

        AssertAbout(TimeSpan.FromHours(81), ofUse: true, left); // under a point in an hour: at least 81 hours
        Assert.True(left!.Value.AtLeast);
    }

    [Fact]
    public void Floor_AllowsForAPointThatHasNearlyGone()
    {
        Use(_forecast, "mouse", Start, TimeSpan.FromHours(1), 81, 80);

        AssertAbout(TimeSpan.FromHours(80 / 2.0), ofUse: true, _forecast.Estimate("mouse", 80, charging: false)); // under 2 points an hour
    }

    [Fact]
    public void DeviceReportingInSteps_GetsAPace_OnlyAfterTwoSteps()
    {
        // A DualShock 4 reports tenths: it showed 75 when connected, and 65 a minute later.
        _forecast.Observe("pad", 75, charging: false, Start, step: 10);
        Pad(Start.AddMinutes(1), TimeSpan.FromHours(1), 65);
        var floor = _forecast.Estimate("pad", 65, charging: false);

        AssertAbout(TimeSpan.FromHours(65 * 1.0 / 20), ofUse: true, floor); // under two steps in an hour
        Assert.True(floor!.Value.AtLeast);

        Pad(Start.AddMinutes(62), TimeSpan.FromHours(1), 55);

        Assert.False(_forecast.Estimate("pad", 55, charging: false)!.Value.AtLeast);
    }

    [Fact]
    public void DeviceReportingInSteps_WobblingBetweenTwo_IsNotChargedElsewhere()
    {
        _forecast.Observe("pad", 75, charging: false, Start, step: 10);
        for (var minute = 1; minute <= 120; minute++)
            _forecast.Observe("pad", minute < 100 && minute % 2 == 0 ? 75 : 65, charging: false, Start.AddMinutes(minute), step: 10);

        // One step lost in 2 hours, not 50: under two steps, so a floor.
        AssertAbout(TimeSpan.FromHours(65 * 2 / 20.0), ofUse: true, _forecast.Estimate("pad", 65, charging: false));
    }

    [Fact]
    public void AfterABreak_TheEstimateStays_AndTheFirstMinutesBackDontDecideIt()
    {
        Use(_forecast, "mouse", Start, TimeSpan.FromHours(2), 81, 76); // 2.5 points an hour
        var before = _forecast.Estimate("mouse", 76, charging: false);

        // Three weeks away, then ten minutes back without losing a point.
        Use(_forecast, "mouse", Start.AddDays(21), TimeSpan.FromMinutes(10), 76, 76);
        var after = _forecast.Estimate("mouse", 76, charging: false);

        Assert.False(after!.Value.AtLeast);
        Assert.InRange(after.Value.Duration / before!.Value.Duration, 1, 1.2);
    }

    [Fact]
    public void DaysGearfuelWasntRunning_DontStretchDaysLeft()
    {
        Use(_forecast, "mouse", Start, TimeSpan.FromHours(2), 90, 80);
        // The PC was off for five days.
        Use(_forecast, "mouse", Start.AddDays(6), TimeSpan.FromHours(2), 80, 70);
        _forecast.Observe("mouse", 70, charging: false, Start.AddDays(7));

        AssertAbout(TimeSpan.FromDays(7), ofUse: false, _forecast.Estimate("mouse", 70, charging: false)); // 10 points a day
    }

    [Fact]
    public void DaysTheDeviceWasntUsed_CountAsDaysWithoutDrain()
    {
        Use(_forecast, "pad", Start, TimeSpan.FromHours(2), 90, 80);
        // The PC was on, but the controller stayed off.
        for (var day = 1; day <= 5; day++)
            _forecast.Watch(Start.AddDays(day));
        Use(_forecast, "pad", Start.AddDays(6), TimeSpan.FromHours(2), 80, 70);
        _forecast.Observe("pad", 70, charging: false, Start.AddDays(7));

        var left = _forecast.Estimate("pad", 70, charging: false)!.Value.Duration;
        Assert.InRange(left.TotalDays, 15, 40); // 20 points in a week, the recent day weighing most
    }

    [Fact]
    public void DeviceAsleepForDays_ShowsTheTimeLeftItWillHaveWhenItWakes()
    {
        Use(_forecast, "keys", Start, TimeSpan.FromHours(2), 90, 80);
        _forecast.Observe("keys", 80, charging: false, Start.AddDays(1));
        var beforeSleep = _forecast.Estimate("keys", 80, charging: false, Start.AddDays(1))!.Value.Duration;
        // The PC was on, but the keyboard stayed asleep.
        for (var day = 2; day <= 5; day++)
            _forecast.Watch(Start.AddDays(day));

        var asleep = _forecast.Estimate("keys", 80, charging: false, Start.AddDays(5));
        _forecast.Observe("keys", 80, charging: false, Start.AddDays(5));

        Assert.Equal(_forecast.Estimate("keys", 80, charging: false, Start.AddDays(5)), asleep);
        Assert.True(asleep!.Value.Duration > beforeSleep); // the idle days lowered the daily pace
    }

    [Fact]
    public void WhatsLostAsleep_CountsTowardDaysLeft()
    {
        Use(_forecast, "keys", Start, TimeSpan.FromHours(2), 100, 90);
        _forecast.Observe("keys", 85, charging: false, Start.AddHours(20)); // 5 points lost overnight
        _forecast.Observe("keys", 85, charging: false, Start.AddDays(1).AddHours(1));

        AssertAbout(TimeSpan.FromDays(85 / 15.0), ofUse: false, _forecast.Estimate("keys", 85, charging: false));
    }

    [Fact]
    public void AfterADay_ShowsDaysLeft_AtTheUsualDailyUse()
    {
        Use(_forecast, "pad", Start, TimeSpan.FromHours(2), 100, 90);
        _forecast.Observe("pad", 90, charging: false, Start.AddDays(1)); // switched off until the next day

        AssertAbout(TimeSpan.FromDays(9), ofUse: false, _forecast.Estimate("pad", 90, charging: false)); // 10 points a day
    }

    [Fact]
    public void Charging_KeepsWhatWasLearned()
    {
        Use(_forecast, "pad", Start, TimeSpan.FromHours(2), 100, 90);
        Use(_forecast, "pad", Start.AddDays(1), TimeSpan.FromMinutes(30), 90, 100, charging: true);
        _forecast.Observe("pad", 100, charging: false, Start.AddDays(1).AddMinutes(31));

        AssertAbout(TimeSpan.FromDays(10), ofUse: false, _forecast.Estimate("pad", 100, charging: false));
    }

    [Fact]
    public void Charging_EstimatesTimeUntilFull()
    {
        Use(_forecast, "mouse", Start, TimeSpan.FromMinutes(20), 40, 50, charging: true); // half a point a minute

        AssertAbout(TimeSpan.FromMinutes(100), ofUse: false, _forecast.Estimate("mouse", 50, charging: true));
    }

    [Fact]
    public void SleepingDevice_CountsNeitherTheTimeAsleepNorWhatItLost()
    {
        Use(_forecast, "keys", Start, TimeSpan.FromHours(1), 100, 94);
        Use(_forecast, "keys", Start.AddHours(9), TimeSpan.FromHours(1), 91, 85); // lost 3 points asleep, or on another PC

        AssertAbout(TimeSpan.FromHours(85 / 6.0), ofUse: true, _forecast.Estimate("keys", 85, charging: false));
    }

    [Fact]
    public void RiseWithoutCharging_MeansChargedElsewhere_AndIsNotCounted()
    {
        var end = Use(_forecast, "pad", Start, TimeSpan.FromHours(1), 100, 94);
        Use(_forecast, "pad", end.AddMinutes(1), TimeSpan.FromHours(1), 99, 93);

        AssertAbout(TimeSpan.FromHours(93 / 6.0), ofUse: true, _forecast.Estimate("pad", 93, charging: false));
    }

    [Fact]
    public void RecentWeeks_CountMost()
    {
        // Two weeks of light use, then a week of three times as much.
        for (var day = 0; day < 21; day++)
            Use(_forecast, "mouse", Start.AddDays(day), TimeSpan.FromHours(1), 90, day < 14 ? 85 : 75);

        // 15 points a day would leave 6 days; the three weeks' average, 8.3 points a day, nearly 11.
        var left = _forecast.Estimate("mouse", 90, charging: false)!.Value.Duration;
        Assert.InRange(left.TotalDays, 6, 8);
    }

    [Fact]
    public void HistorySurvivesARestart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gearfuel-forecast-{Guid.NewGuid()}.json");
        try
        {
            Use(new Forecast(path), "pad", Start, TimeSpan.FromHours(1), 100, 94);

            AssertAbout(TimeSpan.FromHours(94 / 6.0), ofUse: true, new Forecast(path).Estimate("pad", 94, charging: false));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SavingAtShutdown_KeepsReadingsSinceTheLastAutomaticSave()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gearfuel-forecast-{Guid.NewGuid()}.json");
        try
        {
            var forecast = new Forecast(path);
            var end = Use(forecast, "pad", Start, TimeSpan.FromHours(1), 100, 94); // saved automatically at the end
            Use(forecast, "pad", end, TimeSpan.FromMinutes(6), 94, 93);
            forecast.Save();

            // 7 points in 66 minutes; without the save, 6 points in 60.
            AssertAbout(TimeSpan.FromHours(93 * 1.1 / 7), ofUse: true, new Forecast(path).Estimate("pad", 93, charging: false));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void HistoryFromBeforeVersion16_StartsOver()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gearfuel-forecast-{Guid.NewGuid()}.json");
        try
        {
            File.WriteAllText(path, """{"pad":{"Since":"2026-10-01T09:00:00+00:00","Percent":85,"Charging":false}}""");
            var forecast = new Forecast(path);
            Use(forecast, "pad", Start, TimeSpan.FromHours(1), 100, 94);

            AssertAbout(TimeSpan.FromHours(94 / 6.0), ofUse: true, forecast.Estimate("pad", 94, charging: false));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Readings a minute apart, as Gearfuel takes them while a device is in use.</summary>
    /// <returns>The time of the last reading.</returns>
    internal static DateTimeOffset Use(Forecast forecast, string id, DateTimeOffset from, TimeSpan duration, int fromPercent, int toPercent, bool charging = false)
    {
        var minutes = (int)duration.TotalMinutes;
        for (var minute = 0; minute <= minutes; minute++)
            forecast.Observe(id, fromPercent + (toPercent - fromPercent) * minute / minutes, charging, from.AddMinutes(minute));
        return from.AddMinutes(minutes);
    }

    // A DualShock 4 in use, holding one level.
    void Pad(DateTimeOffset from, TimeSpan duration, int percent)
    {
        for (var minute = 0; minute <= (int)duration.TotalMinutes; minute++)
            _forecast.Observe("pad", percent, charging: false, from.AddMinutes(minute), step: 10);
    }

    // History fades a little even within a test, so estimates are compared to within 2%.
    static void AssertAbout(TimeSpan expected, bool ofUse, TimeLeft? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(ofUse, actual.Value.OfUse);
        Assert.InRange(actual.Value.Duration.TotalMinutes, expected.TotalMinutes * 0.98, expected.TotalMinutes * 1.02);
    }
}
