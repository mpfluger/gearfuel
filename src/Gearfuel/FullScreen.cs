using System.Runtime.InteropServices;

namespace Gearfuel;

/// <summary>Whether a game or other app fills the screen, as Windows tells apps that show notifications.</summary>
static partial class FullScreen
{
    const int Busy = 2, Direct3D = 3, App = 7;

    // A borderless full-screen window, e.g. Age of Empires II, is "busy"; CS2 is Direct3D full screen, yet Windows'
    // banners still show over it.
    public static bool Running => SHQueryUserNotificationState(out var state) == 0 && state is Busy or Direct3D or App;

    [LibraryImport("shell32.dll")]
    private static partial int SHQueryUserNotificationState(out int state);
}
