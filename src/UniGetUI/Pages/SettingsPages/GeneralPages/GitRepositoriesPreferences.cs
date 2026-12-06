using System.Globalization;
using UniGetUI.Core.SettingsEngine;
using UniGetUI.Extensions.GitRepositories;

namespace UniGetUI.Pages.SettingsPages.GeneralPages;

internal static class GitRepositoriesPreferences
{
    private static string ListName => Settings.ResolveKey(Settings.K.GitRepositories);

    public static IReadOnlyList<string> Load() => Settings.GetList<string>(ListName) ?? [];

    public static bool Add(string path)
    {
        List<string> paths = [.. Load()];
        if (paths.Any(existing => GitRepositoryService.SamePath(existing, path)))
            return false;

        paths.Add(path);
        Settings.SetList(ListName, paths);
        return true;
    }

    public static void Remove(string path)
    {
        Settings.SetList(ListName, Load().Where(p => !GitRepositoryService.SamePath(p, path)).ToList());
        SetBranch(path, null);
    }

    public static string? GetBranch(string path) =>
        Settings.GetDictionaryItem<string, string>(Settings.K.GitRepositoryBranches, path);

    public static void SetBranch(string path, string? branch)
    {
        if (string.IsNullOrWhiteSpace(branch))
            Settings.RemoveDictionaryKey<string, string>(Settings.K.GitRepositoryBranches, path);
        else
            Settings.SetDictionaryItem(Settings.K.GitRepositoryBranches, path, branch.Trim());
    }

    public static readonly int[] CheckIntervals = [0, 15, 30, 60, 240];

    public static int CheckIntervalMinutes
    {
        get => int.TryParse(
            Settings.GetValue(Settings.K.GitRepositoriesCheckInterval), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out int minutes
        ) && CheckIntervals.Contains(minutes) ? minutes : 0;
        set => Settings.SetValue(
            Settings.K.GitRepositoriesCheckInterval,
            value > 0 ? value.ToString(CultureInfo.InvariantCulture) : ""
        );
    }

    public static bool AutoUpdate
    {
        get => Settings.Get(Settings.K.GitRepositoriesAutoUpdate);
        set => Settings.Set(Settings.K.GitRepositoriesAutoUpdate, value);
    }

    public static bool ShowBranches
    {
        get => Settings.GetValue(Settings.K.GitRepositoriesDetailsView) == "branches";
        set => Settings.SetValue(Settings.K.GitRepositoriesDetailsView, value ? "branches" : "");
    }
}
