using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Gearfuel;

/// <summary>
/// A pause in typing and aiming to wait for before the minute's refresh. Asking a mouse's receiver for its battery
/// delays about one report in 80 by a millisecond while it relays the question, as measured on a Razer receiver during
/// a game; a second without any input, as between rounds, avoids even that.
/// </summary>
static partial class InputPause
{
    public static readonly TimeSpan Quiet = TimeSpan.FromSeconds(1);
    // Short of the next refresh, so one is never skipped, even through a long stretch of nonstop input.
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(50);

    /// <summary>How much longer to wait, or null to go ahead.</summary>
    internal static TimeSpan? Remaining(TimeSpan sinceInput, TimeSpan waited) =>
        sinceInput >= Quiet || waited >= Longest ? null : Quiet - sinceInput;

    public static async Task WaitAsync()
    {
        var waited = Stopwatch.StartNew();
        while (Remaining(SinceInput(), waited.Elapsed) is { } wait)
            await Task.Delay(wait);
    }

    internal static TimeSpan SinceInput()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref info) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time)) : Quiet;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct LastInputInfo
    {
        public uint Size, Time;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LastInputInfo info);
}
