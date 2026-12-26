using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace Astra;

/// <summary>
/// Дерево вкладок в боковой ленте: вкладки, открытые по ссылке из другой вкладки,
/// становятся дочерними; ветки можно сворачивать и закрывать целиком.
/// </summary>
public partial class MainWindow
{
    private BrowserTab? TreeParent(BrowserTab tab)
    {
        if (tab.ParentTabId is not Guid pid) return null;
        return _tabs.FirstOrDefault(t => t.Id == pid && !t.IsClosed);
    }

    private List<BrowserTab> TreeChildren(BrowserTab tab)
    {
        return _tabs.Where(t => !t.IsClosed && t.ParentTabId == tab.Id).ToList();
    }

    private bool TreeHasChildren(BrowserTab tab)
    {
        return _tabs.Any(t => !t.IsClosed && t.ParentTabId == tab.Id);
    }

    private int TreeDepth(BrowserTab tab)
    {
        var depth = 0;
        var seen = new HashSet<Guid> { tab.Id };
        var cur = tab;
        while (depth < 32)
        {
            var p = TreeParent(cur);
            if (p == null || !seen.Add(p.Id)) break;
            depth++;
            cur = p;
        }
        return depth;
    }

    private bool TreeHiddenByCollapsedAncestor(BrowserTab tab)
    {
        var seen = new HashSet<Guid> { tab.Id };
        var p = TreeParent(tab);
        while (p != null)
        {
            if (p.TreeCollapsed) return true;
            if (!seen.Add(p.Id)) break;
            p = TreeParent(p);
        }
        return false;
    }

    private List<BrowserTab> TreeDescendants(BrowserTab tab)
    {
        var result = new List<BrowserTab>();
        var seen = new HashSet<Guid> { tab.Id };
        var stack = new Stack<BrowserTab>();
        foreach (var c in TreeChildren(tab)) stack.Push(c);
        while (stack.Count > 0)
        {
            var c = stack.Pop();
            if (!seen.Add(c.Id)) continue;
            result.Add(c);
            foreach (var cc in TreeChildren(c)) stack.Push(cc);
        }
        return result;
    }

    private void EnsureTabTreeVisible(BrowserTab tab)
    {
        if (!_settings.TabTree || tab == null || tab.IsClosed) return;
        var changed = false;
        var seen = new HashSet<Guid> { tab.Id };
        for (var p = TreeParent(tab); p != null; p = TreeParent(p))
        {
            if (!seen.Add(p.Id)) break;
            if (p.TreeCollapsed) { p.TreeCollapsed = false; changed = true; }
        }
        if (changed && _settings.VerticalTabs) RefreshTabStripOrder();
    }

    /// <summary>
    /// Делает вкладку дочерней для opener (если дерево включено и вкладки одной приватности),
    /// раскрывает предков и ставит её сразу после поддерева родителя.
    /// </summary>
    private void AttachTabToTree(BrowserTab tab, BrowserTab opener)
    {
        if (!_settings.TabTree || tab == null || opener == null) return;
        if (tab.IsClosed || opener.IsClosed || ReferenceEquals(tab, opener)) return;
        if (opener.IsPrivate != tab.IsPrivate) return;
        if (IsEphemeralFeatureTab(opener) || IsEphemeralFeatureTab(tab)) return;

        tab.ParentTabId = opener.Id;
        opener.TreeCollapsed = false;
        var seen = new HashSet<Guid> { opener.Id };
        for (var p = TreeParent(opener); p != null; p = TreeParent(p))
        {
            if (!seen.Add(p.Id)) break;
            p.TreeCollapsed = false;
        }
        // Дочерняя вкладка из сгруппированной родительской остаётся в той же группе.
        if (!opener.IsPrivate && !string.IsNullOrEmpty(opener.GroupId))
        {
            var group = FindTabGroup(opener.GroupId);
            if (group != null)
            {
                group.Collapsed = false;
                tab.GroupId = group.Id;
            }
        }
        // Собираем id родителя и всего его поддерева, чтобы поставить дочернюю в конец ветки.
        var ids = new HashSet<Guid> { opener.Id };
        var queue = new Queue<BrowserTab>();
        queue.Enqueue(opener);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            foreach (var c in _tabs)
            {
                if (c.IsClosed || c.ParentTabId != cur.Id) continue;
                if (ids.Add(c.Id)) queue.Enqueue(c);
            }
        }
        var curIdx = _tabs.IndexOf(tab);
        if (curIdx < 0) return;
        var insertAfter = -1;
        for (var i = 0; i < _tabs.Count; i++)
            if (i != curIdx && ids.Contains(_tabs[i].Id)) insertAfter = i;
        if (insertAfter < 0) return;
        _tabs.RemoveAt(curIdx);
        var after = -1;
        for (var i = 0; i < _tabs.Count; i++)
            if (ids.Contains(_tabs[i].Id)) after = i;
        _tabs.Insert(Math.Min(after + 1, _tabs.Count), tab);
    }

    private void ToggleTabTreeCollapsed(BrowserTab tab)
    {
        if (tab == null || tab.IsClosed) return;
        if (!TreeHasChildren(tab)) return;
        var collapse = !tab.TreeCollapsed;
        if (collapse)
        {
            // Не оставляем активной вкладку, которая скроется внутри свёрнутой ветки.
            var cur = _activeTab;
            var seen = new HashSet<Guid>();
            while (cur != null && !cur.IsClosed && seen.Add(cur.Id))
            {
                if (ReferenceEquals(cur, tab))
                {
                    SetActiveTab(tab, false);
                    break;
                }
                cur = TreeParent(cur);
            }
        }
        tab.TreeCollapsed = collapse;
        if (_settings.VerticalTabs) RefreshTabStripOrder();
        PersistSession();
    }

    /// <summary>Параллельные списки для session.json/workspaces.json: индекс родителя (-1 — корень) и свёрнутость ветки.</summary>
    private static void BuildTabTreeSnapshot(List<BrowserTab> tabs, List<int> parents, List<bool> collapsed)
    {
        var index = new Dictionary<Guid, int>(tabs.Count);
        for (var i = 0; i < tabs.Count; i++) index[tabs[i].Id] = i;
        for (var i = 0; i < tabs.Count; i++)
        {
            var t = tabs[i];
            var parentIndex = -1;
            if (t.ParentTabId is Guid pid && index.TryGetValue(pid, out var pi) && pi != i) parentIndex = pi;
            parents.Add(parentIndex);
            collapsed.Add(t.TreeCollapsed);
        }
    }

    /// <summary>Восстанавливает связи дерева после загрузки вкладок из сессии/пространства.</summary>
    private static void ApplyTabTreeSnapshot(IReadOnlyList<BrowserTab?> map, List<int>? parents, List<bool>? collapsed)
    {
        if (map == null) return;
        for (var i = 0; i < map.Count; i++)
        {
            var tab = map[i];
            if (tab == null) continue;
            tab.ParentTabId = null;
            tab.TreeCollapsed = false;
            if (parents != null && i < parents.Count)
            {
                var p = parents[i];
                if (p >= 0 && p < i && p < map.Count && map[p] != null)
                    tab.ParentTabId = map[p]!.Id;
            }
            if (collapsed != null && i < collapsed.Count) tab.TreeCollapsed = collapsed[i];
        }
    }
}
