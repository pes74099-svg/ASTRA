using Astra.Services;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Astra;

public partial class MainWindow
{
    // ───────────────────────────── Машина времени ─────────────────────────────
    // Лента посещённых страниц: для каждой обычной http/https страницы после
    // загрузки делается маленькая локальная миниатюра (JPEG ~360px по ширине).
    // Индекс хранится в features/timemachine.json, файлы — в features/timemachine/.
    // Приватные и временные вкладки не записываются. Лента открывается из меню
    // «Инструменты»: поиск по названию/адресу/сайту, переход по клику и очистка.

    private const int TimeMachineMaxEntries = 300;
    private const long TimeMachineDedupeMs = 45_000;

    private readonly object _timeMachineGate = new();
    private readonly Dictionary<Guid, long> _timeMachineVersions = new();
    private List<TimeMachineEntry> _timeMachineEntries = new();
    private bool _timeMachineLoaded;
    private long _timeMachineTick;

    private static string TimeMachineDir => Path.Combine(FeatureStore.StoreDir, "timemachine");

    private void InitTimeMachineFeature()
    {
        try
        {
            lock (_timeMachineGate)
            {
                _timeMachineEntries = FeatureStore.LoadTimeMachine()
                    .Where(e => e != null && IsWebUrl(e.Url) && e.VisitedAt > 0)
                    .OrderByDescending(e => e.VisitedAt)
                    .ToList();
                if (_timeMachineEntries.Count > TimeMachineMaxEntries)
                    _timeMachineEntries.RemoveRange(TimeMachineMaxEntries, _timeMachineEntries.Count - TimeMachineMaxEntries);
            }
        }
        catch (Exception ex)
        {
            App.Log("TIMEMACHINE INIT: " + ex.Message);
            lock (_timeMachineGate) _timeMachineEntries = new();
        }
        _timeMachineLoaded = true;
        UpdateTimeMachineHint();
    }

    private void EnsureTimeMachineLoaded()
    {
        if (_timeMachineLoaded) return;
        InitTimeMachineFeature();
    }

    private void UpdateTimeMachineHint()
    {
        try
        {
            if (FindName("MenuTimeMachineHint") is not TextBlock tb) return;
            int count;
            lock (_timeMachineGate) count = _timeMachineEntries.Count;
            tb.Text = count == 0 ? "пусто" : count + " снимк.";
        }
        catch { }
    }

    private void OnNavigationCompletedTimeMachine(BrowserTab tab, bool success)
    {
        if (!success || !_featuresReady || !_featureFlags.TimeMachine) return;
        ScheduleTimeMachineCapture(tab);
    }

    private void OnHistoryChangedTimeMachine(BrowserTab tab)
    {
        if (!_featuresReady || !_featureFlags.TimeMachine) return;
        ScheduleTimeMachineCapture(tab);
    }

    private void ScheduleTimeMachineCapture(BrowserTab tab)
    {
        if (tab == null || tab.IsClosed || tab.IsPrivate || IsEphemeralFeatureTab(tab)) return;
        if (!IsFeatureTabWeb(tab)) return;
        if (!IsWebUrl(tab.Url)) return;
        long version;
        lock (_timeMachineGate)
        {
            version = ++_timeMachineTick;
            _timeMachineVersions[tab.Id] = version;
        }
        _ = CaptureTimeMachineAsync(tab, version);
    }

    private void OnTabClosedTimeMachine(BrowserTab tab)
    {
        lock (_timeMachineGate) _timeMachineVersions.Remove(tab.Id);
    }

    private void CancelTimeMachinePending()
    {
        lock (_timeMachineGate)
        {
            _timeMachineTick++;
            _timeMachineVersions.Clear();
        }
    }

    private async Task CaptureTimeMachineAsync(BrowserTab tab, long version)
    {
        try
        {
            // Даём странице дорисоваться и обновить заголовок.
            await Task.Delay(1300);
            if (!_featuresReady || _isClosing || !_featureFlags.TimeMachine) return;
            if (tab.IsClosed || !tab.CoreReady || tab.IsPrivate || IsEphemeralFeatureTab(tab) || !IsFeatureTabWeb(tab)) return;
            lock (_timeMachineGate)
            {
                if (!_timeMachineVersions.TryGetValue(tab.Id, out var cur) || cur != version) return;
            }
            var url = tab.Url;
            if (!IsWebUrl(url)) return;
            EnsureTimeMachineLoaded();
            var now = NowMs();
            lock (_timeMachineGate)
            {
                if (_timeMachineEntries.Count > 0)
                {
                    var last = _timeMachineEntries[0];
                    if (string.Equals(last.Url, url, StringComparison.OrdinalIgnoreCase) && now - last.VisitedAt < TimeMachineDedupeMs) return;
                }
            }

            var title = string.IsNullOrWhiteSpace(tab.Title) ? HostOfFeatureUrl(url) : tab.Title.Trim();
            if (title.Length > 200) title = title[..200];

            byte[]? jpg = null;
            try { jpg = await CaptureTimeMachineThumbAsync(tab); }
            catch (Exception ex) { App.Log("TIMEMACHINE THUMB CAPTURE: " + ex.Message); }

            if (!_featuresReady || _isClosing || !_featureFlags.TimeMachine) return;
            lock (_timeMachineGate)
            {
                if (!_timeMachineVersions.TryGetValue(tab.Id, out var cur) || cur != version) return;
            }

            var id = Guid.NewGuid().ToString("N");
            var thumbName = "";
            if (jpg != null && jpg.Length > 0)
            {
                try
                {
                    var dir = TimeMachineDir;
                    Directory.CreateDirectory(dir);
                    thumbName = "tm_" + id + ".jpg";
                    await File.WriteAllBytesAsync(Path.Combine(dir, thumbName), jpg);
                }
                catch (Exception ex)
                {
                    App.Log("TIMEMACHINE THUMB WRITE: " + ex.Message);
                    thumbName = "";
                }
            }

            if (!_featuresReady || _isClosing || !_featureFlags.TimeMachine)
            {
                if (thumbName.Length > 0) DeleteTimeMachineThumbQuiet(thumbName);
                return;
            }

            var obsolete = new List<string>();
            lock (_timeMachineGate)
            {
                if (!_timeMachineVersions.TryGetValue(tab.Id, out var cur) || cur != version)
                {
                    if (thumbName.Length > 0) obsolete.Add(thumbName);
                }
                else if (_timeMachineEntries.Count > 0 &&
                         string.Equals(_timeMachineEntries[0].Url, url, StringComparison.OrdinalIgnoreCase) &&
                         NowMs() - _timeMachineEntries[0].VisitedAt < TimeMachineDedupeMs)
                {
                    if (thumbName.Length > 0) obsolete.Add(thumbName);
                }
                else
                {
                    _timeMachineEntries.Insert(0, new TimeMachineEntry
                    {
                        Id = id,
                        Url = url,
                        Title = title,
                        Thumb = thumbName,
                        VisitedAt = now
                    });
                    while (_timeMachineEntries.Count > TimeMachineMaxEntries)
                    {
                        var oldest = _timeMachineEntries[^1];
                        _timeMachineEntries.RemoveAt(_timeMachineEntries.Count - 1);
                        if (!string.IsNullOrWhiteSpace(oldest.Thumb)) obsolete.Add(oldest.Thumb);
                    }
                    FeatureStore.SaveDeferred("timemachine", _timeMachineEntries.ToList());
                }
            }
            if (obsolete.Count > 0)
                _ = Task.Run(() => { foreach (var f in obsolete) DeleteTimeMachineThumbQuiet(f); });
            UpdateTimeMachineHint();
        }
        catch (Exception ex)
        {
            App.Log("TIMEMACHINE CAPTURE: " + ex.Message);
        }
    }

    private static async Task<byte[]?> CaptureTimeMachineThumbAsync(BrowserTab tab)
    {
        try
        {
            double vw = 0, vh = 0, px = 0, py = 0;
            try
            {
                var metricsJson = await tab.Core.CallDevToolsProtocolMethodAsync("Page.getLayoutMetrics", "{}");
                using var metrics = JsonDocument.Parse(metricsJson);
                if (metrics.RootElement.TryGetProperty("cssVisualViewport", out var vp) && vp.ValueKind == JsonValueKind.Object)
                {
                    if (vp.TryGetProperty("clientWidth", out var wEl) && wEl.TryGetDouble(out var wv)) vw = wv;
                    if (vp.TryGetProperty("clientHeight", out var hEl) && hEl.TryGetDouble(out var hv)) vh = hv;
                    if (vp.TryGetProperty("pageX", out var xEl) && xEl.TryGetDouble(out var xv)) px = xv;
                    if (vp.TryGetProperty("pageY", out var yEl) && yEl.TryGetDouble(out var yv)) py = yv;
                }
            }
            catch { }
            if (vw < 50 || vh < 50)
            {
                vw = Math.Max(320, tab.View.ActualWidth);
                vh = Math.Max(200, tab.View.ActualHeight);
                px = 0;
                py = 0;
            }
            var scale = Math.Min(1.0, 360.0 / vw);
            scale = Math.Min(scale, 300.0 / vh);
            if (scale < 0.08) scale = 0.08;

            var parameters = JsonSerializer.Serialize(new
            {
                format = "jpeg",
                quality = 60,
                fromSurface = true,
                captureBeyondViewport = false,
                clip = new { x = px, y = py, width = vw, height = vh, scale }
            });
            var shotJson = await tab.Core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", parameters);
            using var shot = JsonDocument.Parse(shotJson);
            if (shot.RootElement.TryGetProperty("data", out var dataEl) && dataEl.ValueKind == JsonValueKind.String)
            {
                var b64 = dataEl.GetString();
                if (!string.IsNullOrEmpty(b64) && b64.Length <= 1_200_000)
                {
                    var bytes = Convert.FromBase64String(b64);
                    if (bytes.Length > 100 && bytes.Length <= 600_000) return bytes;
                }
            }
        }
        catch (Exception ex)
        {
            App.Log("TIMEMACHINE CAPTURE THUMB: " + ex.Message);
        }
        return null;
    }

    private static bool IsSafeTimeMachineThumbName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80) return false;
        if (!name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)) return false;
        if (name.Contains("..", StringComparison.Ordinal)) return false;
        foreach (var c in name)
        {
            if (!(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.')) return false;
        }
        return true;
    }

    private static void DeleteTimeMachineThumbQuiet(string? name)
    {
        try
        {
            if (!IsSafeTimeMachineThumbName(name)) return;
            var path = Path.Combine(TimeMachineDir, name!);
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    private ImageSource? LoadTimeMachineThumb(string? name, Dictionary<string, ImageSource?> cache)
    {
        var key = name ?? "";
        if (cache.TryGetValue(key, out var cached)) return cached;
        ImageSource? result = null;
        try
        {
            if (IsSafeTimeMachineThumbName(name))
            {
                var path = Path.Combine(TimeMachineDir, name!);
                if (File.Exists(path))
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                    bmp.DecodePixelWidth = 248;
                    bmp.UriSource = new Uri(path, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();
                    result = bmp;
                }
            }
        }
        catch { result = null; }
        cache[key] = result;
        return result;
    }

    private static string TimeMachineDayLabel(DateTimeOffset local)
    {
        var today = DateTime.Today;
        if (local.Date == today) return "Сегодня";
        if (local.Date == today.AddDays(-1)) return "Вчера";
        return local.ToString("dd.MM.yyyy");
    }

    private void MenuTimeMachine_Click(object sender, RoutedEventArgs e)
    {
        if (MenuPopup != null) MenuPopup.IsOpen = false;
        if (!_featureFlags.TimeMachine) { ShowFeatureToast("Машина времени", "Функция выключена в настройках."); return; }
        OpenTimeMachineSheet();
    }

    private void OpenTimeMachineSheet()
    {
        if (!_featureFlags.TimeMachine)
        {
            ShowFeatureToast("Машина времени", "Функция выключена в настройках.");
            return;
        }
        EnsureTimeMachineLoaded();
        var thumbCache = new Dictionary<string, ImageSource?>(StringComparer.Ordinal);
        var body = OpenFeatureSheet("Машина времени",
            "Лента посещённых страниц с локальными миниатюрами. Всё хранится только на этом компьютере; приватные вкладки не записываются.",
            760, 680, () => thumbCache.Clear());

        var topRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var searchFrame = MakeSheetInputFrame("Поиск по названию, адресу или сайту", out var searchBox, 34, false, 0);
        searchFrame.Margin = new Thickness(0, 0, 10, 0);
        try { System.Windows.Automation.AutomationProperties.SetAutomationId(searchBox, "TimeMachineSearch"); } catch { }
        topRow.Children.Add(searchFrame);

        Button? clearBtn = null;
        clearBtn = MakeDangerSheetButton("Очистить всё", () =>
        {
            ShowFeatureConfirm("Очистить машину времени",
                "Удалить все записи ленты и сохранённые миниатюры? Это действие нельзя отменить.",
                "Очистить", () =>
                {
                    ClearTimeMachine();
                    OpenTimeMachineSheet();
                });
        });
        clearBtn.Margin = new Thickness(0);
        try { System.Windows.Automation.AutomationProperties.SetAutomationId(clearBtn, "TimeMachineClear"); } catch { }
        Grid.SetColumn(clearBtn, 1);
        topRow.Children.Add(clearBtn);
        body.Children.Add(topRow);

        var countText = MakeSheetText("", 11, "MutedBrush", false);
        countText.Margin = new Thickness(0, 0, 0, 4);
        body.Children.Add(countText);

        var listPanel = new StackPanel();
        body.Children.Add(listPanel);

        void Render()
        {
            List<TimeMachineEntry> snapshot;
            lock (_timeMachineGate) snapshot = _timeMachineEntries.ToList();
            snapshot.Sort((a, b) => b.VisitedAt.CompareTo(a.VisitedAt));
            var q = (searchBox.Text ?? "").Trim();
            var filtered = q.Length == 0
                ? snapshot
                : snapshot.Where(e =>
                    (e.Title ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    (e.Url ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    HostOfFeatureUrl(e.Url).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();

            var thumbCount = snapshot.Count(e => IsSafeTimeMachineThumbName(e.Thumb));
            countText.Text = snapshot.Count == 0
                ? "записей пока нет"
                : $"записей: {snapshot.Count} · миниатюр: {thumbCount} · показано: {filtered.Count}";
            if (clearBtn != null) clearBtn.IsEnabled = snapshot.Count > 0;
            listPanel.Children.Clear();

            if (snapshot.Count == 0)
            {
                var empty = MakeSheetText("Машина времени пока пуста. Открывайте обычные сайты — миниатюры и записи появятся здесь автоматически. Приватные вкладки не записываются.", 12, "MutedBrush", true);
                empty.Margin = new Thickness(0, 14, 0, 8);
                listPanel.Children.Add(empty);
                return;
            }
            if (filtered.Count == 0)
            {
                var none = MakeSheetText("Ничего не найдено. Измените запрос.", 12, "MutedBrush", true);
                none.Margin = new Thickness(0, 14, 0, 8);
                listPanel.Children.Add(none);
                return;
            }

            string? lastDay = null;
            var entryIndex = 0;
            foreach (var entry in filtered)
            {
                DateTimeOffset dt;
                try { dt = DateTimeOffset.FromUnixTimeMilliseconds(entry.VisitedAt).ToLocalTime(); }
                catch { dt = DateTimeOffset.Now; }
                var dayKey = dt.ToString("yyyy-MM-dd");
                if (dayKey != lastDay)
                {
                    lastDay = dayKey;
                    var head = MakeSheetText(TimeMachineDayLabel(dt), 11.5, "Text2Brush", false, true);
                    head.Margin = new Thickness(0, listPanel.Children.Count > 0 ? 12 : 2, 0, 4);
                    listPanel.Children.Add(head);
                }

                var captured = entry;
                var card = new Button
                {
                    Style = TryFindResource("MenuCardStyle") as Style,
                    Margin = new Thickness(0, 0, 0, 2),
                    ToolTip = "Открыть в новой вкладке: " + entry.Url
                };
                try { System.Windows.Automation.AutomationProperties.SetAutomationId(card, "TimeMachineEntry" + entryIndex); } catch { }
                entryIndex++;
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(132) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var thumbHost = new Border
                {
                    Width = 124,
                    Height = 70,
                    CornerRadius = new CornerRadius(7),
                    ClipToBounds = true
                };
                thumbHost.SetResourceReference(Border.BackgroundProperty, "Surface2Brush");
                var imgSource = LoadTimeMachineThumb(entry.Thumb, thumbCache);
                if (imgSource != null)
                {
                    thumbHost.Child = new Image { Source = imgSource, Stretch = Stretch.UniformToFill };
                }
                else
                {
                    var glyph = MakeSheetText("◷", 20, "MutedBrush", false);
                    glyph.HorizontalAlignment = HorizontalAlignment.Center;
                    glyph.VerticalAlignment = VerticalAlignment.Center;
                    thumbHost.Child = glyph;
                }
                grid.Children.Add(thumbHost);

                var info = new StackPanel { Margin = new Thickness(12, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                var titleText = string.IsNullOrWhiteSpace(entry.Title) ? HostOfFeatureUrl(entry.Url) : entry.Title.Trim();
                var title = MakeSheetText(titleText, 12.5, "TextBrush", false, true);
                title.ToolTip = entry.Url;
                info.Children.Add(title);
                var host = HostOfFeatureUrl(entry.Url).Replace("www.", "", StringComparison.OrdinalIgnoreCase);
                var timeLine = MakeSheetText(dt.ToString("HH:mm") + " · " + host, 10.5, "MutedBrush", false);
                timeLine.Margin = new Thickness(0, 2, 0, 0);
                info.Children.Add(timeLine);
                var urlLine = MakeSheetText(entry.Url, 10, "FaintBrush", false);
                urlLine.Margin = new Thickness(0, 1, 0, 0);
                info.Children.Add(urlLine);
                Grid.SetColumn(info, 1);
                grid.Children.Add(info);

                var openGlyph = MakeSheetText("↗", 13, "MutedBrush", false);
                openGlyph.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(openGlyph, 2);
                grid.Children.Add(openGlyph);

                card.Content = grid;
                card.Click += (_, e) =>
                {
                    e.Handled = true;
                    CloseFeatureSheet();
                    _ = OpenTimeMachineEntryAsync(captured);
                };
                listPanel.Children.Add(card);
            }
        }

        searchBox.TextChanged += (_, _) => Render();
        Render();
        try { searchBox.Focus(); } catch { }
    }

    private async Task OpenTimeMachineEntryAsync(TimeMachineEntry? entry)
    {
        try
        {
            if (entry == null || !IsWebUrl(entry.Url)) return;
            var tab = await CreateTabAsync(entry.Url, activate: false);
            if (tab != null && !tab.IsClosed && !_isClosing) SetActiveTab(tab, true);
        }
        catch (Exception ex)
        {
            App.Log("TIMEMACHINE OPEN: " + ex.Message);
        }
    }

    private void ClearTimeMachine()
    {
        EnsureTimeMachineLoaded();
        List<TimeMachineEntry> old;
        lock (_timeMachineGate)
        {
            old = _timeMachineEntries.ToList();
            _timeMachineEntries.Clear();
            FeatureStore.SaveNow("timemachine", _timeMachineEntries.ToList());
        }
        UpdateTimeMachineHint();
        _ = Task.Run(() =>
        {
            foreach (var e in old)
                if (!string.IsNullOrWhiteSpace(e.Thumb)) DeleteTimeMachineThumbQuiet(e.Thumb);
            try
            {
                var dir = TimeMachineDir;
                if (Directory.Exists(dir))
                {
                    foreach (var f in Directory.GetFiles(dir, "*.jpg"))
                    {
                        try { File.Delete(f); } catch { }
                    }
                }
            }
            catch { }
        });
    }
}
