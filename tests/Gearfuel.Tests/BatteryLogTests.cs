namespace Gearfuel.Tests;

public class BatteryLogTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    static DateTimeOffset At(double minutes) => T0.AddMinutes(minutes);

    static List<(double Minutes, double Percent)> Saved(BatteryLog log, string id = "mouse") =>
        log.Timeline(id)!.Readings.Select(r => ((r.Time - T0).TotalMinutes, r.Percent)).ToList();

    [Fact]
    public void SavesAReading_OnlyWhenTheLevelMoves_NotForAWobbleBack()
    {
        var log = new BatteryLog(null);
        log.Observe("mouse", 50, false, At(0));
        log.Observe("mouse", 50, false, At(1));
        log.Observe("mouse", 49.6, false, At(2)); // less than a point
        log.Observe("mouse", 51, false, At(3)); // a point back: a wobble
        log.Observe("mouse", 49, false, At(4));

        Assert.Equal([(0, 50), (4, 49)], Saved(log));
    }

    [Fact]
    public void ALevelThatHeld_GetsAReadingWhereItLastHeld_SoTheLineStaysLevel()
    {
        var log = new BatteryLog(null);
        for (var minute = 0; minute <= 30; minute++) log.Observe("mouse", 50, false, At(minute));
        log.Observe("mouse", 49, false, At(31));

        Assert.Equal([(0, 50), (30, 50), (31, 49)], Saved(log));
    }

    [Fact]
    public void AReadingAfterAGap_IsMarked_AndTheLastSeenIsKept()
    {
        var log = new BatteryLog(null);
        log.Observe("mouse", 50, false, At(0));
        log.Observe("mouse", 50, false, At(2));
        log.Observe("mouse", 45, false, At(60));

        var readings = log.Timeline("mouse")!.Readings;
        Assert.Equal([(0, 50), (2, 50), (60, 45)], Saved(log));
        Assert.Equal([true, false, true], readings.Select(r => r.AfterGap));
    }

    [Fact]
    public void AChargeSeen_IsKept_WithTheUseBeforeIt()
    {
        var log = new BatteryLog(null);
        for (var minute = 0; minute <= 10; minute++) log.Observe("mouse", 30 - minute, false, At(minute));
        for (var minute = 11; minute <= 27; minute++) log.Observe("mouse", Math.Min(100, 21 + (minute - 11) * 5), true, At(minute));
        log.Observe("mouse", 100, false, At(28));

        var charge = Assert.Single(log.Timeline("mouse")!.Charges);
        Assert.Equal((At(11), At(28), 21.0, 100.0, false), (charge.Start, charge.End, charge.From, charge.To, charge.Elsewhere));
        Assert.Equal(10 / 60.0, charge.UseHours, 3);
    }

    [Fact]
    public void ABigRiseWhileUnseen_IsAChargeElsewhere()
    {
        var log = new BatteryLog(null);
        log.Observe("pad", 40, false, At(0));
        log.Observe("pad", 90, false, At(300));

        var charge = Assert.Single(log.Timeline("pad")!.Charges);
        Assert.Equal((At(0), At(300), 40.0, 90.0, true), (charge.Start, charge.End, charge.From, charge.To, charge.Elsewhere));
    }

    [Fact]
    public void History_IsSavedAndReadBack_SkippingACutOffLine()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var log = new BatteryLog(folder);
            log.Observe("mouse", 50, false, At(0));
            log.Observe("mouse", 48, false, At(1));
            log.Observe("mouse", 48, false, At(3)); // last seen, saved on exit
            log.Observe("pad", 40, false, At(0));
            log.Observe("pad", 90, false, At(300));
            log.Flush();
            File.AppendAllText(Directory.GetFiles(folder).First(), "R 17647");

            var again = new BatteryLog(folder);

            Assert.Equal([(0, 50), (1, 48), (3, 48)], Saved(again));
            Assert.Equal([true, false, false], again.Timeline("mouse")!.Readings.Select(r => r.AfterGap));
            Assert.True(Assert.Single(again.Timeline("pad")!.Charges).Elsewhere);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void OldReadings_AreForgotten_ChargesKeptLonger()
    {
        var log = new BatteryLog(null);
        log.Observe("pad", 40, false, At(0));
        log.Observe("pad", 90, false, At(300));
        var later = T0 + BatteryLog.KeepReadings + TimeSpan.FromDays(2);
        log.Observe("pad", 80, false, later);

        log.Watch(later);

        Assert.Equal([later], log.Timeline("pad")!.Readings.Select(r => r.Time));
        Assert.Single(log.Timeline("pad")!.Charges);
    }

    [Fact]
    public void Adopt_MovesTheHistoryToTheNewId_OrDropsAStrayCopy()
    {
        var log = new BatteryLog(null);
        log.Observe("path", 50, false, At(0));
        log.Adopt("path", "serial");
        Assert.Null(log.Timeline("path"));
        Assert.Equal(50, Assert.Single(log.Timeline("serial")!.Readings).Percent);

        log.Observe("stray", 20, false, At(1));
        log.Adopt("stray", "serial");
        Assert.Null(log.Timeline("stray"));
        Assert.Equal(50, Assert.Single(log.Timeline("serial")!.Readings).Percent);
    }

    [Fact]
    public void Timeline_EndsWhereTheDeviceWasLastSeen()
    {
        var log = new BatteryLog(null);
        log.Observe("mouse", 50, false, At(0));
        log.Observe("mouse", 50, false, At(2));

        Assert.Equal([(0, 50), (2, 50)], Saved(log));
        Assert.Null(log.Timeline("keyboard"));
    }
}
