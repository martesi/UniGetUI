using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using UniGetUI.Controls;
using UniGetUI.Core.SettingsEngine;
using UniGetUI.Core.Tools;
using UniGetUI.Interface.Pages;
using UniGetUI.Pages.DialogPages;
using UniGetUI.Pages.More;
using UniGetUI.Pages.SettingsPages;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace UniGetUI.Interface;

public sealed partial class MainView
{
    private const string NavigationDragFormat = "UniGetUI.Classic.NavigationPage";
    private sealed record NavigationTile(MoreTile Tile, CustomNavViewItem Item, Func<Page>? CreatePage);

    private readonly Dictionary<PageType, NavigationTile> _movablePages = [];
    private readonly Dictionary<PageType, Page> _extensionPages = [];
    private readonly HashSet<PageType> _enabledExtensions = [];
    private readonly Dictionary<PageType, string> _extensionBadges = [];
    private NavigationPlacement _navigationPlacement = null!;
    private MoreNavigationPage? _morePage;
    private ManagerHealthPage? _moreManagerHealthPage;
    private readonly InfoBadge _moreBadge = new() { Visibility = Visibility.Collapsed };
    private string? _draggingPage;

    internal Action? BrowseMoreExtensions { get; set; }

    private void InitializeMoreNavigation()
    {
        _navigationPlacement = new NavigationPlacement(
            Settings.GetValue(Settings.K.NavigationPageOrder),
            Settings.GetValue(Settings.K.NavigationMorePages),
            Settings.GetValue(Settings.K.NavigationKnownPages)
        );
        AddMovablePage(PageType.Discover, "Discover Packages", "\uF6FA", DiscoverNavBtn);
        AddMovablePage(PageType.Updates, "Software Updates", "\uE895", UpdatesNavBtn);
        AddMovablePage(PageType.Installed, "Installed Packages", "\uE977", InstalledNavBtn);
        AddMovablePage(PageType.Bundles, "Package Bundles", "\uF133", BundlesNavBtn);
        SettingsNavBtn.ContextFlyout = CreateSidebarVisibilityMenu();
        ManagersNavBtn.ContextFlyout = CreateSidebarVisibilityMenu();
        MoreNavBtn.ContextFlyout = CreateSidebarVisibilityMenu();
        var paneMenu = CreateSidebarVisibilityMenu();
        NavView.ContextRequested += (_, args) =>
        {
            // The NavigationView also contains the active page. Restrict the
            // fallback to blank pane space; items supply their own flyouts.
            if (args.Handled || _draggingPage is not null
                || NavView.PaneDisplayMode == NavigationViewPaneDisplayMode.Top
                || (!NavView.IsPaneOpen && NavView.DisplayMode == NavigationViewDisplayMode.Minimal)
                || !args.TryGetPosition(NavView, out var point))
                return;

            double paneWidth = NavView.IsPaneOpen ? NavView.OpenPaneLength : NavView.CompactPaneLength;
            double paneX = NavView.FlowDirection == FlowDirection.RightToLeft
                ? NavView.ActualWidth - point.X : point.X;
            if (paneX < 0 || paneX >= paneWidth)
                return;

            args.Handled = true;
            paneMenu.ShowAt(NavView, point);
        };
        NavView.ContextCanceled += (_, _) => paneMenu.Hide();

        MoreNavBtn.InfoBadge = _moreBadge;
        ConfigureNavigationDrag(MoreNavBtn, null, (page, _) => MoveToMore(page), vertical: true);
        RefreshMoreNavigation();
    }

    internal void RegisterMoreExtension(PageType page, string title, string glyph, Func<Page> createPage, bool enabled)
    {
        var item = new CustomNavViewItem
        {
            Tag = page,
            Text = title,
            GlyphIcon = glyph,
            FontSize = 14,
        };
        AddMovablePage(page, title, glyph, item, createPage);
        SetMoreExtensionEnabled(page, enabled);
    }

    internal void SetMoreExtensionEnabled(PageType page, bool enabled)
    {
        if (!_movablePages.TryGetValue(page, out NavigationTile? entry) || entry.CreatePage is null)
            return;

        if (enabled)
        {
            _enabledExtensions.Add(page);
            if (_navigationPlacement.ObserveEnabledExtension(page.ToString()))
                SaveNavigationPlacement();
        }
        else
        {
            _enabledExtensions.Remove(page);
            int removed = NavigationHistory.RemoveAll(item => item == page);
            if (CurrentPage_t == page)
                NavigateTo(PageType.More, toHistory: false);
            if (removed > 0)
            {
                CanGoBackChanged?.Invoke(this, NavigationHistory.Count > 0
                    || (ContentFrame.Content as IInnerNavigationPage)?.CanGoBack() == true);
            }
        }
        RefreshMoreNavigation();
    }

    internal void SetMoreBadge(PageType page, string? badge)
    {
        if (string.IsNullOrEmpty(badge))
            _extensionBadges.Remove(page);
        else
            _extensionBadges[page] = badge;

        if (_movablePages.TryGetValue(page, out NavigationTile? entry))
        {
            entry.Item.InfoBadge ??= new InfoBadge();
            entry.Item.InfoBadge.Visibility = string.IsNullOrEmpty(badge)
                ? Visibility.Collapsed : Visibility.Visible;
            entry.Item.InfoBadge.Value = int.TryParse(badge, out int count) && count > 0 ? count : -1;
        }
        RefreshMoreBadges();
    }

    internal void ResetMoreNavigation()
    {
        _navigationPlacement.Reset();
        SaveNavigationPlacement();
        RefreshMoreNavigation();
    }

    private void AddMovablePage(PageType page, string title, string glyph, CustomNavViewItem item, Func<Page>? createPage = null)
    {
        string id = page.ToString();
        _movablePages.Add(page, new NavigationTile(new MoreTile(id, title, glyph, () => NavigateTo(page)), item, createPage));
        var move = new MenuFlyoutItem { Text = CoreTools.Translate("Move to the More page") };
        move.Click += (_, _) => MoveToMore(id);
        var menu = new MenuFlyout();
        menu.Items.Add(move);
        AddSidebarReorder(item, menu, id, earlier: true);
        AddSidebarReorder(item, menu, id, earlier: false);
        menu.Opening += (_, _) => move.IsEnabled = _navigationPlacement.CanMoveToMore(id, AvailableMovablePages());
        item.ContextFlyout = CreateSidebarVisibilityMenu(menu);
        ConfigureNavigationDrag(item, id, (source, after) => MoveToSidebar(source, id, after), vertical: true);
    }

    private MenuFlyout CreateSidebarVisibilityMenu(MenuFlyout? menu = null)
    {
        MenuFlyout flyout = menu ?? new MenuFlyout();
        MenuFlyoutItemBase[] commands = [.. flyout.Items];
        flyout.Opening += (_, _) =>
        {
            flyout.Items.Clear();
            string[] available = AvailableMovablePages();
            string[] sidebar = _navigationPlacement.SidebarPages(available);
            foreach (string page in available)
            {
                bool shown = sidebar.Contains(page);
                var toggle = new ToggleMenuFlyoutItem
                {
                    Text = CoreTools.Translate(_movablePages[Enum.Parse<PageType>(page)].Tile.Title),
                    IsChecked = shown,
                    IsEnabled = !shown || sidebar.Length > 1,
                };
                AutomationProperties.SetAutomationId(toggle, $"SidebarVisibility{page}");
                toggle.RegisterPropertyChangedCallback(ToggleMenuFlyoutItem.IsCheckedProperty, (sender, _) =>
                {
                    bool show = ((ToggleMenuFlyoutItem)sender).IsChecked;
                    MainApp.Dispatcher.TryEnqueue(() =>
                    {
                        flyout.Hide();
                        if (show)
                            MoveToSidebar(page);
                        else
                            MoveToMore(page);
                    });
                });
                flyout.Items.Add(toggle);
            }

            flyout.Items.Add(new MenuFlyoutSeparator());
            var reset = new MenuFlyoutItem { Text = CoreTools.Translate("Reset the navigation menu") };
            reset.Click += (_, _) => ResetMoreNavigation();
            flyout.Items.Add(reset);

            if (commands.Length > 0)
            {
                flyout.Items.Add(new MenuFlyoutSeparator());
                foreach (MenuFlyoutItemBase command in commands)
                    flyout.Items.Add(command);
            }
        };
        return flyout;
    }

    private void AddSidebarReorder(CustomNavViewItem item, MenuFlyout menu, string page, bool earlier)
    {
        void Reorder()
        {
            if (_navigationPlacement.MoveSidebarByOne(page, AvailableMovablePages(), earlier))
                RefreshAfterSidebarMove(page);
        }

        var command = new MenuFlyoutItem
        {
            Text = CoreTools.Translate(earlier ? "Move earlier" : "Move later"),
            KeyboardAcceleratorTextOverride = earlier ? "Alt+Up" : "Alt+Down",
        };
        command.Click += (_, _) => Reorder();
        menu.Items.Add(command);

        var accelerator = new KeyboardAccelerator
        {
            Key = earlier ? VirtualKey.Up : VirtualKey.Down,
            Modifiers = VirtualKeyModifiers.Menu,
            ScopeOwner = item,
        };
        accelerator.Invoked += (_, args) =>
        {
            Reorder();
            args.Handled = true;
        };
        item.KeyboardAccelerators.Add(accelerator);
    }

    private Page GetExtensionPage(PageType page)
    {
        if (_extensionPages.TryGetValue(page, out Page? cachedPage))
            return cachedPage;
        if (!_movablePages.TryGetValue(page, out NavigationTile? entry) || entry.CreatePage is not { } factory)
            throw new InvalidDataException($"Unknown page type {page}");

        return _extensionPages[page] = factory();
    }

    private MoreNavigationPage GetMorePage()
    {
        if (_morePage is not null)
            return _morePage;

        MoreTile[] tools =
        [
            new("OwnLog", "UniGetUI Log", "\uE943", () => NavigateTo(PageType.OwnLog)),
            new("ManagerLog", "Package Manager logs", "\uE756", () => OpenManagerLogs()),
            new("OperationHistory", "Operation history", "\uE81C", () => NavigateTo(PageType.OperationHistory)),
            new("ManagerHealth", "Manager Health", "\uE95E", () => NavigateTo(PageType.ManagerHealth)),
            new("ReleaseNotes", "Release notes", "\uE789", () => _ = DialogHelper.ShowReleaseNotes()),
            new("Help", "Help", "\uE897", () => ShowHelp()),
            new("About", "About", "\uE946", () => _ = _aboutNavButton_Click()),
        ];

        _morePage = new MoreNavigationPage(
            tools,
            page => MoveToSidebar(page),
            MoveToMore,
            () =>
            {
                if (BrowseMoreExtensions is { } browse)
                    browse();
                else
                    NavigateTo(PageType.Settings);
            },
            CheckForUpdates,
            () => MainApp.Instance.DisposeAndQuit(),
            ConfigureNavigationDrag
        );
        RefreshMoreTiles(AvailableMovablePages());
        return _morePage;
    }

    private string[] AvailableMovablePages() =>
        [.. _movablePages.Where(pair => pair.Value.CreatePage is null || _enabledExtensions.Contains(pair.Key))
            .Select(pair => pair.Value.Tile.Id)];

    private void SaveNavigationPlacement()
    {
        Settings.SetValue(Settings.K.NavigationPageOrder, _navigationPlacement.SidebarOrder);
        Settings.SetValue(Settings.K.NavigationMorePages, _navigationPlacement.MoreOrder);
        Settings.SetValue(Settings.K.NavigationKnownPages, _navigationPlacement.KnownExtensions);
    }

    private void MoveToMore(string page, string? target = null, bool after = false)
    {
        if (!_navigationPlacement.MoveToMore(page, AvailableMovablePages(), target, after))
            return;

        SaveNavigationPlacement();
        RefreshMoreNavigation();
        MainApp.Dispatcher.TryEnqueue(() =>
        {
            if (CurrentPage_t == PageType.More)
                _morePage?.FocusTile(page);
            else if (CurrentPage_t.ToString() == page)
                MoreNavBtn.Focus(FocusState.Programmatic);
        });
    }

    private void MoveToSidebar(string page, string? target = null, bool after = false)
    {
        if (_navigationPlacement.MoveToSidebar(page, AvailableMovablePages(), target, after))
            RefreshAfterSidebarMove(page);
    }

    private void RefreshAfterSidebarMove(string page)
    {
        SaveNavigationPlacement();
        RefreshMoreNavigation();
        if (Enum.TryParse(page, out PageType type) && _movablePages.TryGetValue(type, out NavigationTile? entry))
            MainApp.Dispatcher.TryEnqueue(() => entry.Item.Focus(FocusState.Programmatic));
    }

    private void RefreshMoreNavigation()
    {
        string[] available = AvailableMovablePages();
        bool wasAutomatic = _lastNavItemSelectionWasAuto;
        try
        {
            _lastNavItemSelectionWasAuto = true;
            foreach (NavigationTile entry in _movablePages.Values)
                NavView.MenuItems.Remove(entry.Item);
            foreach (string page in _navigationPlacement.SidebarPages(available))
                NavView.MenuItems.Add(_movablePages[Enum.Parse<PageType>(page)].Item);
            SelectNavButtonForPage(CurrentPage_t);
        }
        finally
        {
            _lastNavItemSelectionWasAuto = wasAutomatic;
        }
        RefreshMoreTiles(available);
    }

    private void RefreshMoreTiles(string[] available)
    {
        _morePage?.SetPages(
            [.. _navigationPlacement.MorePages(available).Select(id => _movablePages[Enum.Parse<PageType>(id)].Tile)],
            [.. _navigationPlacement.SidebarPages(available).Select(id => _movablePages[Enum.Parse<PageType>(id)].Tile)],
            [.. _movablePages.Where(pair => pair.Value.CreatePage is not null && !_enabledExtensions.Contains(pair.Key))
                .Select(pair => pair.Value.Tile.Title)]
        );
        RefreshMoreBadges();
    }

    private void RefreshMoreBadges()
    {
        if (_navigationPlacement is null)
            return;

        bool showMoreBadge = false;
        foreach (string id in _navigationPlacement.MorePages(AvailableMovablePages()))
        {
            PageType page = Enum.Parse<PageType>(id);
            string? badge = page switch
            {
                PageType.Updates when UpdatesBadge.Value > 0 => UpdatesBadge.Value.ToString(),
                PageType.Bundles when BundlesPage.HasUnsavedChanges => "•",
                _ => _extensionBadges.GetValueOrDefault(page),
            };
            _morePage?.SetBadge(id, badge);
            showMoreBadge |= !string.IsNullOrEmpty(badge);
        }
        _moreBadge.Visibility = showMoreBadge ? Visibility.Visible : Visibility.Collapsed;
    }

    private PageType AdjacentSidebarPage(PageType page, bool backwards)
    {
        PageType[] pages =
        [
            .. NavView.MenuItems.OfType<CustomNavViewItem>().Select(item => item.Tag),
            PageType.Settings,
            PageType.Managers,
            PageType.More,
        ];
        int index = Array.IndexOf(pages, page);
        if (index < 0)
            return backwards ? pages[^1] : pages[0];

        return pages[(index + (backwards ? pages.Length - 1 : 1)) % pages.Length];
    }

    private void ConfigureNavigationDrag(
        FrameworkElement element,
        string? source,
        Action<string, bool> drop,
        bool vertical
    )
    {
        if (source is not null)
        {
            element.CanDrag = true;
            element.DragStarting += (_, args) =>
            {
                _draggingPage = source;
                args.Data.RequestedOperation = DataPackageOperation.Move;
                args.Data.SetData(NavigationDragFormat, source);
            };
            element.DropCompleted += (_, _) => _draggingPage = null;
        }

        element.AllowDrop = true;
        void DragOver(object sender, DragEventArgs args)
        {
            if (_draggingPage is not { } dragged || !args.DataView.Contains(NavigationDragFormat))
                return;

            args.AcceptedOperation = dragged == source ? DataPackageOperation.None : DataPackageOperation.Move;
            args.Handled = true;
        }
        element.DragOver += DragOver;
        element.DragEnter += DragOver;
        element.Drop += (_, args) =>
        {
            if (_draggingPage is not { } dragged || !args.DataView.Contains(NavigationDragFormat))
                return;

            args.AcceptedOperation = dragged == source ? DataPackageOperation.None : DataPackageOperation.Move;
            args.Handled = true;
            _draggingPage = null;
            if (dragged == source)
                return;

            var position = args.GetPosition(element);
            bool after = vertical ? position.Y > element.ActualHeight / 2
                : (position.X > element.ActualWidth / 2) == (element.FlowDirection == FlowDirection.LeftToRight);
            drop(dragged, after);
        };
    }
}
