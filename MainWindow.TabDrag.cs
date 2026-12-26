using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Astra.Services;

namespace Astra;

/// <summary>
/// Перетаскивание вкладок и групп вкладок («островов»): изменение порядка,
/// перенос вкладки в группу или из неё, перестановка групп целиком.
/// Работает и для верхней ленты, и для вертикальной боковой панели.
/// </summary>
public partial class MainWindow
{
    private enum TabDragKind { None, Tab, Group }

    private sealed class TabDropTarget
    {
        public bool NoChange;
        public bool JoinGroup;
        public string GroupId = "";
        public int InsertIndex;
        public Rect? LineRoot;
        public Rect? HighlightRoot;
        public string SplitEdge = "";
        public Color Color;
    }

    private sealed class TabStripItem
    {
        public bool IsGroup;
        public BrowserTab? Tab;
        public TabGroupState? Group;
        public FrameworkElement? Visual;
        public int ListStart;
        public int ListEnd;
    }

    private TabDragKind _tabDragKind;
    private BrowserTab? _tabDragTab;
    private BrowserTab? _tabDragPrevActive;
    private TabGroupState? _tabDragGroup;
    private FrameworkElement? _tabDragAnchor;
    private Point _tabDragStartPoint;
    private bool _tabDragActive;
    private TabDropTarget? _tabDropTarget;
    private Border? _tabDragLine;
    private Border? _tabDragHighlight;

    private const double TabDragThreshold = 5.0;

    // ───────────────────────────── начало и завершение жеста ─────────────────────────────

    private void BeginTabDragCandidate(BrowserTab tab, FrameworkElement anchor, MouseButtonEventArgs e, BrowserTab? previousActive = null)
    {
        if (tab.IsClosed || _tabDragKind != TabDragKind.None) return;
        HideTabPreview();
        _tabDragKind = TabDragKind.Tab;
        _tabDragTab = tab;
        _tabDragPrevActive = previousActive;
        _tabDragGroup = null;
        _tabDragAnchor = anchor;
        _tabDragStartPoint = e.GetPosition(RootGrid);
        _tabDragActive = false;
        _tabDropTarget = null;
        try { anchor.CaptureMouse(); } catch { }
    }

    private void BeginGroupDragCandidate(TabGroupState group, FrameworkElement header, MouseButtonEventArgs e)
    {
        if (FindTabGroup(group.Id) == null || _tabDragKind != TabDragKind.None) return;
        HideTabPreview();
        _tabDragKind = TabDragKind.Group;
        _tabDragGroup = group;
        _tabDragTab = null;
        _tabDragAnchor = header;
        _tabDragStartPoint = e.GetPosition(RootGrid);
        _tabDragActive = false;
        _tabDropTarget = null;
        try { header.CaptureMouse(); } catch { }
    }

    private void TabDrag_MouseMoveForTab(BrowserTab tab, FrameworkElement anchor, MouseEventArgs e)
    {
        if (_tabDragKind != TabDragKind.Tab || !ReferenceEquals(_tabDragTab, tab) || !ReferenceEquals(_tabDragAnchor, anchor)) return;
        HandleTabDragMouseMove(e);
    }

    private void TabDrag_MouseMoveForGroup(TabGroupState group, FrameworkElement header, MouseEventArgs e)
    {
        if (_tabDragKind != TabDragKind.Group || !ReferenceEquals(_tabDragGroup, group) || !ReferenceEquals(_tabDragAnchor, header)) return;
        HandleTabDragMouseMove(e);
    }

    private void HandleTabDragMouseMove(MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            CancelTabDrag();
            return;
        }
        var p = e.GetPosition(RootGrid);
        if (!_tabDragActive)
        {
            if (Math.Abs(p.X - _tabDragStartPoint.X) < TabDragThreshold &&
                Math.Abs(p.Y - _tabDragStartPoint.Y) < TabDragThreshold) return;
            StartTabDrag();
        }
        UpdateTabDrag(p);
        e.Handled = true;
    }

    private bool TabDrag_MouseLeftButtonUpForTab(BrowserTab tab, FrameworkElement anchor, MouseButtonEventArgs e)
    {
        if (_tabDragKind != TabDragKind.Tab || !ReferenceEquals(_tabDragTab, tab) || !ReferenceEquals(_tabDragAnchor, anchor))
            return false;
        var moved = _tabDragActive;
        if (moved) CommitTabDrag();
        else CancelTabDrag();
        if (!tab.IsClosed && ReferenceEquals(_activeTab, tab))
            FocusTabContentSoon(tab);
        return true;
    }

    private bool TabDrag_MouseLeftButtonUpForGroup(TabGroupState group, FrameworkElement header, MouseButtonEventArgs e)
    {
        if (_tabDragKind != TabDragKind.Group || !ReferenceEquals(_tabDragGroup, group) || !ReferenceEquals(_tabDragAnchor, header))
            return false;
        if (_tabDragActive)
        {
            CommitTabDrag();
            return true;
        }
        CancelTabDrag();
        if (FindTabGroup(group.Id) != null) ScheduleGroupHeaderClick(group);
        return true;
    }

    private void TabDrag_LostMouseCaptureForTab(BrowserTab tab, FrameworkElement anchor)
    {
        if (_tabDragKind == TabDragKind.Tab && ReferenceEquals(_tabDragTab, tab) && ReferenceEquals(_tabDragAnchor, anchor))
            CancelTabDrag();
    }

    private void TabDrag_LostMouseCaptureForGroup(TabGroupState group, FrameworkElement header)
    {
        if (_tabDragKind == TabDragKind.Group && ReferenceEquals(_tabDragGroup, group) && ReferenceEquals(_tabDragAnchor, header))
            CancelTabDrag();
    }

    /// <summary>Отменяет ещё не начатый или активный жест (например, перед контекстным меню).</summary>
    private void CancelTabDragIfPending()
    {
        if (_tabDragKind == TabDragKind.None) return;
        CancelTabDrag();
    }

    /// <summary>Esc: отменяет перетаскивание и возвращает вкладки на место.</summary>
    private bool CancelTabDrag()
    {
        if (_tabDragKind == TabDragKind.None) return false;
        CleanupTabDrag(restoreVisuals: true);
        return true;
    }

    private void StartTabDrag()
    {
        if (_tabDragKind == TabDragKind.None) return;
        _tabDragActive = true;
        HideTabPreview();
        CancelPendingGroupHeaderClick();
        if (TabContextPopup != null && TabContextPopup.IsOpen) TabContextPopup.IsOpen = false;
        if (GroupEditPopup != null && GroupEditPopup.IsOpen) GroupEditPopup.IsOpen = false;
        if (_tabDragKind == TabDragKind.Tab)
        {
            if (_tabDragTab?.TabVisual != null) _tabDragTab.TabVisual.Opacity = 0.55;
            // Круглая цель «Чёрной дыры» появляется только при перетаскивании вкладки.
            if (_tabDragTab != null && _featuresReady && _featureFlags.BlackHole && IsWebUrl(_tabDragTab.Url))
                try { ShowBlackHoleDropTarget(); } catch { }
        }
        else if (_tabDragKind == TabDragKind.Group && _tabDragGroup != null &&
                 _groupWrappers.TryGetValue(_tabDragGroup.Id, out var wrap))
        {
            wrap.Opacity = 0.55;
        }
        EnsureTabDragOverlay();
    }

    private void UpdateTabDrag(Point p)
    {
        TabDropTarget? target;
        if (_tabDragKind == TabDragKind.Tab && _tabDragTab != null && !_tabDragTab.IsClosed)
        {
            var splitEdge = ComputeSplitDropEdge(_tabDragTab, p);
            target = splitEdge.Length > 0 ? BuildSplitDropTarget(splitEdge) : ComputeTabDropTarget(_tabDragTab, p);
        }
        else if (_tabDragKind == TabDragKind.Group && _tabDragGroup != null && FindTabGroup(_tabDragGroup.Id) != null)
            target = ComputeGroupDropTarget(_tabDragGroup, p);
        else
            target = null;
        _tabDropTarget = target;
        RenderTabDropTarget(target);
        // Если курсор над круглой целью «Чёрной дыры», обычные линии перетаскивания прячем.
        if (_tabDragKind == TabDragKind.Tab && _tabDragTab != null && UpdateBlackHoleDropHover(p))
            ClearTabDragOverlay();
    }

    private void CommitTabDrag()
    {
        if (_tabDragKind == TabDragKind.None) return;
        var kind = _tabDragKind;
        var tab = _tabDragTab;
        var prevActive = _tabDragPrevActive;
        var group = _tabDragGroup;
        var target = _tabDropTarget;
        var wasActive = _tabDragActive;
        var splitEdge = target?.SplitEdge ?? "";
        var dropToBlackHole = kind == TabDragKind.Tab && tab != null && _blackHoleDropTarget != null && _blackHoleDragHot;
        CleanupTabDrag(restoreVisuals: true);
        if (dropToBlackHole)
        {
            if (tab != null && !tab.IsClosed) SendTabToBlackHole(tab);
            return;
        }
        if (wasActive && kind == TabDragKind.Tab && tab != null && !tab.IsClosed && splitEdge.Length > 0)
        {
            _ = DropTabToSplitEdgeAsync(tab, splitEdge, prevActive);
            return;
        }
        if (!wasActive || target == null || target.NoChange) return;

        if (kind == TabDragKind.Tab && tab != null && !tab.IsClosed)
        {
            var oldIndex = _tabs.IndexOf(tab);
            if (oldIndex < 0) return;
            var remaining = _tabs.Where(t => !ReferenceEquals(t, tab)).ToList();
            var pinnedCount = remaining.Count(t => !t.IsClosed && t.IsPinned);
            var oldGroupId = tab.GroupId ?? "";
            var newGroupId = tab.IsPinned ? "" : (target.JoinGroup ? target.GroupId : "");
            var idx = Math.Clamp(target.InsertIndex, 0, remaining.Count);
            idx = tab.IsPinned ? Math.Clamp(idx, 0, pinnedCount) : Math.Max(idx, pinnedCount);
            if (idx == oldIndex && string.Equals(oldGroupId, newGroupId, StringComparison.Ordinal)) return;

            var oldGroup = FindTabGroup(oldGroupId);
            remaining.Insert(idx, tab);
            _tabs.Clear();
            _tabs.AddRange(remaining);
            tab.GroupId = newGroupId;
            var newGroup = FindTabGroup(newGroupId);
            if (newGroup != null) newGroup.Collapsed = false;
            PruneTabGroups();
            HideTabPreview();
            RefreshTabStripOrder();
            PersistSession();
            if (!string.Equals(oldGroupId, newGroupId, StringComparison.Ordinal))
            {
                if (newGroup != null) ShowToastOnActive($"Вкладка добавлена в группу «{newGroup.Name}»");
                else if (oldGroup != null) ShowToastOnActive($"Вкладка убрана из группы «{oldGroup.Name}»");
            }
            if (!tab.IsClosed && ReferenceEquals(_activeTab, tab)) FocusTabContentSoon(tab);
            return;
        }

        if (kind == TabDragKind.Group && group != null && FindTabGroup(group.Id) != null)
        {
            var moving = _tabs.Where(t => !t.IsClosed && string.Equals(t.GroupId, group.Id, StringComparison.Ordinal)).ToList();
            if (moving.Count == 0) return;
            var remaining = _tabs.Where(t => !moving.Contains(t)).ToList();
            var pinnedCount = remaining.Count(t => !t.IsClosed && t.IsPinned);
            var idx = Math.Clamp(target.InsertIndex, pinnedCount, remaining.Count);
            var firstIdx = _tabs.IndexOf(moving[0]);
            var originalStart = Math.Clamp(firstIdx, pinnedCount, remaining.Count);
            if (idx == originalStart) return;
            remaining.InsertRange(idx, moving);
            _tabs.Clear();
            _tabs.AddRange(remaining);
            HideTabPreview();
            RefreshTabStripOrder();
            PersistSession();
        }
    }

    private void CleanupTabDrag(bool restoreVisuals)
    {
        var anchor = _tabDragAnchor;
        if (restoreVisuals)
        {
            if (_tabDragTab?.TabVisual != null) _tabDragTab.TabVisual.Opacity = 1;
            if (_tabDragGroup != null && _groupWrappers.TryGetValue(_tabDragGroup.Id, out var wrap)) wrap.Opacity = 1;
        }
        _tabDragKind = TabDragKind.None;
        _tabDragTab = null;
        _tabDragPrevActive = null;
        _tabDragGroup = null;
        _tabDragAnchor = null;
        _tabDragActive = false;
        _tabDropTarget = null;
        ClearTabDragOverlay();
        HideBlackHoleDropTarget();
        if (anchor != null && anchor.IsMouseCaptured)
        {
            try { anchor.ReleaseMouseCapture(); } catch { }
        }
    }

    // ───────────────────────────── расчёт цели сброса ─────────────────────────────

    private Rect RectInRoot(FrameworkElement? el)
    {
        if (el == null || RootGrid == null || !el.IsVisible) return Rect.Empty;
        try
        {
            var p = el.TranslatePoint(new Point(0, 0), RootGrid);
            var w = Math.Max(0, el.ActualWidth);
            var h = Math.Max(0, el.ActualHeight);
            if (w <= 0 || h <= 0) return Rect.Empty;
            return new Rect(p.X, p.Y, w, h);
        }
        catch { return Rect.Empty; }
    }

    private static double MainCoord(Point p, bool vertical) => vertical ? p.Y : p.X;
    private static double MainCenter(Rect r, bool vertical) => vertical ? (r.Top + r.Bottom) / 2 : (r.Left + r.Right) / 2;

    private Color AccentMarkerColor()
    {
        var accent = Hex(_settings.Accent);
        return _settings.Theme == "light" ? Mix(accent, Hex("#1c1710"), 0.50) : accent;
    }

    private Rect MakeStripInsertLine(Rect anchorRect, bool leading, bool vertical, Rect stripRect)
    {
        if (vertical)
        {
            var y = leading ? anchorRect.Top - 2 : anchorRect.Bottom;
            var x = stripRect.Left + 6;
            var w = Math.Max(24, stripRect.Width - 12);
            return new Rect(x, y, w, 3);
        }
        else
        {
            var x = leading ? anchorRect.Left - 2 : anchorRect.Right;
            var y = stripRect.Top + 4;
            var h = Math.Max(24, stripRect.Height - 8);
            return new Rect(x, y, 3, h);
        }
    }

    private Rect MakeStripEmptyLine(IReadOnlyList<BrowserTab> remaining, int pinnedCount, Rect stripRect, bool vertical)
    {
        if (pinnedCount > 0)
        {
            BrowserTab? lastPinned = null;
            for (var i = Math.Min(pinnedCount, remaining.Count) - 1; i >= 0; i--)
            {
                if (!remaining[i].IsClosed && remaining[i].TabVisual != null)
                {
                    lastPinned = remaining[i];
                    break;
                }
            }
            if (lastPinned?.TabVisual != null)
            {
                var r = RectInRoot(lastPinned.TabVisual);
                if (!r.IsEmpty) return MakeStripInsertLine(r, false, vertical, stripRect);
            }
        }
        if (vertical)
        {
            var x = stripRect.Left + 6;
            var w = Math.Max(24, stripRect.Width - 12);
            return new Rect(x, stripRect.Top + 2, w, 3);
        }
        else
        {
            var y = stripRect.Top + 4;
            var h = Math.Max(24, stripRect.Height - 8);
            return new Rect(stripRect.Left + 2, y, 3, h);
        }
    }

    private Rect? MakeGroupInsertLine(Rect tabRect, bool leading, bool vertical)
    {
        if (tabRect.IsEmpty) return null;
        if (vertical)
        {
            var y = leading ? tabRect.Top - 1 : tabRect.Bottom;
            return new Rect(tabRect.Left + 2, y, Math.Max(20, tabRect.Width - 4), 3);
        }
        var x = leading ? tabRect.Left - 1 : tabRect.Right;
        return new Rect(x, tabRect.Top + 2, 3, Math.Max(20, tabRect.Height - 4));
    }

    private List<TabStripItem> BuildNonPinnedItems(IReadOnlyList<BrowserTab> remaining, int pinnedCount)
    {
        var items = new List<TabStripItem>();
        for (var i = pinnedCount; i < remaining.Count; i++)
        {
            var t = remaining[i];
            if (t.IsClosed || t.TabVisual == null) continue;
            var g = GroupOfTab(t);
            if (g != null && _groupWrappers.TryGetValue(g.Id, out var wrap) && !RectInRoot(wrap).IsEmpty)
            {
                var j = i + 1;
                while (j < remaining.Count && !remaining[j].IsClosed &&
                       string.Equals(remaining[j].GroupId, g.Id, StringComparison.Ordinal)) j++;
                items.Add(new TabStripItem { IsGroup = true, Group = g, Visual = wrap, ListStart = i, ListEnd = j });
                i = j - 1;
            }
            else
            {
                items.Add(new TabStripItem { IsGroup = false, Tab = t, Visual = t.TabVisual, ListStart = i, ListEnd = i + 1 });
            }
        }
        return items;
    }

    private TabDropTarget? ComputeTabDropTarget(BrowserTab src, Point p)
    {
        if (RootGrid == null || ActiveTabStrip == null) return null;
        var vertical = _settings.VerticalTabs;
        var stripRect = RectInRoot(ActiveTabStrip);
        if (stripRect.IsEmpty) return null;
        if (vertical)
        {
            if (p.X < stripRect.Left - 44 || p.X > stripRect.Right + 100) return null;
        }
        else
        {
            if (p.Y < stripRect.Top - 36 || p.Y > stripRect.Bottom + 96) return null;
        }

        var remaining = _tabs.Where(t => !ReferenceEquals(t, src)).ToList();
        var pinnedCount = remaining.Count(t => !t.IsClosed && t.IsPinned);
        var main = MainCoord(p, vertical);

        if (src.IsPinned)
        {
            var pinned = remaining.Where(t => !t.IsClosed && t.IsPinned && t.TabVisual != null).ToList();
            var pinnedSlot = pinned.Count;
            for (var i = 0; i < pinned.Count; i++)
            {
                var r = RectInRoot(pinned[i].TabVisual);
                if (r.IsEmpty) continue;
                if (main < MainCenter(r, vertical)) { pinnedSlot = i; break; }
            }
            var oldPinnedIndex = _tabs.IndexOf(src);
            if (pinnedSlot == oldPinnedIndex) return new TabDropTarget { NoChange = true };
            Rect? line = null;
            if (pinned.Count == 0)
            {
                line = MakeStripEmptyLine(remaining, pinnedCount, stripRect, vertical);
            }
            else if (pinnedSlot < pinned.Count)
            {
                var r = RectInRoot(pinned[pinnedSlot].TabVisual);
                if (!r.IsEmpty) line = MakeStripInsertLine(r, true, vertical, stripRect);
            }
            else
            {
                var r = RectInRoot(pinned[^1].TabVisual);
                if (!r.IsEmpty) line = MakeStripInsertLine(r, false, vertical, stripRect);
            }
            return new TabDropTarget
            {
                JoinGroup = false,
                GroupId = "",
                InsertIndex = pinnedSlot,
                LineRoot = line ?? MakeStripEmptyLine(remaining, pinnedCount, stripRect, vertical),
                Color = AccentMarkerColor()
            };
        }

        // Группы: попадание внутрь контейнера добавляет вкладку в группу
        foreach (var g in _tabGroups.ToList())
        {
            if (!_groupWrappers.TryGetValue(g.Id, out var wrap)) continue;
            var wr = RectInRoot(wrap);
            if (wr.IsEmpty || !wr.Contains(p)) continue;
            var groupTabs = remaining.Where(t => !t.IsClosed && string.Equals(t.GroupId, g.Id, StringComparison.Ordinal)).ToList();
            if (groupTabs.Count == 0)
            {
                if (string.Equals(src.GroupId, g.Id, StringComparison.Ordinal))
                    return new TabDropTarget { NoChange = true };
                continue;
            }
            var pos = 0;
            for (; pos < groupTabs.Count; pos++)
            {
                var tr = RectInRoot(groupTabs[pos].TabVisual);
                if (!tr.IsEmpty && main < MainCenter(tr, vertical)) break;
            }
            var insertIndex = pos < groupTabs.Count
                ? remaining.IndexOf(groupTabs[pos])
                : remaining.IndexOf(groupTabs[^1]) + 1;
            var sameGroup = string.Equals(src.GroupId ?? "", g.Id, StringComparison.Ordinal);
            if (insertIndex == _tabs.IndexOf(src) && sameGroup)
                return new TabDropTarget { NoChange = true };

            Rect? line;
            if (pos < groupTabs.Count)
            {
                var tr = RectInRoot(groupTabs[pos].TabVisual);
                line = MakeGroupInsertLine(tr, true, vertical);
            }
            else
            {
                var tr = RectInRoot(groupTabs[^1].TabVisual);
                line = MakeGroupInsertLine(tr, false, vertical);
            }
            var highlight = wr;
            highlight.Inflate(1, 1);
            return new TabDropTarget
            {
                JoinGroup = true,
                GroupId = g.Id,
                InsertIndex = insertIndex,
                LineRoot = line,
                HighlightRoot = highlight,
                Color = GroupInkColor(g)
            };
        }

        var items = BuildNonPinnedItems(remaining, pinnedCount);
        var slot = items.Count;
        for (var i = 0; i < items.Count; i++)
        {
            var r = RectInRoot(items[i].Visual);
            if (r.IsEmpty) continue;
            if (main < MainCenter(r, vertical)) { slot = i; break; }
        }
        int idx;
        if (items.Count == 0) idx = pinnedCount;
        else if (slot < items.Count) idx = items[slot].ListStart;
        else idx = remaining.Count;
        idx = Math.Clamp(idx, pinnedCount, remaining.Count);
        if (idx == _tabs.IndexOf(src) && string.IsNullOrEmpty(src.GroupId))
            return new TabDropTarget { NoChange = true };

        Rect? boundary;
        if (items.Count == 0)
        {
            boundary = MakeStripEmptyLine(remaining, pinnedCount, stripRect, vertical);
        }
        else if (slot < items.Count)
        {
            var r = RectInRoot(items[slot].Visual);
            boundary = r.IsEmpty ? MakeStripEmptyLine(remaining, pinnedCount, stripRect, vertical)
                                 : MakeStripInsertLine(r, true, vertical, stripRect);
        }
        else
        {
            var r = RectInRoot(items[^1].Visual);
            boundary = r.IsEmpty ? MakeStripEmptyLine(remaining, pinnedCount, stripRect, vertical)
                                 : MakeStripInsertLine(r, false, vertical, stripRect);
        }
        return new TabDropTarget
        {
            JoinGroup = false,
            GroupId = "",
            InsertIndex = idx,
            LineRoot = boundary,
            Color = AccentMarkerColor()
        };
    }

    private TabDropTarget? ComputeGroupDropTarget(TabGroupState group, Point p)
    {
        if (RootGrid == null || ActiveTabStrip == null) return null;
        var vertical = _settings.VerticalTabs;
        var stripRect = RectInRoot(ActiveTabStrip);
        if (stripRect.IsEmpty) return null;
        if (vertical)
        {
            if (p.X < stripRect.Left - 44 || p.X > stripRect.Right + 100) return null;
        }
        else
        {
            if (p.Y < stripRect.Top - 36 || p.Y > stripRect.Bottom + 96) return null;
        }
        if (_groupWrappers.TryGetValue(group.Id, out var selfWrap))
        {
            var selfRect = RectInRoot(selfWrap);
            if (!selfRect.IsEmpty && selfRect.Contains(p)) return new TabDropTarget { NoChange = true };
        }

        var moving = _tabs.Where(t => !t.IsClosed && string.Equals(t.GroupId, group.Id, StringComparison.Ordinal)).ToList();
        if (moving.Count == 0) return null;
        var remaining = _tabs.Where(t => !moving.Contains(t)).ToList();
        var pinnedCount = remaining.Count(t => !t.IsClosed && t.IsPinned);
        var firstIdx = _tabs.IndexOf(moving[0]);
        var originalStart = Math.Clamp(firstIdx, pinnedCount, remaining.Count);

        var items = BuildNonPinnedItems(remaining, pinnedCount);
        var main = MainCoord(p, vertical);
        var slot = items.Count;
        for (var i = 0; i < items.Count; i++)
        {
            var r = RectInRoot(items[i].Visual);
            if (r.IsEmpty) continue;
            if (main < MainCenter(r, vertical)) { slot = i; break; }
        }
        int idx;
        if (items.Count == 0) idx = pinnedCount;
        else if (slot < items.Count) idx = items[slot].ListStart;
        else idx = remaining.Count;
        idx = Math.Clamp(idx, pinnedCount, remaining.Count);
        if (idx == originalStart) return new TabDropTarget { NoChange = true };

        Rect? boundary;
        if (items.Count == 0)
        {
            boundary = MakeStripEmptyLine(remaining, pinnedCount, stripRect, vertical);
        }
        else if (slot < items.Count)
        {
            var r = RectInRoot(items[slot].Visual);
            boundary = r.IsEmpty ? MakeStripEmptyLine(remaining, pinnedCount, stripRect, vertical)
                                 : MakeStripInsertLine(r, true, vertical, stripRect);
        }
        else
        {
            var r = RectInRoot(items[^1].Visual);
            boundary = r.IsEmpty ? MakeStripEmptyLine(remaining, pinnedCount, stripRect, vertical)
                                 : MakeStripInsertLine(r, false, vertical, stripRect);
        }
        return new TabDropTarget
        {
            JoinGroup = false,
            GroupId = "",
            InsertIndex = idx,
            LineRoot = boundary,
            Color = GroupInkColor(group)
        };
    }

    // ───────────────────────────── индикатор сброса ─────────────────────────────

    private void EnsureTabDragOverlay()
    {
        if (TabDragOverlay == null) return;
        if (_tabDragHighlight == null)
        {
            _tabDragHighlight = new Border
            {
                CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(2),
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            Panel.SetZIndex(_tabDragHighlight, 1);
            TabDragOverlay.Children.Add(_tabDragHighlight);
        }
        if (_tabDragLine == null)
        {
            _tabDragLine = new Border
            {
                CornerRadius = new CornerRadius(2),
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            Panel.SetZIndex(_tabDragLine, 2);
            TabDragOverlay.Children.Add(_tabDragLine);
        }
    }

    private void ClearTabDragOverlay()
    {
        if (_tabDragLine != null) _tabDragLine.Visibility = Visibility.Collapsed;
        if (_tabDragHighlight != null) _tabDragHighlight.Visibility = Visibility.Collapsed;
    }

    private void RenderTabDropTarget(TabDropTarget? target)
    {
        if (target == null || target.NoChange)
        {
            ClearTabDragOverlay();
            return;
        }
        var brush = new SolidColorBrush(target.Color);
        if (_tabDragHighlight != null)
        {
            if (target.HighlightRoot is Rect hr && hr.Width > 0 && hr.Height > 0)
            {
                _tabDragHighlight.BorderBrush = brush;
                _tabDragHighlight.Background = new SolidColorBrush(Color.FromArgb(22, target.Color.R, target.Color.G, target.Color.B));
                Canvas.SetLeft(_tabDragHighlight, hr.X);
                Canvas.SetTop(_tabDragHighlight, hr.Y);
                _tabDragHighlight.Width = hr.Width;
                _tabDragHighlight.Height = hr.Height;
                _tabDragHighlight.Visibility = Visibility.Visible;
            }
            else
            {
                _tabDragHighlight.Visibility = Visibility.Collapsed;
            }
        }
        if (_tabDragLine != null)
        {
            if (target.LineRoot is Rect lr && lr.Width > 0 && lr.Height > 0)
            {
                _tabDragLine.Background = brush;
                Canvas.SetLeft(_tabDragLine, lr.X);
                Canvas.SetTop(_tabDragLine, lr.Y);
                _tabDragLine.Width = lr.Width;
                _tabDragLine.Height = lr.Height;
                _tabDragLine.Visibility = Visibility.Visible;
            }
            else
            {
                _tabDragLine.Visibility = Visibility.Collapsed;
            }
        }
    }
}
