using System.Globalization;
using Microsoft.UI.Xaml;
using UniGetUI.Core.SettingsEngine;
using UniGetUI.PackageEngine.PackageLoader;
using UniGetUI.Pages.SettingsPages.GeneralPages;

namespace UniGetUI.Interface;

public sealed partial class MainView
{
    private void InitializeClassicExtensions()
    {
        RegisterMoreExtension(
            PageType.AgentSkills,
            "Agent Skills & Plugins",
            "\uE7BE",
            () => new AgentSkillsPage(),
            Settings.Get(Settings.K.EnableAgentSkills)
        );
        RegisterMoreExtension(
            PageType.GitRepositories,
            "Git Repositories",
            "\uE8F1",
            () => new GitRepositoriesPage(),
            Settings.Get(Settings.K.EnableGitRepositories)
        );
        RegisterMoreExtension(
            PageType.Drivers,
            "Drivers",
            "\uE950",
            () => new DriversPage(),
            Settings.Get(Settings.K.EnableDrivers)
        );

        BrowseMoreExtensions = () => OpenSettingsPage(typeof(ExtensionsPage));
        Loaded += OnClassicExtensionsLoaded;
        Unloaded += OnClassicExtensionsUnloaded;
    }

    private void OnClassicExtensionsLoaded(object sender, RoutedEventArgs args)
    {
        ExtensionsPage.ExtensionChanged += OnClassicExtensionChanged;
        Interface_P.NavigationResetRequested += ResetMoreNavigation;
        DriversPage.AvailableCountChanged += UpdateDriversBadge;
        UpgradablePackagesLoader.Instance.FinishedLoading += CheckForDriverUpdates;
        GitRepositoriesPage.StartMonitoring(DispatcherQueue);
        GitRepositoriesPage.StatusChanged += UpdateGitRepositoriesBadge;
        UpdateGitRepositoriesBadge(null, EventArgs.Empty);
        UpdateDriversBadge(DriversPage.AvailableCount);
    }

    private void OnClassicExtensionsUnloaded(object sender, RoutedEventArgs args)
    {
        ExtensionsPage.ExtensionChanged -= OnClassicExtensionChanged;
        Interface_P.NavigationResetRequested -= ResetMoreNavigation;
        DriversPage.AvailableCountChanged -= UpdateDriversBadge;
        GitRepositoriesPage.StatusChanged -= UpdateGitRepositoriesBadge;
        UpgradablePackagesLoader.Instance.FinishedLoading -= CheckForDriverUpdates;
        DriversPage.StopBackgroundChecks();
    }

    private void CheckForDriverUpdates(object? sender, EventArgs args)
    {
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (!MainApp.Instance.IsQuitting)
                _ = DriversPage.CheckForUpdatesInBackgroundAsync();
        });
    }

    private void UpdateDriversBadge(int count) =>
        SetMoreBadge(PageType.Drivers, count > 0 ? count.ToString(CultureInfo.CurrentCulture) : null);

    private void UpdateGitRepositoriesBadge(object? sender, EventArgs args)
    {
        int count = Settings.Get(Settings.K.EnableGitRepositories) ? GitRepositoriesPage.BehindCount : 0;
        SetMoreBadge(PageType.GitRepositories, count > 0 ? count.ToString(CultureInfo.CurrentCulture) : null);
    }

    private void OnClassicExtensionChanged(Settings.K key, bool enabled)
    {
        switch (key)
        {
            case Settings.K.EnableAgentSkills:
                SetMoreExtensionEnabled(PageType.AgentSkills, enabled);
                break;
            case Settings.K.EnableGitRepositories:
                SetMoreExtensionEnabled(PageType.GitRepositories, enabled);
                break;
            case Settings.K.EnableDrivers:
                SetMoreExtensionEnabled(PageType.Drivers, enabled);
                if (enabled)
                    _ = DriversPage.CheckForUpdatesInBackgroundAsync();
                else
                    DriversPage.StopBackgroundChecks();
                break;
        }
    }
}
