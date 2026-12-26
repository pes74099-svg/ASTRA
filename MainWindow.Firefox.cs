using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Astra.Services;

namespace Astra;

/// <summary>
/// Функции работы с вкладками и страницами: закрепление вкладок, снимок всей страницы,
/// сохранение страницы в PDF и контекстные меню панели закладок.
/// </summary>
public partial class MainWindow
{
    // ───────────────────────────── закреплённые вкладки ─────────────────────────────

    private void SetTabPinned(BrowserTab tab, bool pinned)
    {
        if (tab.IsClosed || tab.IsPinned == pinned) return;
        HideTabPreview();
        CancelTabDragIfPending();
        tab.IsPinned = pinned;
        if (pinned) tab.GroupId = "";
        var index = _tabs.IndexOf(tab);
        if (index >= 0)
        {
            // Закреплённые всегда слева; откреплённая встаёт в начало обычных вкладок.
            var target = _tabs.Count(t => !ReferenceEquals(t, tab) && t.IsPinned);
            _tabs.RemoveAt(index);
            _tabs.Insert(Math.Clamp(target, 0, _tabs.Count), tab);
        }
        PruneTabGroups();
        if (GroupEditPopup != null && GroupEditPopup.IsOpen && FindTabGroup(_groupEditingId) == null)
            GroupEditPopup.IsOpen = false;
        RefreshTabStripOrder();
        UpdateTabsUi();
        PersistSession();
        try { tab.TabVisual.BringIntoView(); } catch { }
    }

    // ───────────────────────────── вертикальные вкладки ─────────────────────────────

    private StackPanel ActiveTabStrip => _settings.VerticalTabs ? VerticalTabStrip : TabStrip;

    private void DetachTabVisual(BrowserTab tab)
    {
        if (tab.TabVisual == null) return;
        (tab.TabVisual.Parent as Panel)?.Children.Remove(tab.TabVisual);
    }

    private DispatcherTimer? _vtAnimTimer;
    private long _vtAnimStart;
    private double _vtAnimFrom;
    private double _vtAnimTo;
    private bool _vtAnimShow;
    private bool _vtAppliedOnce;
    private ColumnDefinition? _vtAnimColumn;

    private void ApplyVerticalTabs(bool save)
    {
        if (save) SettingsStore.Save(_settings);
        if (VerticalSidebar == null || SidebarColumn == null) return;
        var pos = _settings.TabPosition is "left" or "right" ? _settings.TabPosition : "top";
        _settings.TabPosition = pos;
        _settings.VerticalTabs = pos != "top";
        var vertical = _settings.VerticalTabs;
        var right = pos == "right";
        var showSidebar = vertical && !_isContentFullscreen;
        if (MenuVerticalTabsCheck != null)
            MenuVerticalTabsCheck.Visibility = vertical ? Visibility.Visible : Visibility.Collapsed;
        if (TitleBrand != null) TitleBrand.Visibility = vertical ? Visibility.Collapsed : Visibility.Visible;
        if (TabsHost != null) TabsHost.Visibility = vertical ? Visibility.Collapsed : Visibility.Visible;
        if (TitleRow != null && !_isContentFullscreen) TitleRow.Height = new GridLength(_densityTitleRow);

        var target = ActiveTabStrip;
        var shouldRefresh = _tabs.Any(t => !t.IsClosed && t.TabVisual != null && !ReferenceEquals(t.TabVisual.Parent, target));
        if (shouldRefresh) RefreshTabStripOrder();
        UpdateTabsUi();

        Grid.SetColumn(VerticalSidebar, right ? 2 : 0);
        VerticalSidebar.BorderThickness = right ? new Thickness(1, 0, 0, 0) : new Thickness(0, 0, 1, 0);
        var activeCol = right ? RightSidebarColumn : SidebarColumn;
        var otherCol = right ? SidebarColumn : RightSidebarColumn;
        if (otherCol != null) otherCol.Width = new GridLength(0);
        if (activeCol == null) return;

        const double sidebarWidth = 232;
        var to = showSidebar ? sidebarWidth : 0;
        var from = activeCol.Width.IsAbsolute ? activeCol.Width.Value : (showSidebar ? 0 : sidebarWidth);
        var animate = _vtAppliedOnce && IsLoaded && Math.Abs(from - to) > 0.5 && !_isContentFullscreen;
        if (!animate)
        {
            _vtAnimTimer?.Stop();
            activeCol.Width = new GridLength(to);
            VerticalSidebar.Visibility = showSidebar ? Visibility.Visible : Visibility.Collapsed;
            _vtAppliedOnce = true;
            RefreshWebViewLayout();
            return;
        }

        VerticalSidebar.ClipToBounds = true;
        if (showSidebar) VerticalSidebar.Visibility = Visibility.Visible;
        _vtAnimColumn = activeCol;
        _vtAnimFrom = from;
        _vtAnimTo = to;
        _vtAnimShow = showSidebar;
        _vtAnimStart = Environment.TickCount64;
        if (_vtAnimTimer == null)
        {
            _vtAnimTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
            _vtAnimTimer.Tick += (_, _) => TickVerticalTabsAnimation();
        }
        _vtAnimTimer.Start();
        _vtAppliedOnce = true;
    }

    private void TickVerticalTabsAnimation()
    {
        const int durationMs = 210;
        var t = Math.Clamp((Environment.TickCount64 - _vtAnimStart) / (double)durationMs, 0, 1);
        var eased = 1 - Math.Pow(1 - t, 3);
        var w = _vtAnimFrom + (_vtAnimTo - _vtAnimFrom) * eased;
        var col = _vtAnimColumn ?? SidebarColumn;
        if (col != null) col.Width = new GridLength(w);
        if (t >= 1)
        {
            _vtAnimTimer?.Stop();
            if (col != null) col.Width = new GridLength(_vtAnimTo);
            if (VerticalSidebar != null && !_vtAnimShow) VerticalSidebar.Visibility = Visibility.Collapsed;
            RefreshWebViewLayout();
        }
    }

    /// <summary>
    /// После изменения ширины боковой панели/раскладки WebView2 иногда не пересчитывает
    /// область отрисовки до следующего ресайза окна. Принудительно прогоняем цикл
    /// раскладки и дважды позиционируем HwndHost, чтобы контроллер WebView2 получил новые bounds.
    /// </summary>
    private void RefreshWebViewLayout()
    {
        try
        {
            UpdateLayout();
            ContentHost?.UpdateLayout();
            var views = new List<FrameworkElement>();
            foreach (var t in _tabs)
            {
                if (t.IsClosed || t.View == null) continue;
                try
                {
                    t.View.InvalidateMeasure();
                    t.View.InvalidateArrange();
                    views.Add(t.View);
                }
                catch { }
            }
            ContentHost?.UpdateLayout();
            if (views.Count == 0) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    foreach (var v in views)
                    {
                        try { var m = v.Margin; v.Margin = new Thickness(m.Left, m.Top, m.Right, m.Bottom + 1); } catch { }
                    }
                    ContentHost?.UpdateLayout();
                    foreach (var v in views)
                    {
                        try { var m = v.Margin; v.Margin = new Thickness(m.Left, m.Top, m.Right, Math.Max(0, m.Bottom - 1)); } catch { }
                    }
                    ContentHost?.UpdateLayout();
                }
                catch { }
            }), DispatcherPriority.Loaded);
        }
        catch { }
    }

    private void ToggleVerticalTabs()
    {
        if (_settings.TabPosition == "top")
        {
            _settings.TabPosition = "left";
            _settings.VerticalTabs = true;
        }
        else
        {
            _settings.TabPosition = "top";
            _settings.VerticalTabs = false;
        }
        ApplyVerticalTabs(true);
        BroadcastSettingsToNewTabs();
        var t = _activeTab;
        if (t != null && !t.IsClosed && t.CoreReady)
            ShowPageToast(t, _settings.TabPosition switch
            {
                "left" => "Вкладки слева",
                "right" => "Вкладки справа",
                _ => "Вкладки сверху"
            });
    }

    private void MenuVerticalTabs_Click(object sender, RoutedEventArgs e)
    {
        ToggleVerticalTabs();
    }

    // ───────────────────────────── список для чтения ─────────────────────────────

    private void UpdateReadingUi()
    {
        try
        {
            var t = _activeTab;
            var has = t != null && !t.IsClosed && !t.IsNewTab && !t.IsInternal && IsWebPageUrl(t.Url) && ReadingListStore.Contains(t.Url);
            if (MenuReadLaterCheck != null)
                MenuReadLaterCheck.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            if (MenuReadingHint != null)
            {
                var n = ReadingListStore.Count;
                MenuReadingHint.Text = n > 0 ? n.ToString() : "пусто";
            }
            if (MenuVerticalTabsCheck != null)
                MenuVerticalTabsCheck.Visibility = _settings.VerticalTabs ? Visibility.Visible : Visibility.Collapsed;
        }
        catch { }
    }

    private void ToggleReadLaterForActiveTab()
    {
        var tab = _activeTab;
        if (tab == null || tab.IsClosed) return;
        if (tab.IsNewTab || tab.IsInternal || !IsWebPageUrl(tab.Url))
        {
            ShowPageToast(tab, "Читать позже доступно только на веб-странице");
            return;
        }
        var added = ReadingListStore.Toggle(tab.Url, string.IsNullOrWhiteSpace(tab.Title) ? tab.Url : tab.Title);
        ShowPageToast(tab, added ? "Добавлено в список для чтения" : "Удалено из списка для чтения");
        UpdateReadingUi();
        UpdateToolbarButtons();
        _ = PushReadingListToAllAsync();
    }

    private void OpenReadingList()
    {
        _ = CreateTabAsync(InternalUrl("reading"), activate: true);
    }

    private void MenuReadLater_Click(object sender, RoutedEventArgs e)
    {
        ToggleReadLaterForActiveTab();
    }

    private void MenuReadingList_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        OpenReadingList();
    }

    private async Task PushReadingListToAllAsync()
    {
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || !t.CoreReady || !t.IsInternal) continue;
            var view = AddressResolver.InternalViewOf(t.Url);
            if (view is "reading" or "clear")
                await PushInternalStateAsync(t);
        }
    }

    private void HandleReadingListAction(BrowserTab tab, string op, string id)
    {
        switch (op)
        {
            case "open":
                var item = ReadingListStore.Find(id);
                if (item == null) break;
                ReadingListStore.SetRead(id, true);
                _ = PushReadingListToAllAsync();
                UpdateToolbarButtons();
                var url = AddressResolver.ResolveExternal(item.Url, NewTabUrl());
                if (url != null)
                {
                    SetActiveTab(tab, true);
                    NavigateTab(tab, url);
                    FocusActiveContent();
                }
                break;
            case "toggle":
                var cur = ReadingListStore.Find(id);
                if (cur == null) break;
                ReadingListStore.SetRead(id, cur.ReadAt == 0);
                _ = PushReadingListToAllAsync();
                break;
            case "remove":
                ReadingListStore.Remove(id);
                _ = PushReadingListToAllAsync();
                UpdateReadingUi();
                UpdateToolbarButtons();
                break;
        }
    }

    // ───────────────────────────── сохранение страницы (MHTML) и чистая ссылка ─────────────────────────────

    private void MenuSavePage_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        _ = SavePageMhtmlAsync();
    }

    private async Task SavePageMhtmlAsync()
    {
        var tab = _activeTab;
        if (tab == null || tab.IsClosed || !tab.CoreReady) return;
        if (tab.IsNewTab || tab.IsInternal || !IsWebPageUrl(tab.Url))
        {
            ShowPageToast(tab, "Сохранение страницы доступно только для веб-страницы");
            return;
        }

        try
        {
            // Один файл .mhtml со всей страницей.
            var result = await tab.Core.CallDevToolsProtocolMethodAsync("Page.captureSnapshot", "{\"format\":\"mhtml\"}");
            if (tab.IsClosed) return;
            string? data = null;
            using (var doc = JsonDocument.Parse(result))
                if (doc.RootElement.TryGetProperty("data", out var dataEl)) data = dataEl.GetString();
            if (string.IsNullOrEmpty(data))
            {
                if (ReferenceEquals(tab, _activeTab)) ShowPageToast(tab, "Не удалось сохранить страницу");
                return;
            }
            var file = DownloadManager.NextFilePath(SafeFileStem(tab) + ".mhtml");
            await File.WriteAllTextAsync(file, data, new System.Text.UTF8Encoding(false));
            _downloads.AddLocalFile(file, tab.Url, tab.IsPrivate || IsEphemeralFeatureTab(tab));
            if (!tab.IsClosed && ReferenceEquals(tab, _activeTab)) ShowPageToast(tab, "Страница сохранена в Загрузки (MHTML)");
        }
        catch (Exception ex)
        {
            App.Log("SAVE PAGE: " + ex.Message);
            if (!tab.IsClosed && ReferenceEquals(tab, _activeTab)) ShowPageToast(tab, "Не удалось сохранить страницу");
        }
    }

    private static readonly HashSet<string> TrackingParams = new(StringComparer.OrdinalIgnoreCase)
    {
        "fbclid", "gclid", "dclid", "gbraid", "wbraid", "yclid", "ysclid", "msclkid", "twclid", "ttclid",
        "li_fat_id", "igshid", "mc_cid", "mc_eid", "_openstat", "ref", "referer", "referrer", "ref_src", "ref_url", "spm", "scm", "si",
        "mkt_tok", "oly_enc_id", "oly_anon_id", "vero_id", "wickedid", "_hsenc", "_hsmi", "trk", "trkCampaign"
    };

    /// <summary>Убирает из ссылки известные параметры отслеживания.</summary>
    private static string CleanTrackingUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Query))
            return url;
        var parts = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
        var kept = new List<string>();
        var changed = false;
        foreach (var part in parts)
        {
            var eq = part.IndexOf('=');
            var rawKey = eq >= 0 ? part[..eq] : part;
            string key;
            try { key = Uri.UnescapeDataString(rawKey.Replace('+', ' ')); } catch { key = rawKey; }
            if (key.StartsWith("utm_", StringComparison.OrdinalIgnoreCase) || TrackingParams.Contains(key))
            {
                changed = true;
                continue;
            }
            kept.Add(part);
        }
        if (!changed) return url;
        try
        {
            var ub = new UriBuilder(uri) { Query = string.Join("&", kept) };
            return ub.Uri.AbsoluteUri;
        }
        catch { return url; }
    }

    // ───────────────────────────── снимок страницы и PDF ─────────────────────────────

    private static string SafeFileStem(BrowserTab tab)
    {
        string host = "";
        try { host = new Uri(tab.Url).Host; } catch { }
        if (string.IsNullOrWhiteSpace(host)) host = "page";
        if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) host = host[4..];
        var invalid = Path.GetInvalidFileNameChars();
        var chars = host.Select(ch => Array.IndexOf(invalid, ch) >= 0 ? '_' : ch).ToArray();
        var stem = new string(chars).Trim('.', ' ');
        if (stem.Length == 0) stem = "page";
        if (stem.Length > 50) stem = stem[..50];
        return "ASTRA_" + stem + "_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
    }

    private void MenuScreenshot_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        _ = CapturePageScreenshotAsync();
    }

    private void MenuPdf_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        _ = SavePagePdfAsync();
    }

    private void MenuPrint_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        PrintActivePage();
    }

    /// <summary>Печать текущей страницы системным/встроенным диалогом WebView2 (Ctrl+P).</summary>
    private void PrintActivePage()
    {
        var tab = _activeTab;
        if (tab == null || tab.IsClosed || !tab.CoreReady) return;
        try
        {
            App.Log("PRINT page tab=" + tab.Id + " url=" + tab.Url);
            tab.Core.ShowPrintUI(Microsoft.Web.WebView2.Core.CoreWebView2PrintDialogKind.Browser);
        }
        catch (Exception ex)
        {
            App.Log("PRINT: " + ex.Message);
            if (!tab.IsClosed && ReferenceEquals(tab, _activeTab)) ShowPageToast(tab, "Не удалось открыть диалог печати");
        }
    }

    private async Task CapturePageScreenshotAsync()
    {
        var tab = _activeTab;
        if (tab == null || tab.IsClosed || !tab.CoreReady) return;
        if (tab.IsNewTab || tab.IsInternal || !IsWebPageUrl(tab.Url))
        {
            ShowPageToast(tab, "Снимок страницы доступен только на веб-странице");
            return;
        }

        try
        {
            double width = 0, height = 0;
            try
            {
                var metricsJson = await tab.Core.CallDevToolsProtocolMethodAsync("Page.getLayoutMetrics", "{}");
                using var metrics = JsonDocument.Parse(metricsJson);
                var root = metrics.RootElement;
                var hasSize = root.TryGetProperty("cssContentSize", out var size);
                if (!hasSize) hasSize = root.TryGetProperty("contentSize", out size);
                if (hasSize && size.ValueKind == JsonValueKind.Object)
                {
                    if (size.TryGetProperty("width", out var wEl) && wEl.TryGetDouble(out var wv)) width = wv;
                    if (size.TryGetProperty("height", out var hEl) && hEl.TryGetDouble(out var hv)) height = hv;
                }
            }
            catch (Exception ex)
            {
                App.Log("SCREENSHOT METRICS: " + ex.Message);
            }

            if (double.IsNaN(width) || double.IsInfinity(width) || width < 1) width = Math.Max(1, tab.View.ActualWidth);
            if (double.IsNaN(height) || double.IsInfinity(height) || height < 1) height = Math.Max(1, tab.View.ActualHeight);
            // Ограничиваем гигантские страницы, чтобы не съесть память.
            var w = Math.Clamp(Math.Ceiling(width), 1, 3200);
            var h = Math.Clamp(Math.Ceiling(height), 1, 12000);

            var parameters = JsonSerializer.Serialize(new
            {
                format = "png",
                fromSurface = true,
                captureBeyondViewport = true,
                clip = new { x = 0, y = 0, width = w, height = h, scale = 1 }
            });
            var resultJson = await tab.Core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", parameters);
            if (tab.IsClosed) return;

            string? data = null;
            using (var result = JsonDocument.Parse(resultJson))
                if (result.RootElement.TryGetProperty("data", out var dataEl)) data = dataEl.GetString();
            if (string.IsNullOrEmpty(data))
            {
                if (ReferenceEquals(tab, _activeTab)) ShowPageToast(tab, "Не удалось сделать снимок страницы");
                return;
            }

            var bytes = Convert.FromBase64String(data);
            var file = DownloadManager.NextFilePath(SafeFileStem(tab) + ".png");
            await File.WriteAllBytesAsync(file, bytes);
            _downloads.AddLocalFile(file, tab.Url, tab.IsPrivate || IsEphemeralFeatureTab(tab));
            if (ReferenceEquals(tab, _activeTab)) ShowPageToast(tab, "Снимок страницы сохранён в Загрузки");
        }
        catch (Exception ex)
        {
            App.Log("SCREENSHOT: " + ex.Message);
            if (!tab.IsClosed && ReferenceEquals(tab, _activeTab)) ShowPageToast(tab, "Не удалось сделать снимок страницы");
        }
    }

    private async Task SavePagePdfAsync()
    {
        var tab = _activeTab;
        if (tab == null || tab.IsClosed || !tab.CoreReady) return;
        if (tab.IsNewTab || tab.IsInternal || !IsWebPageUrl(tab.Url))
        {
            ShowPageToast(tab, "Сохранение в PDF доступно только для веб-страницы");
            return;
        }

        try
        {
            var file = DownloadManager.NextFilePath(SafeFileStem(tab) + ".pdf");
            var printSettings = tab.Core.Environment.CreatePrintSettings();
            var ok = await tab.Core.PrintToPdfAsync(file, printSettings);
            if (!ok || !File.Exists(file))
            {
                if (!tab.IsClosed && ReferenceEquals(tab, _activeTab)) ShowPageToast(tab, "Не удалось сохранить страницу в PDF");
                return;
            }
            _downloads.AddLocalFile(file, tab.Url, tab.IsPrivate || IsEphemeralFeatureTab(tab));
            if (!tab.IsClosed && ReferenceEquals(tab, _activeTab)) ShowPageToast(tab, "Страница сохранена в PDF (папка Загрузки)");
        }
        catch (Exception ex)
        {
            App.Log("PDF: " + ex.Message);
            if (!tab.IsClosed && ReferenceEquals(tab, _activeTab)) ShowPageToast(tab, "Не удалось сохранить страницу в PDF");
        }
    }

    // ───────────────────────────── меню панели закладок ─────────────────────────────

    private void OpenBookmarkContextMenu(BookmarkEntry b)
    {
        if (BookmarkContextPopup == null || BookmarkContextPanel == null) return;
        BookmarkContextPanel.Children.Clear();
        AddContextItem(BookmarkContextPanel, "↗", "Открыть в новой вкладке", "", () => _ = CreateTabAsync(b.Url, activate: true));
        AddContextItem(BookmarkContextPanel, "◐", "Открыть в приватной вкладке", "", () => _ = CreateTabAsync(b.Url, activate: true, isPrivate: true));
        AddContextItem(BookmarkContextPanel, "❐", "Копировать адрес", "", () =>
        {
            try { Clipboard.SetText(b.Url); } catch (Exception ex) { App.Log("COPY URL: " + ex.Message); }
        });
        var cleanUrl = CleanTrackingUrl(b.Url);
        AddContextItem(BookmarkContextPanel, "✂", "Копировать без трекинга", "", () =>
        {
            try
            {
                Clipboard.SetText(cleanUrl);
                if (_activeTab != null && !_activeTab.IsClosed) ShowPageToast(_activeTab, "Ссылка скопирована без трекинга");
            }
            catch (Exception ex) { App.Log("COPY CLEAN URL: " + ex.Message); }
        });
        AddContextSeparator(BookmarkContextPanel);
        AddContextItem(BookmarkContextPanel, "★", "Удалить закладку", "", () =>
        {
            BookmarksStore.Remove(b.Id);
            UpdateBookmarkUi();
            UpdateBookmarksBarItems();
            RefreshBookmarksInternalPages();
        });
        BookmarkContextPopup.IsOpen = true;
    }

    private void OpenBookmarksBarMenu()
    {
        if (BookmarkContextPopup == null || BookmarkContextPanel == null) return;
        BookmarkContextPanel.Children.Clear();
        void ModeItem(string label, string mode)
        {
            AddContextItem(BookmarkContextPanel, _settings.BookmarksBarMode == mode ? "✓" : "", label, "", () => SetBookmarksBarMode(mode));
        }
        ModeItem("Всегда показывать", "always");
        ModeItem("Только на новой вкладке", "newtab");
        ModeItem("Скрыть панель закладок", "never");
        AddContextSeparator(BookmarkContextPanel);
        var canBookmark = _activeTab != null && !_activeTab.IsClosed && !_activeTab.IsNewTab && !_activeTab.IsInternal &&
                          (_activeTab.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                           _activeTab.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
        AddContextItem(BookmarkContextPanel, "+", "Добавить страницу в закладки", "Ctrl+D", () => ToggleBookmarkForActiveTab(), canBookmark);
        AddContextItem(BookmarkContextPanel, "★", "Менеджер закладок", "", () => _ = CreateTabAsync(InternalUrl("bookmarks"), activate: true));
        BookmarkContextPopup.IsOpen = true;
    }

    private void BookmarksBar_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        OpenBookmarksBarMenu();
        e.Handled = true;
    }

    private void RefreshBookmarksInternalPages()
    {
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || !t.CoreReady || !t.IsInternal) continue;
            if (string.Equals(AddressResolver.InternalViewOf(t.Url), "bookmarks", StringComparison.OrdinalIgnoreCase))
                _ = PushInternalStateAsync(t);
        }
    }
}
