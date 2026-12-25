using Astra.Services;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Astra;

public partial class MainWindow
{
    // ───────────────────────────── Чёрная дыра ─────────────────────────────
    // Вкладка выгружается, а её адрес, название, значок и дата сохраняются в features/blackhole.json.
    // Открыть можно из списка с поиском (открыть / открыть все / удалить).
    // Плюс круглая цель, появляющаяся при перетаскивании вкладки.

    private List<BlackHoleEntry> _blackHole = new();
    private Border? _blackHoleDropTarget;
    private bool _blackHoleDragHot;

    private void InitBlackHoleFeature()
    {
        _blackHole = FeatureStore.LoadBlackHole()
            .Where(e => e != null && IsWebUrl(e.Url))
            .OrderByDescending(e => e.SavedAt)
            .ToList();
        UpdateBlackHoleHint();
    }

    private void UpdateBlackHoleHint()
    {
        if (FindName("MenuBlackHoleHint") is TextBlock tb)
            tb.Text = _blackHole.Count == 0 ? "пусто" : _blackHole.Count + " сохран.";
    }

    private void SaveBlackHole() => FeatureStore.SaveDeferred("blackhole", _blackHole);

    private static string? CaptureFaviconPng(BrowserTab tab)
    {
        try
        {
            if (tab.FaviconImage?.Source is not BitmapSource src) return null;
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(src));
            using var ms = new MemoryStream();
            enc.Save(ms);
            var bytes = ms.ToArray();
            if (bytes.Length == 0 || bytes.Length > 48 * 1024) return null;
            return Convert.ToBase64String(bytes);
        }
        catch { return null; }
    }

    private static ImageSource? DecodeFaviconPng(string? b64)
    {
        if (string.IsNullOrWhiteSpace(b64)) return null;
        try
        {
            var bytes = Convert.FromBase64String(b64);
            if (bytes.Length == 0 || bytes.Length > 64 * 1024) return null;
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    private static bool IsWebUrl(string? url)
    {
        return !string.IsNullOrWhiteSpace(url) &&
               (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
    }

    private string HostOfFeatureUrl(string? url)
    {
        try { return new Uri(url ?? "").Host; } catch { return url ?? ""; }
    }

    private void SendTabToBlackHole(BrowserTab tab)
    {
        if (!_featureFlags.BlackHole || tab.IsClosed) return;
        if (tab.IsPrivate)
        {
            ShowFeatureToast("Чёрная дыра", "Приватная вкладка не сохраняется.");
            return;
        }
        if (!IsWebUrl(tab.Url))
        {
            ShowFeatureToast("Чёрная дыра", "Эту вкладку нельзя сохранить: нужен обычный сайт (http или https).");
            return;
        }
        try
        {
            var entry = new BlackHoleEntry
            {
                Id = Guid.NewGuid().ToString("N"),
                Url = tab.Url,
                Title = string.IsNullOrWhiteSpace(tab.Title) ? HostOfFeatureUrl(tab.Url) : tab.Title.Trim(),
                FaviconPng = CaptureFaviconPng(tab) ?? "",
                SavedAt = NowMs()
            };
            _blackHole.RemoveAll(e => string.Equals(e.Url, entry.Url, StringComparison.OrdinalIgnoreCase));
            _blackHole.Insert(0, entry);
            if (_blackHole.Count > 500) _blackHole.RemoveRange(500, _blackHole.Count - 500);
            SaveBlackHole();
            UpdateBlackHoleHint();
            _suppressRememberTabs.Add(tab.Id);
            CloseTab(tab);
            ShowFeatureToast("Чёрная дыра", "Вкладка выгружена: «" + entry.Title + "». Открыть можно из меню «Вкладки» → «Чёрная дыра».");
        }
        catch (Exception ex)
        {
            App.Log("BLACKHOLE SEND: " + ex.Message);
        }
    }

    private void OpenBlackHoleSheet()
    {
        var body = OpenFeatureSheet("Чёрная дыра", "Выгруженные вкладки: адрес, название, значок и дата. Поиск по названию или адресу.", 640, 650);
        var topRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var searchFrame = MakeSheetInputFrame("Поиск по названию или адресу", out var searchBox, 34, false, 0);
        searchFrame.Margin = new Thickness(0, 0, 10, 0);
        topRow.Children.Add(searchFrame);
        var countText = MakeSheetText("", 11, "MutedBrush", false);
        countText.VerticalAlignment = VerticalAlignment.Center;
        countText.Margin = new Thickness(0, 0, 0, 0);
        var listPanel = new StackPanel();
        var iconCache = new Dictionary<string, ImageSource?>(StringComparer.Ordinal);
        var emptyText = MakeSheetText("В чёрной дыре пока пусто. Отправьте вкладку из её меню или перетащите вкладку на круглую цель во время перетаскивания.", 12, "MutedBrush", true);
        emptyText.Margin = new Thickness(0, 16, 0, 8);

        string Query() => (searchBox.Text ?? "").Trim();

        List<BlackHoleEntry> Filtered()
        {
            var q = Query();
            if (q.Length == 0) return _blackHole.ToList();
            return _blackHole.Where(e =>
                (e.Title ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                (e.Url ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        }

        void OpenEntries(List<BlackHoleEntry> entries, bool closeSheet)
        {
            if (entries.Count == 0) return;
            if (closeSheet) CloseFeatureSheet();
            // Запись удаляем только после успешного открытия вкладки (в OpenBlackHoleTabsAsync).
            _ = OpenBlackHoleTabsAsync(entries);
        }

        var openAllBtn = MakeSheetButton("Открыть все", true, () => OpenEntries(Filtered(), true));

        void Render()
        {
            var allFiltered = Filtered();
            countText.Text = _blackHole.Count == 0 ? "нет записей" : $"показано: {allFiltered.Count} из {_blackHole.Count}";
            openAllBtn.IsEnabled = allFiltered.Count > 0;
            listPanel.Children.Clear();
            body.Children.Remove(emptyText);
            if (_blackHole.Count == 0)
            {
                body.Children.Add(emptyText);
                return;
            }
            if (allFiltered.Count == 0)
            {
                var none = MakeSheetText("Ничего не найдено. Измените запрос.", 12, "MutedBrush", true);
                none.Margin = new Thickness(0, 14, 0, 8);
                listPanel.Children.Add(none);
                return;
            }
            foreach (var entry in allFiltered)
            {
                var row = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 8, 0, 8) };
                row.SetResourceReference(Border.BorderBrushProperty, "ChromeBorder");
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var iconHost = new Grid { Width = 26, Height = 26, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
                var favKey = entry.FaviconPng ?? "";
                if (!iconCache.TryGetValue(favKey, out var imgSource))
                {
                    imgSource = DecodeFaviconPng(favKey);
                    iconCache[favKey] = imgSource;
                }
                if (imgSource != null)
                {
                    iconHost.Children.Add(new Image { Source = imgSource, Width = 20, Height = 20, Stretch = Stretch.Uniform });
                }
                else
                {
                    var circle = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12) };
                    circle.SetResourceReference(Border.BackgroundProperty, "Surface2Brush");
                    circle.Child = MakeSheetText(((entry.Title ?? "?").Trim().FirstOrDefault() is var ch && ch != '\0' ? char.ToUpperInvariant(ch) : '?').ToString(), 12, "AccentInkBrush", false, true);
                    ((TextBlock)circle.Child).HorizontalAlignment = HorizontalAlignment.Center;
                    iconHost.Children.Add(circle);
                }
                grid.Children.Add(iconHost);

                var info = new StackPanel { Margin = new Thickness(2, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                var title = MakeSheetText(string.IsNullOrWhiteSpace(entry.Title) ? HostOfFeatureUrl(entry.Url) : entry.Title, 12.5, "TextBrush", false);
                title.ToolTip = entry.Title;
                info.Children.Add(title);
                var dt = "—";
                try { dt = DateTimeOffset.FromUnixTimeMilliseconds(entry.SavedAt).ToLocalTime().ToString("dd.MM.yyyy HH:mm"); } catch { }
                var sub = MakeSheetText(HostOfFeatureUrl(entry.Url) + " · " + dt, 10.5, "MutedBrush", false);
                sub.ToolTip = entry.Url;
                info.Children.Add(sub);
                Grid.SetColumn(info, 1);
                grid.Children.Add(info);

                var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var captured = entry;
                actions.Children.Add(MakeSheetButton("Открыть", false, () => OpenEntries(new List<BlackHoleEntry> { captured }, true)));
                var del = MakeDangerSheetButton("Удалить", () =>
                {
                    _blackHole.RemoveAll(e => e.Id == captured.Id);
                    SaveBlackHole();
                    UpdateBlackHoleHint();
                    Render();
                });
                actions.Children.Add(del);
                Grid.SetColumn(actions, 2);
                grid.Children.Add(actions);

                row.Child = grid;
                listPanel.Children.Add(row);
            }
        }

        Grid.SetColumn(openAllBtn, 1);
        topRow.Children.Add(openAllBtn);
        body.Children.Add(topRow);
        body.Children.Add(countText);
        body.Children.Add(listPanel);
        searchBox.TextChanged += (_, _) => Render();
        Render();
        try { searchBox.Focus(); } catch { }
    }

    private async Task OpenBlackHoleTabsAsync(List<BlackHoleEntry> entries)
    {
        var removed = false;
        BrowserTab? lastOpened = null;
        try
        {
            foreach (var entry in entries)
            {
                if (_isClosing) break;
                if (!IsWebUrl(entry.Url))
                {
                    if (_blackHole.RemoveAll(e => e.Id == entry.Id) > 0) removed = true;
                    continue;
                }
                BrowserTab? created = null;
                try { created = await CreateTabAsync(entry.Url, activate: false); }
                catch (Exception ex) { App.Log("BLACKHOLE OPEN: " + ex.Message); }
                if (created == null || created.IsClosed) continue;
                lastOpened = created;
                if (_blackHole.RemoveAll(e => e.Id == entry.Id) > 0) removed = true;
            }
            if (lastOpened != null && !lastOpened.IsClosed && !_isClosing)
                SetActiveTab(lastOpened, true);
        }
        catch (Exception ex)
        {
            App.Log("BLACKHOLE OPEN: " + ex.Message);
        }
        finally
        {
            if (removed)
            {
                SaveBlackHole();
                UpdateBlackHoleHint();
            }
        }
    }

    // ── круг-цель при перетаскивании вкладки ──

    private void ShowBlackHoleDropTarget()
    {
        if (!_featureFlags.BlackHole || !_featuresReady) return;
        try
        {
            if (TabDragOverlay == null) return;
            HideBlackHoleDropTarget();
            var w = TabDragOverlay.ActualWidth > 10 ? TabDragOverlay.ActualWidth : Math.Max(200, RootGrid.ActualWidth);
            var h = TabDragOverlay.ActualHeight > 10 ? TabDragOverlay.ActualHeight : Math.Max(200, RootGrid.ActualHeight);
            var size = 78.0;
            var left = Math.Max(12, w - size - 28);
            var top = Math.Max(12, h - size - 28);

            var circle = new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(size / 2),
                BorderThickness = new Thickness(1.5),
                Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x16, 0x15, 0x12)),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(1, 1),
                ToolTip = "Отпустите вкладку здесь, чтобы отправить её в чёрную дыру"
            };
            circle.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var glyph = new TextBlock { Text = "◉", FontSize = 23, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -2, 0, 0) };
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "AccentInkBrush");
            content.Children.Add(glyph);
            var label = new TextBlock { Text = "Чёрная дыра", FontSize = 8.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 1, 0, 0) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            content.Children.Add(label);
            circle.Child = content;
            Canvas.SetLeft(circle, left);
            Canvas.SetTop(circle, top);
            TabDragOverlay.Children.Add(circle);
            _blackHoleDropTarget = circle;
            _blackHoleDragHot = false;
            try
            {
                if (_settings.Anim && SystemParameters.ClientAreaAnimation)
                {
                    circle.Opacity = 0;
                    circle.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
                }
            }
            catch { }
        }
        catch (Exception ex)
        {
            App.Log("BLACKHOLE TARGET: " + ex.Message);
        }
    }

    private void HideBlackHoleDropTarget()
    {
        _blackHoleDragHot = false;
        var t = _blackHoleDropTarget;
        _blackHoleDropTarget = null;
        if (t == null) return;
        try { (t.Parent as Canvas)?.Children.Remove(t); } catch { }
    }

    private bool UpdateBlackHoleDropHover(Point p)
    {
        var t = _blackHoleDropTarget;
        if (t == null) { _blackHoleDragHot = false; return false; }
        var cx = Canvas.GetLeft(t) + t.Width / 2;
        var cy = Canvas.GetTop(t) + t.Height / 2;
        var dx = p.X - cx;
        var dy = p.Y - cy;
        var hot = dx * dx + dy * dy <= 52 * 52;
        _blackHoleDragHot = hot;
        try
        {
            if (t.RenderTransform is ScaleTransform st)
            {
                st.ScaleX = hot ? 1.12 : 1.0;
                st.ScaleY = hot ? 1.12 : 1.0;
            }
            t.SetResourceReference(Border.BorderBrushProperty, hot ? "AccentInkBrush" : "AccentBrush");
            t.Opacity = hot ? 1.0 : 0.92;
        }
        catch { }
        return hot;
    }
}
