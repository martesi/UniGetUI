using Microsoft.UI.Dispatching;
using UniGetUI.Core.Logging;
using UniGetUI.Core.SettingsEngine;
using UniGetUI.Extensions.GitRepositories;

namespace UniGetUI.Pages.SettingsPages.GeneralPages;

/// <summary>Session-wide repository checks. Opening the page only inspects local state.</summary>
internal sealed class GitRepositoriesMonitor
{
    public static GitRepositoriesMonitor Instance { get; } = new();

    private DispatcherQueueTimer? _timer;
    private CancellationTokenSource? _check;
    private readonly Dictionary<string, GitRepositoryStatus> _statuses =
        new(StringComparer.OrdinalIgnoreCase);

    public GitRepositoryService Git { get; } = new();
    public IReadOnlyDictionary<string, GitRepositoryStatus> Statuses => _statuses;
    public bool IsBusy => _check is not null;
    public bool InteractiveBusy { get; set; }
    public int BehindCount => _statuses.Values.Count(status => status.CanUpdate);
    public event EventHandler? Changed;

    public void Start(DispatcherQueue dispatcher)
    {
        if (_timer is null)
        {
            _timer = dispatcher.CreateTimer();
            _timer.Tick += async (_, _) =>
                await RefreshAsync(GitRepositoriesPreferences.Load(), GitRefreshMode.Scheduled);
            ExtensionsPage.ExtensionChanged += (key, _) =>
            {
                if (key == Settings.K.EnableGitRepositories)
                    ReloadPreferences();
            };
        }
        ReloadPreferences();
    }

    public void ReloadPreferences()
    {
        _timer?.Stop();
        bool enabled = Settings.Get(Settings.K.EnableGitRepositories);
        int interval = GitRepositoriesPreferences.CheckIntervalMinutes;
        if (!enabled)
        {
            _check?.Cancel();
            _statuses.Clear();
        }
        else if (_timer is not null && interval > 0)
        {
            _timer.Interval = TimeSpan.FromMinutes(interval);
            _timer.Start();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Forget(string path)
    {
        _statuses.Remove(path);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task<GitRefreshSummary> RefreshAsync(
        IReadOnlyList<string> paths, GitRefreshMode mode
    )
    {
        if (IsBusy || (mode == GitRefreshMode.Scheduled && InteractiveBusy) ||
            paths.Count == 0 || !Settings.Get(Settings.K.EnableGitRepositories))
            return new GitRefreshSummary();

        using var check = new CancellationTokenSource();
        _check = check;
        Changed?.Invoke(this, EventArgs.Empty);
        var summary = new GitRefreshSummary();
        try
        {
            // Only the dispatcher thread reads/writes settings and publishes UI-facing status.
            var targets = paths.Select(path => (Path: path, Branch: GitRepositoriesPreferences.GetBranch(path))).ToArray();
            bool auto = mode == GitRefreshMode.Scheduled && GitRepositoriesPreferences.AutoUpdate;
            foreach (var batch in targets.Chunk(4))
            {
                var results = await Task.WhenAll(batch.Select(async target =>
                {
                    try
                    {
                        GitRepositoryStatus status;
                        GitUpdateOutcome? outcome = null;
                        if (mode == GitRefreshMode.Update)
                        {
                            GitUpdateResult result = await Git.UpdateAsync(target.Path,
                                defaultBranch: target.Branch, cancellationToken: check.Token);
                            status = result.Status;
                            outcome = result.Outcome;
                            if (outcome == GitUpdateOutcome.Failed)
                                status = status with { State = GitRepositoryState.Error, Error = result.Output };
                        }
                        else
                        {
                            status = mode == GitRefreshMode.Inspect
                                ? await Git.InspectAsync(target.Path, target.Branch, check.Token)
                                : await Git.CheckAsync(target.Path, target.Branch, check.Token);
                            if (auto && status.CanUpdate)
                            {
                                GitUpdateResult result = await Git.UpdateAsync(
                                    target.Path, fetch: false, defaultBranch: target.Branch,
                                    cancellationToken: check.Token);
                                status = result.Status;
                                outcome = result.Outcome;
                                if (outcome == GitUpdateOutcome.Failed)
                                    status = status with { State = GitRepositoryState.Error, Error = result.Output };
                            }
                        }
                        return (target.Path, Status: status, Outcome: outcome);
                    }
                    catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException)
                    {
                        Logger.Warn(ex);
                        return (target.Path, Status: new GitRepositoryStatus(
                            target.Path, GitRepositoryState.Error, Error: ex.Message), Outcome: (GitUpdateOutcome?)null);
                    }
                }));
                check.Token.ThrowIfCancellationRequested();
                foreach (var result in results)
                {
                    var status = result.Status;
                    if (mode == GitRefreshMode.Inspect &&
                        _statuses.TryGetValue(result.Path, out var old) && old.RemoteRefreshFailed)
                        status = status with
                        {
                            State = GitRepositoryState.Error,
                            Error = status.Error ?? old.Error,
                            RemoteRefreshFailed = true,
                        };
                    _statuses[result.Path] = status;
                    summary = summary.Add(status, result.Outcome);
                }
            }
        }
        catch (OperationCanceledException) when (check.IsCancellationRequested) { }
        finally
        {
            _check = null;
            Changed?.Invoke(this, EventArgs.Empty);
        }
        return summary;
    }
}

internal enum GitRefreshMode { Inspect, Check, Update, Scheduled }

internal sealed record GitRefreshSummary(int Updated = 0, int Failed = 0, int Refused = 0)
{
    public GitRefreshSummary Add(GitRepositoryStatus status, GitUpdateOutcome? outcome) => this with
    {
        Updated = Updated + (outcome == GitUpdateOutcome.Updated ? 1 : 0),
        Failed = Failed + (status.State == GitRepositoryState.Error ? 1 : 0),
        Refused = Refused + (outcome == GitUpdateOutcome.Refused ? 1 : 0),
    };
}
