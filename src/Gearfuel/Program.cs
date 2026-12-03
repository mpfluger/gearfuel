using Gearfuel.Devices;
using Velopack;

namespace Gearfuel;

static class Program
{
    [STAThread]
    static void Main()
    {
        // Handles the installer's hooks (which exit the process) and must run first.
        VelopackApp.Build()
            .OnAfterInstallFastCallback(_ => StartWithWindows.Enabled = true)
            .OnAfterUpdateFastCallback(_ => StartWithWindows.RefreshAfterUpdate())
            .OnBeforeUninstallFastCallback(_ => StartWithWindows.Enabled = false)
            .Run();

        using var mutex = new Mutex(initiallyOwned: true, "Gearfuel.SingleInstance", out var isFirstInstance);
        if (!isFirstInstance) return;

        // A start without an exit after it means something ended the process from outside.
        Diagnostics.LogTo(Diagnostics.DefaultPath);
        Diagnostics.Note($"Started {AppInfo.Version}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Diagnostics.Report($"Crashed: {e.ExceptionObject}");

        ApplicationConfiguration.Initialize();
        // A menu action that fails, e.g. while another app holds the clipboard, shows up in Copy diagnostics
        // instead of as a crash dialog.
        Application.ThreadException += (_, e) => Diagnostics.Report($"Unexpected error: {e.Exception}");
        using var app = new TrayApp(new BluetoothDevices(), new RazerDevices(), new LogitechDevices(), new PlayStationControllers(), new XboxControllers(), new Headsets());
        _ = Updater.KeepUpdatedAsync(restart: app.ExitThread);
        Application.Run(app);
        Diagnostics.Note("Exited");
    }
}
