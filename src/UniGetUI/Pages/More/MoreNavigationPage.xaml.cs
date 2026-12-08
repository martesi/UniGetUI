using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using UniGetUI.Core.Data;
using UniGetUI.Core.Tools;

namespace UniGetUI.Pages.More;

internal sealed record MoreTile(string Id, string Title, string Glyph, Action Invoke);

public sealed partial class MoreNavigationPage : Page
{
    private const double MinimumTileWidth = 180;
    private const int MaximumColumns = 4;
    private readonly Dictionary<string, (Button Tile, InfoBadge? Badge, string Title)> _tiles = [];
    private readonly Action<string> _pin;
    private IReadOnlyList<MoreTile> _morePages = [];
    private IReadOnlyList<MoreTile> _sidebarPages = [];
    private readonly Action<string, string?, bool> _reorder;
    private readonly Action _browseExtensions;
    private readonly Action _checkUpdates;
    private readonly Action _quit;
    private readonly Action<FrameworkElement, string?, Action<string, bool>, bool> _configureDrag;

    internal MoreNavigationPage(
        IEnumerable<MoreTile> tools,
        Action<string> pin,
        Action<string, string?, bool> reorder,
        Action browseExtensions,
        Action checkUpdates,
        Action quit,
        Action<FrameworkElement, string?, Action<string, bool>, bool> configureDrag
    )
    {
        InitializeComponent();
        _pin = pin;
        _reorder = reorder;
        _browseExtensions = browseExtensions;
        _checkUpdates = checkUpdates;
        _quit = quit;
        _configureDrag = configureDrag;

        PageTitle.Text = CoreTools.Translate("More");
        SidebarPagesButton.Content = CoreTools.Translate("Pages in the sidebar");
        ToolTipService.SetToolTip(SidebarPagesButton,
            CoreTools.Translate("Checked pages appear in the sidebar. Unchecked pages appear here."));
        PagesTitle.Text = CoreTools.Translate("Pages");
        ToolsTitle.Text = CoreTools.Translate("Tools");
        VersionText.Text = CoreTools.Translate("UniGetUI Version {0}", CoreData.VersionName);
        BrowseExtensionsButton.Content = CoreTools.Translate("Browse extensions");
        CheckUpdatesButton.Content = CoreTools.Translate("Check for UniGetUI updates");
        QuitButton.Content = CoreTools.Translate("Quit UniGetUI");
        AutomationProperties.SetAutomationId(this, "MoreNavigationPage");

        foreach (MoreTile tool in tools)
            ToolTiles.Children.Add(CreateTile(tool, movable: false));

        _configureDrag(this, null, (page, _) => _reorder(page, null, false), false);

        PageTiles.SizeChanged += (_, _) => ArrangeTiles(PageTiles);
        ToolTiles.SizeChanged += (_, _) => ArrangeTiles(ToolTiles);
        Loaded += (_, _) =>
        {
            ArrangeTiles(PageTiles);
            ArrangeTiles(ToolTiles);
        };
    }

    private void SidebarPagesMenu_Opening(object sender, object args)
    {
        SidebarPagesMenu.Items.Clear();
        foreach (MoreTile page in _sidebarPages)
            AddSidebarPageOption(page, pinned: true);
        foreach (MoreTile page in _morePages)
            AddSidebarPageOption(page, pinned: false);
    }

    private void AddSidebarPageOption(MoreTile page, bool pinned)
    {
        var item = new ToggleMenuFlyoutItem { Text = CoreTools.Translate(page.Title), IsChecked = pinned };
        item.Click += (_, _) =>
        {
            if (pinned)
                _reorder(page.Id, null, false);
            else
                _pin(page.Id);
        };
        SidebarPagesMenu.Items.Add(item);
    }

    internal void SetPages(
        IReadOnlyList<MoreTile> pages, IReadOnlyList<MoreTile> sidebarPages,
        IReadOnlyList<string> availableExtensions
    )
    {
        _morePages = pages;
        _sidebarPages = sidebarPages;
        _tiles.Clear();
        PageTiles.Children.Clear();

        string[] ids = [.. pages.Select(page => page.Id)];
        for (int i = 0; i < pages.Count; i++)
        {
            MoreTile page = pages[i];
            Button tile = CreateTile(page, movable: true);
            var menu = new MenuFlyout();
            AddMenuItem(menu, "Pin to the navigation menu", () => _pin(page.Id));
            if (i > 0)
            {
                string previous = ids[i - 1];
                AddMenuItem(menu, "Move earlier", () => _reorder(page.Id, previous, false));
            }
            if (i < pages.Count - 1)
            {
                string next = ids[i + 1];
                AddMenuItem(menu, "Move later", () => _reorder(page.Id, next, true));
            }
            tile.ContextFlyout = menu;
            _configureDrag(tile, page.Id, (source, after) => _reorder(source, page.Id, after), false);
            PageTiles.Children.Add(tile);
        }

        bool empty = pages.Count == 0;
        PagesTitle.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        EmptyCard.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        BrowseExtensionsButton.Visibility = availableExtensions.Count > 0
            ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = CoreTools.Translate(availableExtensions.Count > 0
            ? "Add more pages" : "Keep the navigation menu short");
        EmptyText.Text = availableExtensions.Count > 0
            ? CoreTools.Translate(
                "Turn on extensions such as {0} to add their pages here. You can also drag a page from the navigation menu onto More, or right-click it, to keep it here.",
                string.Join(", ", availableExtensions.Select(name => CoreTools.Translate(name))))
            : CoreTools.Translate(
                "Drag a page from the navigation menu onto More, or right-click it, to keep it here instead.");
        ArrangeTiles(PageTiles);
    }

    internal void SetBadge(string id, string? value)
    {
        if (!_tiles.TryGetValue(id, out var entry) || entry.Badge is not { } badge)
            return;

        bool visible = !string.IsNullOrEmpty(value);
        badge.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        badge.Value = int.TryParse(value, out int count) && count > 0 ? count : -1;
        AutomationProperties.SetName(
            entry.Tile, visible && badge.Value > 0 ? $"{entry.Title} ({badge.Value})" : entry.Title);
    }

    internal void FocusTile(string id)
    {
        if (_tiles.TryGetValue(id, out var entry))
            entry.Tile.Focus(FocusState.Programmatic);
    }

    private Button CreateTile(MoreTile tile, bool movable)
    {
        string title = CoreTools.Translate(tile.Title);
        var panel = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        panel.ColumnDefinitions.Add(new ColumnDefinition());
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition());
        panel.Children.Add(new FontIcon
        {
            Glyph = tile.Glyph,
            FontSize = 24,
            HorizontalAlignment = HorizontalAlignment.Left,
        });
        var label = new TextBlock
        {
            Text = title,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Bottom,
            MaxLines = 2,
        };
        Grid.SetRow(label, 1);
        Grid.SetColumnSpan(label, 2);
        panel.Children.Add(label);
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MinHeight = 100,
            Padding = new Thickness(12),
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Content = panel,
        };
        ToolTipService.SetToolTip(button, title);
        AutomationProperties.SetName(button, title);
        AutomationProperties.SetAutomationId(button, $"MoreTile{tile.Id}");
        button.Click += (_, _) => tile.Invoke();

        if (movable)
        {
            var badge = new InfoBadge { Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(badge, 1);
            panel.Children.Add(badge);
            _tiles.Add(tile.Id, (button, badge, title));
        }

        return button;
    }

    private static void ArrangeTiles(Grid grid)
    {
        int columns = Math.Clamp((int)(grid.ActualWidth / MinimumTileWidth), 1, MaximumColumns);
        int rows = (grid.Children.Count + columns - 1) / columns;
        if (grid.ColumnDefinitions.Count != columns)
        {
            grid.ColumnDefinitions.Clear();
            for (int i = 0; i < columns; i++)
                grid.ColumnDefinitions.Add(new ColumnDefinition());
        }
        if (grid.RowDefinitions.Count != rows)
        {
            grid.RowDefinitions.Clear();
            for (int i = 0; i < rows; i++)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        for (int i = 0; i < grid.Children.Count; i++)
        {
            if (grid.Children[i] is not FrameworkElement tile) continue;
            Grid.SetRow(tile, i / columns);
            Grid.SetColumn(tile, i % columns);
        }
    }

    private static void AddMenuItem(MenuFlyout flyout, string name, Action invoke)
    {
        var item = new MenuFlyoutItem { Text = CoreTools.Translate(name) };
        item.Click += (_, _) => invoke();
        flyout.Items.Add(item);
    }

    private void BrowseExtensions_Click(object sender, RoutedEventArgs e) => _browseExtensions();
    private void CheckUpdates_Click(object sender, RoutedEventArgs e) => _checkUpdates();
    private void Quit_Click(object sender, RoutedEventArgs e) => _quit();
}
