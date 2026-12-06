using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using UniGetUI.Core.SettingsEngine;
using UniGetUI.Core.Tools;

namespace UniGetUI.Pages.SettingsPages.GeneralPages;

public sealed class ExtensionsPage : Page, ISettingsPage
{
    private readonly StackPanel _entries = new() { Spacing = 12 };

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
        Content = new ScrollViewer { Content = _entries };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _entries.Children.Clear();
        AddExtension("Agent Skills & Plugins", Settings.K.EnableAgentSkills, typeof(AgentSkillsPage));
        AddExtension("Git Repositories", Settings.K.EnableGitRepositories, typeof(GitRepositoriesPage));
        AddExtension("Drivers", Settings.K.EnableDrivers, typeof(DriversPage));
    }

    private void AddExtension(string title, Settings.K key, Type page)
    {
        string name = CoreTools.Translate(title);
        var toggle = new ToggleSwitch
        {
            Header = name,
            IsOn = Settings.Get(key),
        };
        AutomationProperties.SetAutomationId(toggle, key.ToString());
        var open = new Button
        {
            Content = CoreTools.Translate("Open"),
            IsEnabled = toggle.IsOn,
        };
        AutomationProperties.SetName(open, name);
        AutomationProperties.SetAutomationId(open, $"Open{key}");
        toggle.Toggled += (_, _) =>
        {
            SetExtensionEnabled(key, toggle.IsOn);
            open.IsEnabled = toggle.IsOn;
        };
        open.Click += (_, _) => NavigationRequested?.Invoke(this, page);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.Add(toggle);
        row.Children.Add(open);
        _entries.Children.Add(row);
    }
}
