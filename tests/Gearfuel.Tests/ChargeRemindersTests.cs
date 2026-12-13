using Gearfuel.Devices;

namespace Gearfuel.Tests;

public class ChargeRemindersTests
{
    readonly ChargeReminders _reminders = new();

    [Fact]
    public void LowDevice_IsRemindedOf_OnlyOnceItPauses()
    {
        Assert.Empty(_reminders.Update([Pad(15, awake: true)])); // mid-game

        var reminder = Assert.Single(_reminders.Update([Pad(15, awake: false)]));
        Assert.Equal("Charge your DualShock 4", reminder.Title);
        Assert.Equal("15% left, 2h of use.", reminder.Text);
    }

    [Fact]
    public void LowDevice_ListedFromTheLastRun_IsNotRemindedOf_UntilItAnswersAndPausesAgain()
    {
        Assert.Empty(_reminders.Update([Pad(15, awake: false) with { Remembered = true }])); // reminded of last run
        Assert.Empty(_reminders.Update([]));  // its receiver unplugged

        Assert.Empty(_reminders.Update([Pad(15, awake: true)]));
        Assert.Single(_reminders.Update([Pad(15, awake: false)]));
    }

    [Fact]
    public void DeviceWithLessThanASessionOfUseLeft_IsRemindedOf_AboveTwentyPercent()
    {
        var pad = new DeviceStatus("pad1", "DualShock 4", 35, false, new TimeLeft(TimeSpan.FromHours(1.8)), TimeSpan.FromMinutes(3));

        Assert.Equal("35% left, 1h of use.", Assert.Single(_reminders.Update([pad])).Text);
    }

    [Fact]
    public void LowDevice_SwitchedOff_IsRemindedOfAsItDisappears()
    {
        Assert.Empty(_reminders.Update([Pad(15, awake: true)]));

        Assert.Equal("Charge your DualShock 4", Assert.Single(_reminders.Update([])).Title);
    }

    [Fact]
    public void NearlyEmptyDevice_IsRemindedOf_EvenInUse() =>
        Assert.Single(_reminders.Update([Pad(5, awake: true)]));

    [Fact]
    public void Reminder_ComesOncePerDischarge()
    {
        _reminders.Update([Pad(15, awake: false)]);
        Assert.Empty(_reminders.Update([Pad(14, awake: false)]));

        _reminders.Update([Pad(60, awake: true, charging: true)]);
        Assert.Single(_reminders.Update([Pad(15, awake: false)]));
    }

    [Fact]
    public void DeviceChargedElsewhere_IsRemindedOfAgainNextTime()
    {
        _reminders.Update([Pad(15, awake: false)]);
        _reminders.Update([Pad(90, awake: false)]); // charged on a console, say

        Assert.Single(_reminders.Update([Pad(15, awake: false)]));
    }

    [Fact]
    public void RoughLevel_IsShownAsApproximate()
    {
        var xbox = new DeviceStatus("xbox", "Xbox controller", 20, false, null, TimeSpan.FromMinutes(3)) { Approximate = true };

        Assert.Equal("~20% left.", Assert.Single(_reminders.Update([xbox])).Text);
    }

    [Fact]
    public void DevicesRunningLowTogether_ShareOneReminder()
    {
        var reminder = Assert.Single(_reminders.Update([Pad(15, awake: false), new("keys", "PRO X TKL", 10, false, null, TimeSpan.FromMinutes(5))]));

        Assert.Equal("Charge 2 devices", reminder.Title);
        Assert.Equal("DualShock 4 (15%), PRO X TKL (10%)", reminder.Text);
    }

    [Fact]
    public void ChargedDevice_IsReportedFull_OncePerCharge()
    {
        _reminders.Update([Pad(95, awake: true, charging: true)]);

        Assert.Equal("DualShock 4 is charged", Assert.Single(_reminders.Update([Pad(100, awake: true, charging: true)])).Title);
        Assert.Empty(_reminders.Update([Pad(100, awake: true, charging: true)]));
    }

    [Fact]
    public void ControllerReportingFullOnItsCable_IsReportedCharged()
    {
        // From the controller's own reports: charging at level 9, then full (level 11) on the cable.
        _reminders.Update([DualShock4(0x19)]);

        Assert.Equal("DualShock 4 is charged", Assert.Single(_reminders.Update([DualShock4(0x1B)])).Title);

        static DeviceStatus DualShock4(byte status)
        {
            var (percent, charging, _) = PlayStationControllers.ParseBattery(PlayStationControllersTests.Report(0x01, statusOffset: 30, status), bluetooth: false, isDualSense: false)!.Value;
            return new("pad1", "DualShock 4", percent, charging, null, TimeSpan.Zero);
        }
    }

    [Fact]
    public void AlwaysPluggedInDevice_IsNeverReportedFull() =>
        Assert.Empty(_reminders.Update([Pad(100, awake: true, charging: true)]));

    [Fact]
    public void IdenticalDevices_AreRemindedOfSeparately()
    {
        _reminders.Update([Pad(15, awake: false)]);

        Assert.Single(_reminders.Update([Pad(15, awake: false), Pad(12, awake: false, id: "pad2")]));
    }

    static readonly DateTimeOffset Evening = new(2026, 12, 13, 19, 0, 0, TimeSpan.Zero);

    [Fact]
    public void LowDevice_IsRemindedOfAgain_AsItWakesAfterABreak()
    {
        Assert.Empty(_reminders.Update([Pad(15, awake: true)], Evening));
        Assert.Single(_reminders.Update([Pad(15, awake: false)], Evening.AddMinutes(5))); // paused after the game

        var reminder = Assert.Single(_reminders.Update([Pad(15, awake: true)], Evening.AddHours(20))); // the next day
        Assert.Equal("Charge your DualShock 4", reminder.Title);
        Assert.Empty(_reminders.Update([Pad(15, awake: false)], Evening.AddHours(21))); // already reminded this session
    }

    [Fact]
    public void LowDevice_WakingFromADoze_IsNotRemindedOfAgain()
    {
        Assert.Empty(_reminders.Update([Pad(15, awake: true)], Evening));
        Assert.Single(_reminders.Update([Pad(15, awake: false)], Evening.AddMinutes(5)));

        Assert.Empty(_reminders.Update([Pad(15, awake: true)], Evening.AddMinutes(15)));
    }

    [Fact]
    public void LowController_SwitchedOn_IsRemindedOf()
    {
        Assert.Empty(_reminders.Update([], Evening));

        Assert.Single(_reminders.Update([Pad(15, awake: true)], Evening.AddMinutes(1)));
    }

    [Fact]
    public void LowDevice_AnsweringAsGearfuelStarts_IsNotRemindedOf_UntilItPauses() =>
        Assert.Empty(_reminders.Update([Pad(15, awake: true)], Evening));

    [Fact]
    public void LowDevice_ListedFromTheLastRun_IsRemindedOf_AsItWakesAfterTheNight()
    {
        Assert.Empty(_reminders.Update([Pad(15, awake: false) with { Remembered = true, SinceSeen = TimeSpan.FromHours(10) }], Evening));

        Assert.Single(_reminders.Update([Pad(15, awake: true)], Evening.AddMinutes(1)));
    }

    [Fact]
    public void LowDevice_ListedFromTheLastRun_IsNotRemindedOf_AfterARestart()
    {
        // Seen a minute before an update restarted Gearfuel; listed as asleep since then, as all devices from the last run are.
        Assert.Empty(_reminders.Update([Pad(15, awake: false) with { Remembered = true, SinceSeen = TimeSpan.FromMinutes(16) }], Evening));

        Assert.Empty(_reminders.Update([Pad(15, awake: true)], Evening.AddMinutes(1)));
    }

    [Fact]
    public void DeviceWithPlenty_IsNotRemindedOf_AsItWakes()
    {
        Assert.Empty(_reminders.Update([Pad(80, awake: true) with { TimeLeft = new(TimeSpan.FromHours(30)) }], Evening));

        Assert.Empty(_reminders.Update([Pad(80, awake: true) with { TimeLeft = new(TimeSpan.FromHours(30)) }], Evening.AddHours(20)));
    }

    static DeviceStatus Pad(int percent, bool awake, bool charging = false, string id = "pad1") =>
        new(id, "DualShock 4", percent, charging, charging ? null : new TimeLeft(TimeSpan.FromHours(2)),
            awake ? TimeSpan.Zero : TimeSpan.FromMinutes(3));

    [Fact]
    public void ADeviceWithoutALevel_IsNeverRemindedAbout()
    {
        var reminders = new ChargeReminders();
        Assert.Empty(reminders.Update([Pad(0, awake: false) with { NoLevel = "why" }]));
        Assert.Empty(reminders.Update([]));
    }
}
