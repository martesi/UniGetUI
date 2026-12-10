using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UniGetUI.Core.Logging;
using UniGetUI.Core.SettingsEngine;
using UniGetUI.Core.Tools;
using UniGetUI.Extensions.GitRepositories;

namespace UniGetUI.Pages.SettingsPages.GeneralPages;

public sealed partial class GitRepositoriesPage : Page, ISettingsPage
{
    private static GitRepositoriesMonitor Monitor => GitRepositoriesMonitor.Instance;

    public static void StartMonitoring(DispatcherQueue dispatcher) => Monitor.Start(dispatcher);

    internal static int BehindCount => Monitor.BehindCount;

    internal static event EventHandler? StatusChanged
    {
        add => Monitor.Changed += value;
        remove => Monitor.Changed -= value;
    }

    private string? _selectedPath;
    private string? _gitVersion;
    private bool _busy;
    private bool _loaded;
    private bool _rendering;
    private bool _changingAutoUpdate;
    private bool _syncingEnabled;
    private CancellationTokenSource? _detailsCheck;
    private IReadOnlyList<GitBranch> _branches = [];
    private readonly Dictionary<string, long?> _sizes = new(StringComparer.OrdinalIgnoreCase);

    public bool CanGoBack => true;
    public string ShortTitle => T("Git Repositories");

    public event EventHandler? RestartRequired
    {
        add { }
        remove { }
    }

    public event EventHandler<Type>? NavigationRequested
    {
        add { }
        remove { }
    }

    public GitRepositoriesPage()
    {
        InitializeComponent();
        ExtensionEnabled.Header = ShortTitle;
        ExtensionEnabled.IsOn = Settings.Get(Settings.K.EnableGitRepositories);
        AddButton.Content = T("Add folder");
        CheckButton.Content = T("Check all");
        UpdateButton.Content = T("Update all");
        AutoUpdate.Content = T("Update automatically");
        AutoUpdate.IsChecked = GitRepositoriesPreferences.AutoUpdate;
        ClonesHeader.Text = T("Clones");
        MeasureButton.Content = T("Measure disk use");
        EmptyClones.Text = T("Add a git clone or a folder that contains clones.");
        CheckInterval.Header = T("Check for updates");
        SetChoices(CheckInterval, ["Only when asked", "Every 15 minutes", "Every 30 minutes", "Every hour", "Every 4 hours"],
            Math.Max(0, Array.IndexOf(GitRepositoriesPreferences.CheckIntervals, GitRepositoriesPreferences.CheckIntervalMinutes)));
        Sort.Header = T("Sort clones");
        SetChoices(Sort, ["Listed order", "Name (A–Z)", "Name (Z–A)", "Largest first", "Smallest first"]);
        SetChoices(DetailsMode, ["Worktrees", "Branches"], GitRepositoriesPreferences.ShowBranches ? 1 : 0);
        SetChoices(WorktreeSort, ["Listed order", "Name (A–Z)", "Name (Z–A)", "Largest first", "Smallest first"]);
        WorktreeSort.SelectionChanged += (_, _) => _ = LoadDetailsAsync();
        DeleteMerged.Content = T("Delete merged branches");
        Notice.IsClosable = true;
        ExtensionEnabled.Toggled += ExtensionEnabled_Toggled;
        AddButton.Click += async (_, _) => await RunActionAsync(AddFolderAsync);
        MeasureButton.Click += async (_, _) => await RunActionAsync(MeasureAllAsync);
        CheckButton.Click += async (_, _) => await RunActionAsync(() => RefreshAsync(GitRefreshMode.Check));
        UpdateButton.Click += async (_, _) => await RunActionAsync(UpdateAllAsync);
        CheckInterval.SelectionChanged += (_, _) =>
        {
            if (CheckInterval.SelectedIndex >= 0)
            {
                GitRepositoriesPreferences.CheckIntervalMinutes =
                    GitRepositoriesPreferences.CheckIntervals[CheckInterval.SelectedIndex];
                Monitor.ReloadPreferences();
            }
        };
        AutoUpdate.Checked += AutoUpdate_Checked;
        AutoUpdate.Unchecked += (_, _) =>
        {
            if (!_changingAutoUpdate)
                GitRepositoriesPreferences.AutoUpdate = false;
        };
        Sort.SelectionChanged += (_, _) => RenderClones();
        Clones.SelectionChanged += (_, _) =>
        {
            if (_rendering)
                return;
            _selectedPath = (Clones.SelectedItem as ListViewItem)?.Tag as string;
            _ = LoadDetailsAsync();
        };
        DetailsMode.SelectionChanged += (_, _) =>
        {
            GitRepositoriesPreferences.ShowBranches = DetailsMode.SelectedIndex == 1;
            _ = LoadDetailsAsync();
        };
        DeleteMerged.Click += async (_, _) => await RunActionAsync(DeleteMergedAsync);
        Loaded += async (_, _) =>
        {
            if (_loaded)
                return;
            _loaded = true;
            _syncingEnabled = true;
            ExtensionEnabled.IsOn = Settings.Get(Settings.K.EnableGitRepositories);
            _syncingEnabled = false;
            Monitor.Changed += Monitor_Changed;
            StartMonitoring(DispatcherQueue);
            await RunActionAsync(ApplyEnabledStateAsync);
        };
        Unloaded += (_, _) =>
        {
            _loaded = false;
            Monitor.Changed -= Monitor_Changed;
            _detailsCheck?.Cancel();
        };
        SetEnabledControls();
    }

    private static void SetChoices(ComboBox combo, string[] choices, int selected = 0)
    {
        foreach (string choice in choices)
            combo.Items.Add(T(choice));
        combo.SelectedIndex = selected;
    }

    private void Monitor_Changed(object? sender, EventArgs args)
    {
        if (!_loaded)
            return;
        SetEnabledControls();
        RenderClones();
    }

    private async void ExtensionEnabled_Toggled(object sender, RoutedEventArgs args)
    {
        if (_syncingEnabled)
            return;
        ExtensionsPage.SetExtensionEnabled(Settings.K.EnableGitRepositories, ExtensionEnabled.IsOn);
        Monitor.ReloadPreferences();
        if (!ExtensionEnabled.IsOn)
            _detailsCheck?.Cancel();
        await RunActionAsync(ApplyEnabledStateAsync);
    }

    private async Task ApplyEnabledStateAsync()
    {
        SetEnabledControls();
        if (!ExtensionEnabled.IsOn)
            return;

        _gitVersion = await Monitor.Git.GetGitVersionAsync();
        if (_gitVersion is null)
        {
            ShowGitMissing();
            return;
        }

        RenderClones();
        await RefreshAsync(GitRefreshMode.Inspect);
    }

    private void ShowGitMissing()
    {
        _gitVersion = null;
        ShowNotice(T("Git was not found"), T("Install Git and make sure it is on the PATH."),
            InfoBarSeverity.Warning);
    }

    private void SetEnabledControls()
    {
        bool enabled = ExtensionEnabled.IsOn;
        bool idle = enabled && _gitVersion is not null && !_busy && !Monitor.IsBusy;
        Library.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        AddButton.IsEnabled = idle;
        CheckButton.IsEnabled = idle && Clones.Items.Count > 0;
        UpdateButton.IsEnabled = idle && Clones.Items.Count > 0;
        MeasureButton.IsEnabled = idle && Clones.Items.Count > 0;
        DeleteMerged.IsEnabled = idle;
        Details.IsEnabled = idle;
    }

    private async Task RunActionAsync(Func<Task> action)
    {
        if (_busy || Monitor.InteractiveBusy)
            return;
        _busy = true;
        Monitor.InteractiveBusy = true;
        SetEnabledControls();
        try
        {
            await action();
        }
        catch (GitException ex) when (ex.InnerException is System.ComponentModel.Win32Exception)
        {
            Logger.Warn(ex);
            ShowGitMissing();
        }
        catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Logger.Warn(ex);
            ShowNotice(T("Git operation could not finish"), GitError.Summarize(ex.Message), InfoBarSeverity.Error);
        }
        finally
        {
            _busy = false;
            Monitor.InteractiveBusy = false;
            RenderClones();
            SetEnabledControls();
        }
    }

    private async Task RefreshAsync(GitRefreshMode mode, string? path = null)
    {
        if (Monitor.IsBusy)
            return;
        IReadOnlyList<string> paths = path is null ? GitRepositoriesPreferences.Load() : [path];
        GitRefreshSummary result = await Monitor.RefreshAsync(paths, mode);
        if (!_loaded || !ExtensionEnabled.IsOn)
            return;
        RenderClones();
        if (mode != GitRefreshMode.Inspect)
        {
            string detail = result.Failed > 0
                ? CoreTools.Translate("{0} repositories could not be checked. See the status on each clone.", result.Failed)
                : mode == GitRefreshMode.Update
                    ? CoreTools.Translate("{0} repositories updated. {1} were left alone.", result.Updated, result.Refused)
                    : T("Repository checks finished.");
            ShowNotice(T("Git Repositories"), detail,
                result.Failed > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success);
        }
        await LoadDetailsAsync();
    }

    private void RenderClones()
    {
        if (!_loaded || !ExtensionEnabled.IsOn)
            return;
        _rendering = true;
        try
        {
            Clones.Items.Clear();
            var paths = GitRepositoriesPreferences.Load();
            var sorted = Sort.SelectedIndex switch
            {
                1 => paths.OrderBy(p => Path.GetFileName(p), StringComparer.CurrentCultureIgnoreCase),
                2 => paths.OrderByDescending(p => Path.GetFileName(p), StringComparer.CurrentCultureIgnoreCase),
                3 => paths.OrderByDescending(p => _sizes.GetValueOrDefault(p) ?? -1),
                4 => paths.OrderBy(p => _sizes.GetValueOrDefault(p) ?? long.MaxValue),
                _ => paths.AsEnumerable(),
            };

            foreach (string path in sorted)
            {
                Monitor.Statuses.TryGetValue(path, out GitRepositoryStatus? status);
                var content = new StackPanel { Spacing = 4 };
                content.Children.Add(Label(Path.GetFileName(path)));
                content.Children.Add(Label(path, selectable: true));
                content.Children.Add(Label(FormatStatus(status)));
                if (_sizes.TryGetValue(path, out long? bytes) && bytes is long size)
                    content.Children.Add(Label(CoreTools.Translate("{0} on disk including worktrees", CoreTools.FormatAsSize(size))));
                var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                commands.Children.Add(ButtonFor("Open folder", () => OpenFolderAsync(path)));
                Button check = ButtonFor(status?.RemoteRefreshFailed == true ? "Retry" : "Check",
                    () => RefreshAsync(GitRefreshMode.Check, path));
                check.IsEnabled = !_busy && !Monitor.IsBusy;
                commands.Children.Add(check);
                Button update = ButtonFor("Update", () => RefreshAsync(GitRefreshMode.Update, path));
                update.IsEnabled = !_busy && !Monitor.IsBusy && status?.CanUpdate == true;
                commands.Children.Add(update);
                Button branch = ButtonFor("Target branch", () => SelectBranchAsync(path, status?.DefaultBranch));
                branch.IsEnabled = !_busy && !Monitor.IsBusy;
                commands.Children.Add(branch);
                Button remove = ButtonFor("Remove from list", () => RemoveFromListAsync(path));
                remove.IsEnabled = !_busy && !Monitor.IsBusy;
                commands.Children.Add(remove);
                content.Children.Add(commands);
                var row = new ListViewItem { Content = content, Tag = path, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                Clones.Items.Add(row);
                if (_selectedPath is not null && GitRepositoryService.SamePath(path, _selectedPath))
                    Clones.SelectedItem = row;
            }
            EmptyClones.Visibility = Clones.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            SetEnabledControls();
        }
        finally
        {
            _rendering = false;
        }
    }

    private static string FormatStatus(GitRepositoryStatus? status)
    {
        string detail = status?.State switch
        {
            null => T("Not checked yet"),
            GitRepositoryState.UpToDate => T("Up to date"),
            GitRepositoryState.Behind => CoreTools.Translate("{0} commits behind", status.Behind),
            GitRepositoryState.Ahead => CoreTools.Translate("{0} local commits not on the remote", status.Ahead),
            GitRepositoryState.Diverged => CoreTools.Translate("Diverged from {0}", status.TrackingRef ?? ""),
            GitRepositoryState.HasLocalChanges => T("Has local changes"),
            GitRepositoryState.NotOnDefaultBranch => CoreTools.Translate("On {0} instead of {1}",
                status.CurrentBranch ?? "", status.DefaultBranch ?? ""),
            GitRepositoryState.DetachedHead => T("No branch checked out"),
            GitRepositoryState.NoUpstream => T("No remote branch to follow"),
            GitRepositoryState.Error when status.RemoteRefreshFailed => T("Could not refresh from remote"),
            _ => T("Could not be checked"),
        };
        if (status?.Error is { } error && !string.IsNullOrWhiteSpace(error))
            detail += Environment.NewLine + GitError.Summarize(error);
        return status?.CurrentBranch is { Length: > 0 } currentBranch
            ? $"{currentBranch}  ·  {detail}" : detail;
    }

    private Button ButtonFor(string text, Func<Task> action)
    {
        var button = new Button { Content = T(text) };
        button.Click += async (_, _) => await RunActionAsync(action);
        return button;
    }

    private void ShowNotice(string title, string detail, InfoBarSeverity severity)
    {
        if (!_loaded)
            return;
        Notice.Title = title;
        Notice.Message = detail;
        Notice.Severity = severity;
        Notice.IsOpen = true;
    }

    private static TextBlock Label(string value, bool selectable = false) => new()
    {
        Text = value,
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = selectable,
    };

    private static string T(string value) => CoreTools.Translate(value);
}
