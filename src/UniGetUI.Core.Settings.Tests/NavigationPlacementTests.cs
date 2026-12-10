using UniGetUI.Core.SettingsEngine;

namespace UniGetUI.Core.Settings.Tests;

public class NavigationPlacementTests
{
    private static readonly string[] PackagePages = ["Discover", "Updates", "Installed", "Bundles"];
    private static readonly string[] AllPages = [.. PackagePages, "AgentSkills", "Drivers"];

    [Fact]
    public void DefaultsKeepTheExistingSidebar()
    {
        var state = new NavigationPlacement("", "", "");

        Assert.Equal(PackagePages, state.SidebarPages(PackagePages));
        Assert.Empty(state.MorePages(PackagePages));
    }

    [Fact]
    public void NewlyEnabledExtensionsStartInMoreAndKeepTheirPlacement()
    {
        var state = new NavigationPlacement("", "", "");

        Assert.True(state.ObserveEnabledExtension("Drivers"));
        Assert.Equal(["Drivers"], state.MorePages(AllPages));
        Assert.True(state.MoveToSidebar("Drivers", AllPages, "Updates"));
        var reopened = new NavigationPlacement(state.SidebarOrder, state.MoreOrder, state.KnownExtensions);

        Assert.Empty(reopened.MorePages(PackagePages));
        Assert.False(reopened.ObserveEnabledExtension("Drivers"));
        Assert.Equal(["Discover", "Drivers", "Updates", "Installed", "Bundles"],
            reopened.SidebarPages([.. PackagePages, "Drivers"]));
    }

    [Fact]
    public void ReorderingMoreKeepsDisabledPagesAndRejectsPinnedTools()
    {
        var state = new NavigationPlacement("", "Installed, Drivers, Bundles, Installed", "Drivers");

        Assert.True(state.MoveToMore("Bundles", PackagePages, "Installed"));
        Assert.False(state.MoveToMore("Settings", PackagePages));
        Assert.False(state.MoveToMore("Managers", PackagePages));
        Assert.False(state.MoveToMore("More", PackagePages));
        Assert.Equal(["Bundles", "Installed", "Drivers"], state.MorePages(AllPages));
    }

    [Fact]
    public void KeyboardReorderMovesOnlyVisibleSidebarPagesWithoutWrapping()
    {
        var state = new NavigationPlacement("Discover,Drivers,Updates,Installed,Bundles", "Installed", "Drivers");

        Assert.False(state.MoveSidebarByOne("Discover", PackagePages, earlier: true));
        Assert.False(state.MoveSidebarByOne("Bundles", PackagePages, earlier: false));
        Assert.False(state.MoveSidebarByOne("Installed", PackagePages, earlier: true));
        Assert.False(state.MoveSidebarByOne("Drivers", PackagePages, earlier: false));
        Assert.False(state.MoveSidebarByOne("Settings", PackagePages, earlier: false));
        Assert.True(state.MoveSidebarByOne("Discover", PackagePages, earlier: false));
        Assert.Equal(["Updates", "Discover", "Bundles"], state.SidebarPages(PackagePages));
        Assert.Equal(["Installed"], state.MorePages(AllPages));
        Assert.True(state.MoveSidebarByOne("Discover", PackagePages, earlier: true));
        Assert.Equal(["Discover", "Updates", "Bundles"], state.SidebarPages(PackagePages));

        var reopened = new NavigationPlacement(state.SidebarOrder, state.MoreOrder, state.KnownExtensions);
        Assert.Equal(["Drivers", "Discover", "Updates", "Bundles", "AgentSkills"], reopened.SidebarPages(AllPages));
    }

    [Fact]
    public void KeepOneSidebarPageWhileAllowingMoreReorderAndPin()
    {
        var state = new NavigationPlacement("", "Updates,Installed,Bundles,Drivers", "Drivers");

        Assert.False(state.CanMoveToMore("Discover", PackagePages));
        Assert.False(state.MoveToMore("Discover", PackagePages));
        Assert.True(state.MoveToMore("Bundles", PackagePages, "Updates"));
        Assert.Equal(["Bundles", "Updates", "Installed"], state.MorePages(PackagePages));
        Assert.True(state.MoveToSidebar("Installed", PackagePages));
        Assert.True(state.MoveToMore("Discover", PackagePages));
        Assert.Equal(["Installed"], state.SidebarPages(PackagePages));
    }

    [Fact]
    public void ResetRestoresKnownPagesToTheSidebar()
    {
        var state = new NavigationPlacement("Bundles,Updates", "Drivers,Installed", "Drivers");

        state.Reset();

        Assert.False(state.ObserveEnabledExtension("Drivers"));
        Assert.Equal(AllPages, state.SidebarPages(AllPages));
        Assert.Empty(state.MorePages(AllPages));
    }
}
