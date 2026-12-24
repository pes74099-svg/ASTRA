using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Astra.Services;
using Path = System.Windows.Shapes.Path;

namespace Astra;

/// <summary>
/// Группы вкладок («острова»): имя, приглушённый цвет, сворачивание, добавление/исключение вкладок, закрытие и расформирование.
/// Группы хранятся в session.json и в рабочих пространствах (workspaces.json).
/// </summary>
public partial class MainWindow
{
    private readonly List<TabGroupState> _tabGroups = new();
    private readonly Dictionary<string, Border> _groupWrappers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StackPanel> _groupTabPanels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FrameworkElement> _groupHeaders = new(StringComparer.Ordinal);
    private bool _suppressTabStripRefresh;

    private string _groupEditingId = "";
    private BrowserTab? _groupEditorTab;
    private FrameworkElement? _groupEditorAnchor;
    private string _groupEditorColor = TabGroupDefaults.DefaultColor;
    private DispatcherTimer? _groupHeaderClickTimer;
    private TabGroupState? _pendingGroupHeaderClick;

    private void InitTabGroups()
    {
        _groupHeaderClickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _groupHeaderClickTimer.Tick += (_, _) =>
        {
            _groupHeaderClickTimer?.Stop();
            var pending = _pendingGroupHeaderClick;
            _pendingGroupHeaderClick = null;
            if (pending == null || FindTabGroup(pending.Id) == null) return;
            ToggleGroupCollapsed(pending);
        };
        if (GroupEditPopup != null)
        {
            GroupEditPopup.Closed += (_, _) =>
            {
                _groupEditingId = "";
                _groupEditorTab = null;
                _groupEditorAnchor = null;
            };
        }
    }

    private void ScheduleGroupHeaderClick(TabGroupState group)
    {
        _pendingGroupHeaderClick = group;
        if (_groupHeaderClickTimer == null) return;
        _groupHeaderClickTimer.Stop();
        _groupHeaderClickTimer.Start();
    }

    private void CancelPendingGroupHeaderClick()
    {
        if (_groupHeaderClickTimer != null) _groupHeaderClickTimer.Stop();
        _pendingGroupHeaderClick = null;
    }

    // ───────────────────────────── модель и порядок ─────────────────────────────

    private TabGroupState? FindTabGroup(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        foreach (var g in _tabGroups)
            if (string.Equals(g.Id, id, StringComparison.Ordinal)) return g;
        return null;
    }

    private TabGroupState? GroupOfTab(BrowserTab? tab)
    {
        if (tab == null || tab.IsClosed || string.IsNullOrEmpty(tab.GroupId)) return null;
        return FindTabGroup(tab.GroupId);
    }

    private List<BrowserTab> GroupTabs(TabGroupState group) =>
        _tabs.Where(t => !t.IsClosed && string.Equals(t.GroupId, group.Id, StringComparison.Ordinal)).ToList();

    private static string TabsWordRu(int n)
    {
        var m10 = n % 10;
        var m100 = n % 100;
        if (m10 == 1 && m100 != 11) return n + " вкладка";
        if (m10 >= 2 && m10 <= 4 && (m100 < 12 || m100 > 14)) return n + " вкладки";
        return n + " вкладок";
    }

    private string NewGroupId()
    {
        for (var i = 0; i < 32; i++)
        {
            var id = Guid.NewGuid().ToString("N")[..8];
            if (FindTabGroup(id) == null) return id;
        }
        return Guid.NewGuid().ToString("N");
    }

    /// <summary>Убирает ссылки на отсутствующие группы, отцепляет закреплённые и пустые группы.</summary>
    private bool PruneTabGroups()
    {
        var changed = false;
        foreach (var t in _tabs)
        {
            if (t.IsClosed || string.IsNullOrEmpty(t.GroupId)) continue;
            if (t.IsPinned || FindTabGroup(t.GroupId) == null)
            {
                t.GroupId = "";
                changed = true;
            }
        }
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in _tabs)
            if (!t.IsClosed && !string.IsNullOrEmpty(t.GroupId)) used.Add(t.GroupId);
        var before = _tabGroups.Count;
        _tabGroups.RemoveAll(g => !used.Contains(g.Id));
        if (_tabGroups.Count != before)
        {
            changed = true;
            if (GroupEditPopup != null && GroupEditPopup.IsOpen && _groupEditingId.Length > 0 && FindTabGroup(_groupEditingId) == null)
                GroupEditPopup.IsOpen = false;
        }
        return changed;
    }

    /// <summary>Переставляет вкладку в конец её группы, чтобы вкладки группы всегда шли подряд.</summary>
    private void PlaceTabAfterGroup(BrowserTab tab, string groupId)
    {
        var idx = _tabs.IndexOf(tab);
        if (idx < 0 || string.IsNullOrEmpty(groupId)) return;
        var lastIdx = -1;
        for (var i = 0; i < _tabs.Count; i++)
        {
            var t = _tabs[i];
            if (ReferenceEquals(t, tab) || t.IsClosed) continue;
            if (string.Equals(t.GroupId, groupId, StringComparison.Ordinal)) lastIdx = i;
        }
        if (lastIdx < 0) return;
        _tabs.RemoveAt(idx);
        if (idx <= lastIdx) lastIdx--;
        _tabs.Insert(Math.Clamp(lastIdx + 1, 0, _tabs.Count), tab);
    }

    /// <summary>
    /// Гарантирует, что вкладки каждой группы идут подряд, сохраняя порядок групп
    /// и одиночных вкладок. Нужно после загрузки сессии или рабочего пространства.
    /// </summary>
    private static TabGroupState CloneTabGroup(TabGroupState g) => new()
    {
        Id = g.Id,
        Name = g.Name,
        Color = g.Color,
        Collapsed = g.Collapsed
    };

    private void LoadTabGroups(IEnumerable<TabGroupState> groups)
    {
        _tabGroups.Clear();
        foreach (var g in groups) _tabGroups.Add(CloneTabGroup(g));
    }

    private void NormalizeGroupContiguity()
    {
        if (_tabs.Count <= 1) return;
        var emitted = new HashSet<BrowserTab>();
        var doneGroups = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<BrowserTab>(_tabs.Count);
        foreach (var t in _tabs)
        {
            if (emitted.Contains(t)) continue;
            if (t.IsClosed)
            {
                emitted.Add(t);
                result.Add(t);
                continue;
            }
            var g = GroupOfTab(t);
            if (t.IsPinned || g == null)
            {
                emitted.Add(t);
                result.Add(t);
                continue;
            }
            if (!doneGroups.Add(g.Id)) continue;
            foreach (var other in _tabs)
            {
                if (other.IsClosed || emitted.Contains(other)) continue;
                if (!string.Equals(other.GroupId, g.Id, StringComparison.Ordinal)) continue;
                emitted.Add(other);
                result.Add(other);
            }
        }
        foreach (var t in _tabs)
            if (!emitted.Contains(t)) result.Add(t);
        _tabs.Clear();
        _tabs.AddRange(result);
    }

    /// <summary>Вызывается из SetActiveTab: переход к вкладке в свёрнутой группе раскрывает её.</summary>
    private bool EnsureTabGroupExpanded(BrowserTab tab)
    {
        var g = GroupOfTab(tab);
        if (g == null || !g.Collapsed) return false;
        g.Collapsed = false;
        RefreshTabStripOrder();
        return true;
    }

    private void OnTabClosedForGroups(BrowserTab tab)
    {
        if (!string.IsNullOrEmpty(tab.GroupId)) tab.GroupId = "";
        HideTabPreview();
        PruneTabGroups();
        RefreshTabStripOrder();
        if (GroupEditPopup != null && GroupEditPopup.IsOpen && _groupEditingId.Length > 0 && FindTabGroup(_groupEditingId) == null)
            GroupEditPopup.IsOpen = false;
    }

    // ───────────────────────────── операции ─────────────────────────────

    private bool AssignTabToGroup(BrowserTab tab, TabGroupState group, bool refresh = true)
    {
        if (tab.IsClosed || tab.IsPinned || FindTabGroup(group.Id) == null) return false;
        if (tab.GroupId == group.Id)
        {
            if (group.Collapsed) { group.Collapsed = false; if (refresh) { RefreshTabStripOrder(); PersistSession(); } }
            return true;
        }
        tab.GroupId = group.Id;
        group.Collapsed = false;
        PlaceTabAfterGroup(tab, group.Id);
        PruneTabGroups();
        if (refresh)
        {
            HideTabPreview();
            RefreshTabStripOrder();
            PersistSession();
            ShowToastOnActive($"Вкладка добавлена в группу «{group.Name}»");
        }
        return true;
    }

    private void RemoveTabFromGroup(BrowserTab tab)
    {
        var g = GroupOfTab(tab);
        if (g == null) return;
        var name = g.Name;
        tab.GroupId = "";
        PruneTabGroups();
        HideTabPreview();
        RefreshTabStripOrder();
        PersistSession();
        ShowToastOnActive($"Вкладка убрана из группы «{name}»");
    }

    private void ToggleGroupCollapsed(TabGroupState group)
    {
        if (FindTabGroup(group.Id) == null) return;
        BrowserTab? replacement = null;
        if (!group.Collapsed && _activeTab != null && !_activeTab.IsClosed &&
            string.Equals(_activeTab.GroupId, group.Id, StringComparison.Ordinal))
        {
            replacement = FindTabOutsideGroupNear(group);
            if (replacement == null)
            {
                ShowToastOnActive("Сначала откройте вкладку вне группы — активная вкладка не должна скрываться");
                return;
            }
        }
        group.Collapsed = !group.Collapsed;
        HideTabPreview();
        RefreshTabStripOrder();
        PersistSession();
        if (group.Collapsed && replacement != null)
            SetActiveTab(replacement, true);
    }

    private BrowserTab? FindTabOutsideGroupNear(TabGroupState group)
    {
        var first = -1;
        var last = -1;
        for (var i = 0; i < _tabs.Count; i++)
        {
            var t = _tabs[i];
            if (t.IsClosed || !string.Equals(t.GroupId, group.Id, StringComparison.Ordinal)) continue;
            if (first < 0) first = i;
            last = i;
        }
        if (first < 0) return null;
        for (var i = first - 1; i >= 0; i--)
            if (!_tabs[i].IsClosed && !string.Equals(_tabs[i].GroupId, group.Id, StringComparison.Ordinal)) return _tabs[i];
        for (var i = last + 1; i < _tabs.Count; i++)
            if (!_tabs[i].IsClosed && !string.Equals(_tabs[i].GroupId, group.Id, StringComparison.Ordinal)) return _tabs[i];
        return null;
    }

    private void UngroupAllTabs(TabGroupState group)
    {
        if (FindTabGroup(group.Id) == null) return;
        foreach (var t in _tabs)
            if (string.Equals(t.GroupId, group.Id, StringComparison.Ordinal)) t.GroupId = "";
        _tabGroups.RemoveAll(g => g.Id == group.Id);
        if (GroupEditPopup != null && GroupEditPopup.IsOpen && _groupEditingId == group.Id) GroupEditPopup.IsOpen = false;
        HideTabPreview();
        RefreshTabStripOrder();
        PersistSession();
        ShowToastOnActive($"Группа «{group.Name}» расформирована");
    }

    private void CloseGroupTabs(TabGroupState group)
    {
        if (FindTabGroup(group.Id) == null) return;
        var tabs = GroupTabs(group);
        var name = group.Name;
        if (GroupEditPopup != null && GroupEditPopup.IsOpen && _groupEditingId == group.Id) GroupEditPopup.IsOpen = false;
        _tabGroups.RemoveAll(g => g.Id == group.Id);
        foreach (var t in tabs) t.GroupId = "";
        HideTabPreview();
        foreach (var t in tabs) CloseTab(t);
        if (_tabs.Count > 0) RefreshTabStripOrder();
        PersistSession();
        ShowToastOnActive($"Группа «{name}» закрыта — вкладки можно вернуть через «Недавно закрытые»");
    }

    private void CreateTabInGroup(TabGroupState group)
    {
        if (FindTabGroup(group.Id) == null) return;
        HideTabPreview();
        _ = CreateTabAsync(NewTabUrl(), activate: true, groupId: group.Id);
    }

    private void ShowToastOnActive(string text)
    {
        var t = _activeTab;
        if (t != null && !t.IsClosed && t.CoreReady) ShowPageToast(t, text);
    }

    // ───────────────────────────── палитра групп ─────────────────────────────

    private static Color GroupRawColor(TabGroupState g) => Hex(TabGroupDefaults.NormalizeColor(g.Color));

    private Color GroupInkColor(TabGroupState g)
    {
        var c = GroupRawColor(g);
        return _settings.Theme == "light" ? Mix(c, Hex("#1c1710"), 0.52) : Mix(c, Hex("#ffffff"), 0.20);
    }

    private static SolidColorBrush GroupAlphaBrush(TabGroupState g, byte alpha)
    {
        var c = GroupRawColor(g);
        return new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
    }

    private Brush GroupDotBrush(TabGroupState g) => new SolidColorBrush(GroupRawColor(g));

    // ───────────────────────────── отрисовка ленты вкладок ─────────────────────────────

    /// <summary>
    /// Полностью пересобирает активную ленту вкладок (верхнюю или боковую):
    /// обычные вкладки идут прямо в ленте, группы — в цветных контейнерах с заголовком.
    /// </summary>
    private void RefreshTabStripOrder()
    {
        if (_suppressTabStripRefresh) return;
        if (TabStrip == null || VerticalTabStrip == null) return;
        TabStrip.Children.Clear();
        VerticalTabStrip.Children.Clear();
        _groupWrappers.Clear();
        _groupTabPanels.Clear();
        _groupHeaders.Clear();

        var target = ActiveTabStrip;
        var vertical = _settings.VerticalTabs;
        var builtGroups = new HashSet<string>(StringComparer.Ordinal);

        foreach (var t in _tabs)
        {
            if (t.IsClosed || t.TabVisual == null) continue;
            (t.TabVisual.Parent as Panel)?.Children.Remove(t.TabVisual);

            var group = GroupOfTab(t);
            if (group == null)
            {
                if (!string.IsNullOrEmpty(t.GroupId)) t.GroupId = "";
                target.Children.Add(t.TabVisual);
                MaybePlayTabEntrance(t);
                continue;
            }

            if (!_groupTabPanels.TryGetValue(group.Id, out var panel))
            {
                var container = BuildTabGroupContainer(group, vertical);
                target.Children.Add(container);
                _groupTabPanels.TryGetValue(group.Id, out panel);
                builtGroups.Add(group.Id);
            }
            if (panel != null)
            {
                (t.TabVisual.Parent as Panel)?.Children.Remove(t.TabVisual);
                panel.Children.Add(t.TabVisual);
                MaybePlayTabEntrance(t);
            }
            else
            {
                target.Children.Add(t.TabVisual);
                MaybePlayTabEntrance(t);
            }
        }

        foreach (var t in _tabs)
            if (!t.IsClosed && t.TabVisual != null) UpdateTabVisual(t);
    }

    private Border BuildTabGroupContainer(TabGroupState group, bool vertical)
    {
        var light = _settings.Theme == "light";
        var wrap = new Border
        {
            CornerRadius = new CornerRadius(vertical ? 12 : 10),
            BorderThickness = new Thickness(1),
            Background = GroupAlphaBrush(group, (byte)(light ? 24 : 32)),
            BorderBrush = GroupAlphaBrush(group, (byte)(light ? 92 : 118)),
            Tag = "group:" + group.Id,
            SnapsToDevicePixels = true
        };

        var tabsPanel = new StackPanel
        {
            Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = group.Collapsed ? Visibility.Collapsed : Visibility.Visible
        };
        _groupTabPanels[group.Id] = tabsPanel;

        if (vertical)
        {
            wrap.Margin = new Thickness(5, 3, 5, 4);
            wrap.Padding = new Thickness(0, 0, 0, 3);
            wrap.HorizontalAlignment = HorizontalAlignment.Stretch;
            var col = new StackPanel { Orientation = Orientation.Vertical };
            var top = new Grid { Height = 30, Margin = new Thickness(5, 3, 4, 0) };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var header = BuildGroupHeader(group, vertical: true);
            Grid.SetColumn(header, 0);
            top.Children.Add(header);
            var add = BuildGroupAddButton(group);
            Grid.SetColumn(add, 1);
            top.Children.Add(add);
            col.Children.Add(top);
            tabsPanel.Margin = new Thickness(0, 2, 0, 0);
            col.Children.Add(tabsPanel);
            wrap.Child = col;
        }
        else
        {
            wrap.Margin = new Thickness(5, 2, 3, 2);
            wrap.Height = 36;
            wrap.VerticalAlignment = VerticalAlignment.Center;
            wrap.HorizontalAlignment = HorizontalAlignment.Left;
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var header = BuildGroupHeader(group, vertical: false);
            row.Children.Add(header);
            row.Children.Add(BuildGroupAddButton(group));
            row.Children.Add(tabsPanel);
            wrap.Child = row;
        }

        _groupWrappers[group.Id] = wrap;
        return wrap;
    }

    private Brush GroupHeaderBackground(TabGroupState g)
    {
        var activeHidden = g.Collapsed && _activeTab != null && !_activeTab.IsClosed &&
                           string.Equals(_activeTab.GroupId, g.Id, StringComparison.Ordinal);
        return activeHidden ? GroupAlphaBrush(g, (byte)(_settings.Theme == "light" ? 54 : 66)) : Brushes.Transparent;
    }

    private FrameworkElement BuildGroupHeader(TabGroupState group, bool vertical)
    {
        var ink = new SolidColorBrush(GroupInkColor(group));
        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = GroupDotBrush(group),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        var name = new TextBlock
        {
            Text = group.Name,
            FontSize = vertical ? 12 : 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = ink,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
            MaxWidth = vertical ? 110 : 94,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            IsHitTestVisible = false
        };
        var count = GroupTabs(group).Count;
        var countText = new TextBlock
        {
            Text = count.ToString(),
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = ink,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        var badge = new Border
        {
            Background = GroupAlphaBrush(group, (byte)(_settings.Theme == "light" ? 46 : 60)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(5, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = group.Collapsed ? Visibility.Visible : Visibility.Collapsed,
            Child = countText,
            IsHitTestVisible = false
        };
        var chevron = new Path
        {
            Data = Geometry.Parse(group.Collapsed ? "M0,0 L3.2,3.2 L0,6.4" : "M0,0 L3.2,3.2 L6.4,0"),
            Stroke = ink,
            StrokeThickness = 1.25,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 1, 0, 0),
            IsHitTestVisible = false
        };

        var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(dot);
        content.Children.Add(name);
        content.Children.Add(badge);
        content.Children.Add(chevron);

        var header = new Border
        {
            Background = GroupHeaderBackground(group),
            Cursor = Cursors.Hand,
            Height = 30,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(vertical ? 4 : 6, 0, vertical ? 3 : 2, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = content,
            ToolTip = $"«{group.Name}» · {TabsWordRu(count)}\nКлик — свернуть или развернуть · двойной клик — переименовать · правый клик — меню"
        };
        if (vertical) header.HorizontalAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(header, "Группа вкладок " + group.Name);

        var captured = group;
        header.MouseEnter += (_, _) =>
        {
            if (FindTabGroup(captured.Id) == null) return;
            header.Background = GroupAlphaBrush(captured, (byte)(_settings.Theme == "light" ? 34 : 46));
        };
        header.MouseLeave += (_, _) =>
        {
            if (FindTabGroup(captured.Id) == null) return;
            header.Background = GroupHeaderBackground(captured);
        };
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount >= 2)
            {
                CancelPendingGroupHeaderClick();
                CancelTabDragIfPending();
                var anchor = _groupHeaders.TryGetValue(captured.Id, out var fresh) ? fresh : (FrameworkElement)header;
                OpenGroupEditorForExisting(captured, anchor);
                e.Handled = true;
                return;
            }
            CancelPendingGroupHeaderClick();
            BeginGroupDragCandidate(captured, header, e);
            e.Handled = true;
        };
        header.MouseLeftButtonUp += (_, e) =>
        {
            if (TabDrag_MouseLeftButtonUpForGroup(captured, header, e)) e.Handled = true;
        };
        header.MouseMove += (_, e) => TabDrag_MouseMoveForGroup(captured, header, e);
        header.LostMouseCapture += (_, _) => TabDrag_LostMouseCaptureForGroup(captured, header);
        header.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            CancelTabDragIfPending();
            CancelPendingGroupHeaderClick();
            OpenGroupContextMenu(captured);
        };

        _groupHeaders[group.Id] = header;
        return header;
    }

    private Button BuildGroupAddButton(TabGroupState group)
    {
        var canvas = new Canvas { Width = 10, Height = 10 };
        var path = new Path
        {
            Data = Geometry.Parse("M5,1 V9 M1,5 H9"),
            StrokeThickness = 1.25,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        path.SetResourceReference(Path.StrokeProperty, "MutedBrush");
        canvas.Children.Add(path);
        var btn = new Button
        {
            Style = (Style)FindResource("MiniIconButtonStyle"),
            Width = 22,
            Height = 22,
            Margin = new Thickness(0, 0, 3, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Content = canvas,
            ToolTip = $"Новая вкладка в группе «{group.Name}»"
        };
        AutomationProperties.SetName(btn, "Новая вкладка в группе " + group.Name);
        btn.Click += (_, e) =>
        {
            e.Handled = true;
            CreateTabInGroup(group);
        };
        btn.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            OpenGroupContextMenu(group);
        };
        return btn;
    }

    // ───────────────────────────── контекстные меню ─────────────────────────────

    /// <summary>Добавляет в меню вкладки действия с группами (вызывается из OpenTabContextMenu).</summary>
    private void AppendTabGroupMenuItems(BrowserTab tab)
    {
        AddTabContextSeparator();
        var current = GroupOfTab(tab);
        if (current != null)
        {
            var anchor = _groupHeaders.TryGetValue(current.Id, out var header) ? header : tab.TabVisual;
            AddTabContextItem("✎", "Переименовать группу…", current.Name, () => OpenGroupEditorForExisting(current, anchor));
            AddTabContextItem(current.Collapsed ? "▸" : "▾",
                current.Collapsed ? "Развернуть группу" : "Свернуть группу", TabsWordRu(GroupTabs(current).Count),
                () => ToggleGroupCollapsed(current));
            AddTabContextItem("⊖", "Убрать из группы", "", () => RemoveTabFromGroup(tab));
            AddTabContextItem("×", "Закрыть группу", TabsWordRu(GroupTabs(current).Count), () => CloseGroupTabs(current));
            return;
        }

        var canGroup = !tab.IsPinned && _tabGroups.Count < TabGroupDefaults.MaxGroups;
        var hint = tab.IsPinned ? "открепите" : (_tabGroups.Count >= TabGroupDefaults.MaxGroups ? "лимит" : "остров");
        AddTabContextItem("＋", "Создать группу вкладок…", hint, () =>
        {
            if (canGroup) OpenGroupEditorForNew(tab, tab.TabVisual);
        }, canGroup);

        if (tab.IsPinned) return;
        foreach (var g in _tabGroups.ToList())
        {
            var captured = g;
            AddTabContextItem("●", $"В группу «{captured.Name}»", "", () => AssignTabToGroup(tab, captured, refresh: true));
        }
    }

    private void OpenGroupContextMenu(TabGroupState group)
    {
        if (FindTabGroup(group.Id) == null || TabContextPanel == null || TabContextPopup == null) return;
        HideTabPreview();
        TabContextPanel.Children.Clear();
        var anchor = _groupHeaders.TryGetValue(group.Id, out var h) ? h : null;
        var tabs = GroupTabs(group);
        AddTabContextItem("✎", "Переименовать и цвет…", "", () => OpenGroupEditorForExisting(group, anchor));
        AddTabContextItem(group.Collapsed ? "▸" : "▾", group.Collapsed ? "Развернуть группу" : "Свернуть группу", TabsWordRu(tabs.Count), () => ToggleGroupCollapsed(group));
        AddTabContextItem("＋", "Новая вкладка в группе", "", () => CreateTabInGroup(group));
        AddTabContextSeparator();
        AddTabContextItem("×", "Закрыть группу", TabsWordRu(tabs.Count), () => CloseGroupTabs(group));
        AddTabContextItem("⊖", "Расформировать", "вкладки останутся", () => UngroupAllTabs(group));
        TabContextPopup.IsOpen = true;
    }

    // ───────────────────────────── редактор группы ─────────────────────────────

    private string NextGroupName()
    {
        var used = new HashSet<string>(_tabGroups.Select(g => g.Name), StringComparer.OrdinalIgnoreCase);
        for (var n = 1; n <= TabGroupDefaults.MaxGroups + 2; n++)
        {
            var candidate = "Группа " + n;
            if (!used.Contains(candidate)) return candidate;
        }
        return "Группа";
    }

    private string NextGroupColor()
    {
        var used = new HashSet<string>(_tabGroups.Select(g => TabGroupDefaults.NormalizeColor(g.Color)), StringComparer.Ordinal);
        foreach (var c in TabGroupDefaults.ColorKeys)
            if (!used.Contains(c)) return c;
        return TabGroupDefaults.ColorKeys[_tabGroups.Count % TabGroupDefaults.ColorKeys.Length];
    }

    private void OpenGroupEditorForNew(BrowserTab tab, FrameworkElement? anchor)
    {
        if (tab.IsClosed || tab.IsPinned) return;
        if (_tabGroups.Count >= TabGroupDefaults.MaxGroups)
        {
            ShowToastOnActive($"Лимит: не больше {TabGroupDefaults.MaxGroups} групп вкладок");
            return;
        }
        _groupEditingId = "";
        _groupEditorTab = tab;
        _groupEditorAnchor = anchor ?? tab.TabVisual;
        _groupEditorColor = NextGroupColor();
        var title = string.IsNullOrWhiteSpace(tab.Title) ? "Новая вкладка" : tab.Title.Trim();
        if (title.Length > 32) title = title[..32].TrimEnd() + "…";
        ShowGroupEditor("Новая группа", $"Вкладка «{title}»", NextGroupName(), "Создать", showDelete: false);
    }

    private void OpenGroupEditorForExisting(TabGroupState group, FrameworkElement? anchor)
    {
        if (FindTabGroup(group.Id) == null) return;
        _groupEditingId = group.Id;
        _groupEditorTab = null;
        _groupEditorAnchor = anchor ?? (_groupHeaders.TryGetValue(group.Id, out var h) ? h : null);
        _groupEditorColor = TabGroupDefaults.NormalizeColor(group.Color);
        var n = GroupTabs(group).Count;
        ShowGroupEditor("Группа вкладок", $"{TabsWordRu(n)} · цвет и название", group.Name, "Сохранить", showDelete: true);
    }

    private void ShowGroupEditor(string title, string subtitle, string name, string saveLabel, bool showDelete)
    {
        if (GroupEditPopup == null || GroupEditNameBox == null || _groupEditorAnchor == null) return;
        HideTabPreview();
        HideLinkPreview();
        if (TabContextPopup != null) TabContextPopup.IsOpen = false;
        GroupEditTitle.Text = title;
        GroupEditSubtitle.Text = subtitle;
        GroupEditNameBox.Text = name;
        GroupEditSaveBtn.Content = saveLabel;
        GroupEditDeleteBtn.Visibility = showDelete ? Visibility.Visible : Visibility.Collapsed;
        RenderGroupEditorColors();

        GroupEditPopup.PlacementTarget = _groupEditorAnchor;
        GroupEditPopup.Placement = _settings.VerticalTabs ? PlacementMode.Right : PlacementMode.Bottom;
        GroupEditPopup.HorizontalOffset = _settings.VerticalTabs ? 4 : -12;
        GroupEditPopup.VerticalOffset = _settings.VerticalTabs ? 0 : 4;
        GroupEditPopup.IsOpen = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (GroupEditPopup == null || !GroupEditPopup.IsOpen) return;
            try
            {
                GroupEditNameBox.Focus();
                Keyboard.Focus(GroupEditNameBox);
                GroupEditNameBox.SelectAll();
            }
            catch { }
        }), DispatcherPriority.Input);
    }

    private void RenderGroupEditorColors()
    {
        if (GroupEditColors == null) return;
        GroupEditColors.Children.Clear();
        var selected = TabGroupDefaults.NormalizeColor(_groupEditorColor);
        for (var i = 0; i < TabGroupDefaults.ColorKeys.Length; i++)
        {
            var hex = TabGroupDefaults.ColorKeys[i];
            var colorName = TabGroupDefaults.ColorNames[i];
            var swatch = new Border
            {
                Width = 20,
                Height = 20,
                Margin = new Thickness(2, 2, 2, 2),
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(2),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Tag = hex,
                ToolTip = colorName
            };
            var inner = new Border
            {
                Width = 12,
                Height = 12,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Hex(hex)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            swatch.Child = inner;
            if (hex == selected) swatch.SetResourceReference(Border.BorderBrushProperty, "TextBrush");
            AutomationProperties.SetName(swatch, "Цвет группы: " + colorName);
            var captured = hex;
            swatch.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                _groupEditorColor = captured;
                RenderGroupEditorColors();
            };
            GroupEditColors.Children.Add(swatch);
        }
    }

    private void SaveGroupEditor()
    {
        if (GroupEditPopup == null || !GroupEditPopup.IsOpen) return;
        var raw = (GroupEditNameBox?.Text ?? "").Trim();
        var name = System.Text.RegularExpressions.Regex.Replace(raw, @"\s+", " ");
        var editingId = _groupEditingId;
        var editingGroup = FindTabGroup(editingId);
        var tab = _groupEditorTab;
        if (name.Length == 0) name = editingGroup?.Name ?? "Группа";
        if (name.Length > TabGroupDefaults.MaxNameLength) name = name[..TabGroupDefaults.MaxNameLength].TrimEnd();
        var color = TabGroupDefaults.NormalizeColor(_groupEditorColor);
        GroupEditPopup.IsOpen = false;

        if (editingId.Length > 0)
        {
            if (editingGroup == null || FindTabGroup(editingId) == null) return;
            editingGroup.Name = name;
            editingGroup.Color = color;
            HideTabPreview();
            RefreshTabStripOrder();
            PersistSession();
            ShowToastOnActive($"Группа «{name}» обновлена");
            return;
        }

        if (tab == null || tab.IsClosed || tab.IsPinned) return;
        if (_tabGroups.Count >= TabGroupDefaults.MaxGroups)
        {
            ShowToastOnActive($"Лимит: не больше {TabGroupDefaults.MaxGroups} групп вкладок");
            return;
        }
        var group = new TabGroupState
        {
            Id = NewGroupId(),
            Name = name,
            Color = color,
            Collapsed = false
        };
        _tabGroups.Add(group);
        tab.GroupId = group.Id;
        PlaceTabAfterGroup(tab, group.Id);
        PruneTabGroups();
        HideTabPreview();
        RefreshTabStripOrder();
        PersistSession();
        ShowToastOnActive($"Вкладка добавлена в группу «{name}»");
    }

    private void GroupEditSave_Click(object sender, RoutedEventArgs e) => SaveGroupEditor();

    private void GroupEditCancel_Click(object sender, RoutedEventArgs e)
    {
        if (GroupEditPopup != null) GroupEditPopup.IsOpen = false;
        FocusActiveContent();
    }

    private void GroupEditDelete_Click(object sender, RoutedEventArgs e)
    {
        var id = _groupEditingId;
        if (GroupEditPopup != null) GroupEditPopup.IsOpen = false;
        var group = FindTabGroup(id);
        if (group != null) UngroupAllTabs(group);
    }

    private void GroupEditNameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SaveGroupEditor();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (GroupEditPopup != null) GroupEditPopup.IsOpen = false;
            FocusActiveContent();
        }
    }

    private void GroupEditPopup_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (GroupEditPopup != null) GroupEditPopup.IsOpen = false;
        FocusActiveContent();
    }

    /// <summary>Esc: отменяет активное перетаскивание вкладки/группы или закрывает редактор группы.</summary>
    private bool TryCancelTabInteraction()
    {
        if (_pendingGroupHeaderClick != null)
        {
            CancelPendingGroupHeaderClick();
            return true;
        }
        if (CancelTabDrag()) return true;
        if (GroupEditPopup != null && GroupEditPopup.IsOpen)
        {
            GroupEditPopup.IsOpen = false;
            FocusActiveContent();
            return true;
        }
        return false;
    }
}
