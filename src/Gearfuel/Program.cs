using System.Runtime.InteropServices;
using Gearfuel.Devices;
using Velopack;

namespace Gearfuel;

static partial class Program
{
    [STAThread]
    static void Main()
    {
        // Handles the installer's hooks (which exit the process) and must run first.
        bool firstRun = false, updated = false;
        VelopackApp.Build()
            .OnFirstRun(_ => firstRun = true)
            .OnRestarted(_ => updated = true)
            .OnAfterInstallFastCallback(_ => StartWithWindows.Enabled = true)
            .OnAfterUpdateFastCallback(_ => StartWithWindows.RefreshAfterUpdate())
            .OnBeforeUninstallFastCallback(_ => StartWithWindows.Enabled = false)
            .Run();

        using var mutex = new Mutex(initiallyOwned: true, "Gearfuel.SingleInstance", out var isFirstInstance);
        if (!isFirstInstance)
        {
            // Started again, e.g. from the Start menu: the running Gearfuel opens its card, which shows it's there even
            // while its icon is hidden in the overflow. It may take the focus, which only this process has now.
            if (!EventWaitHandle.TryOpenExisting(TrayApp.OpenCardEvent, out var openCard)) return;
            const int anyProcess = -1;
            AllowSetForegroundWindow(anyProcess);
            using (openCard) openCard.Set();
            return;
        }

        // A start without an exit after it means something ended the process from outside.
        Diagnostics.LogTo(Diagnostics.DefaultPath);
        Diagnostics.Note($"Started {AppInfo.Version}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Diagnostics.Report($"Crashed: {e.ExceptionObject}");

        ApplicationConfiguration.Initialize();
        // A menu action that fails, e.g. while another app holds the clipboard, shows up in Copy diagnostics
        // instead of as a crash dialog.
        Application.ThreadException += (_, e) => Diagnostics.Report($"Unexpected error: {e.Exception}");
        using var app = new TrayApp(new BluetoothDevices(), new RazerDevices(), new LogitechDevices(), new PlayStationControllers(), new XboxControllers(), new Headsets()) { Welcome = firstRun, Updated = updated };
        _ = Updater.KeepUpdatedAsync(restart: app.ExitThread);
        Application.Run(app);
        Diagnostics.Note("Exited");
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);
}
