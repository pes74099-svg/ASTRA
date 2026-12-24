using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Astra.Services;

namespace Astra;

/// <summary>
/// Боковая панель в духе Firefox: закладки, история и список для чтения.
/// Может открываться слева или справа, ширина регулируется и сохраняется в settings.json.
/// </summary>
public partial class MainWindow
{
    private bool _sidebarRendering;

    private string SidebarSignature() =>
        $"{_settings.SidebarOpen}|{_settings.SidebarMode}|{_settings.SidebarSide}|{_settings.SidebarWidth:0}|{_isContentFullscreen}";

    private void ApplySidebar(bool save)
    {
        if (save) SettingsStore.Save(_settings);
        if (FirefoxSidebar == null || SidebarLeftColumn == null || SidebarRightColumn == null) return;
        var show = _settings.SidebarOpen && !_isContentFullscreen;
        var right = _settings.SidebarSide == "right";
        var width = Math.Clamp(_settings.SidebarWidth, 220, 560);
        var activeCol = right ? SidebarRightColumn : SidebarLeftColumn;
        var otherCol = right ? SidebarLeftColumn : SidebarRightColumn;
        var activeFrom = activeCol.Width.IsAbsolute ? activeCol.Width.Value : 0;
        var otherFrom = otherCol.Width.IsAbsolute ? otherCol.Width.Value : 0;
        var to = show ? width : 0;
        // Если панель была открыта на противоположной стороне, переносим её без
        // анимации ширины; иначе анимируем от текущей ширины этой же колонки.
        var from = otherFrom > 0.5 && activeFrom < 0.5 ? to : activeFrom;
        var animate = IsLoaded && !_isContentFullscreen && Math.Abs(from - to) > 0.5 && MotionEnabled;
        CancelColumnTweens(otherCol);
        CancelColumnTweens(activeCol);
        otherCol.Width = new GridLength(0);
        Grid.SetColumn(FirefoxSidebar, right ? 2 : 0);
        FirefoxSidebar.BorderThickness = right ? new Thickness(1, 0, 0, 0) : new Thickness(0, 0, 1, 0);
        FirefoxSidebar.ClipToBounds = true;
        if (MenuSidebarCheck != null)
            MenuSidebarCheck.Visibility = _settings.SidebarOpen ? Visibility.Visible : Visibility.Collapsed;
        UpdateSidebarModeUi();
        if (show)
        {
            FirefoxSidebar.Visibility = Visibility.Visible;
            RenderSidebarItems();
        }
        else if (!animate)
        {
            FirefoxSidebar.Visibility = Visibility.Collapsed;
            SidebarItemsPanel?.Children.Clear();
        }
        AnimateColumnWidth(activeCol, from, to, animate ? 280 : 0, () =>
        {
            if (!show)
            {
                FirefoxSidebar.Visibility = Visibility.Collapsed;
                SidebarItemsPanel?.Children.Clear();
            }
            RefreshWebViewLayout();
        });
    }

    private void UpdateSidebarModeUi()
    {
        try
        {
            void Style(Button? btn, string mode)
            {
                if (btn == null) return;
                var active = string.Equals(_settings.SidebarMode, mode, StringComparison.OrdinalIgnoreCase);
                btn.SetResourceReference(Control.ForegroundProperty, active ? "AccentInkBrush" : "MutedBrush");
                btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            }
            Style(SidebarBookmarksBtn, "bookmarks");
            Style(SidebarHistoryBtn, "history");
            Style(SidebarReadingBtn, "reading");
        }
        catch { }
    }

    private double SidebarRowHeight()
    {
        var h = DensityCompact ? 38.0 : DensitySpacious ? 52.0 : 46.0;
        return h;
    }

    private void RenderSidebarItems()
    {
        if (SidebarItemsPanel == null || _sidebarRendering) return;
        if (!_settings.SidebarOpen || _isContentFullscreen)
        {
            SidebarItemsPanel.Children.Clear();
            return;
        }
        _sidebarRendering = true;
        try
        {
            SidebarItemsPanel.Children.Clear();
            var mode = _settings.SidebarMode;
            if (mode == "history") RenderSidebarHistory();
            else if (mode == "reading") RenderSidebarReading();
            else RenderSidebarBookmarks();
            if (SidebarItemsPanel.Children.Count == 0)
            {
                var empty = new TextBlock
                {
                    Text = mode == "history" ? "История пуста" : mode == "reading" ? "Список для чтения пуст" : "Закладок пока нет",
                    FontSize = 12,
                    Margin = new Thickness(8, 12, 8, 8)
                };
                empty.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                SidebarItemsPanel.Children.Add(empty);
            }
        }
        catch (Exception ex)
        {
            App.Log("SIDEBAR RENDER: " + ex.Message);
        }
        finally
        {
            _sidebarRendering = false;
        }
    }

    private void RenderSidebarBookmarks()
    {
        foreach (var b in BookmarksStore.All().Take(120))
        {
            var item = b;
            var remove = AddSidebarRow("★", string.IsNullOrWhiteSpace(item.Title) ? item.Url : item.Title, item.Url,
                () => OpenSidebarUrl(item.Url), "Удалить закладку", () =>
                {
                    BookmarksStore.Remove(item.Id);
                    UpdateBookmarkUi();
                    UpdateBookmarksBarItems();
                    RefreshBookmarksInternalPages();
                    RenderSidebarItems();
                });
            _ = remove;
        }
    }

    private void RenderSidebarHistory()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in HistoryStore.Recent(120))
        {
            if (!seen.Add(h.Url)) continue;
            var item = h;
            AddSidebarRow("↺", string.IsNullOrWhiteSpace(item.Title) ? item.Url : item.Title, item.Url,
                () => OpenSidebarUrl(item.Url));
        }
    }

    private void RenderSidebarReading()
    {
        foreach (var r in ReadingListStore.All())
        {
            var item = r;
            var glyph = item.ReadAt > 0 ? "✓" : "▤";
            AddSidebarRow(glyph, string.IsNullOrWhiteSpace(item.Title) ? item.Url : item.Title,
                (item.ReadAt > 0 ? "Прочитано · " : "Не прочитано · ") + item.Url,
                () =>
                {
                    ReadingListStore.SetRead(item.Id, true);
                    _ = PushReadingListToAllAsync();
                    OpenSidebarUrl(item.Url);
                    UpdateToolbarButtons();
                    RenderSidebarItems();
                },
                "Убрать из списка для чтения", () =>
                {
                    ReadingListStore.Remove(item.Id);
                    _ = PushReadingListToAllAsync();
                    UpdateReadingUi();
                    UpdateToolbarButtons();
                    RenderSidebarItems();
                });
        }
    }

    private FrameworkElement AddSidebarRow(string glyph, string title, string subtitle, Action onClick, string? actionTip = null, Action? onAction = null)
    {
        var row = new Grid { Margin = new Thickness(0, 1, 0, 1), Height = SidebarRowHeight() };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var glyphText = new TextBlock
        {
            Text = glyph,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        glyphText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        Grid.SetColumn(glyphText, 0);
        grid.Children.Add(glyphText);

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 4, 0) };
        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 12.2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        stack.Children.Add(titleText);
        if (DensityCompact == false || SidebarRowHeight() >= 44)
        {
            var subText = new TextBlock
            {
                Text = subtitle,
                FontSize = 10.2,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                Margin = new Thickness(0, 1, 0, 0)
            };
            subText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            stack.Children.Add(subText);
        }
        Grid.SetColumn(stack, 1);
        grid.Children.Add(stack);

        var btn = new Button
        {
            Style = (Style)FindResource("MenuItemStyle"),
            Height = SidebarRowHeight(),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = grid,
            ToolTip = subtitle
        };
        btn.Click += (_, _) => onClick();
        Grid.SetColumn(btn, 0);
        row.Children.Add(btn);

        if (onAction != null)
        {
            var act = new Button
            {
                Style = (Style)FindResource("MiniIconButtonStyle"),
                Width = 26,
                Height = 26,
                Margin = new Thickness(2, 0, 0, 0),
                ToolTip = actionTip ?? "",
                Content = new TextBlock { Text = "×", FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            act.Click += (_, e) => { e.Handled = true; onAction(); };
            Grid.SetColumn(act, 1);
            row.Children.Add(act);
        }
        SidebarItemsPanel.Children.Add(row);
        return row;
    }

    private void OpenSidebarUrl(string url)
    {
        var resolved = AddressResolver.ResolveExternal(url, NewTabUrl());
        if (resolved == null) return;
        var t = _activeTab;
        if (t != null && !t.IsClosed && t.CoreReady)
        {
            NavigateTab(t, resolved);
            FocusActiveContent();
        }
        else
        {
            _ = CreateTabAsync(resolved, activate: true);
        }
    }

    private void ToggleSidebar()
    {
        _settings.SidebarOpen = !_settings.SidebarOpen;
        ApplySidebar(true);
        BroadcastSettingsToNewTabs();
        var t = _activeTab;
        if (t != null && !t.IsClosed && t.CoreReady)
            ShowPageToast(t, _settings.SidebarOpen ? "Боковая панель открыта (Ctrl+B)" : "Боковая панель скрыта");
    }

    private void MenuSidebar_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        ToggleSidebar();
    }

    private void SidebarModeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string mode } && mode is "bookmarks" or "history" or "reading")
        {
            _settings.SidebarMode = mode;
            ApplySidebar(true);
            BroadcastSettingsToNewTabs();
        }
    }

    private void SidebarSideBtn_Click(object sender, RoutedEventArgs e)
    {
        _settings.SidebarSide = _settings.SidebarSide == "right" ? "left" : "right";
        ApplySidebar(true);
        BroadcastSettingsToNewTabs();
    }

    private void SidebarNarrowBtn_Click(object sender, RoutedEventArgs e)
    {
        _settings.SidebarWidth = Math.Clamp(_settings.SidebarWidth - 32, 220, 560);
        ApplySidebar(true);
        BroadcastSettingsToNewTabs();
    }

    private void SidebarWideBtn_Click(object sender, RoutedEventArgs e)
    {
        _settings.SidebarWidth = Math.Clamp(_settings.SidebarWidth + 32, 220, 560);
        ApplySidebar(true);
        BroadcastSettingsToNewTabs();
    }

    private void SidebarCloseBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!_settings.SidebarOpen) return;
        _settings.SidebarOpen = false;
        ApplySidebar(true);
        BroadcastSettingsToNewTabs();
        var t = _activeTab;
        if (t != null && !t.IsClosed) FocusTabContentSoon(t);
    }
}
