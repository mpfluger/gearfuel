using Gearfuel.Devices;

namespace Gearfuel.Tests;

public class ChargeRemindersTests
{
    readonly ChargeReminders _reminders = new();

    [Fact]
    public void DeviceRunningLow_IsRemindedOf_Once_AsABanner()
    {
        var reminder = Assert.Single(_reminders.Update([Pad(15)]));
        Assert.Equal(("DualShock 4 is running low", "15% left, 2h of use.", false), (reminder.Title, reminder.Text, reminder.Urgent));

        Assert.Empty(_reminders.Update([Pad(14)]));
    }

    [Fact]
    public void DeviceNearlyEmpty_IsRemindedOfAgain_Urgently()
    {
        _reminders.Update([Pad(15)]);

        var reminder = Assert.Single(_reminders.Update([Pad(10)]));
        Assert.Equal(("Charge your DualShock 4 now", true), (reminder.Title, reminder.Urgent));
        Assert.Empty(_reminders.Update([Pad(9)]));
    }

    [Fact]
    public void DeviceFirstSeenNearlyEmpty_IsRemindedOf_OnlyUrgently()
    {
        Assert.True(Assert.Single(_reminders.Update([Pad(8)])).Urgent);

        Assert.Empty(_reminders.Update([Pad(7)]));
    }

    [Fact]
    public void DeviceWithLessThanASessionOfUseLeft_IsRunningLow_AboveTwentyPercent()
    {
        var pad = Pad(35) with { TimeLeft = new TimeLeft(TimeSpan.FromHours(1.8)) };

        var reminder = Assert.Single(_reminders.Update([pad]));
        Assert.Equal(("35% left, 1h of use.", false), (reminder.Text, reminder.Urgent));
    }

    [Fact]
    public void DeviceWithLessThanHalfAnHourOfUseLeft_IsNearlyEmpty_AboveTenPercent() =>
        Assert.True(Assert.Single(_reminders.Update([Pad(30) with { TimeLeft = new TimeLeft(TimeSpan.FromMinutes(20)) }])).Urgent);

    [Fact]
    public void AFloorOnTheTimeLeft_IsNotRunningLow() =>
        Assert.Empty(_reminders.Update([Pad(30) with { TimeLeft = new TimeLeft(TimeSpan.FromMinutes(20), AtLeast: true) }]));

    [Fact]
    public void Reminders_ComeOncePerDischarge()
    {
        _reminders.Update([Pad(15)]);
        _reminders.Update([Pad(9)]);

        _reminders.Update([Pad(60, charging: true)]);
        Assert.Single(_reminders.Update([Pad(15)]));
        Assert.Single(_reminders.Update([Pad(9)]));
    }

    [Fact]
    public void DeviceChargedElsewhere_IsRemindedOfAgainNextTime()
    {
        _reminders.Update([Pad(15)]);
        _reminders.Update([Pad(90)]); // charged on a console, say

        Assert.Single(_reminders.Update([Pad(15)]));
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
        var reminder = Assert.Single(_reminders.Update([Pad(15), new("keys", "PRO X TKL", 18, false, null, TimeSpan.Zero)]));

        Assert.Equal("2 devices are running low", reminder.Title);
        Assert.Equal("DualShock 4 (15%), PRO X TKL (18%)", reminder.Text);
    }

    [Fact]
    public void DevicesNearlyEmptyAndRunningLow_AreRemindedOfSeparately_NearlyEmptyFirst()
    {
        var reminders = _reminders.Update([Pad(15), new("keys", "PRO X TKL", 8, false, null, TimeSpan.Zero)]);

        Assert.Equal(["Charge your PRO X TKL now", "DualShock 4 is running low"], reminders.Select(r => r.Title));
    }

    [Fact]
    public void ChargedDevice_IsReportedFull_OncePerCharge()
    {
        _reminders.Update([Pad(95, charging: true)]);

        Assert.Equal("DualShock 4 is charged", Assert.Single(_reminders.Update([Pad(100, charging: true)])).Title);
        Assert.Empty(_reminders.Update([Pad(100, charging: true)]));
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
        Assert.Empty(_reminders.Update([Pad(100, charging: true)]));

    [Fact]
    public void IdenticalDevices_AreRemindedOfSeparately()
    {
        _reminders.Update([Pad(15)]);

        Assert.Single(_reminders.Update([Pad(15), Pad(12, id: "pad2")]));
    }

    [Fact]
    public void DeviceListedFromTheLastRun_IsNotRemindedOf_UntilItAnswers()
    {
        Assert.Empty(_reminders.Update([Pad(15) with { Remembered = true, SinceSeen = TimeSpan.FromHours(10) }]));

        Assert.Single(_reminders.Update([Pad(15)]));
    }

    static readonly DateTimeOffset Evening = new(2026, 12, 13, 19, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AfterAnUpdate_DevicesAlreadyLow_AreNotRemindedOfAgain_ButStillAsTheyGetNearlyEmpty()
    {
        var reminders = new ChargeReminders { QuietUntil = Evening.AddMinutes(5) };

        Assert.Empty(reminders.Update([Pad(15)], Evening));
        Assert.Empty(reminders.Update([Pad(15)], Evening.AddMinutes(10)));
        Assert.True(Assert.Single(reminders.Update([Pad(9)], Evening.AddMinutes(30))).Urgent);
    }

    [Fact]
    public void DeviceWithPlenty_IsNotRemindedOf() =>
        Assert.Empty(_reminders.Update([Pad(80) with { TimeLeft = new(TimeSpan.FromHours(30)) }]));

    [Fact]
    public void ADeviceWithoutALevel_IsNeverRemindedAbout() =>
        Assert.Empty(_reminders.Update([Pad(0) with { NoLevel = "why" }]));

    static DeviceStatus Pad(int percent, bool charging = false, string id = "pad1") =>
        new(id, "DualShock 4", percent, charging, charging ? null : new TimeLeft(TimeSpan.FromHours(2)), TimeSpan.Zero);
}
