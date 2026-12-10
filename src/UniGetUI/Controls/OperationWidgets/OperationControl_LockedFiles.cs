using Microsoft.UI.Xaml.Controls;
using UniGetUI.Core.Tools;
using UniGetUI.Interface.Widgets;
using UniGetUI.PackageEngine.Enums;
using UniGetUI.PackageEngine.Operations;
using UniGetUI.PackageEngine.Operations.LockedFiles;
using UniGetUI.PackageOperations;
using UniGetUI.Pages.DialogPages;

namespace UniGetUI.Controls.OperationWidgets;

public partial class OperationControl
{
    private void AddLockingRetryOptions(UpdatePackageOperation operation, Action closeOriginal, List<MenuFlyoutItemBase> menu)
    {
        if (operation.Status is not OperationStatus.Failed)
            return;

        var owners = operation.LockingProcesses;
        var closable = owners.Where(process => process.CanBeClosed).ToArray();
        if (closable.Length > 0)
        {
            var closeAndRetry = new BetterMenuItem { Text = CoreTools.Translate("Close programs and retry") };
            closeAndRetry.Click += async (_, _) =>
            {
                closeOriginal();
                string names = string.Join("\n", closable.Select(process =>
                    "• " + CoreTools.Translate("{0} (PID {1})", process.DisplayName, process.ProcessId)));
                if (await ConfirmRetryAsync(
                    CoreTools.Translate("Close programs and retry"),
                    CoreTools.Translate("UniGetUI will ask these programs to close. Save your work before continuing.")
                        + "\n\n" + names,
                    CoreTools.Translate("Close programs and retry")
                ) && operation.Status is OperationStatus.Failed
                  && ReferenceEquals(owners, operation.LockingProcesses))
                {
                    operation.Retry(AbstractOperation.RetryMode.Retry_CloseLockingApps);
                }
            };
            menu.Add(closeAndRetry);
        }

        bool queued = RestartUpdateRetryStore.IsQueued(operation.Package);
        if (!queued && !operation.CanRetryAfterRestart)
            return;

        var afterRestart = new BetterMenuItem
        {
            Text = queued
                ? CoreTools.Translate("Cancel retry after restart")
                : CoreTools.Translate("Retry after restart"),
        };
        afterRestart.Click += async (_, _) =>
        {
            closeOriginal();
            if (queued)
            {
                RestartUpdateRetryStore.Cancel(operation.Package);
                MenuStateOnLoaded = null;
                return;
            }

            if (!RestartUpdateRetryStore.CanDetectRestart)
            {
                var unavailable = DialogHelper.DialogFactory.Create();
                unavailable.Title = CoreTools.Translate("Retry after restart is unavailable");
                unavailable.Content = CoreTools.Translate("Restart Windows and retry this update manually.");
                unavailable.CloseButtonText = CoreTools.Translate("Close");
                await DialogHelper.ShowDialogAsync(unavailable);
                return;
            }

            if (!await ConfirmRetryAsync(
                CoreTools.Translate("Retry after restart"),
                CoreTools.Translate("Restart your computer when you are ready. UniGetUI will retry it the next time it starts."),
                CoreTools.Translate("Retry after restart")
            ) || !operation.CanRetryAfterRestart || !ReferenceEquals(owners, operation.LockingProcesses))
                return;

            if (RestartUpdateRetryStore.Queue(operation))
                MenuStateOnLoaded = null;
            else
            {
                var dialog = DialogHelper.DialogFactory.Create();
                dialog.Title = CoreTools.Translate("Failed to queue the update");
                dialog.CloseButtonText = CoreTools.Translate("Close");
                await DialogHelper.ShowDialogAsync(dialog);
            }
        };
        menu.Add(afterRestart);
    }

    private static async Task<bool> ConfirmRetryAsync(string title, string message, string confirm)
    {
        var dialog = DialogHelper.DialogFactory.Create();
        dialog.Title = title;
        dialog.Content = new ScrollViewer
        {
            MaxHeight = 340,
            Content = new TextBlock { Text = message, TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap },
        };
        dialog.PrimaryButtonText = confirm;
        dialog.CloseButtonText = CoreTools.Translate("Cancel");
        dialog.DefaultButton = ContentDialogButton.Close;
        return await DialogHelper.ShowDialogAsync(dialog) is ContentDialogResult.Primary;
    }
}
