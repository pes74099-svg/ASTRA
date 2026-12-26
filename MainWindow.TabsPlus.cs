using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Astra.Services;

namespace Astra;

/// <summary>
/// Дополнительные возможности вкладок: возврат закрытых вкладок, контекстное меню вкладки,
/// поиск по вкладкам (Ctrl+Shift+A) и масштаб страницы (Ctrl+ + / - / 0) с запоминанием по сайту.
/// </summary>
public partial class MainWindow
{
    private const int MaxClosedTabs = 25;
    private static readonly double[] ZoomSteps = { 0.5, 0.67, 0.75, 0.8, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0, 4.0, 5.0 };

    private readonly List<ClosedTabState> _closedTabs = new();
    private DispatcherTimer? _zoomSaveTimer;
    private DispatcherTimer? _zoomBadgeTimer;
    private bool _applyingZoom;
    private List<BrowserTab> _tabSearchItems = new();
    private int _tabSearchIndex = -1;

    private void InitPlusFeatures()
    {
        try
        {
            foreach (var entry in ClosedTabsStore.Load())
                if (!string.IsNullOrWhiteSpace(entry.Url)) _closedTabs.Add(entry);
            if (_closedTabs.Count > MaxClosedTabs)
                _closedTabs.RemoveRange(0, _closedTabs.Count - MaxClosedTabs);
        }
        catch { }

        _zoomSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _zoomSaveTimer.Tick += (_, _) =>
        {
            _zoomSaveTimer!.Stop();
            try { SettingsStore.Save(_settings); } catch (Exception ex) { App.Log("ZOOM SAVE: " + ex.Message); }
        };
        _zoomBadgeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        _zoomBadgeTimer.Tick += (_, _) =>
        {
            _zoomBadgeTimer!.Stop();
            HideZoomBadge();
        };
    }

    // ───────────────────────────── закрытые вкладки ─────────────────────────────

    private void SaveClosedTabs()
    {
        try { ClosedTabsStore.Save(_closedTabs); } catch { }
        UpdateClosedTabsMenuUi();
    }

    private void RememberClosedTab(BrowserTab tab)
    {
        if (tab.IsPrivate || _suppressClosedRemember || IsEphemeralFeatureTab(tab)) return;
        try
        {
            var url = tab.IsNewTab ? "astra://newtab" : tab.Url;
            if (string.IsNullOrWhiteSpace(url) || url.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return;
            _closedTabs.Add(new ClosedTabState
            {
                Url = url,
                Title = (tab.Title ?? "").Trim(),
                ClosedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            });
            if (_closedTabs.Count > MaxClosedTabs)
                _closedTabs.RemoveRange(0, _closedTabs.Count - MaxClosedTabs);
            SaveClosedTabs();
            if (ClosedTabsPopup != null && ClosedTabsPopup.IsOpen) RenderClosedTabsPopup();
        }
        catch { }
    }

    private void OpenClosedTabEntry(ClosedTabState entry)
    {
        var url = AddressResolver.ResolveExternal(entry.Url, NewTabUrl()) ?? NewTabUrl();
        _ = CreateTabAsync(url, activate: true);
    }

    private void ReopenClosedTab()
    {
        if (_closedTabs.Count == 0) return;
        var entry = _closedTabs[^1];
        _closedTabs.RemoveAt(_closedTabs.Count - 1);
        SaveClosedTabs();
        if (ClosedTabsPopup != null && ClosedTabsPopup.IsOpen) RenderClosedTabsPopup();
        OpenClosedTabEntry(entry);
    }

    private void ReopenClosedTabAt(int index)
    {
        if (index < 0 || index >= _closedTabs.Count) return;
        var entry = _closedTabs[index];
        _closedTabs.RemoveAt(index);
        SaveClosedTabs();
        if (ClosedTabsPopup != null) ClosedTabsPopup.IsOpen = false;
        OpenClosedTabEntry(entry);
    }

    private void UpdateClosedTabsMenuUi()
    {
        try
        {
            if (MenuClosedHint != null)
                MenuClosedHint.Text = _closedTabs.Count == 0 ? "пусто" : _closedTabs.Count.ToString();
        }
        catch { }
    }

    private void MenuClosedTabs_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        if (ClosedTabsPopup == null) return;
        if (ClosedTabsPopup.IsOpen) { ClosedTabsPopup.IsOpen = false; return; }
        HideLinkPreview();
        RenderClosedTabsPopup();
        ClosedTabsPopup.IsOpen = true;
    }

    private void ClosedTabsPopup_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (ClosedTabsPopup != null) ClosedTabsPopup.IsOpen = false;
        FocusActiveContent();
    }

    private static string FormatClosedAgo(long ms)
    {
        if (ms <= 0) return "";
        var diff = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - ms;
        if (diff < 60000) return "только что";
        if (diff < 3600000) return Math.Max(1, diff / 60000) + " мин назад";
        if (diff < 86400000) return Math.Max(1, diff / 3600000) + " ч назад";
        if (diff < 7 * 86400000L) return Math.Max(1, diff / 86400000) + " дн назад";
        try { return DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("dd.MM", CultureInfo.InvariantCulture); }
        catch { return ""; }
    }

    private void RenderClosedTabsPopup()
    {
        if (ClosedTabsListPanel == null || ClosedTabsEmpty == null) return;
        ClosedTabsListPanel.Children.Clear();
        ClosedTabsEmpty.Visibility = _closedTabs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        for (var i = _closedTabs.Count - 1; i >= 0; i--)
        {
            var entry = _closedTabs[i];
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var glyph = new TextBlock { Text = "↺", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            Grid.SetColumn(glyph, 0);
            grid.Children.Add(glyph);

            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var display = AddressResolver.DisplayUrl(entry.Url);
            var title = string.IsNullOrWhiteSpace(entry.Title) ? (display.Length > 0 ? display : entry.Url) : entry.Title;
            var titleTb = new TextBlock
            {
                Text = title,
                FontSize = 12.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap
            };
            titleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            texts.Children.Add(titleTb);
            if (!string.IsNullOrWhiteSpace(display))
            {
                var sub = new TextBlock
                {
                    Text = display,
                    FontSize = 10.5,
                    Margin = new Thickness(0, 1, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.NoWrap
                };
                sub.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                texts.Children.Add(sub);
            }
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);

            var when = new TextBlock
            {
                Text = FormatClosedAgo(entry.ClosedAt),
                FontSize = 10.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 2, 0)
            };
            when.SetResourceReference(TextBlock.ForegroundProperty, "FaintBrush");
            Grid.SetColumn(when, 2);
            grid.Children.Add(when);

            var idx = i;
            var btn = new Button
            {
                Style = (Style)FindResource("MenuItemStyle"),
                Height = 40,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = grid
            };
            btn.Click += (_, _) => ReopenClosedTabAt(idx);
            ClosedTabsListPanel.Children.Add(btn);
        }
    }

    // ───────────────────────────── звук вкладки ─────────────────────────────

    // Динамик с волнами (звук играет) и динамик с крестиком (звук выключен).
    private const string TabAudioPlayingGeometry =
        "M1.4,4.5 H3.6 L6.1,2.4 V9.6 L3.6,7.5 H1.4 Z M8.1,4.0 C9.0,4.8 9.0,7.2 8.1,8.0 M9.7,2.8 C11.3,4.2 11.3,7.8 9.7,9.2";
    private const string TabAudioMutedGeometry =
        "M1.4,4.5 H3.6 L6.1,2.4 V9.6 L3.6,7.5 H1.4 Z M8.2,4.3 L10.9,8.1 M10.9,4.3 L8.2,8.1";

    private void OnTabMutedChanged(BrowserTab tab)
    {
        if (tab.IsClosed || !tab.CoreReady) return;
        try { tab.IsMuted = tab.Core.IsMuted; } catch { }
        UpdateTabVisual(tab);
    }

    private void OnTabAudioPlayingChanged(BrowserTab tab)
    {
        if (tab.IsClosed || !tab.CoreReady) return;
        try { tab.IsPlayingAudio = tab.Core.IsDocumentPlayingAudio; } catch { }
        App.Log("TAB AUDIO playing tab=" + tab.Id + " on=" + (tab.IsPlayingAudio ? "1" : "0"));
        UpdateTabVisual(tab);
    }

    /// <summary>Клик по иконке звука на вкладке: выключить/включить звук (включая снятие mute сайта).</summary>
    private void ToggleTabAudioFromIndicator(BrowserTab tab)
    {
        if (tab == null || tab.IsClosed) return;
        var effective = tab.ManualMute || IsSiteMuted(tab.Url);
        if (!effective)
        {
            tab.ManualMute = true;
            ApplyTabMute(tab);
            App.Log("TAB AUDIO click tab=" + tab.Id + " action=mute");
            if (tab.CoreReady) ShowPageToast(tab, "Звук вкладки выключен");
            return;
        }

        var siteUnmuted = false;
        var host = HostOfUrl(tab.Url);
        if (host.Length > 0 &&
            _settings.MutedSites.RemoveAll(h => string.Equals(h, host, StringComparison.OrdinalIgnoreCase)) > 0)
        {
            siteUnmuted = true;
            SettingsStore.Save(_settings);
        }
        tab.ManualMute = false;
        foreach (var t in _tabs.ToList()) ApplyTabMute(t);
        if (siteUnmuted) UpdateToolbarButtons();
        App.Log("TAB AUDIO click tab=" + tab.Id + " action=unmute" + (siteUnmuted ? " site=1" : ""));
        if (tab.CoreReady) ShowPageToast(tab, "Звук вкладки включён");
    }

    private void SetTabMuted(BrowserTab tab, bool mute)
    {
        if (tab.IsClosed) return;
        tab.ManualMute = mute;
        ApplyTabMute(tab);
    }

    // ───────────────────────────── контекстное меню вкладки ─────────────────────────────

    private Button AddContextItem(StackPanel panel, string icon, string text, string hint, Action onClick, bool enabled = true)
    {
        var btn = new Button
        {
            Style = (Style)FindResource("MenuItemStyle"),
            Height = 31,
            IsEnabled = enabled,
            Content = BuildTabMenuItemContent(icon, text, hint)
        };
        btn.Click += (_, e) =>
        {
            e.Handled = true;
            if (TabContextPopup != null) TabContextPopup.IsOpen = false;
            if (BookmarkContextPopup != null) BookmarkContextPopup.IsOpen = false;
            try { onClick(); }
            catch (Exception ex) { App.Log("CONTEXT: " + ex.Message); }
        };
        panel.Children.Add(btn);
        return btn;
    }

    private void AddContextSeparator(StackPanel panel)
    {
        var sep = new Border { Height = 1, Margin = new Thickness(8, 4, 8, 4) };
        sep.SetResourceReference(Border.BackgroundProperty, "ChromeBorder");
        panel.Children.Add(sep);
    }

    private void AddTabContextItem(string icon, string text, string hint, Action onClick, bool enabled = true) =>
        AddContextItem(TabContextPanel, icon, text, hint, onClick, enabled);

    private void AddTabContextSeparator() => AddContextSeparator(TabContextPanel);

    private FrameworkElement BuildTabMenuItemContent(string icon, string text, string hint)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var ic = new TextBlock { Text = icon, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        ic.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        Grid.SetColumn(ic, 0);
        grid.Children.Add(ic);
        var tx = new TextBlock { Text = text, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        tx.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        Grid.SetColumn(tx, 1);
        grid.Children.Add(tx);
        if (!string.IsNullOrEmpty(hint))
        {
            var h = new TextBlock { Text = hint, FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            h.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            Grid.SetColumn(h, 2);
            grid.Children.Add(h);
        }
        return grid;
    }

    private void OpenTabContextMenu(BrowserTab tab)
    {
        if (tab.IsClosed || TabContextPanel == null) return;
        HideTabPreview();
        CancelTabDragIfPending();
        TabContextPanel.Children.Clear();

        AddTabContextItem("↻", "Обновить", "F5", () =>
        {
            if (tab.IsClosed || !tab.CoreReady) return;
            try { tab.Core.Reload(); } catch { }
        }, tab.CoreReady);

        AddTabContextItem("❐", "Дублировать", "", () => DuplicateTab(tab));
        if (IsSplitActive)
        {
            if (ReferenceEquals(tab, _splitLeft) || ReferenceEquals(tab, _splitRight))
                AddTabContextItem("◫", "Выйти из разделённого экрана", "", () => ExitSplitScreen());
            else if (_activeTab != null && !_activeTab.IsClosed)
                AddTabContextItem("◫", "Разделить экран с текущей", "", () =>
                {
                    var cur = _activeTab;
                    ExitSplitScreen();
                    if (cur != null) EnterSplitScreen(cur, tab);
                });
        }
        else if (!ReferenceEquals(tab, _activeTab) && _activeTab != null && !_activeTab.IsClosed)
            AddTabContextItem("◫", "Разделить экран с текущей", "", () => EnterSplitScreen(_activeTab!, tab));
        else if (ReferenceEquals(tab, _activeTab))
            AddTabContextItem("◫", "Разделить экран", "Ctrl+Shift+X", () => ToggleSplitScreen());

        AddTabContextItem(tab.IsPinned ? "⚐" : "⚑", tab.IsPinned ? "Открепить вкладку" : "Закрепить вкладку", "", () => SetTabPinned(tab, !tab.IsPinned));

        if (tab.CoreReady)
        {
            var manual = tab.ManualMute;
            AddTabContextItem("♪", manual ? "Включить звук вкладки" : "Выключить звук вкладки", "", () => SetTabMuted(tab, !manual));
            var siteHost = HostOfUrl(tab.Url);
            if (siteHost.Length > 0)
            {
                var siteMuted = IsSiteMuted(tab.Url);
                AddTabContextItem("♪", siteMuted ? "Включить звук на сайте" : "Выключить звук на сайте", siteHost, () => ToggleSiteMuteForTab(tab));
            }
        }

        AppendTabGroupMenuItems(tab);

        if (_settings.TabTree && TreeHasChildren(tab))
        {
            var descendants = TreeDescendants(tab);
            AddTabContextItem(tab.TreeCollapsed ? "▸" : "▾", tab.TreeCollapsed ? "Развернуть ветку" : "Свернуть ветку", TabsWordRu(descendants.Count), () => ToggleTabTreeCollapsed(tab));
            AddTabContextItem("×", "Закрыть ветку", TabsWordRu(descendants.Count), () => CloseTab(tab));
        }

        // Новые функции: чёрная дыра и капсула времени (для обычных веб-вкладок).
        if (_featuresReady && !tab.IsPrivate && IsWebUrl(tab.Url))
        {
            if (_featureFlags.BlackHole)
                AddTabContextItem("◉", "Отправить в чёрную дыру", "выгрузить", () => SendTabToBlackHole(tab));
            if (_featureFlags.TimeCapsule)
                AddTabContextItem("◷", "Капсула времени…", "вернуть позже", () => OpenTimeCapsuleSheet(tab));
        }

        AddTabContextSeparator();
        AddTabContextItem("↗", "Копировать адрес", "", () => CopyTabUrl(tab));
        AddTabContextItem("✂", "Копировать без трекинга", "", () => CopyTabUrlClean(tab));

        AddTabContextSeparator();
        var idx = _tabs.IndexOf(tab);
        AddTabContextItem("×", "Закрыть вкладку", "Ctrl+W", () => CloseTab(tab));
        AddTabContextItem("×", "Закрыть другие", "", () => CloseOtherTabs(tab), _tabs.Count > 1);
        AddTabContextItem("×", "Закрыть справа", "", () => CloseTabsToRight(tab), idx >= 0 && idx < _tabs.Count - 1);

        TabContextPopup.IsOpen = true;
    }

    private void DuplicateTab(BrowserTab tab)
    {
        if (tab.IsClosed) return;
        string url;
        if (tab.IsNewTab)
            url = tab.IsPrivate ? AddressResolver.BuildNewTabUrl(_settings, false, isPrivate: true) : NewTabUrl();
        else
            url = tab.Url;
        if (string.IsNullOrWhiteSpace(url) || url.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
            url = tab.IsPrivate ? AddressResolver.BuildNewTabUrl(_settings, false, isPrivate: true) : NewTabUrl();
        var groupId = tab.IsPrivate || string.IsNullOrEmpty(tab.GroupId) ? null : tab.GroupId;
        _ = CreateTabAsync(url, activate: true, isPrivate: tab.IsPrivate, groupId: groupId);
    }

    private void CopyTabUrl(BrowserTab tab)
    {
        try
        {
            var text = AddressResolver.DisplayUrl(tab.Url);
            if (!string.IsNullOrEmpty(text)) Clipboard.SetText(text);
        }
        catch (Exception ex) { App.Log("COPY URL: " + ex.Message); }
    }

    private void CopyTabUrlClean(BrowserTab tab)
    {
        try
        {
            var text = CleanTrackingUrl(AddressResolver.DisplayUrl(tab.Url));
            if (!string.IsNullOrEmpty(text))
            {
                Clipboard.SetText(text);
                if (!tab.IsClosed) ShowPageToast(tab, "Ссылка скопирована без трекинга");
            }
        }
        catch (Exception ex) { App.Log("COPY CLEAN URL: " + ex.Message); }
    }

    private void CloseOtherTabs(BrowserTab keep)
    {
        if (keep.IsClosed) return;
        foreach (var other in _tabs.Where(t => !ReferenceEquals(t, keep)).ToList())
            CloseTab(other);
        if (!keep.IsClosed && !ReferenceEquals(_activeTab, keep))
            SetActiveTab(keep, true);
    }

    private void CloseTabsToRight(BrowserTab tab)
    {
        if (tab.IsClosed) return;
        var idx = _tabs.IndexOf(tab);
        if (idx < 0) return;
        foreach (var other in _tabs.Skip(idx + 1).ToList())
            CloseTab(other);
    }

    // ───────────────────────────── поиск по вкладкам ─────────────────────────────

    private void QuickTabsBtn_Click(object sender, RoutedEventArgs e) => OpenTabSearch();

    private void OpenTabSearch()
    {
        if (_tabs.Count == 0 || TabSearchPopup == null) return;
        if (ConsumeTriggerToggleClose(TabSearchPopup)) return;
        if (TabSearchPopup.IsOpen) { TabSearchPopup.IsOpen = false; return; }
        _tabSearchIndex = 0;
        TabSearchBox.Text = "";
        RenderTabSearch("");
        TabSearchPopup.HorizontalOffset = Math.Max(8, (ContentHost.ActualWidth - 480) / 2 - 4);
        TabSearchPopup.IsOpen = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!TabSearchPopup.IsOpen) return;
            try { TabSearchBox.Focus(); Keyboard.Focus(TabSearchBox); TabSearchBox.SelectAll(); } catch { }
        }), DispatcherPriority.Input);
    }

    private void TabSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!TabSearchPopup.IsOpen) return;
        _tabSearchIndex = 0;
        RenderTabSearch(TabSearchBox.Text);
    }

    private void TabSearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            TabSearchPopup.IsOpen = false;
            FocusActiveContent();
        }
        else if (e.Key == Key.Down)
        {
            e.Handled = true;
            MoveTabSearchSelection(1);
        }
        else if (e.Key == Key.Up)
        {
            e.Handled = true;
            MoveTabSearchSelection(-1);
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (_tabSearchIndex >= 0 && _tabSearchIndex < _tabSearchItems.Count)
                ActivateTabSearchItem(_tabSearchItems[_tabSearchIndex]);
        }
    }

    private void MoveTabSearchSelection(int delta)
    {
        if (_tabSearchItems.Count == 0) return;
        _tabSearchIndex = ((_tabSearchIndex + delta) % _tabSearchItems.Count + _tabSearchItems.Count) % _tabSearchItems.Count;
        UpdateTabSearchHighlight();
        try
        {
            if (_tabSearchIndex >= 0 && _tabSearchIndex < TabSearchList.Children.Count &&
                TabSearchList.Children[_tabSearchIndex] is FrameworkElement fe)
                fe.BringIntoView();
        }
        catch { }
    }

    private void ActivateTabSearchItem(BrowserTab tab)
    {
        TabSearchPopup.IsOpen = false;
        if (tab.IsClosed) return;
        SetActiveTab(tab, true);
        try { tab.TabVisual.BringIntoView(); } catch { }
    }

    private void RenderTabSearch(string query)
    {
        if (TabSearchList == null) return;
        var q = (query ?? "").Trim();
        var terms = q.Length == 0 ? Array.Empty<string>() : q.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);

        var ordered = new List<BrowserTab>();
        if (_activeTab != null && !_activeTab.IsClosed) ordered.Add(_activeTab);
        foreach (var t in _tabs)
            if (!t.IsClosed && !ReferenceEquals(t, _activeTab)) ordered.Add(t);

        var matched = new List<BrowserTab>();
        foreach (var t in ordered)
        {
            if (terms.Length > 0)
            {
                var hay = ((t.Title ?? "") + " " + AddressResolver.DisplayUrl(t.Url) + " " + t.Url).ToLowerInvariant();
                var ok = true;
                foreach (var term in terms) if (!hay.Contains(term, StringComparison.Ordinal)) { ok = false; break; }
                if (!ok) continue;
            }
            matched.Add(t);
            if (matched.Count >= 40) break;
        }

        _tabSearchItems = matched;
        if (matched.Count == 0) _tabSearchIndex = -1;
        else _tabSearchIndex = Math.Clamp(_tabSearchIndex < 0 ? 0 : _tabSearchIndex, 0, matched.Count - 1);

        TabSearchList.Children.Clear();
        TabSearchEmpty.Visibility = matched.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (TabSearchEmpty.Text != (q.Length == 0 ? "Нет открытых вкладок" : "Вкладки не найдены"))
        {
            // одинаковый текст для обоих состояний — подсказка остаётся нейтральной
        }

        for (var i = 0; i < matched.Count; i++)
        {
            var t = matched[i];
            var row = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(9, 6, 9, 6),
                Margin = new Thickness(0, 1, 0, 1),
                BorderThickness = new Thickness(1),
                BorderBrush = Brushes.Transparent,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Tag = i
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var glyph = new TextBlock
            {
                Text = FallbackGlyph(t),
                FontSize = 12.5,
                Width = 22,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            glyph.SetResourceReference(TextBlock.ForegroundProperty, ReferenceEquals(t, _activeTab) ? "AccentInkBrush" : "MutedBrush");
            Grid.SetColumn(glyph, 0);
            grid.Children.Add(glyph);

            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(t.Title) ? "Новая вкладка" : t.Title,
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            texts.Children.Add(title);
            var disp = AddressResolver.DisplayUrl(t.Url);
            if (!string.IsNullOrEmpty(disp))
            {
                var sub = new TextBlock
                {
                    Text = disp,
                    FontSize = 11,
                    Margin = new Thickness(0, 1, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.NoWrap
                };
                sub.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                texts.Children.Add(sub);
            }
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);

            if (ReferenceEquals(t, _activeTab))
            {
                var badge = new TextBlock { Text = "текущая", FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 2, 0) };
                badge.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                Grid.SetColumn(badge, 2);
                grid.Children.Add(badge);
            }

            row.Child = grid;
            var captured = t;
            row.MouseLeftButtonUp += (_, e) => { e.Handled = true; ActivateTabSearchItem(captured); };
            row.MouseEnter += (_, _) =>
            {
                if (row.Tag is int idx && idx != _tabSearchIndex)
                {
                    _tabSearchIndex = idx;
                    UpdateTabSearchHighlight();
                }
            };
            TabSearchList.Children.Add(row);
        }

        UpdateTabSearchHighlight();
    }

    private void UpdateTabSearchHighlight()
    {
        if (TabSearchList == null) return;
        foreach (var child in TabSearchList.Children)
        {
            if (child is not Border row || row.Tag is not int idx) continue;
            if (idx == _tabSearchIndex)
            {
                row.SetResourceReference(Border.BackgroundProperty, "HoverBrush");
                row.SetResourceReference(Border.BorderBrushProperty, "ChromeBorder");
            }
            else
            {
                row.Background = Brushes.Transparent;
                row.BorderBrush = Brushes.Transparent;
            }
        }
    }

    // ───────────────────────────── масштаб страницы ─────────────────────────────

    private static bool IsWebPageUrl(string? url) =>
        !string.IsNullOrEmpty(url) &&
        (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) &&
        !IsAstraUrl(url);

    private static string ZoomKeyOf(string? url) => IsWebPageUrl(url) ? HostOf(url) : "";

    private void ApplyStoredZoomForTab(BrowserTab tab)
    {
        if (tab.IsClosed || !tab.CoreReady) return;
        var key = ZoomKeyOf(tab.Url);
        var target = 1.0;
        if (key.Length > 0 && _settings.ZoomLevels != null && _settings.ZoomLevels.TryGetValue(key, out var stored))
            target = Math.Clamp(stored, 0.25, 5.0);
        try
        {
            var current = tab.View.ZoomFactor;
            if (Math.Abs(current - target) > 0.0005)
            {
                _applyingZoom = true;
                try { tab.View.ZoomFactor = target; }
                finally { _applyingZoom = false; }
                tab.LastAppliedZoom = target;
                tab.LastAppliedZoomAt = Environment.TickCount64;
            }
            tab.CurrentZoom = tab.View.ZoomFactor;
        }
        catch (Exception ex)
        {
            _applyingZoom = false;
            App.Log("ZOOM APPLY: " + ex.Message);
        }
    }

    private void SetTabZoom(BrowserTab tab, double factor, bool persist, bool showBadge)
    {
        if (tab.IsClosed || !tab.CoreReady) return;
        factor = Math.Clamp(factor, 0.25, 5.0);
        try
        {
            _applyingZoom = true;
            try { tab.View.ZoomFactor = factor; }
            finally { _applyingZoom = false; }
            tab.CurrentZoom = factor;
            tab.LastAppliedZoom = factor;
            tab.LastAppliedZoomAt = Environment.TickCount64;
        }
        catch (Exception ex)
        {
            _applyingZoom = false;
            App.Log("ZOOM SET: " + ex.Message);
            return;
        }
        if (persist)
        {
            var key = ZoomKeyOf(tab.Url);
            if (key.Length > 0)
            {
                _settings.ZoomLevels ??= new Dictionary<string, double>();
                if (Math.Abs(factor - 1.0) < 0.005) _settings.ZoomLevels.Remove(key);
                else _settings.ZoomLevels[key] = Math.Round(factor, 4);
                _zoomSaveTimer?.Stop();
                _zoomSaveTimer?.Start();
            }
        }
        if (showBadge) ShowZoomBadge(factor);
    }

    private void OnTabZoomFactorChanged(BrowserTab tab)
    {
        if (_applyingZoom || tab.IsClosed || !tab.CoreReady) return;
        double factor;
        try { factor = tab.View.ZoomFactor; } catch { return; }
        tab.CurrentZoom = factor;
        // Отсечка эха от собственного применения масштаба (навигация, шаги клавиатуры).
        if (Math.Abs(factor - tab.LastAppliedZoom) < 0.0005 && Environment.TickCount64 - tab.LastAppliedZoomAt < 600)
            return;
        var key = ZoomKeyOf(tab.Url);
        if (key.Length > 0)
        {
            _settings.ZoomLevels ??= new Dictionary<string, double>();
            if (Math.Abs(factor - 1.0) < 0.005) _settings.ZoomLevels.Remove(key);
            else _settings.ZoomLevels[key] = Math.Round(factor, 4);
            _zoomSaveTimer?.Stop();
            _zoomSaveTimer?.Start();
        }
        if (ReferenceEquals(tab, _activeTab)) ShowZoomBadge(factor);
    }

    private void ZoomActive(int dir)
    {
        var tab = _activeTab;
        if (tab == null || tab.IsClosed || !tab.CoreReady || !IsWebPageUrl(tab.Url)) return;
        double cur;
        try { cur = tab.View.ZoomFactor; } catch { return; }
        var next = cur;
        if (dir > 0)
        {
            foreach (var step in ZoomSteps)
                if (step > cur + 0.005) { next = step; break; }
        }
        else
        {
            for (var i = ZoomSteps.Length - 1; i >= 0; i--)
                if (ZoomSteps[i] < cur - 0.005) { next = ZoomSteps[i]; break; }
        }
        if (Math.Abs(next - cur) < 0.001) { ShowZoomBadge(cur); return; }
        SetTabZoom(tab, next, true, true);
    }

    private void ZoomResetActive()
    {
        var tab = _activeTab;
        if (tab == null || tab.IsClosed || !tab.CoreReady || !IsWebPageUrl(tab.Url)) return;
        SetTabZoom(tab, 1.0, true, true);
    }

    private void ShowZoomBadge(double factor)
    {
        if (ZoomBadgePopup == null || ZoomBadgeBorder == null || ZoomBadgeText == null) return;
        ZoomBadgeText.Text = Math.Round(factor * 100).ToString(CultureInfo.InvariantCulture) + "%";
        ZoomBadgePopup.HorizontalOffset = Math.Max(8, ContentHost.ActualWidth - 96);
        ZoomBadgePopup.VerticalOffset = 0;
        ZoomBadgePopup.IsOpen = true;
        ZoomBadgeBorder.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
        _zoomBadgeTimer?.Stop();
        _zoomBadgeTimer?.Start();
    }

    private void HideZoomBadge()
    {
        if (ZoomBadgePopup == null || ZoomBadgeBorder == null || !ZoomBadgePopup.IsOpen) return;
        var anim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
        anim.Completed += (_, _) =>
        {
            if (_zoomBadgeTimer == null || !_zoomBadgeTimer.IsEnabled) ZoomBadgePopup.IsOpen = false;
        };
        ZoomBadgeBorder.BeginAnimation(UIElement.OpacityProperty, anim);
    }
}
