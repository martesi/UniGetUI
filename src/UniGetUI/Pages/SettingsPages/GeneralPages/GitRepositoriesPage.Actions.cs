using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UniGetUI.Core.Logging;
using UniGetUI.Core.Tools;
using UniGetUI.Extensions.GitRepositories;

namespace UniGetUI.Pages.SettingsPages.GeneralPages;

public sealed partial class GitRepositoriesPage
{
    private async Task AddFolderAsync()
    {
        if (Monitor.IsBusy)
            return;
        var picker = new ExternalLibraries.Pickers.FolderPicker(MainApp.Instance.MainWindow.GetWindowHandle());
        string path = picker.Show();
        if (string.IsNullOrWhiteSpace(path))
            return;

        GitRepositoryLocation? selected = await Monitor.Git.LocateAsync(path);
        if (!_loaded || !ExtensionEnabled.IsOn)
            return;
        IReadOnlyList<string> candidates = selected is { } location
            ? [location.MainClonePath]
            : await Task.Run(() => FindClones(path));
        if (!_loaded || !ExtensionEnabled.IsOn)
            return;
        int added = 0;
        foreach (string candidate in candidates)
        {
            GitRepositoryLocation? match = selected ?? await Monitor.Git.LocateAsync(candidate);
            if (!_loaded || !ExtensionEnabled.IsOn)
                return;
            if (match is null || !GitRepositoriesPreferences.Add(match.MainClonePath))
                continue;
            _selectedPath = match.MainClonePath;
            added++;
        }
        if (added > 0)
            await RefreshAsync(GitRefreshMode.Inspect);
        string detail = candidates.Count == 0
            ? T("No Git clones found in this folder or two levels of subfolders.")
            : added == 0
                ? T("These repositories are already in the list.")
                : selected?.IsLinkedWorktree == true
                    ? T("Added the main clone of this worktree.")
                    : CoreTools.Translate("{0} repositories added.", added);
        ShowNotice(ShortTitle, detail, InfoBarSeverity.Informational);
    }

    private static List<string> FindClones(string root, int depth = 2)
    {
        var found = new List<string>();
        try
        {
            if (Directory.Exists(Path.Combine(root, ".git")))
                found.Add(root);
            else if (depth > 0)
            {
                foreach (string child in Directory.EnumerateDirectories(root).Order(StringComparer.OrdinalIgnoreCase))
                {
                    FileAttributes attributes = File.GetAttributes(child);
                    if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Hidden)) == 0 &&
                        !Path.GetFileName(child).StartsWith('.'))
                        found.AddRange(FindClones(child, depth - 1));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Warn(ex);
        }
        return found;
    }

    private async Task RemoveFromListAsync(string path)
    {
        if (Monitor.IsBusy)
            return;
        if (!await ConfirmAsync("Remove from list", T("Keep the repository on disk and remove it from this list."), "Remove") ||
            !_loaded || !ExtensionEnabled.IsOn)
            return;
        GitRepositoriesPreferences.Remove(path);
        Monitor.Forget(path);
        _sizes.Remove(path);
        _measurements.Remove(path);
        if (_selectedPath is not null && GitRepositoryService.SamePath(path, _selectedPath))
            _selectedPath = null;
        RenderClones();
        await LoadDetailsAsync();
    }

    private async Task SelectBranchAsync(string path, string? defaultBranch)
    {
        if (Monitor.IsBusy)
            return;
        var input = new TextBox
        {
            Header = T("Branch to keep current"),
            Text = GitRepositoriesPreferences.GetBranch(path) ?? "",
            PlaceholderText = defaultBranch ?? "main",
        };
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Label(T("Leave the field empty to follow the remote default branch.")));
        body.Children.Add(input);
        if (await Dialog("Target branch", body, "Save").ShowAsync() != ContentDialogResult.Primary)
            return;
        GitRepositoriesPreferences.SetBranch(path, input.Text);
        await RefreshAsync(GitRefreshMode.Inspect, path);
    }

    private async Task UpdateAllAsync()
    {
        if (await ConfirmAsync("Update all", T("Fast-forward clean repositories on their target branches."), "Update"))
            await RefreshAsync(GitRefreshMode.Update);
    }

    private async void AutoUpdate_Checked(object sender, RoutedEventArgs args)
    {
        if (_changingAutoUpdate)
            return;
        _changingAutoUpdate = true;
        try
        {
            bool accepted = await ConfirmAsync("Update automatically",
                T("Scheduled checks can fast-forward clean clones. Local changes and divergent branches are kept."), "Enable");
            GitRepositoriesPreferences.AutoUpdate = accepted;
            AutoUpdate.IsChecked = accepted;
        }
        catch (InvalidOperationException ex)
        {
            Logger.Warn(ex);
            GitRepositoriesPreferences.AutoUpdate = false;
            AutoUpdate.IsChecked = false;
        }
        finally
        {
            _changingAutoUpdate = false;
        }
    }

    private async Task RemoveWorktreeAsync(string path, GitWorktree worktree)
    {
        if (Monitor.IsBusy)
            return;
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Label(worktree.Path, selectable: true));
        if (worktree.IsPrunable)
            body.Children.Add(Label(T("The folder is gone. Git will prune missing worktree entries.")));
        else if (worktree.HasLocalChanges)
            body.Children.Add(Label(T("This worktree has changed or untracked files. Removing it discards those files.")));
        if (worktree.UniqueCommits is > 0)
            body.Children.Add(Label(CoreTools.Translate("{0} commits are not on the target branch.", worktree.UniqueCommits.Value)));

        var deleteBranch = new CheckBox
        {
            Content = T("Also delete the local branch"),
            IsEnabled = worktree.Branch is not null && !worktree.IsPrunable,
        };
        // Do not conflate a dirty-tree removal with consent to lose unique branch commits.
        if (!worktree.IsMerged)
            deleteBranch.Content = T("Also delete the local branch and its unique commits");
        body.Children.Add(deleteBranch);
        ContentDialog dialog = Dialog("Remove worktree", body, "Remove");
        dialog.DefaultButton = ContentDialogButton.Close;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || !_loaded || !ExtensionEnabled.IsOn)
            return;

        string? target = GitRepositoriesPreferences.GetBranch(path);
        var current = await Monitor.Git.ListWorktreesAsync(path, target, checkLocalChanges: false);
        GitWorktree? selected = current.FirstOrDefault(item => GitRepositoryService.SamePath(item.Path, worktree.Path));
        if (selected is null || selected.IsMain || selected.IsLocked || selected.Head != worktree.Head ||
            selected.Branch != worktree.Branch || selected.IsPrunable != worktree.IsPrunable ||
            (!worktree.HasLocalChanges && await Monitor.Git.HasLocalChangesAsync(worktree.Path)) ||
            (deleteBranch.IsChecked == true && worktree.IsMerged && !selected.IsMerged))
        {
            ShowNotice(ShortTitle, T("The worktree changed. Review the list again."), InfoBarSeverity.Warning);
            await LoadDetailsAsync();
            return;
        }
        GitOperationResult result = await Monitor.Git.RemoveWorktreeAsync(
            path, worktree.Path, force: worktree.HasLocalChanges || (deleteBranch.IsChecked == true && !worktree.IsMerged),
            deleteBranch: deleteBranch.IsChecked == true, defaultBranch: target);
        await AfterCleanupAsync(path, result);
    }

    private async Task DeleteBranchAsync(string path, GitBranch branch)
    {
        if (Monitor.IsBusy || branch.IsDefault || branch.WorktreePath is not null)
            return;
        string detail = CoreTools.Translate("Delete the local branch {0} from {1}?", branch.Name, path);
        if (!branch.IsMerged)
            detail += Environment.NewLine + T("Commits not on the target branch may be lost.");
        if (!await ConfirmAsync("Delete branch", detail, "Delete") || !_loaded || !ExtensionEnabled.IsOn)
            return;
        string? target = GitRepositoriesPreferences.GetBranch(path);
        var current = await Monitor.Git.ListBranchesAsync(path, target);
        if (!current.Contains(branch))
        {
            ShowNotice(ShortTitle, T("The branch changed. Review the list again."), InfoBarSeverity.Warning);
            await LoadDetailsAsync();
            return;
        }
        GitOperationResult result = await Monitor.Git.DeleteBranchAsync(
            path, branch.Name, force: !branch.IsMerged, defaultBranch: target);
        await AfterCleanupAsync(path, result);
    }

    private async Task DeleteMergedAsync()
    {
        if (Monitor.IsBusy || _selectedPath is not { } path)
            return;
        string[] candidates = [.. _branches.Where(b => b.IsMerged && !b.IsDefault && b.WorktreePath is null)
            .Select(b => b.Name)];
        if (candidates.Length == 0 || !await ConfirmAsync("Delete merged branches",
            string.Join(Environment.NewLine, candidates), "Delete") || !_loaded || !ExtensionEnabled.IsOn)
            return;

        // Refresh branch safety after the confirmation; a different tool can advance or check out a branch.
        string? target = GitRepositoriesPreferences.GetBranch(path);
        var current = await Monitor.Git.ListBranchesAsync(path, target);
        string[] eligible = [.. current.Where(b => b.IsMerged && !b.IsDefault && b.WorktreePath is null &&
            candidates.Contains(b.Name, StringComparer.Ordinal)).Select(b => b.Name)];
        if (eligible.Length != candidates.Length)
        {
            ShowNotice(ShortTitle, T("The branches changed. Review the list again."), InfoBarSeverity.Warning);
            await LoadDetailsAsync();
            return;
        }
        GitOperationResult result = await Monitor.Git.DeleteBranchesAsync(path, eligible, defaultBranch: target);
        await AfterCleanupAsync(path, result);
    }

    private async Task AfterCleanupAsync(string path, GitOperationResult result)
    {
        _sizes.Remove(path);
        _measurements.Remove(path);
        RenderClones();
        await LoadDetailsAsync();
        ShowNotice(ShortTitle, result.Success ? T("Git cleanup finished.") : GitError.Summarize(result.Output),
            result.Success ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
    }

    private static Task OpenFolderAsync(string path)
    {
        if (Directory.Exists(path))
            CoreTools.Launch(path);
        return Task.CompletedTask;
    }

    private ContentDialog Dialog(string title, object content, string primary) => new()
    {
        XamlRoot = XamlRoot,
        Title = T(title),
        Content = content,
        PrimaryButtonText = T(primary),
        CloseButtonText = T("Cancel"),
        DefaultButton = ContentDialogButton.Close,
    };

    private async Task<bool> ConfirmAsync(string title, string detail, string primary) =>
        await Dialog(title, new ScrollViewer { Content = Label(detail, selectable: true), MaxHeight = 400 }, primary)
            .ShowAsync() == ContentDialogResult.Primary;
}
