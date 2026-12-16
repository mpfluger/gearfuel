using System.Diagnostics;
using System.Globalization;
using System.Text;
using Gearfuel.Devices;

namespace Gearfuel;

/// <summary>
/// A log of problems and events, such as Gearfuel starting and why it exits, kept in a file so it outlasts the
/// process; and a report of what Gearfuel sees, to paste into an issue.
/// </summary>
static class Diagnostics
{
    // About a megabyte; past that, the log starts over, keeping the previous one beside it.
    internal const long MaxLogLength = 1 << 20;
    const int ReportedLines = 30;
    static readonly Lock Gate = new();
    static string? _path;
    // What is failing now, by what fails, as last reported.
    static readonly Dictionary<string, string> Failing = [];

    public static string DefaultPath => Path.Combine(AppInfo.DataDirectory, "gearfuel.log");

    /// <summary>Where to log from now on; null to stop.</summary>
    public static void LogTo(string? path) => _path = path;

    public static void Report(string problem)
    {
        Trace.TraceWarning(problem);
        Note(problem);
    }

    /// <summary>
    /// Reports a problem that may recur at every refresh, such as a device another app holds: once, and again only when
    /// it changes or after <see cref="Cleared"/>, so it doesn't crowd out the rest of the log.
    /// </summary>
    /// <param name="what">What fails, e.g. a device's path; not logged.</param>
    public static void ReportFailure(string what, string problem)
    {
        lock (Gate)
        {
            if (Failing.GetValueOrDefault(what) == problem) return;
            Failing[what] = problem;
        }
        Report(problem);
    }

    /// <summary>What failed works again, so a new failure of it is reported.</summary>
    public static void Cleared(string what)
    {
        lock (Gate) Failing.Remove(what);
    }

    public static void Note(string happening)
    {
        lock (Gate)
        {
            if (_path is null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                if (new FileInfo(_path) is { Exists: true, Length: > MaxLogLength })
                    File.Move(_path, Path.ChangeExtension(_path, ".old.log"), overwrite: true);
                File.AppendAllText(_path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {happening}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"Couldn't write the log: {e.Message}");
            }
        }
    }

    /// <summary>Lists devices by name and USB IDs, without serial numbers or paths: the report goes into public issues.</summary>
    public static string Describe(IReadOnlyList<DeviceStatus> devices, IReadOnlyList<HidDevice> hidDevices)
    {
        var report = new StringBuilder();
        report.AppendLine(CultureInfo.InvariantCulture, $"Gearfuel {AppInfo.Version} on Windows {Environment.OSVersion.Version}");

        report.AppendLine().AppendLine("Devices:");
        foreach (var d in devices)
            report.AppendLine(d.NoLevel is { } why ? $"  {d.Name}: no level ({why})" : $"  {d.Name}: {d.Percent}%{(d.Charging ? ", charging" : "")}, last answered {d.SinceSeen.TotalMinutes:0} min ago");

        // One line per collection type; Windows lists most devices several times over.
        report.AppendLine().AppendLine("HID collections (vendor:product usage-page:usage input/output/feature report length name):");
        foreach (var hid in hidDevices.DistinctBy(h => (h.VendorId, h.ProductId, h.UsagePage, h.Usage, h.InputReportLength, h.OutputReportLength, h.FeatureReportLength)).OrderBy(h => h.VendorId).ThenBy(h => h.ProductId))
            report.AppendLine(CultureInfo.InvariantCulture, $"  {hid.VendorId:X4}:{hid.ProductId:X4} {hid.UsagePage:X4}:{hid.Usage:X4} {hid.InputReportLength}/{hid.OutputReportLength}/{hid.FeatureReportLength} {hid.ProductName}");

        report.AppendLine().AppendLine("Recent log:");
        var log = RecentLog();
        if (log.Count == 0) report.AppendLine("  nothing");
        foreach (var line in log) report.AppendLine(CultureInfo.InvariantCulture, $"  {line}");
        return report.ToString();
    }

    static List<string> RecentLog()
    {
        lock (Gate)
        {
            try
            {
                return _path is not null && File.Exists(_path) ? File.ReadLines(_path).TakeLast(ReportedLines).ToList() : [];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return [$"Couldn't read the log: {e.Message}"];
            }
        }
    }
}
