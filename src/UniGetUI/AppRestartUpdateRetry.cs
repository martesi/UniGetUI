using UniGetUI.Core.Logging;
using UniGetUI.PackageEngine.Operations;
using UniGetUI.PackageEngine.Operations.LockedFiles;
using UniGetUI.PackageEngine.PackageLoader;
using UniGetUI.PackageEngine.Serializable;

namespace UniGetUI;

public partial class MainApp
{
    public static partial class Operations
    {
        internal static async Task RunUpdatesQueuedBeforeRestartAsync()
        {
            try
            {
                var due = RestartUpdateRetryStore.GetDue();
                if (due.Count == 0)
                    return;

                var loader = UpgradablePackagesLoader.Instance;
                if (loader.IsLoading)
                    await loader.WaitForCurrentLoadAsync();
                else if (!loader.IsLoaded)
                    await loader.ReloadPackages();

                var updates = loader.Packages.ToArray();
                foreach (var entry in due)
                {
                    var matches = updates.Where(entry.Matches).Take(2).ToArray();
                    if (matches.Length != 1 || matches[0].NewerVersionIsInstalled() || AlreadyBeingUpdated(matches[0]))
                        continue;

                    var options = new InstallOptions(entry.Options);
                    options.KillBeforeOperation = [];
                    if (!RestartUpdateRetryStore.Claim(entry))
                        continue;

                    var update = new UpdatePackageOperation(matches[0], options)
                    {
                        KeepUpdatesPaused = entry.KeepUpdatesPaused,
                    };
                    Add(update);
                    Logger.Info($"Queued {entry.PackageId} after a system restart");
                }

                Instance.MainWindow.UpdateSystemTrayStatus();
            }
            catch (Exception ex)
            {
                Logger.Warn("Could not retry package updates after a system restart");
                Logger.Warn(ex);
            }
        }
    }
}
