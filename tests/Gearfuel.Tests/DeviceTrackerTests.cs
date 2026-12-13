using Gearfuel.Devices;

namespace Gearfuel.Tests;

public class DeviceTrackerTests
{
    static readonly DateTimeOffset Start = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);
    readonly DeviceTracker _tracker = new(new Forecast(path: null));

    [Fact]
    public void DevicesThatNeedChargingComeFirst_ChargingOnesLast()
    {
        var devices = _tracker.Update([Reading("mouse", 88), Reading("keys", 60, charging: true), Reading("pad", 15), Reading("headset", 50)], Start);

        Assert.Equal(["pad", "headset", "mouse", "keys"], devices.Select(d => d.Name));
    }

    [Fact]
    public void Low_MeansUnderTwoHoursOfUseLeft_OnceThePaceIsKnown()
    {
        IReadOnlyList<DeviceStatus> devices = [];
        for (var minute = 0; minute <= 120; minute++)
            devices = _tracker.Update([Reading("pad", 90 - 50 * minute / 120), Reading("mouse", 60 - 6 * minute / 120)], Start.AddMinutes(minute));

        var pad = devices.Single(d => d.Name == "pad"); // 25 points an hour: 40% lasts about an hour and a half
        var mouse = devices.Single(d => d.Name == "mouse"); // 3 points an hour: 54% lasts 18 hours
        Assert.True(pad.Low);
        Assert.False(mouse.Low);
    }

    [Fact]
    public void Low_MeansUnderTwoHoursOfUse_OrTwentyPercentOrLess_AndSaysWhich()
    {
        // The card shows in red whichever crossed its line: the level, the time left, or both.
        static (bool Level, bool Time) Low(int percent, TimeLeft? left = null, bool charging = false)
        {
            var device = new DeviceStatus("id", "Device", percent, charging, left, TimeSpan.Zero);
            Assert.Equal(device.LowLevel || device.LowTime, device.Low);
            return (device.LowLevel, device.LowTime);
        }

        Assert.Equal((true, false), Low(20)); // before the pace is known, too
        Assert.Equal((false, false), Low(21));
        Assert.Equal((true, false), Low(20, new(TimeSpan.FromHours(30)))); // plenty of use left, but nearly empty
        Assert.Equal((false, true), Low(40, new(TimeSpan.FromHours(1.9))));
        Assert.Equal((true, true), Low(15, new(TimeSpan.FromHours(1))));
        Assert.Equal((false, false), Low(40, new(TimeSpan.FromHours(2))));
        Assert.Equal((false, false), Low(40, new(TimeSpan.FromHours(1.9), AtLeast: true))); // may last much longer
        Assert.Equal((false, false), Low(15, new(TimeSpan.FromHours(1)), charging: true));
    }

    [Fact]
    public void DaysAtYourPace_ShowOnceTheDeviceWasUsedOnAWholeDay_AndNotWhileCharging()
    {
        for (var minute = 0; minute <= 120; minute++)
            _tracker.Update([Reading("pad", 90 - 10 * minute / 120)], Start.AddMinutes(minute));
        Assert.Null(_tracker.Update([Reading("pad", 80)], Start.AddMinutes(121)).Single().AtYourPace);

        var nextDay = _tracker.Update([Reading("pad", 80)], Start.AddDays(1)).Single();
        Assert.InRange(nextDay.AtYourPace!.Value.Duration.TotalDays, 7.8, 8.2); // 16 hours of use, at two a day

        // Charging for 20 minutes, long enough to know when it'll be full.
        DeviceStatus charging = nextDay;
        for (var minute = 1; minute <= 20; minute++)
            charging = _tracker.Update([Reading("pad", 80 + minute / 2, charging: true)], Start.AddDays(1).AddMinutes(minute)).Single();
        Assert.NotNull(charging.TimeLeft);
        Assert.Null(charging.AtYourPace);
    }

    [Fact]
    public void DeviceWithANewId_KeepsWhatWasLearnedUnderItsFormerOne()
    {
        for (var minute = 0; minute <= 120; minute++)
            _tracker.Update([new("receiver-path#1", "PRO X TKL", 100 - 10 * minute / 120, false)], Start.AddMinutes(minute));

        var device = _tracker.Update([new("logitech:1A2BDA3E", "PRO X TKL", 90, false) { FormerId = "receiver-path#1" }], Start.AddMinutes(121)).Single();

        Assert.InRange(device.TimeLeft!.Value.Duration.TotalHours, 17, 19); // 5 points an hour, as learned before
    }

    [Fact]
    public void TheDeviceWithLeastUseLeftComesFirst_NotTheLowestLevel()
    {
        // Two hours of use: the mouse loses 5 points an hour, the keyboard 1.
        IReadOnlyList<DeviceStatus> devices = [];
        for (var minute = 0; minute <= 120; minute++)
            devices = _tracker.Update([Reading("keys", 32 - 2 * minute / 120), Reading("mouse", 70 - 10 * minute / 120)], Start.AddMinutes(minute));

        Assert.Equal(["mouse", "keys"], devices.Select(d => d.Name)); // 12 hours of use left at 60%, before 30 at 30%
    }

    [Fact]
    public void SilentDevice_KeepsItsLastLevel_TurnsUnreachable_ThenIsForgotten_IfItsConnectionCantBeSeen()
    {
        // Like an Xbox controller, read through XInput.
        _tracker.Update([Reading("mouse", 88)], Start);

        Assert.Equal((88, false), Single(Silent(Start, minutes: 10)));
        Assert.Equal((88, true), Single(Silent(Start.AddMinutes(10), minutes: 10)));
        Assert.Empty(Silent(Start.AddMinutes(20), minutes: 41));
    }

    [Fact]
    public void Devices_AreKept_WhileThePCSleeps_UntilTheyAnswerAgain()
    {
        _tracker.Update([new("mouse", "DeathAdder", 80, false) { Connection = "receiver" }], Start, new HashSet<string> { "receiver" });

        // Overnight asleep, then woken: the receiver isn't back yet.
        var devices = _tracker.Update([], Start.AddHours(8), new HashSet<string>());

        Assert.Equal([("DeathAdder", 80, false)], devices.Select(d => (d.Name, d.Percent, d.Unreachable)));
        Assert.Equal(TimeSpan.Zero, devices.Single().SinceSeen);
    }

    [Fact]
    public void DeviceStillMissing_ALittleAfterWaking_IsGone()
    {
        _tracker.Update([new("pad", "DualShock 4", 80, false) { Connection = "pad" }], Start, new HashSet<string> { "pad" });
        _tracker.Update([], Start.AddHours(8), new HashSet<string>());

        Assert.Empty(_tracker.Update([], Start.AddHours(8).AddMinutes(1), new HashSet<string>()));
    }

    [Fact]
    public void DeviceWhoseConnectionIsGone_GoesAwayRightAway()
    {
        _tracker.Update([new("pad", "DualShock 4", 80, false) { Connection = "pad" }], Start, new HashSet<string> { "pad" });

        Assert.Empty(_tracker.Update([], Start.AddMinutes(1), new HashSet<string>()));
    }

    [Fact]
    public void AsleepDevice_BehindAReceiverThatIsStillThere_StaysPastAnHour_WithItsLastLevel()
    {
        _tracker.Update([new("mouse", "DeathAdder", 80, false) { Connection = "receiver" }], Start, new HashSet<string> { "receiver" });

        Assert.Equal((80, true), Single(Silent(Start, minutes: 120, new HashSet<string> { "receiver" })));
    }

    [Fact]
    public void DeviceSwitchingConnection_IsListedOnce()
    {
        _tracker.Update([new("receiver#1", "DeathAdder", 89, false)], Start);
        // Plugged in to charge: the cable connection answers, the receiver goes quiet.
        var devices = _tracker.Update([new("cable", "DeathAdder", 89, true)], Start.AddMinutes(1));

        Assert.Equal([("DeathAdder", true)], devices.Select(d => (d.Name, d.Charging)));
    }

    [Fact]
    public void IdenticalDevices_AnsweringTogether_AreBothListed()
    {
        _tracker.Update([new("pad1", "DualShock 4", 80, false)], Start);
        var devices = _tracker.Update([new("pad1", "DualShock 4", 80, false), new("pad2", "DualShock 4", 60, false)], Start.AddMinutes(1));

        Assert.Equal(2, devices.Count);
    }

    [Fact]
    public void AfterARestart_DevicesAsleepBehindAReceiverThatIsThere_AreListedFromTheirLastReading()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gearfuel-test-{Guid.NewGuid():N}.json");
        try
        {
            var before = new Forecast(path);
            new DeviceTracker(before).Update(
            [
                new("mouse", "DeathAdder", 48, false) { Connection = "receiver" },
                new("pad", "DualShock 4", 30, false) { Connection = "pad" }, // switched off since: its connection is gone
                new("headset", "Arctis", 60, true) { Connection = "receiver" }, // last read charging, through its cable
                new("xbox", "Xbox controller", 70, false), // read without a connection that can be seen
            ], Start, new HashSet<string> { "receiver", "pad" });
            before.Save();

            var devices = new DeviceTracker(new Forecast(path)).Update([], Start.AddHours(10), new HashSet<string> { "receiver" });

            var mouse = Assert.Single(devices);
            Assert.Equal(("DeathAdder", 48, false, true, true), (mouse.Name, mouse.Percent, mouse.Charging, mouse.Unreachable, mouse.Remembered));

            // Unused for over a month: likely paired elsewhere, or put away.
            Assert.Empty(new DeviceTracker(new Forecast(path)).Update([], Start.AddDays(31), new HashSet<string> { "receiver" }));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void StrayCopyOfADevice_UnderItsFormerId_IsDropped_OnceItAnswers()
    {
        var forecast = new Forecast(path: null);
        new DeviceTracker(forecast).Update(
        [
            new("razer:IO24", "DeathAdder", 48, false) { Connection = "receiver" },
            new("receiver", "DeathAdder", 48, false) { Connection = "receiver" }, // once read without its serial
        ], Start, new HashSet<string> { "receiver" });

        // Restarted: both are listed from the last run until the mouse answers.
        var tracker = new DeviceTracker(forecast);
        Assert.Equal(2, tracker.Update([], Start.AddMinutes(5), new HashSet<string> { "receiver" }).Count);
        var devices = tracker.Update([new("razer:IO24", "DeathAdder", 47, false) { Connection = "receiver", FormerId = "receiver" }], Start.AddMinutes(6), new HashSet<string> { "receiver" });

        Assert.Equal("razer:IO24", Assert.Single(devices).Id);
        Assert.Single(forecast.Remembered());
    }

    [Fact]
    public void RememberedDevice_ThatAnswers_IsListedOnce_AsItIsNow()
    {
        var forecast = new Forecast(path: null);
        new DeviceTracker(forecast).Update([new("mouse", "DeathAdder", 48, false) { Connection = "receiver" }], Start, new HashSet<string> { "receiver" });

        // Restarted, and the mouse answers on the first refresh.
        var devices = new DeviceTracker(forecast).Update([new("mouse", "DeathAdder", 47, false) { Connection = "receiver" }], Start.AddMinutes(5), new HashSet<string> { "receiver" });

        var mouse = Assert.Single(devices);
        Assert.Equal((47, false, false), (mouse.Percent, mouse.Unreachable, mouse.Remembered));
    }

    // Updates every minute, as while the PC is awake, with no device answering.
    IReadOnlyList<DeviceStatus> Silent(DateTimeOffset from, int minutes, IReadOnlySet<string>? connections = null)
    {
        IReadOnlyList<DeviceStatus> devices = [];
        for (var minute = 1; minute <= minutes; minute++)
            devices = _tracker.Update([], from.AddMinutes(minute), connections);
        return devices;
    }

    static (int, bool) Single(IReadOnlyList<DeviceStatus> devices) => (devices.Single().Percent, devices.Single().Unreachable);

    static BatteryReading Reading(string name, int percent, bool charging = false) => new(name, name, percent, charging);

    [Fact]
    public void ADeviceWithoutALevel_IsListedLast_WithWhy_AndNeverLow()
    {
        var devices = _tracker.Update([Reading("mouse", 88), NoLevel("pad"), Reading("keys", 60, charging: true)], Start);

        Assert.Equal(["mouse", "keys", "pad"], devices.Select(d => d.Name));
        var pad = devices[^1];
        Assert.Equal(("why", false, Tone.Unreachable, null), (pad.NoLevel, pad.Low, pad.Tone, pad.TimeLeft));
    }

    [Fact]
    public void ADeviceThatHadALevel_KeepsIt_WhenItStopsReportingOne()
    {
        _tracker.Update([Reading("pad", 40)], Start);
        var pad = _tracker.Update([NoLevel("pad")], Start.AddMinutes(1)).Single();

        Assert.Equal((40, (string?)null, TimeSpan.FromMinutes(1)), (pad.Percent, pad.NoLevel, pad.SinceSeen));
    }

    [Fact]
    public void ADeviceWithoutALevel_IsLeftOut_WhileItHasOneOverAnotherConnection()
    {
        var devices = _tracker.Update([NoLevel("pad") with { Id = "pad over Bluetooth" }, Reading("pad", 40) with { Id = "pad over USB" }], Start);

        Assert.Equal("pad over USB", devices.Single().Id);
    }

    static BatteryReading NoLevel(string name) => new(name, name, 0, Charging: false) { NoLevel = "why" };
}
