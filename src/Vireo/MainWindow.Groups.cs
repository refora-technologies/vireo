using System.Text.Json;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// Tab groups: a named, coloured run of tabs that stand together in the row and can fold to their name. Made from a tab's menu
// (one tab, the tabs chosen with Ctrl+click, or all the tabs of one site); the name pill before the group folds it on a
// click and has its own menu on a right-click (name and colour, new tab in it, fold, move to a new window, ungroup, close).
// A closed group goes to Recently closed whole and comes back as a group. Groups are saved with the session.
public partial class MainWindow
{
    /// <summary>This window's groups, in the order they stand in the row.</summary>
    internal List<TabGroup> Groups => [.. _tabs.Select(t => t.Group).OfType<TabGroup>().Distinct()];

    private List<BrowserTab> TabsOf(TabGroup group) => [.. _tabs.Where(t => t.Group == group)];

    private TabGroup? GroupById(string? id) => id is null ? null : Groups.FirstOrDefault(g => g.Id == id);

    /// <summary>The groups as the session keeps them.</summary>
    private List<SessionGroup> SessionGroups() => [.. Groups.Select(g => new SessionGroup(g.Id, g.Name, g.Color, g.Folded))];

    /// <summary>Every group's tabs together, where its first tab is; pinned tabs are in no group.</summary>
    private void KeepGroupsTogether()
    {
        foreach (var t in _tabs) if (t.IsPinned) t.Group = null;
        var ordered = TabGroup.Together(_tabs, t => t.Group);
        if (ordered.SequenceEqual(_tabs)) return;
        _tabs.Clear();
        _tabs.AddRange(ordered);
    }

    /// <summary>What has changed in the groups is drawn, and saved.</summary>
    private void GroupsChanged()
    {
        KeepGroupsTogether();
        QueueTabs();
        SaveSession();
    }

    /// <summary>A name to start from: the site, when the tabs share one; otherwise "Group" (the name is chosen at once after).</summary>
    private static string SuggestGroupName(IReadOnlyCollection<BrowserTab> tabs)
    {
        var hosts = tabs.Select(t => Uri.TryCreate(t.Url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u : null).ToList();
        if (hosts.Count > 0 && hosts.All(u => u is not null) && hosts.Select(u => SleepHost(u!.AbsoluteUri)).Distinct().Count() == 1)
            return TabGroup.CleanName(SiteName(hosts[0]!));
        return "Group";
    }

    /// <summary>A new group of these tabs (not pinned ones), where the first of them is; its name and colour card opens.</summary>
    internal TabGroup? GroupTabs(IEnumerable<BrowserTab> chosen, bool edit = true)
    {
        var tabs = _tabs.Where(t => chosen.Contains(t) && !t.IsPinned).ToList(); // in the row's order
        if (tabs.Count == 0) return null;
        var group = new TabGroup { Name = SuggestGroupName(tabs), Color = TabGroup.FreeColor(Groups.Where(g => !tabs.All(t => t.Group == g))) };
        var first = _tabs.IndexOf(tabs[0]);
        var rest = _tabs.Where(t => !tabs.Contains(t)).ToList();
        var at = rest.Count(t => _tabs.IndexOf(t) < first);
        foreach (var t in tabs) t.Group = group;
        rest.InsertRange(at, tabs);
        _tabs.Clear();
        _tabs.AddRange(rest);
        GroupsChanged();
        if (edit) EditGroup(group);
        return group;
    }

    /// <summary>The group's name and colour card, by its name pill (the strip draws it once the pill is there).</summary>
    private void EditGroup(TabGroup group)
    {
        Shell.Focus();
        _ = Dispatcher.BeginInvoke(() => Shell.Post("group-edit", new { g = group.Id }), System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>The tab joins the group, at its end (the group opens if it was folded).</summary>
    private void AddToGroup(BrowserTab tab, TabGroup group)
    {
        if (tab.IsPinned || !_tabs.Contains(tab)) return;
        var last = TabsOf(group).LastOrDefault(t => t != tab);
        tab.Group = group;
        group.Folded = false;
        if (last is not null)
        {
            _tabs.Remove(tab);
            _tabs.Insert(_tabs.IndexOf(last) + 1, tab);
        }
        GroupsChanged();
    }

    /// <summary>The tab leaves its group and stands just after it.</summary>
    private void RemoveFromGroup(BrowserTab tab)
    {
        if (tab.Group is not { } group) return;
        var last = TabsOf(group).Last();
        tab.Group = null;
        if (last != tab)
        {
            _tabs.Remove(tab);
            _tabs.Insert(_tabs.IndexOf(last) + 1, tab);
        }
        GroupsChanged();
    }

    /// <summary>The group goes; its tabs stay where they are (Undo puts it back).</summary>
    private void Ungroup(TabGroup group)
    {
        var tabs = TabsOf(group);
        foreach (var t in tabs) t.Group = null;
        GroupsChanged();
        ShowToast($"Ungrouped \"{group.Name}\"", "", null, actions: [("Undo", () =>
        {
            var back = tabs.Where(t => _tabs.Contains(t) && t.Group is null && !t.IsPinned).ToList();
            if (back.Count == 0) return;
            foreach (var t in back) t.Group = group;
            GroupsChanged();
        })]);
    }

    /// <summary>
    /// Folds the group to its name, or opens it. Folding the group holding the tab on screen: the nearest tab outside it opens
    /// (the one after it, else the one before); with none outside it, it stays open.
    /// </summary>
    private void FoldGroup(TabGroup group, bool? fold = null)
    {
        var want = fold ?? !group.Folded;
        if (want && Active?.Group == group)
        {
            var at = _tabs.IndexOf(Active);
            var outside = _tabs.Where(t => t.Group != group).ToList();
            var next = outside.FirstOrDefault(t => _tabs.IndexOf(t) > at) ?? outside.LastOrDefault();
            if (next is null) return;
            _ = ActivateAsync(next);
        }
        group.Folded = want;
        QueueTabs();
        SaveSession();
    }

    /// <summary>A new tab (the start page) at the end of the group.</summary>
    private async Task NewTabInGroupAsync(TabGroup group)
    {
        var last = TabsOf(group).LastOrDefault();
        group.Folded = false;
        var tab = await OpenTabAsync(null, prepare: t => t.Group = group);
        if (last is not null && _tabs.Contains(last) && _tabs.Contains(tab)) MoveTab(tab, _tabs.IndexOf(last) + 1);
        tab.Group = group;
        GroupsChanged();
    }

    /// <summary>
    /// Closes the group's tabs and keeps it whole in Recently closed (Undo brings it back). When the group is all the window
    /// holds, a new tab opens first, so the window stays.
    /// </summary>
    private async Task CloseGroupAsync(TabGroup group)
    {
        var tabs = TabsOf(group);
        if (tabs.Count == 0) return;
        var kept = tabs.Where(t => !t.IsStartPage && SessionStore.Restorable(t.Url)).Select(TabMemory).Select(t => t with { Group = group.Id }).ToList();
        ClosedEntry? entry = null;
        if (kept.Count > 0 && !_private)
        {
            entry = new ClosedEntry(kept[0].Url, group.Name, new SessionWindow(kept, 0), DateTime.UtcNow, new SessionGroup(group.Id, group.Name, group.Color));
            _recentlyClosed.Insert(0, entry);
            TrimClosed(_recentlyClosed);
        }
        if (tabs.Count == _tabs.Count) await OpenTabAsync(null);
        foreach (var t in tabs) if (_tabs.Contains(t)) await CloseTabAsync(t, remember: false);
        SaveSession();
        if (entry is null) return;
        ShowToast($"Closed \"{group.Name}\"", "Bring it back from Recently closed in the menu.", null, actions: [("Undo", () =>
        {
            if (_recentlyClosed.Remove(entry)) _ = ReopenGroupAsync(entry.Group!, entry.Window!);
        })]);
    }

    /// <summary>A closed group comes back in this window, at the end of the row, its tabs asleep until opened.</summary>
    private async Task ReopenGroupAsync(SessionGroup closed, SessionWindow w)
    {
        var clean = SessionStore.CleanGroup(closed);
        var group = new TabGroup { Name = TabGroup.CleanName(clean?.Name), Color = TabGroup.CleanColor(clean?.Color) };
        foreach (var t in w.Tabs)
            await OpenTabAsync(t.Url, activate: false, lazy: true, title: t.Title, prepare: tab => { PrepareMemory(tab, t); tab.Group = group; });
        GroupsChanged();
    }

    /// <summary>The group and its tabs move to a window of their own (pages and all), and stay a group there.</summary>
    private async Task MoveGroupToNewWindowAsync(TabGroup group)
    {
        var tabs = TabsOf(group);
        if (_private || tabs.Count == 0 || tabs.Count == _tabs.Count) return;
        var done = new TaskCompletionSource();
        OpenWindow(async w =>
        {
            foreach (var t in tabs)
            {
                if (!_tabs.Contains(t)) continue;
                await w.AdoptAsync(t, this);
                t.Group = group;
            }
            w.GroupsChanged();
            done.TrySetResult();
        });
        await done.Task;
        GroupsChanged();
    }

    /// <summary>After a tab was dragged to a new place: between two tabs of a group it joins that group; out of its own group it leaves it.</summary>
    private void AfterDragMove(BrowserTab tab)
    {
        var i = _tabs.IndexOf(tab);
        if (i < 0 || tab.IsPinned) return;
        var left = i > 0 ? _tabs[i - 1] : null;
        var right = i + 1 < _tabs.Count ? _tabs[i + 1] : null;
        if (left?.Group is { } lg && lg == right?.Group) tab.Group = lg;
        else if (tab.Group is { } own && left?.Group != own && right?.Group != own && TabsOf(own).Count > 1) tab.Group = null;
        GroupsChanged();
    }

    // ---- The strip's word on groups ----

    private void OnShellGroup(string action, JsonElement m)
    {
        if (GroupById(Str(m, "g")) is not { } group) return;
        switch (action)
        {
            case "group-fold": FoldGroup(group); break;
            case "group-menu": ShowGroupMenu(group, Num(m, "x"), Num(m, "y")); break;
            case "group-name":
                var name = TabGroup.CleanName(Str(m, "name"));
                if (name == group.Name) return;
                group.Name = name;
                QueueTabs();
                SaveSession();
                break;
            case "group-color":
                group.Color = TabGroup.CleanColor(Str(m, "color"));
                QueueTabs();
                SaveSession();
                break;
        }
    }

    /// <summary>The name pill's own menu.</summary>
    private void ShowGroupMenu(TabGroup group, double x, double y)
    {
        var count = TabsOf(group).Count;
        MenuEntry[] items =
        [
            new("edit", "Name and colour..."),
            new("newtab", "New tab in this group"),
            new("fold", group.Folded ? "Open the group" : "Fold the group"),
            new("window", "Move the group to a new window", Disabled: _private || count == _tabs.Count),
            MenuEntry.Line,
            new("ungroup", "Ungroup"),
            new("close", count == 1 ? "Close the group (1 tab)" : $"Close the group ({count} tabs)"),
        ];
        ShowShellMenu("group", x, y, items, item =>
        {
            if (!Groups.Contains(group)) return;
            switch (item)
            {
                case "edit": EditGroup(group); break;
                case "newtab": _ = NewTabInGroupAsync(group); break;
                case "fold": FoldGroup(group); break;
                case "window": _ = MoveGroupToNewWindowAsync(group); break;
                case "ungroup": Ungroup(group); break;
                case "close": _ = CloseGroupAsync(group); break;
            }
        }, context: true);
    }

    /// <summary>The group part of a tab's menu: group it (or the chosen tabs, or its site's tabs), add it to a group, take it out.</summary>
    private List<(MenuEntry Entry, Action Do)> GroupMenuEntries(BrowserTab tab, IReadOnlyList<BrowserTab> chosen)
    {
        var list = new List<(MenuEntry, Action)>();
        if (IsApp || tab.IsPinned) return list;
        if (chosen.Count > 1 && chosen.Contains(tab))
            list.Add((new MenuEntry("g-these", $"Group these {chosen.Count} tabs"), () => GroupTabs(chosen)));
        else
            list.Add((new MenuEntry("g-new", tab.Group is null ? "New group with this tab" : "Move to a new group"), () => GroupTabs([tab])));
        var n = 0;
        foreach (var g in Groups.Where(g => g != tab.Group).Take(6))
        {
            var target = g;
            list.Add((new MenuEntry($"g-to{n++}", $"Add to \"{g.Name}\""), () => AddToGroup(tab, target)));
        }
        var host = SleepHost(tab.Url);
        var same = host.Length == 0 ? [] : _tabs.Where(t => !t.IsPinned && SleepHost(t.Url) == host).ToList();
        if (same.Count > 1 && !same.All(t => t.Group is not null && t.Group == same[0].Group))
            list.Add((new MenuEntry("g-site", $"Group the {same.Count} tabs from {host}"), () => GroupTabs(same)));
        if (tab.Group is not null) list.Add((new MenuEntry("g-out", "Remove from the group"), () => RemoveFromGroup(tab)));
        return list;
    }

    /// <summary>The tabs the strip says are chosen with Ctrl+click (in this window, in the row's order).</summary>
    private List<BrowserTab> ChosenTabs(JsonElement m)
    {
        if (!m.TryGetProperty("sel", out var sel) || sel.ValueKind != JsonValueKind.Array) return [];
        var ids = sel.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).ToHashSet();
        return [.. _tabs.Where(t => ids.Contains(TabId(t)))];
    }

    /// <summary>For the strip: each group's name, colour, fold and count, and the first icons of a folded one.</summary>
    private object[] GroupsForShell() => [.. Groups.Select(g =>
    {
        var tabs = TabsOf(g);
        return (object)new
        {
            id = g.Id, name = g.Name, color = g.Color, folded = g.Folded, count = tabs.Count,
            icons = g.Folded ? tabs.Take(3).Select(t => IconUrl(t.Favicon)).Where(u => u is not null).ToArray() : [],
        };
    })];
}
