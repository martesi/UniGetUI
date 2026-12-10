namespace UniGetUI.Core.SettingsEngine;

/// <summary>Stores the order and location of movable navigation pages, including disabled extensions.</summary>
public sealed class NavigationPlacement(string sidebarOrder, string moreOrder, string knownExtensions)
{
    private readonly List<string> _sidebar = Parse(sidebarOrder);
    private readonly List<string> _more = Parse(moreOrder);
    private readonly List<string> _known = Parse(knownExtensions);

    public string SidebarOrder => string.Join(',', _sidebar);
    public string MoreOrder => string.Join(',', _more);
    public string KnownExtensions => string.Join(',', _known);

    public string[] SidebarPages(IEnumerable<string> availablePages)
    {
        string[] available = availablePages.Distinct(StringComparer.Ordinal).ToArray();
        return [.. _sidebar.Concat(available)
            .Where(page => available.Contains(page) && !_more.Contains(page))
            .Distinct(StringComparer.Ordinal)];
    }

    public string[] MorePages(IEnumerable<string> availablePages) =>
        [.. _more.Where(availablePages.ToHashSet(StringComparer.Ordinal).Contains)];

    public bool ObserveEnabledExtension(string page)
    {
        if (_known.Contains(page))
            return false;

        _known.Add(page);
        if (!_more.Contains(page) && !_sidebar.Contains(page))
            _more.Add(page);

        return true;
    }

    public bool CanMoveToMore(string page, IReadOnlyCollection<string> availablePages) =>
        availablePages.Contains(page) && (_more.Contains(page) || SidebarPages(availablePages).Length > 1);

    public bool MoveToMore(string page, IReadOnlyCollection<string> availablePages, string? target = null, bool after = false)
    {
        if (page == target || !CanMoveToMore(page, availablePages))
            return false;

        return Move(_more, page, target, after);
    }

    public bool MoveToSidebar(string page, IReadOnlyCollection<string> availablePages, string? target = null, bool after = false)
    {
        if (!availablePages.Contains(page) || page == target)
            return false;

        // Materialize the default order so a target can be used before the user has
        // reordered anything, while retaining saved slots for disabled extensions.
        string[] before = [.. _sidebar];
        _sidebar.AddRange(availablePages.Where(id => !_sidebar.Contains(id)).ToArray());
        bool moved = Move(_sidebar, page, target, after);
        bool pinned = _more.Remove(page);
        return moved || pinned || !before.SequenceEqual(_sidebar);
    }

    public bool MoveSidebarByOne(string page, IReadOnlyCollection<string> availablePages, bool earlier)
    {
        string[] sidebar = SidebarPages(availablePages);
        int current = Array.IndexOf(sidebar, page);
        int next = current + (earlier ? -1 : 1);
        return current >= 0 && next >= 0 && next < sidebar.Length
            && MoveToSidebar(page, availablePages, sidebar[next], after: !earlier);
    }

    public void Reset()
    {
        _sidebar.Clear();
        _more.Clear();
    }

    private static List<string> Parse(string value) =>
        [.. value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal)];

    private static bool Move(List<string> items, string id, string? target, bool after)
    {
        int oldIndex = items.IndexOf(id);
        if (oldIndex >= 0)
            items.RemoveAt(oldIndex);
        int targetIndex = target is null ? -1 : items.IndexOf(target);
        int index = targetIndex < 0 ? items.Count : targetIndex + (after ? 1 : 0);
        items.Insert(index, id);
        return index != oldIndex;
    }
}
