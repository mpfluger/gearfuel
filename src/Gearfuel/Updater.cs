using Velopack;
using Velopack.Sources;

namespace Gearfuel;

/// <summary>Installs new GitHub releases in the background.</summary>
static class Updater
{
    static readonly TimeSpan CheckInterval = TimeSpan.FromDays(1);
    // A check takes about a second of CPU, as much as all the rest of Gearfuel's start: it waits until Windows has
    // finished starting, rather than adding to the apps starting with it.
    static readonly TimeSpan FirstCheckAfter = TimeSpan.FromMinutes(5);

    /// <param name="restart">Exits the app; the update is applied and the app restarted once it has.</param>
    public static async Task KeepUpdatedAsync(Action restart)
    {
        var manager = new UpdateManager(new GithubSource(AppInfo.RepositoryUrl, accessToken: null, prerelease: false));
        if (!manager.IsInstalled) return; // e.g. started from a build folder

        await Task.Delay(FirstCheckAfter);
        using var timer = new PeriodicTimer(CheckInterval);
        do
        {
            try
            {
                if (await manager.CheckForUpdatesAsync() is not { } update) continue;

                await manager.DownloadUpdatesAsync(update);
                manager.WaitExitThenApplyUpdates(update.TargetFullRelease, silent: true, restart: true);
                Diagnostics.Note($"Exiting to update to {update.TargetFullRelease.Version}");
                restart();
                return;
            }
            catch (Exception e)
            {
                Diagnostics.Report($"Update failed: {e.Message}");
            }
        } while (await timer.WaitForNextTickAsync());
    }
}
