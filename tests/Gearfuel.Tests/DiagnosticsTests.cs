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

    string OldPath => Path.ChangeExtension(_path, ".old.log");

    public void Dispose()
    {
        Diagnostics.LogTo(null);
        File.Delete(_path);
        File.Delete(OldPath);
    }
}
