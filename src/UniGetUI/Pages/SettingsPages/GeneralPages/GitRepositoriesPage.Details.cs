using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UniGetUI.Core.Logging;
using UniGetUI.Core.Tools;
using UniGetUI.Extensions.GitRepositories;

namespace UniGetUI.Pages.SettingsPages.GeneralPages;

public sealed partial class GitRepositoriesPage
{
    private sealed record DiskUsage(DateTimeOffset MeasuredAt, long? Total, IReadOnlyDictionary<string, long?> Trees);

    private readonly Dictionary<string, DiskUsage> _measurements = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _measurementGate = new(2);

    private async Task MeasureAllAsync()
    {
        foreach (string path in GitRepositoriesPreferences.Load())
        {
            if (!_loaded || !ExtensionEnabled.IsOn)
                return;
            try
            {
                await MeasureCloneAsync(path, null, CancellationToken.None);
            }
            catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException)
            {
                Logger.Warn(ex);
            }
        }
        RenderClones();
    }

    private async Task LoadDetailsAsync()
    {
        _detailsCheck?.Cancel();
        _branches = [];
        Details.Items.Clear();
        DeleteMerged.Visibility = Visibility.Collapsed;
        DetailsLoading.IsActive = false;
        DetailsLoading.Visibility = Visibility.Collapsed;
        EmptyDetails.Text = T("Select a clone to see its worktrees and branches.");
        if (!_loaded || !ExtensionEnabled.IsOn || _gitVersion is null || _selectedPath is not { } path)
            return;

        using var check = new CancellationTokenSource();
        _detailsCheck = check;
        CancellationToken token = check.Token;
        bool showBranches = DetailsMode.SelectedIndex == 1;
        WorktreeSort.Visibility = showBranches ? Visibility.Collapsed : Visibility.Visible;
        string? branch = GitRepositoriesPreferences.GetBranch(path);
        DetailsHeader.Text = showBranches ? T("Branches") : T("Worktrees");
        EmptyDetails.Text = "";
        DetailsLoading.IsActive = true;
        DetailsLoading.Visibility = Visibility.Visible;
        try
        {
            if (showBranches)
            {
                var branches = await Monitor.Git.ListBranchesAsync(path, branch, token);
                token.ThrowIfCancellationRequested();
                _branches = branches;
                foreach (GitBranch item in branches)
                    Details.Items.Add(BranchRow(path, item));
                DeleteMerged.Visibility = branches.Any(b => b.IsMerged && !b.IsDefault && b.WorktreePath is null)
                    ? Visibility.Visible : Visibility.Collapsed;
                if (branches.Count == 0)
                    EmptyDetails.Text = T("No branches.");
                await MeasureCloneAsync(path, null, token);
            }
            else
            {
                IReadOnlyList<GitWorktree> worktrees = await Monitor.Git.ListWorktreesAsync(path, branch,
                    checkLocalChanges: false, cancellationToken: token);
                token.ThrowIfCancellationRequested();
                IReadOnlyList<GitWorktree> names = WorktreeSort.SelectedIndex switch
                {
                    1 => worktrees.OrderBy(item => Path.GetFileName(item.Path), StringComparer.CurrentCultureIgnoreCase).ToArray(),
                    2 => worktrees.OrderByDescending(item => Path.GetFileName(item.Path), StringComparer.CurrentCultureIgnoreCase).ToArray(),
                    _ => worktrees,
                };
                worktrees = names;
                foreach (GitWorktree item in worktrees)
                    Details.Items.Add(WorktreeRow(path, item, changesKnown: item.IsMain || item.IsPrunable));
                if (worktrees.Count == 0)
                    EmptyDetails.Text = T("No worktrees.");

                // Reveal the list before starting git status checks or walking the disk.
                GitWorktree[] checkedTrees = [.. worktrees];
                for (int index = 0; index < worktrees.Count; index++)
                {
                    GitWorktree tree = worktrees[index];
                    if (tree.IsMain || tree.IsPrunable)
                        continue;
                    bool changes = await Monitor.Git.HasLocalChangesAsync(tree.Path, token);
                    token.ThrowIfCancellationRequested();
                    tree = tree with { HasLocalChanges = changes };
                    checkedTrees[index] = tree;
                    Details.Items[index] = WorktreeRow(path, tree, changesKnown: true);
                }
                DiskUsage usage = await MeasureCloneAsync(path,
                    worktrees.Where(item => !item.IsMain && !item.IsPrunable).Select(item => item.Path).ToArray(), token);
                token.ThrowIfCancellationRequested();
                IEnumerable<GitWorktree> sorted = WorktreeSort.SelectedIndex switch
                {
                    3 => checkedTrees.OrderByDescending(item => usage.Trees.GetValueOrDefault(item.Path) ?? -1),
                    4 => checkedTrees.OrderBy(item => usage.Trees.GetValueOrDefault(item.Path) ?? long.MaxValue),
                    _ => checkedTrees,
                };
                Details.Items.Clear();
                foreach (GitWorktree item in sorted)
                    Details.Items.Add(WorktreeRow(path, item, changesKnown: true, usage.Trees.GetValueOrDefault(item.Path)));
            }
            token.ThrowIfCancellationRequested();
            RenderClones();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException)
        {
            Logger.Warn(ex);
            if (!token.IsCancellationRequested)
                EmptyDetails.Text = GitError.Summarize(ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_detailsCheck, check))
            {
                _detailsCheck = null;
                DetailsLoading.IsActive = false;
                DetailsLoading.Visibility = Visibility.Collapsed;
            }
        }
    }

    private async Task<DiskUsage> MeasureCloneAsync(
        string path, IReadOnlyList<string>? linkedTrees, CancellationToken token
    )
    {
        linkedTrees ??= await Monitor.Git.ListLinkedWorktreePathsAsync(path, token);
        if (_measurements.TryGetValue(path, out DiskUsage? existing) &&
            DateTimeOffset.UtcNow - existing.MeasuredAt < TimeSpan.FromMinutes(30) &&
            existing.Trees.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals([path, .. linkedTrees]))
            return existing;

        IReadOnlyList<string> trees = linkedTrees;
        await _measurementGate.WaitAsync(token);
        DiskUsage usage;
        try
        {
            usage = await Task.Run(() =>
            {
                var sizes = new Dictionary<string, long?>(StringComparer.OrdinalIgnoreCase)
                {
                    [path] = DirectorySize.Measure(path, trees, token),
                };
                foreach (string worktree in trees)
                    sizes[worktree] = DirectorySize.Measure(worktree, cancellationToken: token);

                long? total = sizes[path] is long cloneBytes
                    ? cloneBytes + trees.Sum(tree => sizes[tree] ?? 0)
                    : null;
                return new DiskUsage(DateTimeOffset.UtcNow, total, sizes);
            }, token);
        }
        finally
        {
            _measurementGate.Release();
        }
        token.ThrowIfCancellationRequested();
        _measurements[path] = usage;
        _sizes[path] = usage.Total;
        return usage;
    }

    private ListViewItem WorktreeRow(string path, GitWorktree tree, bool changesKnown, long? bytes = null)
    {
        var body = new StackPanel { Spacing = 4 };
        body.Children.Add(Label(tree.Branch ?? T("Detached HEAD")));
        body.Children.Add(Label(tree.Path, selectable: true));
        body.Children.Add(Label(WorktreeState(tree, changesKnown)));
        if (tree.LastCommitDate is DateTimeOffset date)
            body.Children.Add(Label(CoreTools.Translate("Last commit {0}", date.LocalDateTime.ToString("g", CultureInfo.CurrentCulture))));
        if (bytes is long size)
            body.Children.Add(Label(CoreTools.FormatAsSize(size)));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (!tree.IsPrunable)
            actions.Children.Add(ButtonFor("Open folder", () => OpenFolderAsync(tree.Path)));
        if (!tree.IsMain && !tree.IsLocked && changesKnown)
            actions.Children.Add(ButtonFor(tree.IsPrunable ? "Prune worktree" : "Remove worktree", () => RemoveWorktreeAsync(path, tree)));
        body.Children.Add(actions);
        return new ListViewItem { Content = body, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    }

    private static string WorktreeState(GitWorktree tree, bool changesKnown)
    {
        var labels = new List<string>();
        if (tree.IsMain)
            labels.Add(T("Main worktree"));
        if (tree.IsLocked)
            labels.Add(string.IsNullOrEmpty(tree.LockReason) ? T("Locked") : CoreTools.Translate("Locked: {0}", tree.LockReason));
        if (tree.IsPrunable)
            labels.Add(T("Folder missing"));
        if (!changesKnown)
            labels.Add(T("Checking worktree changes…"));
        else if (tree.HasLocalChanges)
            labels.Add(T("Has local changes"));
        else if (!tree.IsPrunable)
            labels.Add(T("No local changes"));
        if (!tree.IsMain && tree.IsMerged)
            labels.Add(T("Merged"));
        else if (tree.UniqueCommits is > 0)
            labels.Add(CoreTools.Translate("{0} commits not on the target branch", tree.UniqueCommits.Value));
        if (tree.UpstreamGone)
            labels.Add(T("Remote branch removed"));
        return string.Join("  ·  ", labels);
    }

    private ListViewItem BranchRow(string path, GitBranch branch)
    {
        var body = new StackPanel { Spacing = 4 };
        body.Children.Add(Label(branch.Name));
        if (!string.IsNullOrWhiteSpace(branch.Subject))
            body.Children.Add(Label(branch.Subject));
        if (branch.LastCommitDate is DateTimeOffset date)
            body.Children.Add(Label(CoreTools.Translate("Last commit {0}", date.LocalDateTime.ToString("g", CultureInfo.CurrentCulture))));

        var labels = new List<string>();
        if (branch.IsDefault)
            labels.Add(T("Target branch"));
        else if (branch.IsMerged)
            labels.Add(T("Merged"));
        else if (branch.UniqueCommits is > 0)
            labels.Add(CoreTools.Translate("{0} commits not on the target branch", branch.UniqueCommits.Value));
        if (branch.WorktreePath is not null)
            labels.Add(CoreTools.Translate("Checked out in {0}", branch.WorktreePath));
        if (branch.UpstreamGone)
            labels.Add(T("Remote branch removed"));
        else if (branch.Upstream is not null)
            labels.Add(CoreTools.Translate("{0}: {1} ahead, {2} behind", branch.Upstream, branch.AheadOfUpstream, branch.BehindUpstream));
        else
            labels.Add(T("Local branch"));
        body.Children.Add(Label(string.Join("  ·  ", labels)));
        if (branch.WorktreePath is { } location)
            body.Children.Add(ButtonFor("Open folder", () => OpenFolderAsync(location)));
        else if (!branch.IsDefault)
            body.Children.Add(ButtonFor("Delete branch", () => DeleteBranchAsync(path, branch)));
        return new ListViewItem { Content = body, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    }
}
