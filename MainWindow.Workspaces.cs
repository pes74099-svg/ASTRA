using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Astra.Services;
using Microsoft.Web.WebView2.Core;

namespace Astra;

/// <summary>
/// Рабочие пространства: именованные наборы вкладок.
/// Каждое пространство хранит свои вкладки в workspaces.json; переключение сохраняет
/// текущий набор и открывает вкладки выбранного пространства.
/// </summary>
public partial class MainWindow
{
    private List<WorkspaceEntry> _workspaces = new();
    private string _workspaceActiveId = "";
    private bool _workspacesReady;
    private bool _workspacesStoreExisted;
    private bool _switchingWorkspace;
    private bool _suppressClosedRemember;
    private bool _workspaceRenameGuard;
    private string _workspaceContainerClearArmedId = "";
    private DateTime _workspaceContainerClearArmedUntil;

    private void InitWorkspaces()
    {
        var loaded = WorkspacesStore.Load();
        _workspacesStoreExisted = loaded != null;
        if (loaded is { Count: > 0 }) _workspaces = loaded;
        if (_workspaces.Count == 0)
        {
            _workspaces.Add(new WorkspaceEntry
            {
                Id = "main",
                Name = "Основное",
                CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            });
            WorkspacesStore.Save(_workspaces);
        }
        var wanted = (_settings.ActiveWorkspaceId ?? "").Trim();
        if (wanted.Length == 0 || !_workspaces.Any(w => string.Equals(w.Id, wanted, StringComparison.OrdinalIgnoreCase)))
        {
            wanted = _workspaces[0].Id;
            _settings.ActiveWorkspaceId = wanted;
            SettingsStore.Save(_settings);
        }
        _workspaceActiveId = _workspaces.First(w => string.Equals(w.Id, wanted, StringComparison.OrdinalIgnoreCase)).Id;
        _workspacesReady = true;
        UpdateWorkspaceUi();
        UpdateClosedTabsMenuUi();
    }

    private WorkspaceEntry ActiveWorkspace()
    {
        var ws = _workspaces.FirstOrDefault(w => w.Id == _workspaceActiveId);
        if (ws == null)
        {
            ws = _workspaces[0];
            _workspaceActiveId = ws.Id;
        }
        return ws;
    }

    private void UpdateWorkspaceUi()
    {
        try
        {
            if (_workspaces.Count == 0) return;
            var name = ActiveWorkspace().Name;
            if (WorkspaceNameText != null) WorkspaceNameText.Text = name;
            if (SidebarWorkspaceNameText != null) SidebarWorkspaceNameText.Text = name;
            if (MenuWorkspaceHint != null) MenuWorkspaceHint.Text = name;
            if (WorkspaceBtn != null) WorkspaceBtn.ToolTip = $"Рабочие пространства · {name}{(string.IsNullOrEmpty(ActiveWorkspace().ContainerId) ? "" : " · изолированный профиль")} (Ctrl+Shift+K)";
            if (SidebarWorkspaceBtn != null) SidebarWorkspaceBtn.ToolTip = $"Рабочие пространства · {name} (Ctrl+Shift+K)";
            UpdateWorkspaceContainerUi();
        }
        catch { /* элементы могли ещё не создаться */ }
    }

    // ───────────────────────────── старт и сохранение ─────────────────────────────

    /// <summary>
    /// Восстанавливает вкладки активного рабочего пространства при запуске.
    /// При первом запуске после обновления переносит прежнюю session.json в первое пространство.
    /// </summary>
    private async Task<bool> RestoreStartupWorkspacesAsync(string newTabUrl)
    {
        if (!_workspacesReady) return false;
        var ws = ActiveWorkspace();
        var urls = ws.Urls.ToList();
        var activeIndex = ws.ActiveIndex;
        var pinnedCount = ws.PinnedCount;
        List<TabGroupState>? savedGroups = ws.Groups;
        List<string>? savedGroupIds = ws.TabGroupIds;
        var savedParents = ws.TabParents;
        var savedCollapsed = ws.TabCollapsed;
        var migrated = false;

        if (urls.Count == 0 && !_workspacesStoreExisted)
        {
            var session = SettingsStore.LoadSession();
            if (session != null && session.Urls.Count > 0)
            {
                urls = session.Urls.Take(WorkspacesStore.MaxUrls).ToList();
                activeIndex = session.ActiveIndex;
                pinnedCount = session.PinnedCount;
                savedGroups = session.Groups;
                savedGroupIds = session.TabGroupIds;
                savedParents = session.TabParents;
                savedCollapsed = session.TabCollapsed;
                migrated = true;
            }
        }
        if (urls.Count == 0) return false;
        pinnedCount = Math.Clamp(pinnedCount, 0, urls.Count);
        var (groups, groupIds) = TabGroupDefaults.Sanitize(savedGroups, savedGroupIds, urls.Count, pinnedCount);
        if (migrated)
        {
            ws.Urls = urls.ToList();
            ws.ActiveIndex = Math.Clamp(activeIndex, 0, Math.Max(0, urls.Count - 1));
            ws.PinnedCount = pinnedCount;
            ws.Groups = groups.Count > 0 ? groups.Select(CloneTabGroup).ToList() : null;
            ws.TabGroupIds = groupIds.Any(x => x.Length > 0) ? groupIds.ToList() : null;
            ws.TabParents = savedParents != null && savedParents.Count == urls.Count ? savedParents.ToList() : null;
            ws.TabCollapsed = savedCollapsed != null && savedCollapsed.Count == urls.Count ? savedCollapsed.ToList() : null;
            WorkspacesStore.Save(_workspaces);
        }
        LoadTabGroups(groups);

        BrowserTab? activeCandidate = null;
        var restored = new BrowserTab?[urls.Count];
        var prevSuppress = _suppressTabStripRefresh;
        _suppressTabStripRefresh = true;
        try
        {
            for (var i = 0; i < urls.Count; i++)
            {
                var url = AddressResolver.ResolveExternal(urls[i], newTabUrl) ?? newTabUrl;
                var tab = await CreateTabAsync(url, activate: false);
                if (tab == null) continue;
                restored[i] = tab;
                if (i < pinnedCount)
                {
                    tab.IsPinned = true;
                    UpdateTabVisual(tab);
                }
                else if (i < groupIds.Count && groupIds[i].Length > 0)
                {
                    tab.GroupId = groupIds[i];
                }
                if (i == Math.Clamp(activeIndex, 0, urls.Count - 1)) activeCandidate = tab;
            }
            ApplyTabTreeSnapshot(restored, savedParents, savedCollapsed);
            NormalizeGroupContiguity();
        }
        finally
        {
            _suppressTabStripRefresh = prevSuppress;
        }
        if (_tabs.Count > 0)
        {
            RefreshTabStripOrder();
            SetActiveTab(activeCandidate ?? _tabs[0], true);
            return true;
        }
        return false;
    }

    /// <summary>Снимок открытых (не приватных) вкладок для session.json и рабочего пространства.</summary>
    private SessionState? SnapshotOpenTabs()
    {
        var urls = new List<string>();
        var groupIds = new List<string>();
        var includedTabs = new List<BrowserTab>();
        var activeIndex = 0;
        var pinnedCount = 0;
        var seenUnpinned = false;
        foreach (var tab in _tabs)
        {
            // Приватные, временные (Комета) и служебные вкладки новых функций в сессию не попадают.
            if (tab.IsClosed || tab.IsPrivate || IsEphemeralFeatureTab(tab)) continue;
            if (ReferenceEquals(tab, _activeTab)) activeIndex = urls.Count;
            if (tab.IsPinned && !seenUnpinned) pinnedCount++;
            else seenUnpinned = true;
            if (tab.IsNewTab) urls.Add("astra://newtab");
            else if (tab.IsInternal) urls.Add(AddressResolver.DisplayUrl(tab.Url));
            else if (tab.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || tab.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                urls.Add(tab.Url);
            else urls.Add("astra://newtab");
            groupIds.Add(tab.IsPinned ? "" : (tab.GroupId ?? ""));
            includedTabs.Add(tab);
        }
        if (urls.Count == 0) return null;
        pinnedCount = Math.Clamp(pinnedCount, 0, urls.Count);
        var (groups, cleanIds) = TabGroupDefaults.Sanitize(_tabGroups, groupIds, urls.Count, pinnedCount);
        var parents = new List<int>();
        var collapsed = new List<bool>();
        BuildTabTreeSnapshot(includedTabs, parents, collapsed);
        return new SessionState
        {
            Urls = urls,
            ActiveIndex = Math.Clamp(activeIndex, 0, urls.Count - 1),
            PinnedCount = pinnedCount,
            Groups = groups.Count > 0 ? groups : null,
            TabGroupIds = cleanIds.Any(x => x.Length > 0) ? cleanIds : null,
            TabParents = parents.Any(x => x >= 0) ? parents : null,
            TabCollapsed = collapsed.Any(x => x) ? collapsed : null
        };
    }

    private static bool SameTabGroups(List<TabGroupState>? a, List<TabGroupState> b)
    {
        var count = a?.Count ?? 0;
        if (count != b.Count) return false;
        for (var i = 0; i < count; i++)
        {
            var x = a![i];
            var y = b[i];
            if (!string.Equals(x.Id, y.Id, StringComparison.Ordinal) ||
                !string.Equals(x.Name, y.Name, StringComparison.Ordinal) ||
                !string.Equals(x.Color, y.Color, StringComparison.Ordinal) ||
                x.Collapsed != y.Collapsed) return false;
        }
        return true;
    }

    private static bool SameTabGroupIds(List<string>? a, List<string> b, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var x = a != null && i < a.Count ? (a[i] ?? "") : "";
            var y = i < b.Count ? (b[i] ?? "") : "";
            if (!string.Equals(x, y, StringComparison.Ordinal)) return false;
        }
        return true;
    }

    private static bool SameNullableList<T>(List<T>? a, List<T>? b)
    {
        if (a == null && b == null) return true;
        if (a == null || b == null) return false;
        return a.SequenceEqual(b);
    }

    private void PersistActiveWorkspace(SessionState snapshot)
    {
        try
        {
            // Только строго активное пространство: при удалении активного его уже нет в списке.
            var ws = _workspaces.FirstOrDefault(w => w.Id == _workspaceActiveId);
            if (ws == null) return;
            var urls = snapshot.Urls.Take(WorkspacesStore.MaxUrls).ToList();
            var activeIndex = Math.Clamp(snapshot.ActiveIndex, 0, Math.Max(0, urls.Count - 1));
            var pinnedCount = Math.Clamp(snapshot.PinnedCount, 0, urls.Count);
            var rawIds = new List<string>(urls.Count);
            for (var i = 0; i < urls.Count; i++)
                rawIds.Add(snapshot.TabGroupIds != null && i < snapshot.TabGroupIds.Count ? (snapshot.TabGroupIds[i] ?? "") : "");
            var (groups, groupIds) = TabGroupDefaults.Sanitize(snapshot.Groups, rawIds, urls.Count, pinnedCount);
            var parents = snapshot.TabParents != null ? snapshot.TabParents.Take(urls.Count).ToList() : null;
            var collapsed = snapshot.TabCollapsed != null ? snapshot.TabCollapsed.Take(urls.Count).ToList() : null;
            if (ws.Urls.SequenceEqual(urls) && ws.ActiveIndex == activeIndex && ws.PinnedCount == pinnedCount &&
                SameTabGroups(ws.Groups, groups) && SameTabGroupIds(ws.TabGroupIds, groupIds, urls.Count) &&
                SameNullableList(ws.TabParents, parents) && SameNullableList(ws.TabCollapsed, collapsed))
                return;
            ws.Urls = urls;
            ws.ActiveIndex = activeIndex;
            ws.PinnedCount = pinnedCount;
            ws.Groups = groups.Count > 0 ? groups.Select(CloneTabGroup).ToList() : null;
            ws.TabGroupIds = groupIds.Any(x => x.Length > 0) ? groupIds : null;
            ws.TabParents = parents != null && parents.Any(x => x >= 0) ? parents : null;
            ws.TabCollapsed = collapsed != null && collapsed.Any(x => x) ? collapsed : null;
            WorkspacesStore.Save(_workspaces);
        }
        catch (Exception ex)
        {
            App.Log("PERSIST WORKSPACE: " + ex.Message);
        }
    }

    // ───────────────────────────── переключение ─────────────────────────────

    private async Task SwitchWorkspaceAsync(string id, string? toast = null)
    {
        if (!_workspacesReady || _switchingWorkspace) return;
        var target = _workspaces.FirstOrDefault(w => w.Id == id);
        if (target == null) return;
        if (id == _workspaceActiveId)
        {
            UpdateWorkspaceUi();
            if (toast != null)
            {
                var cur0 = _activeTab;
                if (cur0 != null && !cur0.IsClosed) ShowPageToast(cur0, toast);
            }
            return;
        }

        BrowserTab? activeCandidate = null;
        var prevSuppress = _suppressTabStripRefresh;
        _switchingWorkspace = true;
        _suppressClosedRemember = true;
        _suppressTabStripRefresh = true;
        try
        {
            var snap = SnapshotOpenTabs();
            if (snap != null) PersistActiveWorkspace(snap);

            _workspaceActiveId = id;
            _settings.ActiveWorkspaceId = id;
            SettingsStore.Save(_settings);

            HideLinkPreview();
            HideTabPreview();
            CancelTabDragIfPending();
            CancelPendingGroupHeaderClick();
            if (VideoSpeedPopup != null && VideoSpeedPopup.IsOpen) VideoSpeedPopup.IsOpen = false;
            if (WorkspacePopup != null) WorkspacePopup.IsOpen = false;
            if (TabContextPopup != null && TabContextPopup.IsOpen) TabContextPopup.IsOpen = false;
            if (GroupEditPopup != null && GroupEditPopup.IsOpen) GroupEditPopup.IsOpen = false;
            if (IsSplitActive) ExitSplitScreen();

            // Закрываем вкладки текущего пространства, не добавляя их в «Недавно закрытые».
            foreach (var t in _tabs.ToList()) CloseTab(t);
            _tabGroups.Clear();

            var newTabUrl = NewTabUrl();
            var urls = target.Urls.Where(u => !string.IsNullOrWhiteSpace(u)).ToList();
            if (urls.Count == 0) urls.Add("astra://newtab");
            var activeIndex = Math.Clamp(target.ActiveIndex, 0, urls.Count - 1);
            var pinnedCount = Math.Clamp(target.PinnedCount, 0, urls.Count);
            var (groups, groupIds) = TabGroupDefaults.Sanitize(target.Groups, target.TabGroupIds, urls.Count, pinnedCount);
            LoadTabGroups(groups);
            var restored = new BrowserTab?[urls.Count];
            for (var i = 0; i < urls.Count; i++)
            {
                var url = AddressResolver.ResolveExternal(urls[i], newTabUrl) ?? newTabUrl;
                var tab = await CreateTabAsync(url, activate: false);
                if (tab == null) continue;
                restored[i] = tab;
                if (i < pinnedCount)
                {
                    tab.IsPinned = true;
                    UpdateTabVisual(tab);
                }
                else if (i < groupIds.Count && groupIds[i].Length > 0)
                {
                    tab.GroupId = groupIds[i];
                }
                if (i == activeIndex) activeCandidate = tab;
            }
            ApplyTabTreeSnapshot(restored, target.TabParents, target.TabCollapsed);
            NormalizeGroupContiguity();
        }
        catch (Exception ex)
        {
            App.Log("SWITCH WORKSPACE: " + ex.Message);
        }
        finally
        {
            _switchingWorkspace = false;
            _suppressClosedRemember = false;
            _suppressTabStripRefresh = prevSuppress;
        }

        RefreshTabStripOrder();
        if (_tabs.Count > 0) SetActiveTab(activeCandidate ?? _tabs[0], true);
        else EnsureSomeTab();
        UpdateWorkspaceUi();
        PersistSession();
        var cur = _activeTab;
        if (cur != null && !cur.IsClosed) ShowPageToast(cur, toast ?? $"Пространство «{target.Name}»");
    }

    // ───────────────────────────── создание, переименование, удаление ─────────────────────────────

    private void ApplyWorkspaceRename()
    {
        if (_workspaceRenameGuard || WorkspaceNameBox == null || _workspaces.Count == 0) return;
        var ws = ActiveWorkspace();
        var name = (WorkspaceNameBox.Text ?? "").Trim();
        if (name.Length > 36) name = name[..36];
        if (name.Length == 0)
        {
            WorkspaceNameBox.Text = ws.Name;
            return;
        }
        if (name == ws.Name) return;
        _workspaceRenameGuard = true;
        try
        {
            ws.Name = name;
            WorkspacesStore.Save(_workspaces);
            UpdateWorkspaceUi();
            // Отложенно: если переименование вызвано потерей фокуса при клике по строке списка,
            // не пересоздаём список до завершения клика.
            Dispatcher.BeginInvoke(new Action(RenderWorkspaceList), System.Windows.Threading.DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            App.Log("RENAME WORKSPACE: " + ex.Message);
        }
        finally
        {
            _workspaceRenameGuard = false;
        }
    }

    private void WorkspacePopup_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (WorkspacePopup != null) WorkspacePopup.IsOpen = false;
        FocusActiveContent();
    }

    private void CreateWorkspaceAndSwitch()
    {
        if (_switchingWorkspace) return;
        ApplyWorkspaceRename();
        if (_workspaces.Count >= WorkspacesStore.MaxItems)
        {
            var cur = _activeTab;
            if (cur != null && !cur.IsClosed)
                ShowPageToast(cur, $"Лимит: не более {WorkspacesStore.MaxItems} рабочих пространств");
            UpdateWorkspaceCreateState();
            return;
        }
        var used = new HashSet<string>(_workspaces.Select(w => w.Name), StringComparer.OrdinalIgnoreCase);
        var n = _workspaces.Count + 1;
        string name;
        do { name = "Пространство " + n; n++; } while (used.Contains(name));
        var ws = new WorkspaceEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        _workspaces.Add(ws);
        WorkspacesStore.Save(_workspaces);
        UpdateWorkspaceUi();
        _ = SwitchWorkspaceAsync(ws.Id, $"Создано пространство «{name}»");
    }

    private void DeleteWorkspace(string id)
    {
        if (_switchingWorkspace || _workspaces.Count <= 1) return;
        var ws = _workspaces.FirstOrDefault(w => w.Id == id);
        if (ws == null) return;
        var wasActive = id == _workspaceActiveId;
        _workspaces.Remove(ws);
        WorkspacesStore.Save(_workspaces);
        if (wasActive)
        {
            var next = _workspaces[0];
            _ = SwitchWorkspaceAsync(next.Id, $"Пространство «{ws.Name}» удалено");
        }
        else
        {
            RenderWorkspaceList();
            UpdateWorkspaceUi();
            var t = _activeTab;
            if (t != null && !t.IsClosed && t.CoreReady) ShowPageToast(t, $"Пространство «{ws.Name}» удалено");
        }
    }

    // ───────────────────────────── интерфейс ─────────────────────────────

    private void WorkspaceBtn_Click(object sender, RoutedEventArgs e)
    {
        if (WorkspacePopup == null) return;
        if (ConsumeTriggerToggleClose(WorkspacePopup)) return;
        if (WorkspacePopup.IsOpen) { WorkspacePopup.IsOpen = false; return; }
        OpenWorkspacePopup();
    }

    private void UpdateWorkspaceCreateState()
    {
        try
        {
            if (WorkspaceCreateBtn == null) return;
            var can = _workspaces.Count < WorkspacesStore.MaxItems;
            WorkspaceCreateBtn.IsEnabled = can;
            WorkspaceCreateBtn.Opacity = can ? 1.0 : 0.45;
        }
        catch { }
    }

    private void MenuWorkspaces_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        OpenWorkspacePopup();
    }

    private void OpenWorkspacePopup()
    {
        if (WorkspacePopup == null) return;
        HideLinkPreview();
        RenderWorkspacePopup();
        WorkspacePopup.IsOpen = true;
    }

    // ───────────────────────────── изолированный профиль (контейнер) ─────────────────────────────
    //
    // Пространство может хранить cookies/кэш/входы в отдельном профиле WebView2.
    // Пустой ContainerId = общий профиль (совместимость со старыми workspaces.json).
    // Переключение применяется к вновь создаваемым вкладкам; после смены пространства
    // все его вкладки пересоздаются в нужном окружении.

    private void WorkspaceContainerBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_switchingWorkspace || _workspaces.Count == 0) return;
        var ws = ActiveWorkspace();
        if (string.IsNullOrEmpty(ws.ContainerId))
            ws.ContainerId = MakeContainerId(ws);
        else
            ws.ContainerId = "";
        WorkspacesStore.Save(_workspaces);
        UpdateWorkspaceContainerUi();
        RenderWorkspaceList();
        App.Log("WORKSPACE CONTAINER id=" + ws.Id + " container=" + (ws.ContainerId.Length > 0 ? ws.ContainerId : "default"));
        var t = _activeTab;
        if (t != null && !t.IsClosed)
        {
            ShowPageToast(t, ws.ContainerId.Length > 0
                ? "Изолированный профиль включён — новые вкладки откроются в отдельном контейнере"
                : "Изолированный профиль выключен — новые вкладки используют общий профиль");
        }
    }

    private static string MakeContainerId(WorkspaceEntry ws)
    {
        var raw = (ws.Id ?? "").Trim().ToLowerInvariant();
        var sb = new System.Text.StringBuilder("ws-");
        uint h = 2166136261;
        foreach (var ch in raw)
        {
            h ^= ch;
            h *= 16777619;
            if (sb.Length < 16 && ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))) sb.Append(ch);
        }
        sb.Append('-');
        sb.Append(h.ToString("x8"));
        var id = sb.ToString();
        return id.Length > 24 ? id[..24] : id;
    }

    private void UpdateWorkspaceContainerUi()
    {
        try
        {
            if (WorkspaceContainerBtn == null) return;
            var ws = _workspaces.Count > 0 ? ActiveWorkspace() : null;
            var on = ws != null && !string.IsNullOrEmpty(ws.ContainerId);
            if (WorkspaceContainerCheck != null) WorkspaceContainerCheck.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (WorkspaceContainerSub != null) WorkspaceContainerSub.Text = on ? "Включён · отдельные cookies и входы" : "Общий профиль браузера";
            if (WorkspaceClearContainerBtn != null)
                WorkspaceClearContainerBtn.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (WorkspaceClearContainerSub != null)
            {
                var id = ws != null ? SanitizeContainerId(ws.ContainerId) : "";
                var armed = on && id.Length > 0 &&
                            string.Equals(_workspaceContainerClearArmedId, id, StringComparison.OrdinalIgnoreCase) &&
                            DateTime.UtcNow <= _workspaceContainerClearArmedUntil;
                WorkspaceClearContainerSub.Text = armed
                    ? "Нажмите ещё раз для подтверждения"
                    : "cookies, кэш и данные сайтов";
            }
        }
        catch { }
    }

    private async void WorkspaceClearContainerBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_workspaces.Count == 0) return;
        var ws = ActiveWorkspace();
        var id = SanitizeContainerId(ws.ContainerId);
        if (id.Length == 0) return;
        var now = DateTime.UtcNow;
        if (!string.Equals(_workspaceContainerClearArmedId, id, StringComparison.OrdinalIgnoreCase) ||
            now > _workspaceContainerClearArmedUntil)
        {
            _workspaceContainerClearArmedId = id;
            _workspaceContainerClearArmedUntil = now.AddSeconds(5);
            UpdateWorkspaceContainerUi();
            return;
        }
        _workspaceContainerClearArmedId = "";
        _workspaceContainerClearArmedUntil = DateTime.MinValue;
        var kinds = CoreWebView2BrowsingDataKinds.Cookies | CoreWebView2BrowsingDataKinds.AllSite |
                    CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage;
        var result = await ClearSingleContainerAsync(id, kinds);
        UpdateWorkspaceContainerUi();
        var t = _activeTab;
        if (t != null && !t.IsClosed)
            ShowPageToast(t, result > 0
                ? "Данные изолированного профиля очищены"
                : result == 0
                    ? "Данные профиля будут очищены при следующем открытии вкладки"
                    : "Не удалось очистить данные профиля");
    }

    private void RenderWorkspacePopup()
    {
        if (WorkspaceListPanel == null) return;
        _workspaceContainerClearArmedId = "";
        _workspaceContainerClearArmedUntil = DateTime.MinValue;
        if (WorkspaceNameBox != null && !WorkspaceNameBox.IsKeyboardFocusWithin)
            WorkspaceNameBox.Text = ActiveWorkspace().Name;
        RenderWorkspaceList();
        UpdateWorkspaceContainerUi();
        UpdateWorkspaceCreateState();
    }

    private void RenderWorkspaceList()
    {
        if (WorkspaceListPanel == null) return;
        WorkspaceListPanel.Children.Clear();
        foreach (var ws in _workspaces.ToList())
        {
            var row = new Grid { Margin = new Thickness(0, 1, 0, 1), Height = 34 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var btn = new Button
            {
                Style = (Style)FindResource("MenuItemStyle"),
                Height = 34,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = BuildWorkspaceRowContent(ws, ws.Id == _workspaceActiveId)
            };
            var capturedId = ws.Id;
            btn.Click += (_, _) =>
            {
                if (WorkspacePopup != null) WorkspacePopup.IsOpen = false;
                _ = SwitchWorkspaceAsync(capturedId);
            };
            Grid.SetColumn(btn, 0);
            row.Children.Add(btn);

            if (_workspaces.Count > 1)
            {
                var del = new Button
                {
                    Style = (Style)FindResource("MiniIconButtonStyle"),
                    Width = 26,
                    Height = 26,
                    Margin = new Thickness(2, 0, 0, 0),
                    ToolTip = "Удалить пространство",
                    Content = new TextBlock
                    {
                        Text = "×",
                        FontSize = 13,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                var capturedDelId = ws.Id;
                del.Click += (_, e) => { e.Handled = true; DeleteWorkspace(capturedDelId); };
                Grid.SetColumn(del, 1);
                row.Children.Add(del);
            }
            WorkspaceListPanel.Children.Add(row);
        }
        UpdateWorkspaceCreateState();
    }

    private static string WorkspaceTabsWord(int n)
    {
        var m10 = n % 10;
        var m100 = n % 100;
        if (m10 == 1 && m100 != 11) return "вкладка";
        if (m10 >= 2 && m10 <= 4 && (m100 < 12 || m100 > 14)) return "вкладки";
        return "вкладок";
    }

    private static FrameworkElement BuildWorkspaceRowContent(WorkspaceEntry ws, bool active)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var check = new TextBlock
        {
            Text = active ? "✓" : "▦",
            FontSize = active ? 12 : 11.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        check.SetResourceReference(TextBlock.ForegroundProperty, active ? "AccentBrush" : "MutedBrush");
        Grid.SetColumn(check, 0);
        grid.Children.Add(check);

        var name = new TextBlock
        {
            Text = ws.Name,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);

        var count = new TextBlock
        {
            Text = (string.IsNullOrEmpty(ws.ContainerId) ? "" : "◈ ") +
                   (ws.Urls.Count == 0 ? "пусто" : $"{ws.Urls.Count} {WorkspaceTabsWord(ws.Urls.Count)}"),
            FontSize = 10.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 2, 0)
        };
        count.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        Grid.SetColumn(count, 2);
        grid.Children.Add(count);
        return grid;
    }

    private void WorkspaceNameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            ApplyWorkspaceRename();
            WorkspaceNameBox.SelectAll();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (WorkspaceNameBox != null) WorkspaceNameBox.Text = ActiveWorkspace().Name;
            if (WorkspacePopup != null) WorkspacePopup.IsOpen = false;
            FocusActiveContent();
        }
    }

    private void WorkspaceNameBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        ApplyWorkspaceRename();
    }

    private void WorkspaceCreateBtn_Click(object sender, RoutedEventArgs e)
    {
        if (WorkspacePopup != null) WorkspacePopup.IsOpen = false;
        CreateWorkspaceAndSwitch();
    }
}
