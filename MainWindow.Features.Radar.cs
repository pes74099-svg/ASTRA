using Astra.Services;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Astra;

public partial class MainWindow
{
    // ───────────────────────────── Радар изменений ─────────────────────────────
    // Слежка за блоком страницы: селектор + последний текст/хеш. Проверка идёт по
    // одной странице за раз в скрытой временной вкладке, затем вкладка выгружается.
    // Расписание: каждые 1, 6 или 24 часа. До 20 слежек. Изменение — уведомление
    // «было / стало»; блок не найден — сообщаем об ошибке.

    private const int RadarMax = 20;
    private List<RadarWatch> _radar = new();
    private DispatcherTimer? _radarTimer;
    private bool _radarProcessing;
    private int _radarPickInterval = 1;
    private bool _radarReopenSheetOnPick;
    private Guid _radarPickTabId = Guid.Empty;
    private Guid _radarCheckTabId = Guid.Empty;
    private TaskCompletionSource<bool>? _radarCheckDone;
    private Action? _radarSheetRefresh;

    private void InitRadarFeature()
    {
        try
        {
            _radar = FeatureStore.LoadRadar()
                .Where(w => w != null && IsWebUrl(w.Url) && !string.IsNullOrWhiteSpace(w.Selector))
                .Select(SanitizeRadarWatch)
                .Take(RadarMax)
                .ToList();
        }
        catch (Exception ex)
        {
            App.Log("RADAR INIT: " + ex.Message);
            _radar = new();
        }
        UpdateRadarHint();
        ScheduleRadarTimer();
    }

    private static RadarWatch SanitizeRadarWatch(RadarWatch w)
    {
        w.Selector = (w.Selector ?? "").Trim();
        if (w.Selector.Length > 1000) w.Selector = w.Selector[..1000];
        w.Label = ClipRadar(w.Label, 120);
        if (w.IntervalHours != 1 && w.IntervalHours != 6 && w.IntervalHours != 24) w.IntervalHours = 1;
        w.LastText = w.LastText ?? "";
        w.LastHash = w.LastHash ?? "";
        w.LastError = w.LastError ?? "";
        if (w.NextAt <= 0) w.NextAt = NowMs() + w.IntervalHours * 3600_000L;
        return w;
    }

    private static string ClipRadar(string? s, int max)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(s ?? "", @"\s+", " ").Trim();
        if (text.Length == 0) return "";
        return text.Length <= max ? text : text[..Math.Max(0, max - 1)].TrimEnd() + "…";
    }

    private static string HashRadarText(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text ?? ""));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string RadarIntervalLabel(int hours) => hours switch { 24 => "раз в 24 ч", 6 => "раз в 6 ч", _ => "раз в 1 ч" };

    private void UpdateRadarHint()
    {
        if (FindName("MenuRadarHint") is TextBlock tb)
            tb.Text = _radar.Count == 0 ? "нет" : _radar.Count + " слеж.";
    }

    /// <summary>Скрытая служебная вкладка Радара: пользователь не должен на неё переключаться.</summary>
    private bool IsHiddenFeatureServiceTab(BrowserTab tab)
    {
        return tab != null && _radarCheckTabId != Guid.Empty && tab.Id == _radarCheckTabId;
    }

    private void OnLoadedRadar()
    {
        if (!_featureFlags.ChangeRadar || _radar.Count == 0) return;
        if (_radar.Any(w => w.NextAt <= NowMs())) _ = ProcessRadarAsync();
        else ScheduleRadarTimer();
    }

    private void OnFeaturePowerResumeRadar()
    {
        if (!_featureFlags.ChangeRadar || _radar.Count == 0) return;
        if (_radar.Any(w => w.NextAt <= NowMs())) _ = ProcessRadarAsync();
        else ScheduleRadarTimer();
    }

    private void StopRadarFeature()
    {
        try { _radarTimer?.Stop(); } catch { }
        if (_radarPickTabId != Guid.Empty)
        {
            var t = _tabs.FirstOrDefault(x => x.Id == _radarPickTabId && !x.IsClosed);
            _radarPickTabId = Guid.Empty;
            _radarReopenSheetOnPick = false;
            if (t != null) SendFeatureMessage(t, new { __astraFeat = true, type = "radarPickCancel" });
        }
    }

    private void ScheduleRadarTimer()
    {
        if (_isClosing || !_featuresReady || !_featureFlags.ChangeRadar || _radar.Count == 0)
        {
            try { _radarTimer?.Stop(); } catch { }
            return;
        }
        var now = NowMs();
        var nearest = _radar.Min(w => w.NextAt);
        var delay = nearest - now;
        if (delay < 1200) delay = 1200;
        // Долгое ожидание просыпается не реже раза в 30 минут: сон и смена часов не собьют расписание.
        if (delay > 30 * 60 * 1000L) delay = 30 * 60 * 1000L;
        if (_radarTimer == null)
        {
            _radarTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(delay) };
            _radarTimer.Tick += (_, _) =>
            {
                try { _radarTimer?.Stop(); } catch { }
                _ = ProcessRadarAsync();
            };
        }
        try
        {
            _radarTimer.Stop();
            _radarTimer.Interval = TimeSpan.FromMilliseconds(delay);
            _radarTimer.Start();
        }
        catch { }
    }

    private async Task ProcessRadarAsync()
    {
        if (_radarProcessing || _isClosing) return;
        if (!_featureFlags.ChangeRadar) { ScheduleRadarTimer(); return; }
        if (!_initialized || _env == null)
        {
            // Окно ещё не готово создавать вкладки — попробуем чуть позже.
            try
            {
                _radarTimer ??= new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
                _radarTimer.Stop();
                _radarTimer.Interval = TimeSpan.FromSeconds(3);
                _radarTimer.Start();
            }
            catch { }
            return;
        }
        _radarProcessing = true;
        try
        {
            var guard = 0;
            while (!_isClosing && _featureFlags.ChangeRadar && guard++ < RadarMax)
            {
                var now = NowMs();
                var watch = _radar.Where(w => w.NextAt <= now).OrderBy(w => w.NextAt).FirstOrDefault();
                if (watch == null) break;
                try { await CheckRadarWatchAsync(watch); }
                catch (Exception ex)
                {
                    App.Log("RADAR CHECK: " + ex.Message);
                    watch.LastError = "Ошибка проверки";
                    watch.LastCheckedAt = NowMs();
                    watch.NextAt = NowMs() + watch.IntervalHours * 3600_000L;
                    FeatureStore.SaveDeferred("radar", _radar);
                }
                try { _radarSheetRefresh?.Invoke(); } catch { }
                if (!_isClosing) await Task.Delay(350);
            }
        }
        catch (Exception ex)
        {
            App.Log("RADAR PROCESS: " + ex.Message);
        }
        finally
        {
            _radarProcessing = false;
            if (!_isClosing) ScheduleRadarTimer();
        }
    }

    private async Task CheckRadarWatchAsync(RadarWatch watch)
    {
        var now = NowMs();
        var intervalMs = watch.IntervalHours * 3600_000L;
        BrowserTab? tab = _tabs.FirstOrDefault(t => !t.IsClosed && !t.IsPrivate && t.CoreReady && !IsEphemeralFeatureTab(t) &&
                                                     string.Equals(t.Url, watch.Url, StringComparison.OrdinalIgnoreCase));
        var temporary = tab == null;
        if (tab == null)
        {
            var prevSuppress = _suppressTabStripRefresh;
            _suppressTabStripRefresh = true;
            try { tab = await CreateTabAsync(watch.Url, activate: false); }
            finally { _suppressTabStripRefresh = prevSuppress; }
            if (tab == null)
            {
                watch.LastError = "Не удалось открыть страницу для проверки";
                watch.LastCheckedAt = now;
                watch.NextAt = now + intervalMs;
                FeatureStore.SaveDeferred("radar", _radar);
                NotifyRadarError(watch);
                return;
            }
            _ephemeralFeatureTabs.Add(tab.Id);
            _suppressRememberTabs.Add(tab.Id);
            try { tab.TabVisual.Visibility = Visibility.Collapsed; } catch { }
        }

        string? failReason = null;
        var found = false;
        var text = "";
        try
        {
            if (temporary)
            {
                var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _radarCheckTabId = tab.Id;
                _radarCheckDone = tcs;
                // Инициализация тоже может зависнуть (занятый рендерер) — ограничиваем ожидание.
                var initTask = EnsureTabInitializedAsync(tab);
                var initDone = await Task.WhenAny(initTask, Task.Delay(30000));
                if (initDone != initTask) failReason = "Страница не ответила за 30 секунд";
                else if (!initTask.IsCompletedSuccessfully || !initTask.Result) failReason = "Не удалось загрузить страницу";
                else
                {
                    var finished = await Task.WhenAny(tcs.Task, Task.Delay(30000));
                    if (finished != tcs.Task) failReason = "Страница не ответила за 30 секунд";
                    else if (!tcs.Task.Result) failReason = "Страница не загрузилась";
                }
                _radarCheckTabId = Guid.Empty;
                _radarCheckDone = null;
                // Даём странице время дорисовать содержимое (лента, виджеты и т.п.).
                if (failReason == null && !_isClosing) await Task.Delay(2600);
            }
            if (failReason == null && !_isClosing && tab != null && !tab.IsClosed && tab.CoreReady)
            {
                var selectorJson = JsonSerializer.Serialize(watch.Selector);
                // Извлечение напрямую из хоста: сайт не может подменить глобальную функцию.
                var extractTask = tab.Core.ExecuteScriptAsync(FeatureScripts.BuildRadarExtractScript(selectorJson));
                var extractDone = await Task.WhenAny(extractTask, Task.Delay(15000));
                if (extractDone != extractTask)
                {
                    failReason = "Страница не ответила за 15 секунд";
                }
                else
                {
                    var raw = await extractTask;
                    if (!tab.IsClosed && !string.IsNullOrWhiteSpace(raw))
                    {
                        var inner = raw;
                        try
                        {
                            if (raw.Length > 1 && raw[0] == '"') inner = JsonSerializer.Deserialize<string>(raw) ?? "";
                        }
                        catch { inner = raw; }
                        if (!string.IsNullOrWhiteSpace(inner) && inner.TrimStart().StartsWith("{", StringComparison.Ordinal))
                        {
                            using var doc = JsonDocument.Parse(inner);
                            var r = doc.RootElement;
                            found = r.TryGetProperty("found", out var f) && f.ValueKind == JsonValueKind.True;
                            text = r.TryGetProperty("text", out var te) && te.ValueKind == JsonValueKind.String ? (te.GetString() ?? "") : "";
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            App.Log("RADAR EXTRACT: " + ex.Message);
            failReason = "Не удалось прочитать блок";
        }
        finally
        {
            _radarCheckTabId = Guid.Empty;
            _radarCheckDone = null;
            if (temporary && tab != null)
            {
                try
                {
                    _suppressRememberTabs.Add(tab.Id);
                    if (!tab.IsClosed) CloseTab(tab);
                }
                catch (Exception ex) { App.Log("RADAR CLOSE TAB: " + ex.Message); }
                _ephemeralFeatureTabs.Remove(tab.Id);
                _suppressRememberTabs.Remove(tab.Id);
            }
        }

        watch.LastCheckedAt = NowMs();
        watch.NextAt = watch.LastCheckedAt + intervalMs;
        if (failReason != null)
        {
            watch.LastError = failReason;
            FeatureStore.SaveDeferred("radar", _radar);
            NotifyRadarError(watch);
            return;
        }
        if (!found)
        {
            watch.LastError = "Блок не найден на странице";
            FeatureStore.SaveDeferred("radar", _radar);
            NotifyRadarError(watch);
            return;
        }
        watch.LastError = "";
        if (text.Length > 4000) text = text[..4000];
        var hash = HashRadarText(text);
        if (string.IsNullOrEmpty(watch.LastHash))
        {
            // Первый снимок — запоминаем как эталон, уведомлять пока не о чем.
            watch.LastText = text;
            watch.LastHash = hash;
        }
        else if (!string.Equals(watch.LastHash, hash, StringComparison.Ordinal))
        {
            var before = ClipRadar(watch.LastText, 150);
            var after = ClipRadar(text, 150);
            watch.LastText = text;
            watch.LastHash = hash;
            var label = string.IsNullOrWhiteSpace(watch.Label) ? HostOfFeatureUrl(watch.Url) : ClipRadar(watch.Label, 44);
            ShowFeatureToast("Радар изменений: «" + label + "»",
                "Было: " + (before.Length == 0 ? "(пусто)" : before) + "\nСтало: " + (after.Length == 0 ? "(пусто)" : after),
                () => { try { if (!_isClosing) OpenRadarSheet(); } catch { } }, 12);
        }
        FeatureStore.SaveDeferred("radar", _radar);
    }

    private void NotifyRadarError(RadarWatch watch)
    {
        var label = string.IsNullOrWhiteSpace(watch.Label) ? HostOfFeatureUrl(watch.Url) : ClipRadar(watch.Label, 44);
        ShowFeatureToast("Радар изменений: ошибка",
            "«" + label + "»: " + (string.IsNullOrWhiteSpace(watch.LastError) ? "блок не найден" : watch.LastError) +
            ". Следующая попытка — " + RadarIntervalLabel(watch.IntervalHours) + ".",
            () => { try { if (!_isClosing) OpenRadarSheet(); } catch { } }, 10);
    }

    private void OnTabClosedRadar(BrowserTab tab)
    {
        if (_radarPickTabId == tab.Id) { _radarPickTabId = Guid.Empty; _radarReopenSheetOnPick = false; }
        if (_radarCheckTabId == tab.Id)
        {
            try { _radarCheckDone?.TrySetResult(false); } catch { }
        }
    }

    private void OnNavigationCompletedRadar(BrowserTab tab, bool success)
    {
        if (_radarPickTabId == tab.Id) { _radarPickTabId = Guid.Empty; _radarReopenSheetOnPick = false; }
        if (_radarCheckTabId == tab.Id && tab.Id != Guid.Empty)
        {
            try { _radarCheckDone?.TrySetResult(success); } catch { }
        }
    }

    // ── выбор блока на странице ──

    private void StartRadarPickForTab(BrowserTab? tab, int interval, bool reopenSheet)
    {
        if (!_featureFlags.ChangeRadar) return;
        if (_radar.Count >= RadarMax)
        {
            ShowFeatureToast("Радар изменений", $"Лимит: не больше {RadarMax} слежек. Удалите старую слежку в списке.");
            return;
        }
        if (tab == null || tab.IsClosed || tab.IsPrivate || !IsFeatureTabWeb(tab))
        {
            ShowFeatureToast("Радар изменений", "Откройте обычный сайт (http или https) и выберите блок на нём.");
            return;
        }
        if (interval != 1 && interval != 6 && interval != 24) interval = 1;
        _radarPickTabId = tab.Id;
        _radarReopenSheetOnPick = reopenSheet;
        SendFeatureMessage(tab, new { __astraFeat = true, type = "radarPick", interval });
        ShowFeatureToast("Радар изменений", "Кликните по блоку на странице, за которым следить. Esc — отмена.");
    }

    private void HandleRadarMessage(BrowserTab tab, string type, JsonElement root)
    {
        // Выбор блока принимается только от той вкладки, где пользователь сам начал выбор.
        if (_radarPickTabId == Guid.Empty || _radarPickTabId != tab.Id) return;
        if (type == "radarPickCancel")
        {
            _radarPickTabId = Guid.Empty;
            _radarReopenSheetOnPick = false;
            return;
        }
        if (type != "radarPicked") return;
        if (!_featureFlags.ChangeRadar) return;
        var reopen = _radarReopenSheetOnPick && _radarPickTabId == tab.Id;
        _radarPickTabId = Guid.Empty;
        _radarReopenSheetOnPick = false;
        if (tab.IsClosed || tab.IsPrivate || !IsWebUrl(tab.Url)) return;
        if (!ReferenceEquals(tab, _activeTab)) return;

        var selector = root.TryGetProperty("selector", out var se) && se.ValueKind == JsonValueKind.String ? (se.GetString() ?? "").Trim() : "";
        if (selector.Length == 0 || selector.Length > 1000 || selector.Any(ch => char.IsControl(ch)))
        {
            ShowFeatureToast("Радар изменений", "Не удалось определить селектор блока. Попробуйте кликнуть по другому элементу.");
            return;
        }
        var label = root.TryGetProperty("label", out var le) && le.ValueKind == JsonValueKind.String ? ClipRadar(le.GetString(), 72) : "";
        var text = root.TryGetProperty("text", out var te) && te.ValueKind == JsonValueKind.String ? ClipRadar(te.GetString(), 4000) : "";
        var interval = root.TryGetProperty("interval", out var ie) && ie.TryGetInt32(out var iv) && (iv == 1 || iv == 6 || iv == 24) ? iv : _radarPickInterval;
        _radarPickInterval = interval;

        var now = NowMs();
        var existing = _radar.FirstOrDefault(w => string.Equals(w.Url, tab.Url, StringComparison.OrdinalIgnoreCase) &&
                                                  string.Equals(w.Selector, selector, StringComparison.Ordinal));
        if (existing != null)
        {
            existing.IntervalHours = interval;
            existing.NextAt = now + interval * 3600_000L;
            existing.LastCheckedAt = now;
            existing.LastError = "";
            if (label.Length > 0) existing.Label = label;
            if (existing.LastHash.Length == 0)
            {
                existing.LastText = text;
                existing.LastHash = HashRadarText(text);
            }
            FeatureStore.SaveDeferred("radar", _radar);
            UpdateRadarHint();
            ScheduleRadarTimer();
            ShowFeatureToast("Радар изменений", "Слежка обновлена: " + RadarIntervalLabel(interval) + ".");
        }
        else
        {
            if (_radar.Count >= RadarMax)
            {
                ShowFeatureToast("Радар изменений", $"Лимит: не больше {RadarMax} слежек. Удалите старую слежку в списке.");
                return;
            }
            var watch = new RadarWatch
            {
                Id = Guid.NewGuid().ToString("N"),
                Url = tab.Url,
                Selector = selector,
                Label = label.Length > 0 ? label : ClipRadar(selector, 72),
                IntervalHours = interval,
                LastText = text,
                LastHash = HashRadarText(text),
                LastCheckedAt = now,
                NextAt = now + interval * 3600_000L,
                LastError = "",
                CreatedAt = now
            };
            _radar.Add(watch);
            FeatureStore.SaveDeferred("radar", _radar);
            UpdateRadarHint();
            ScheduleRadarTimer();
            ShowFeatureToast("Радар изменений",
                $"Слежу за блоком «{ClipRadar(watch.Label, 40)}» {RadarIntervalLabel(interval)}. Проверка — в фоне, по одной странице.");
        }
        if (reopen) { try { OpenRadarSheet(); } catch { } }
    }

    // ── список слежек ──

    private void OpenRadarSheet()
    {
        if (!_featureFlags.ChangeRadar) return;
        _radarSheetRefresh = null;
        var body = OpenFeatureSheet("Радар изменений",
            "Слежка за блоком страницы: проверка идёт по одной странице в фоне, затем временная вкладка выгружается. До 20 слежек.",
            640, 660, () => { _radarSheetRefresh = null; });
        RenderRadarSheet(body);
    }

    private void RenderRadarSheet(StackPanel body)
    {
        body.Children.Clear();
        _radarSheetRefresh = () => { if (_featureSheetBody == body && ReferenceEquals(body, _featureSheetBody)) RenderRadarSheet(body); };

        // Выбор периода и запуск выбора блока.
        var pickRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        foreach (var hours in new[] { 1, 6, 24 })
        {
            var h = hours;
            var selected = _radarPickInterval == h;
            var b = MakeSheetButton((selected ? "✓ " : "") + (h == 24 ? "24 ч" : h + " ч"), selected, () =>
            {
                _radarPickInterval = h;
                RenderRadarSheet(body);
            });
            b.ToolTip = "Проверять " + RadarIntervalLabel(h);
            pickRow.Children.Add(b);
        }
        var pickBtn = MakeSheetButton("Выбрать блок на странице", true, () =>
        {
            var tab = _activeTab;
            if (tab == null || tab.IsClosed || tab.IsPrivate || !IsFeatureTabWeb(tab))
            {
                ShowFeatureToast("Радар изменений", "Откройте обычный сайт (http или https), затем нажмите «Выбрать блок на странице».");
                return;
            }
            if (_radar.Count >= RadarMax)
            {
                ShowFeatureToast("Радар изменений", $"Лимит: не больше {RadarMax} слежек. Удалите старую слежку в списке.");
                return;
            }
            CloseFeatureSheet();
            StartRadarPickForTab(tab, _radarPickInterval, reopenSheet: true);
        });
        pickBtn.MinWidth = 190;
        pickRow.Children.Add(pickBtn);
        body.Children.Add(pickRow);

        var hint = MakeSheetText("Период проверки: " + RadarIntervalLabel(_radarPickInterval) + ". После выбора блока на странице кликните по нужному элементу; Esc — отмена. Тот же выбор доступен в меню правой кнопки на странице: «Следить за блоком».",
            10.5, "MutedBrush", true);
        hint.Margin = new Thickness(0, 0, 0, 10);
        body.Children.Add(hint);

        var count = MakeSheetText(_radar.Count == 0 ? "Слежек нет" : $"Слежки: {_radar.Count} из {RadarMax}", 11.5, "Text2Brush", false, true);
        count.Margin = new Thickness(0, 0, 0, 4);
        body.Children.Add(count);

        if (_radar.Count == 0)
        {
            var empty = MakeSheetText("Пока ничего не отслеживается. Откройте страницу с нужным блоком (ценой, расписанием, объявлением) и нажмите «Выбрать блок на странице» — или «Следить за блоком» в контекстном меню страницы.", 12, "MutedBrush", true);
            empty.Margin = new Thickness(0, 10, 0, 8);
            body.Children.Add(empty);
            return;
        }

        foreach (var watch in _radar.OrderBy(w => w.NextAt).ToList())
        {
            var w = watch;
            var row = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 8, 0, 8) };
            row.SetResourceReference(Border.BorderBrushProperty, "ChromeBorder");
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            var title = MakeSheetText(string.IsNullOrWhiteSpace(w.Label) ? HostOfFeatureUrl(w.Url) : w.Label, 12.5, "TextBrush", false, true);
            title.ToolTip = w.Label;
            info.Children.Add(title);
            var sub = MakeSheetText(HostOfFeatureUrl(w.Url) + " · " + RadarIntervalLabel(w.IntervalHours), 10.5, "MutedBrush", false);
            sub.ToolTip = w.Url;
            info.Children.Add(sub);
            var next = "Следующая проверка: " + FormatRadarTime(w.NextAt);
            if (w.LastCheckedAt > 0) next += " · проверено: " + FormatRadarTime(w.LastCheckedAt);
            var meta = MakeSheetText(next, 10.5, "MutedBrush", true);
            meta.Margin = new Thickness(0, 2, 0, 0);
            info.Children.Add(meta);
            if (!string.IsNullOrWhiteSpace(w.LastError))
            {
                var err = MakeSheetText("Ошибка: " + w.LastError, 10.5, "DangerBrush", true, true);
                err.Margin = new Thickness(0, 2, 0, 0);
                info.Children.Add(err);
            }
            else
            {
                var preview = MakeSheetText("Блок: " + ClipRadar(w.LastText, 120), 10.5, "FaintBrush", true);
                preview.Margin = new Thickness(0, 2, 0, 0);
                info.Children.Add(preview);
            }
            grid.Children.Add(info);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            actions.Children.Add(MakeSheetButton("Проверить", false, () =>
            {
                if (!_featureFlags.ChangeRadar) return;
                w.NextAt = NowMs();
                FeatureStore.SaveDeferred("radar", _radar);
                ShowFeatureToast("Радар изменений", "Проверяю блок «" + ClipRadar(w.Label, 40) + "» в фоне…");
                _ = ProcessRadarAsync();
            }));
            actions.Children.Add(MakeDangerSheetButton("Удалить", () =>
            {
                _radar.RemoveAll(x => x.Id == w.Id);
                FeatureStore.SaveDeferred("radar", _radar);
                UpdateRadarHint();
                ScheduleRadarTimer();
                RenderRadarSheet(body);
            }));
            Grid.SetColumn(actions, 1);
            grid.Children.Add(actions);
            row.Child = grid;
            body.Children.Add(row);
        }
    }

    private string FormatRadarTime(long ms)
    {
        try
        {
            var dt = DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime();
            var today = DateTime.Today;
            if (dt.Date == today) return "сегодня, " + dt.ToString("HH:mm");
            if (dt.Date == today.AddDays(1)) return "завтра, " + dt.ToString("HH:mm");
            return dt.ToString("dd.MM, HH:mm");
        }
        catch { return "—"; }
    }
}
