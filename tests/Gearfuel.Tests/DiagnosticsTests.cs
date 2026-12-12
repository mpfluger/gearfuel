using System.ComponentModel;
using Gearfuel.Devices;

namespace Gearfuel.Tests;

// The log is one for the whole process, which other tests write problems to; these run apart from them.
[CollectionDefinition(nameof(DiagnosticsTests), DisableParallelization = true)]
public class DiagnosticsCollection;

[Collection(nameof(DiagnosticsTests))]
public sealed class DiagnosticsTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), $"gearfuel-{Guid.NewGuid()}.log");

    public DiagnosticsTests() => Diagnostics.LogTo(_path);

    [Fact]
    public void ProblemsAndEvents_OutlastTheProcess_AndShowInTheReport()
    {
        Diagnostics.Note("Started 1.0");
        Diagnostics.Report("Something failed");

        Diagnostics.LogTo(null); // as after a restart, before logging again
        Diagnostics.LogTo(_path);

        var report = Diagnostics.Describe([], []);
        Assert.Matches(@"Recent log:\r?\n  \S+ \S+ Started 1\.0\r?\n  \S+ \S+ Something failed", report);
    }

    [Fact]
    public void LongLog_StartsOver_KeepingThePreviousOne()
    {
        File.WriteAllText(_path, new string('x', (int)Diagnostics.MaxLogLength + 1));

        Diagnostics.Note("Started 1.0");

        Assert.EndsWith("Started 1.0", File.ReadAllText(_path).TrimEnd());
        Assert.Equal(Diagnostics.MaxLogLength + 1, new FileInfo(OldPath).Length);
    }

    [Fact]
    public async Task DeviceThatCantBeRead_DoesntHideTheOthers_AndIsLoggedOnce()
    {
        HidDevice held = new(@"\\?\HID#held", 0x054C, 0x09CC, "Wireless Controller", 1, 5, 64, 32, 0), free = held with { Path = @"\\?\HID#free" };
        Task<IEnumerable<BatteryReading>> Read(HidDevice device) =>
            device == held ? throw new Win32Exception(5) : Task.FromResult<IEnumerable<BatteryReading>>([new(device.Path, "DualShock 4", 50, false)]);

        for (var refresh = 0; refresh < 3; refresh++)
            Assert.Single(await EachDevice.ReadAsync([held, free], Read));

        Assert.Single(File.ReadAllLines(_path), line => line.EndsWith("Couldn't read Wireless Controller (054C:09CC): Access is denied.", StringComparison.Ordinal));
    }

    string OldPath => Path.ChangeExtension(_path, ".old.log");

    public void Dispose()
    {
        Diagnostics.LogTo(null);
        Diagnostics.Cleared(@"\\?\HID#held");
        File.Delete(_path);
        File.Delete(OldPath);
    }
}
