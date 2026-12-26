using Astra.Services;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Astra;

public partial class MainWindow
{
    // ───────────────────────────── Капсула времени ─────────────────────────────
    // Вкладка закрывается и сохраняется в features/timecapsule.json; один таймер ждёт
    // ближайшую капсулу, проверка — при запуске и после сна. В срок вкладка открывается
    // в фоне и показывается уведомление.

    private List<TimeCapsuleEntry> _capsules = new();
    private DispatcherTimer? _capsuleTimer;
    private bool _capsuleProcessing;

    private void InitTimeCapsuleFeature()
    {
        try
        {
            var now = NowMs();
            _capsules = FeatureStore.LoadTimeCapsules()
                .Where(e => e != null && IsWebUrl(e.Url) && e.DueAt > 0)
                .OrderBy(e => e.DueAt)
                .ToList();
            // Совсем старые капсулы (больше 30 дней) не возвращаем, чтобы не открывать лавину вкладок.
            var cutoff = now - 30L * 24 * 3600 * 1000;
            var dropped = _capsules.RemoveAll(e => e.DueAt < cutoff);
            if (dropped > 0) FeatureStore.SaveDeferred("timecapsule", _capsules);
        }
        catch (Exception ex)
        {
            App.Log("CAPSULE INIT: " + ex.Message);
            _capsules = new();
        }
    }

    private void OnLoadedTimeCapsule()
    {
        if (!_featureFlags.TimeCapsule) return;
        if (_capsules.Count > 0) _ = ProcessDueCapsulesAsync();
        ScheduleCapsuleTimer();
    }

    private void OnFeaturePowerResumeCapsule()
    {
        if (!_featureFlags.TimeCapsule || _capsules.Count == 0) return;
        _ = ProcessDueCapsulesAsync();
    }

    private void SaveCapsules() => FeatureStore.SaveNow("timecapsule", _capsules);

    private void ScheduleCapsuleTimer()
    {
        if (_isClosing || !_featuresReady) return;
        if (!_featureFlags.TimeCapsule || _capsules.Count == 0)
        {
            try { _capsuleTimer?.Stop(); } catch { }
            return;
        }
        var now = NowMs();
        var nearest = _capsules.Min(e => e.DueAt);
        var delay = Math.Max(120, nearest - now);
        // Долгие ожидания проверяем не реже раза в 6 часов: сон/смена часов не собьют срок.
        if (delay > 6 * 60 * 60 * 1000) delay = 6 * 60 * 60 * 1000;
        _capsuleTimer ??= CreateCapsuleTimer();
        try
        {
            _capsuleTimer.Stop();
            _capsuleTimer.Interval = TimeSpan.FromMilliseconds(delay);
            _capsuleTimer.Start();
        }
        catch { }
    }

    private DispatcherTimer CreateCapsuleTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
        timer.Tick += (_, _) =>
        {
            try { timer.Stop(); } catch { }
            _ = ProcessDueCapsulesAsync();
        };
        return timer;
    }

    private void StopCapsuleTimer()
    {
        try { _capsuleTimer?.Stop(); } catch { }
    }

    private async Task ProcessDueCapsulesAsync()
    {
        if (_capsuleProcessing || _isClosing) return;
        if (!_featureFlags.TimeCapsule) return;
        if (!_initialized || _env == null)
        {
            // Окно ещё не готово к созданию вкладок — вернёмся через пару секунд.
            try
            {
                _capsuleTimer ??= CreateCapsuleTimer();
                _capsuleTimer.Stop();
                _capsuleTimer.Interval = TimeSpan.FromMilliseconds(1500);
                _capsuleTimer.Start();
            }
            catch { }
            return;
        }
        _capsuleProcessing = true;
        try
        {
            var now = NowMs();
            var due = _capsules.Where(e => e.DueAt <= now).OrderBy(e => e.DueAt).ToList();
            if (due.Count == 0)
            {
                ScheduleCapsuleTimer();
                return;
            }
            var opened = new List<(string title, BrowserTab tab)>();
            var removeIds = new HashSet<string>(StringComparer.Ordinal);
            var failed = new List<TimeCapsuleEntry>();
            foreach (var entry in due)
            {
                if (_isClosing || !_featureFlags.TimeCapsule) break;
                if (!IsWebUrl(entry.Url)) { removeIds.Add(entry.Id); continue; }
                BrowserTab? tab = null;
                try { tab = await CreateTabAsync(entry.Url, activate: false); }
                catch (Exception ex) { App.Log("CAPSULE OPEN: " + ex.Message); }
                if (tab == null || tab.IsClosed)
                {
                    failed.Add(entry);
                    continue;
                }
                removeIds.Add(entry.Id);
                opened.Add((string.IsNullOrWhiteSpace(entry.Title) ? HostOfFeatureUrl(entry.Url) : entry.Title, tab));
            }
            // Удаляем только успешно открытые (и заведомо некорректные) капсулы; неоткрытые
            // оставляем в хранилище и пробуем ещё раз через минуту, чтобы не потерять.
            if (removeIds.Count > 0) _capsules.RemoveAll(e => removeIds.Contains(e.Id));
            if (failed.Count > 0)
            {
                var retryAt = NowMs() + 60_000;
                foreach (var f in failed) f.DueAt = retryAt;
                _capsules = _capsules.OrderBy(e => e.DueAt).ToList();
            }
            if (removeIds.Count > 0 || failed.Count > 0) SaveCapsules();
            if (opened.Count == 0) return;
            // Фоновая вкладка создаётся лениво и сама не вызывает событий навигации: сразу сохраняем сессию,
            // чтобы вернувшаяся капсула не потерялась при закрытии браузера.
            try { PersistSession(); } catch { }
            var lastTab = opened.LastOrDefault(x => x.tab != null && !x.tab.IsClosed).tab;
            var title = opened.Count == 1 ? opened[0].title : $"«{opened[0].title}» и ещё {opened.Count - 1}";
            var message = opened.Count == 1
                ? "Капсула открыта в фоновой вкладке: " + title
                : $"Открыто в фоне вкладок: {opened.Count}. Первая — {title}.";
            ShowFeatureToast("Капсула времени", message, () =>
            {
                try
                {
                    if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                    Activate();
                    if (lastTab != null && !lastTab.IsClosed) SetActiveTab(lastTab, true);
                }
                catch { }
            });
        }
        catch (Exception ex)
        {
            App.Log("CAPSULE PROCESS: " + ex.Message);
        }
        finally
        {
            _capsuleProcessing = false;
            try { if (!_isClosing) ScheduleCapsuleTimer(); } catch { }
        }
    }

    private static long ToUnixMs(DateTime local)
    {
        try
        {
            var dt = DateTime.SpecifyKind(local, DateTimeKind.Local);
            return new DateTimeOffset(dt).ToUnixTimeMilliseconds();
        }
        catch { return 0; }
    }

    private string FormatCapsuleDue(long dueMs)
    {
        try
        {
            var due = DateTimeOffset.FromUnixTimeMilliseconds(dueMs).ToLocalTime();
            var today = DateTime.Today;
            if (due.Date == today) return "сегодня, " + due.ToString("HH:mm");
            if (due.Date == today.AddDays(1)) return "завтра, " + due.ToString("HH:mm");
            return due.ToString("dd.MM.yyyy, HH:mm");
        }
        catch { return dueMs.ToString(); }
    }

    private void ScheduleCapsule(BrowserTab tab, DateTime dueLocal, bool closeSheet)
    {
        if (!_featureFlags.TimeCapsule || tab.IsClosed) return;
        if (tab.IsPrivate) { ShowFeatureToast("Капсула времени", "Приватная вкладка не сохраняется."); return; }
        if (!IsWebUrl(tab.Url)) { ShowFeatureToast("Капсула времени", "Эту вкладку нельзя сохранить: нужен обычный сайт (http или https)."); return; }
        var dueMs = ToUnixMs(dueLocal);
        var now = NowMs();
        if (dueMs <= now + 3000)
        {
            ShowFeatureToast("Капсула времени", "Это время уже прошло — выберите будущее.");
            return;
        }
        var entry = new TimeCapsuleEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            Url = tab.Url,
            Title = string.IsNullOrWhiteSpace(tab.Title) ? HostOfFeatureUrl(tab.Url) : tab.Title.Trim(),
            DueAt = dueMs,
            CreatedAt = now
        };
        _capsules.Add(entry);
        _capsules = _capsules.OrderBy(e => e.DueAt).ToList();
        SaveCapsules();
        ScheduleCapsuleTimer();
        _suppressRememberTabs.Add(tab.Id);
        if (closeSheet) CloseFeatureSheet();
        CloseTab(tab);
        ShowFeatureToast("Капсула времени", $"Вкладка «{entry.Title}» вернётся {FormatCapsuleDue(dueMs)}.");
    }

    private void OpenTimeCapsuleSheet(BrowserTab tab)
    {
        if (!_featureFlags.TimeCapsule) return;
        if (tab.IsPrivate) { ShowFeatureToast("Капсула времени", "Приватная вкладка не сохраняется."); return; }
        if (!IsWebUrl(tab.Url)) { ShowFeatureToast("Капсула времени", "Эту вкладку нельзя сохранить: нужен обычный сайт (http или https)."); return; }

        var title = string.IsNullOrWhiteSpace(tab.Title) ? HostOfFeatureUrl(tab.Url) : tab.Title.Trim();
        var body = OpenFeatureSheet("Капсула времени", "Вкладка закроется и вернётся в фоне в выбранный срок. Пока ждёт — хранится отдельно, в features/timecapsule.json.", 540, 560);
        var card = new Border { CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 0, 13) };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "ChromeBorder");
        var cardStack = new StackPanel();
        cardStack.Children.Add(MakeSheetText(title, 13, "TextBrush", false, true));
        var urlText = MakeSheetText(tab.Url, 10.5, "MutedBrush", false);
        urlText.Margin = new Thickness(0, 2, 0, 0);
        cardStack.Children.Add(urlText);
        card.Child = cardStack;
        body.Children.Add(card);

        var now = DateTime.Now;
        var evening = now.Date.AddHours(19);
        if (evening <= now.AddMinutes(1)) evening = evening.AddDays(1);
        var tomorrow = now.Date.AddDays(1).AddHours(9);

        var quick = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        quick.Children.Add(MakeSheetButton("Через час", false, () => ScheduleCapsule(tab, DateTime.Now.AddHours(1), true)));
        quick.Children.Add(MakeSheetButton("Вечером", false, () => ScheduleCapsule(tab, evening, true)));
        quick.Children.Add(MakeSheetButton("Завтра", false, () => ScheduleCapsule(tab, tomorrow, true)));
        quick.Children.Add(MakeSheetButton("Через неделю", false, () => ScheduleCapsule(tab, DateTime.Now.AddDays(7), true)));
        body.Children.Add(quick);

        var hint = MakeSheetText("Вечером — сегодня в 19:00 (если уже позже — завтра в 19:00). Завтра — в 09:00. Через неделю — ровно через 7 дней.", 10.5, "MutedBrush", true);
        hint.Margin = new Thickness(0, 4, 0, 12);
        body.Children.Add(hint);

        var customTitle = MakeSheetText("Вернуть в дату", 12, "Text2Brush", false, true);
        customTitle.Margin = new Thickness(0, 0, 0, 5);
        body.Children.Add(customTitle);
        var dateRow = new Grid();
        dateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var dateFrame = MakeSheetInputFrame("Например: 26.12.2026 09:30", out var dateBox, 34, false, 0);
        dateFrame.Margin = new Thickness(0, 0, 8, 0);
        dateRow.Children.Add(dateFrame);
        var errText = MakeSheetText("", 10.5, "DangerBrush", true);
        errText.Margin = new Thickness(0, 6, 0, 0);
        var customBtn = MakeSheetButton("Закрыть и вернуть", true, () =>
        {
            var raw = (dateBox.Text ?? "").Trim();
            if (raw.Length == 0)
            {
                errText.Text = "Введите дату и время, например 26.12.2026 09:30.";
                return;
            }
            var ru = CultureInfo.GetCultureInfo("ru-RU");
            var formats = new[] { "dd.MM.yyyy HH:mm", "d.M.yyyy H:mm", "dd.MM.yyyy H:mm", "d.MM.yyyy HH:mm", "dd.MM.yyyy", "d.M.yyyy" };
            DateTime parsed;
            if (!DateTime.TryParseExact(raw, formats, ru, DateTimeStyles.AllowWhiteSpaces, out parsed) &&
                !DateTime.TryParse(raw, ru, DateTimeStyles.AllowWhiteSpaces, out parsed))
            {
                errText.Text = "Не понял дату. Формат: ДД.ММ.ГГГГ ЧЧ:ММ, например 26.12.2026 09:30.";
                return;
            }
            if (raw.Length <= 10) parsed = parsed.Date.AddHours(9);
            ScheduleCapsule(tab, parsed, true);
        });
        customBtn.MinWidth = 132;
        Grid.SetColumn(customBtn, 1);
        dateRow.Children.Add(customBtn);
        customBtn.Margin = new Thickness(0);
        body.Children.Add(dateRow);
        body.Children.Add(errText);
        dateBox.KeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            e.Handled = true;
            try { customBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); } catch { }
        };
        try { dateBox.Focus(); } catch { }
    }
}
