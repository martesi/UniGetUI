using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using UniGetUI.Core.SettingsEngine;
using UniGetUI.Core.Tools;

namespace UniGetUI.Pages.SettingsPages.GeneralPages;

public sealed partial class ExtensionsPage : Page, ISettingsPage
{
    public bool CanGoBack => true;

    public string ShortTitle => CoreTools.Translate("Extensions");

    public event EventHandler? RestartRequired
    {
        add { }
        remove { }
    }

    public event EventHandler<Type>? NavigationRequested;

    internal static event Action<Settings.K, bool>? ExtensionChanged;

    internal static void SetExtensionEnabled(Settings.K key, bool enabled)
    {
        if (Settings.Get(key) == enabled)
            return;

        Settings.Set(key, enabled);
        ExtensionChanged?.Invoke(key, enabled);
    }

    public ExtensionsPage()
    {
        InitializeComponent();
        BindExtension(AgentSkillsToggle, AgentSkillsOpen, "Agent Skills & Plugins", Settings.K.EnableAgentSkills, typeof(AgentSkillsPage));
        BindExtension(GitRepositoriesToggle, GitRepositoriesOpen, "Git Repositories", Settings.K.EnableGitRepositories, typeof(GitRepositoriesPage));
        BindExtension(DriversToggle, DriversOpen, "Drivers", Settings.K.EnableDrivers, typeof(DriversPage));
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        RefreshExtension(AgentSkillsToggle, AgentSkillsOpen, Settings.K.EnableAgentSkills);
        RefreshExtension(GitRepositoriesToggle, GitRepositoriesOpen, Settings.K.EnableGitRepositories);
        RefreshExtension(DriversToggle, DriversOpen, Settings.K.EnableDrivers);
    }

    private static void RefreshExtension(ToggleSwitch toggle, Button open, Settings.K key)
    {
        toggle.IsOn = Settings.Get(key);
        open.IsEnabled = toggle.IsOn;
    }

    private void BindExtension(ToggleSwitch toggle, Button open, string title, Settings.K key, Type page)
    {
        string name = CoreTools.Translate(title);
        toggle.Header = name;
        AutomationProperties.SetName(toggle, name);
        open.Content = CoreTools.Translate("Open");
        AutomationProperties.SetName(open, name);
        RefreshExtension(toggle, open, key);
        toggle.Toggled += (_, _) =>
        {
            SetExtensionEnabled(key, toggle.IsOn);
            open.IsEnabled = toggle.IsOn;
        };
        open.Click += (_, _) => NavigationRequested?.Invoke(this, page);
    }
}
