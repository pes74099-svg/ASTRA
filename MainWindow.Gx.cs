using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Astra.Services;
using Microsoft.Web.WebView2.Core;

namespace Astra;

/// <summary>
/// Дополнительные возможности: автосон вкладок и лимитер памяти,
/// разделённый экран, тёмная тема для светлых сайтов, заметки «Мой поток»
/// и страница очистки данных.
/// </summary>
public partial class MainWindow
{
    private const int NotesPanelWidth = 310;

    private DispatcherTimer? _gxTimer;
    private DispatcherTimer? _notesSaveTimer;
    private DispatcherTimer? _notesClearTimer;
    private bool _memoryMaintBusy;

    private bool _notesLoaded;
    private bool _notesLoading;
    private bool _notesClearArmed;

    private BrowserTab? _splitLeft;
    private BrowserTab? _splitRight;
    private bool _splitFocusSync;

    private static string NotesFilePath => Path.Combine(SettingsStore.DataDir, "notes.txt");

    private bool IsSplitActive =>
        _splitLeft != null && _splitRight != null &&
        !_splitLeft.IsClosed && !_splitRight.IsClosed &&
        !ReferenceEquals(_splitLeft, _splitRight) &&
        _tabs.Contains(_splitLeft) && _tabs.Contains(_splitRight);

    private void InitGxFeatures()
    {
        _gxTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _gxTimer.Tick += (_, _) => { _ = RunMemoryMaintenanceAsync(); };
        // Таймер обслуживания памяти не крутится впустую: он нужен только когда включён
        // автосон или лимитер памяти (см. UpdateBackgroundTimers).

        _notesSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _notesSaveTimer.Tick += (_, _) =>
        {
            _notesSaveTimer?.Stop();
            SaveNotesToDisk();
        };

        _notesClearTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _notesClearTimer.Tick += (_, _) =>
        {
            _notesClearTimer?.Stop();
            DisarmNotesClear();
        };

        // Панель заметок инициализируется лениво: читаем notes.txt только когда панель
        // действительно открыта (ApplyNotesLayout ниже), а не при каждом старте.
        ApplyNotesLayout(false);
        UpdateGxUi();
    }

    /// <summary>Нужен ли фоновый таймер обслуживания памяти (автосон или лимитер памяти).</summary>
    private bool GxTimerNeeded => _settings.AutoSleepMinutes > 0 || _settings.MemoryLimitMb > 0;

    /// <summary>
    /// Запускает/останавливает фоновые таймеры по фактической необходимости:
    /// таймер ресурсов — только при открытом попапе, таймер памяти — только при включённых
    /// автосне/лимитере. Автосон и лимитер работают и при свёрнутом/скрытом окне:
    /// фоновые вкладки должны засыпать после 30 минут неактивности в любом случае.
    /// </summary>
    private void UpdateBackgroundTimers()
    {
        try
        {
            var hidden = _backgroundThrottled;
            if (_memTimer != null)
            {
                var wantMem = !hidden && ResourcesPopup != null && ResourcesPopup.IsOpen;
                if (wantMem && !_memTimer.IsEnabled) _memTimer.Start();
                else if (!wantMem && _memTimer.IsEnabled) _memTimer.Stop();
            }
            if (_gxTimer != null)
            {
                var wantGx = _initialized && GxTimerNeeded;
                if (wantGx && !_gxTimer.IsEnabled) _gxTimer.Start();
                else if (!wantGx && _gxTimer.IsEnabled) _gxTimer.Stop();
            }
        }
        catch { /* таймеры не должны мешать работе окна */ }
    }

    // ───────────────────────────── общее состояние меню ─────────────────────────────

    private static string FormatSleepMinutes(int minutes) =>
        minutes <= 0 ? "выкл" : (minutes >= 60 && minutes % 60 == 0 ? (minutes / 60) + " ч" : minutes + " мин");

    private static string FormatMemoryLimit(int mb) =>
        mb <= 0 ? "выкл" : (mb % 1024 == 0 ? (mb / 1024) + " ГБ" : mb + " МБ");

    private void UpdateGxUi()
    {
        try
        {
            if (MenuAutoSleepCheck != null)
                MenuAutoSleepCheck.Visibility = _settings.AutoSleepMinutes > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (MenuAutoSleepHint != null)
                MenuAutoSleepHint.Text = FormatSleepMinutes(_settings.AutoSleepMinutes);
            if (MenuMemoryLimitHint != null)
                MenuMemoryLimitHint.Text = FormatMemoryLimit(_settings.MemoryLimitMb);
            if (MenuForceDarkCheck != null)
                MenuForceDarkCheck.Visibility = _settings.ForceDarkPages ? Visibility.Visible : Visibility.Collapsed;
            if (MenuNightModeCheck != null)
                MenuNightModeCheck.Visibility = _settings.NightMode ? Visibility.Visible : Visibility.Collapsed;
            if (MenuSplitCheck != null)
                MenuSplitCheck.Visibility = IsSplitActive ? Visibility.Visible : Visibility.Collapsed;
            if (MenuNotesCheck != null)
                MenuNotesCheck.Visibility = _settings.NotesOpen ? Visibility.Visible : Visibility.Collapsed;
        }
        catch { /* меню могло ещё не создаться */ }
        UpdateBackgroundTimers();
    }

    private void OnActiveTabChangedGx(BrowserTab? prev, BrowserTab? tab)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (prev != null && !prev.IsClosed && !ReferenceEquals(prev, tab))
            prev.BackgroundSince = now;
        if (tab != null)
            tab.BackgroundSince = now;
    }

    // ───────────────────────────── автосон вкладок и лимитер памяти ─────────────────────────────

    private bool CanSleepTab(BrowserTab tab)
    {
        if (tab.IsClosed || tab.IsSuspended || !tab.CoreReady) return false;
        if (ReferenceEquals(tab, _activeTab)) return false;
        if (tab.IsPinned) return false;
        if (IsSplitActive && (ReferenceEquals(tab, _splitLeft) || ReferenceEquals(tab, _splitRight))) return false;
        if (tab.IsLoading) return false;
        if (tab.View != null && tab.View.Visibility == Visibility.Visible) return false;
        if (tab.IsPlayingAudio) return false;
        try
        {
            if (tab.Core.IsDocumentPlayingAudio) return false;
        }
        catch { }
        return true;
    }

    /// <summary>
    /// Полная проверка перед сном: кроме базовых условий, не трогаем вкладки со звуком
    /// и заполненными формами (текст, отмеченные флажки, выбранные пункты, contenteditable).
    /// </summary>
    private async Task<bool> CanSleepTabAsync(BrowserTab tab)
    {
        if (!CanSleepTab(tab)) return false;
        try
        {
            if (tab.IsPlayingAudio) return false;
            if (tab.CoreReady && tab.Core.IsDocumentPlayingAudio) return false;
            if (tab.CoreReady)
            {
                var raw = await tab.Core.ExecuteScriptAsync(FeatureScripts.CometBusyScript);
                if (tab.IsClosed || !tab.CoreReady) return false;
                if (string.Equals(raw?.Trim().Trim('"'), "true", StringComparison.OrdinalIgnoreCase)) return false;
            }
            return CanSleepTab(tab);
        }
        catch
        {
            // Если страницу нельзя опросить (форма/скрипт), не рискуем усыплять.
            return false;
        }
    }

    /// <summary>Подсказка Chromium держать память вкладки на минимальном уровне (используется для спящих вкладок).</summary>
    private static void SetTabMemoryTarget(BrowserTab tab, CoreWebView2MemoryUsageTargetLevel level)
    {
        if (tab == null || tab.IsClosed || !tab.CoreReady) return;
        try { tab.Core.MemoryUsageTargetLevel = level; } catch { }
    }

    /// <summary>Усыпляет фоновую вкладку и проверяет, что WebView2 действительно приостановлен.</summary>
    private async Task<bool> SuspendTabGxAsync(BrowserTab tab, string reason)
    {
        if (!await CanSleepTabAsync(tab)) return false;
        try
        {
            if (tab.View.Visibility != Visibility.Collapsed) tab.View.Visibility = Visibility.Collapsed;
            var ok = await tab.Core.TrySuspendAsync();
            if (tab.IsClosed) return false;
            var suspended = ok || tab.Core.IsSuspended;
            if (!suspended)
            {
                App.Log($"SLEEP SKIP tab={tab.Id} reason={reason}");
                return false;
            }
            tab.IsSuspended = true;
            // Дополнительно просим Chromium ужать память спящей вкладки (при пробуждении вернём Normal).
            SetTabMemoryTarget(tab, CoreWebView2MemoryUsageTargetLevel.Low);
            App.Log($"SLEEP tab={tab.Id} reason={reason} memLow=1 url={tab.Url}");
            UpdateTabVisual(tab);
            UpdateGxUi();
            if (ResourcesPopup.IsOpen) RefreshResources();
            return true;
        }
        catch (Exception ex)
        {
            App.Log("SUSPEND TAB: " + ex.Message);
            return false;
        }
    }

    private async Task RunMemoryMaintenanceAsync()
    {
        if (_memoryMaintBusy || _isClosing || !_initialized) return;
        _memoryMaintBusy = true;
        try
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            // 1) Автосон: фоновые вкладки старше N минут.
            var minutes = _settings.AutoSleepMinutes;
            if (minutes > 0)
            {
                var threshold = minutes * 60000L;
                foreach (var tab in _tabs.ToList())
                {
                    if (!CanSleepTab(tab)) continue;
                    if (now - tab.BackgroundSince < threshold) continue;
                    await SuspendTabGxAsync(tab, "auto");
                }
            }

            // 2) Лимитер памяти: усыпляем самые давние фоновые вкладки, пока не уложимся в лимит.
            var limit = _settings.MemoryLimitMb;
            if (limit > 0 && GetAstraMemoryMb() > limit)
            {
                var candidates = _tabs.Where(CanSleepTab).OrderBy(t => t.BackgroundSince).ToList();
                foreach (var tab in candidates)
                {
                    if (GetAstraMemoryMb() <= limit) break;
                    if (!CanSleepTab(tab)) continue;
                    var slept = await SuspendTabGxAsync(tab, "limit");
                    if (slept)
                    {
                        try { await Task.Delay(120); } catch { }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            App.Log("GX MAINT: " + ex.Message);
        }
        finally
        {
            _memoryMaintBusy = false;
        }
    }

    private void MenuAutoSleep_Click(object sender, RoutedEventArgs e)
    {
        _settings.AutoSleepMinutes = _settings.AutoSleepMinutes > 0 ? 0 : 30;
        SettingsStore.Save(_settings);
        UpdateGxUi();
        BroadcastSettingsToNewTabs();
        var t = _activeTab;
        if (t != null && !t.IsClosed)
            ShowPageToast(t, _settings.AutoSleepMinutes > 0
                ? $"Автосон вкладок включён: фоновые засыпают через {FormatSleepMinutes(_settings.AutoSleepMinutes)}"
                : "Автосон вкладок выключен");
    }

    private void MenuMemoryLimit_Click(object sender, RoutedEventArgs e)
    {
        var cycle = new[] { 0, 1024, 2048, 4096, 8192 };
        var idx = Array.IndexOf(cycle, _settings.MemoryLimitMb);
        _settings.MemoryLimitMb = cycle[(Math.Max(idx, 0) + 1) % cycle.Length];
        SettingsStore.Save(_settings);
        UpdateGxUi();
        var t = _activeTab;
        if (t != null && !t.IsClosed)
            ShowPageToast(t, _settings.MemoryLimitMb > 0
                ? $"Лимитер памяти: {FormatMemoryLimit(_settings.MemoryLimitMb)} · фоновые вкладки будут засыпать при превышении"
                : "Лимитер памяти выключен");
    }

    // ───────────────────────────── разделённый экран ─────────────────────────────

    private void ConfigureSplitColumns(bool split)
    {
        if (SplitLeftColumn == null || SplitDividerColumn == null || SplitRightColumn == null || SplitDivider == null) return;
        if (split)
        {
            SplitLeftColumn.Width = new GridLength(1, GridUnitType.Star);
            SplitDividerColumn.Width = new GridLength(7);
            SplitRightColumn.Width = new GridLength(1, GridUnitType.Star);
            SplitDivider.Visibility = Visibility.Visible;
            if (SplitSplitter != null) SplitSplitter.Visibility = Visibility.Visible;
        }
        else
        {
            SplitLeftColumn.Width = new GridLength(1, GridUnitType.Star);
            SplitDividerColumn.Width = new GridLength(0);
            SplitRightColumn.Width = new GridLength(0);
            SplitDivider.Visibility = Visibility.Collapsed;
            if (SplitSplitter != null) SplitSplitter.Visibility = Visibility.Collapsed;
        }
    }

    private void ApplySplitLayout()
    {
        if (!IsSplitActive)
        {
            ResetSingleLayout();
            return;
        }
        if (SplitDividerColumn.Width.Value <= 0)
            ConfigureSplitColumns(true);
        foreach (var t in _tabs)
        {
            if (t.View == null) continue;
            if (ReferenceEquals(t, _splitLeft))
            {
                Grid.SetColumn(t.View, 0);
                if (!t.IsClosed) t.View.Visibility = Visibility.Visible;
            }
            else if (ReferenceEquals(t, _splitRight))
            {
                Grid.SetColumn(t.View, 2);
                if (!t.IsClosed) t.View.Visibility = Visibility.Visible;
            }
            else if (!t.IsClosed)
            {
                t.View.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void ResetSingleLayout()
    {
        ConfigureSplitColumns(false);
        foreach (var t in _tabs)
        {
            if (t.View == null) continue;
            Grid.SetColumn(t.View, 0);
            t.View.Visibility = !t.IsClosed && ReferenceEquals(t, _activeTab) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private bool EnterSplitScreen(BrowserTab left, BrowserTab right)
    {
        if (left == null || right == null || left.IsClosed || right.IsClosed) return false;
        if (ReferenceEquals(left, right)) return false;
        if (!_tabs.Contains(left) || !_tabs.Contains(right)) return false;
        if (!left.CoreReady || !right.CoreReady) return false;

        if (IsSplitActive) ExitSplitScreen();
        if (!ReferenceEquals(_activeTab, left))
        {
            SetActiveTab(left, true);
            if (!ReferenceEquals(_activeTab, left)) return false;
        }

        _splitLeft = left;
        _splitRight = right;
        ConfigureSplitColumns(true);

        // Вторая панель могла спать — будим её.
        if (right.IsSuspended)
        {
            try { right.Core.Resume(); } catch { }
            right.IsSuspended = false;
            UpdateTabVisual(right);
        }
        try
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            left.BackgroundSince = now;
            right.BackgroundSince = now;
            _ = ExecuteScriptSafe(right, "window.__astraPauseParticles && window.__astraPauseParticles(false);");
            _ = ApplyForceDarkAfterNavigationAsync(right);
            _ = ApplyNightModeAfterNavigationAsync(right);
        }
        catch { }

        ApplySplitLayout();
        SyncNewTabParticles();
        UpdateTabsUi();
        UpdateGxUi();
        UpdateToolbarButtons();
        PersistSession();
        return true;
    }

    private void ExitSplitScreen(bool showToast = false)
    {
        if (_splitLeft == null && _splitRight == null && (SplitDivider == null || SplitDivider.Visibility != Visibility.Visible))
            return;
        _splitLeft = null;
        _splitRight = null;
        ResetSingleLayout();
        // Вкладка, оставшаяся за пределами разделённого экрана, снова скрыта — её обои на паузу.
        SyncNewTabParticles();
        UpdateTabsUi();
        UpdateGxUi();
        UpdateToolbarButtons();
        if (showToast && _activeTab != null && !_activeTab.IsClosed)
            ShowPageToast(_activeTab, "Разделённый экран выключен");
    }

    private void ToggleSplitScreen()
    {
        if (IsSplitActive)
        {
            ExitSplitScreen(showToast: true);
            return;
        }
        var active = _activeTab;
        if (active == null || active.IsClosed) return;
        var partner = _tabs
            .Where(t => !t.IsClosed && t.CoreReady && !ReferenceEquals(t, active))
            .OrderByDescending(t => t.BackgroundSince)
            .FirstOrDefault();
        if (partner == null)
        {
            ShowPageToast(active, "Для разделённого экрана нужны две вкладки");
            return;
        }
        if (EnterSplitScreen(active, partner))
            ShowPageToast(active, "Разделённый экран включён · Ctrl+Shift+X — выйти");
    }

    private void OnTabViewGotFocus(BrowserTab tab)
    {
        if (_splitFocusSync || tab.IsClosed) return;
        if (!IsSplitActive) return;
        if (!ReferenceEquals(tab, _splitLeft) && !ReferenceEquals(tab, _splitRight)) return;
        if (ReferenceEquals(tab, _activeTab)) return;
        _splitFocusSync = true;
        try { SetActiveTab(tab, false); }
        catch (Exception ex) { App.Log("SPLIT FOCUS: " + ex.Message); }
        finally { _splitFocusSync = false; }
    }

    private void MenuSplit_Click(object sender, RoutedEventArgs e)
    {
        ToggleSplitScreen();
    }

    // ───────────────────────────── тёмная тема для сайтов ─────────────────────────────

    private void MenuForceDark_Click(object sender, RoutedEventArgs e)
    {
        _settings.ForceDarkPages = !_settings.ForceDarkPages;
        SettingsStore.Save(_settings);
        UpdateGxUi();
        BroadcastSettingsToNewTabs();
        foreach (var tab in _tabs.ToList())
            _ = ApplyForceDarkAfterNavigationAsync(tab);
        var active = _activeTab;
        if (active != null && !active.IsClosed)
            ShowPageToast(active, _settings.ForceDarkPages ? "Тёмная тема для сайтов включена" : "Тёмная тема для сайтов выключена");
    }

    // ───────────────────────────── ночной фильтр ─────────────────────────────

    private void MenuNightMode_Click(object sender, RoutedEventArgs e)
    {
        _settings.NightMode = !_settings.NightMode;
        SettingsStore.Save(_settings);
        UpdateGxUi();
        BroadcastSettingsToNewTabs();
        foreach (var tab in _tabs.ToList())
            _ = ApplyNightModeAfterNavigationAsync(tab);
        var active = _activeTab;
        if (active != null && !active.IsClosed)
            ShowPageToast(active, _settings.NightMode ? "Ночной фильтр включён" : "Ночной фильтр выключен");
    }

    /// <summary>
    /// Тёплый полупрозрачный слой поверх страницы: снижает синеву вечером, не меняя разметку сайта.
    /// Тёмные страницы остаются тёмными (multiply), светлые — мягко теплеют.
    /// </summary>
    private async Task ApplyNightModeAfterNavigationAsync(BrowserTab tab)
    {
        if (tab == null || tab.IsClosed || !tab.CoreReady) return;
        if (tab.IsNewTab || tab.IsInternal || tab.IsSuspended) return;
        if (!IsWebPageUrl(tab.Url)) return;
        var on = _settings.NightMode ? "true" : "false";
        var script = """
        (function () {
          var id = "__astraNightMode";
          var old = document.getElementById(id);
          if (old) old.remove();
          if (!__ON__) return;
          try {
            var root = document.documentElement;
            if (!root) return;
            var el = document.createElement("div");
            el.id = id;
            el.setAttribute("aria-hidden", "true");
            var s = el.style;
            s.position = "fixed";
            s.inset = "0";
            s.width = "100vw";
            s.height = "100vh";
            s.pointerEvents = "none";
            s.zIndex = "2147483646";
            s.background = "rgb(255, 170, 96)";
            s.opacity = "0.17";
            s.mixBlendMode = "multiply";
            root.appendChild(el);
          } catch (e) {}
        })();
        """.Replace("__ON__", on);
        await ExecuteScriptSafe(tab, script);
    }

    /// <summary>
    /// Нативная автотёмная тема WebView2 (Emulation.setAutoDarkModeOverride) не перекрашивает светлые сайты,
    /// поэтому используется аккуратный CSS-фильтр: инверсия с hue-rotate только для страниц со светлым фоном,
    /// изображения и видео возвращаются двойной инверсией. Тёмные страницы не трогаем.
    /// </summary>
    private async Task ApplyForceDarkAfterNavigationAsync(BrowserTab tab)
    {
        if (tab == null || tab.IsClosed || !tab.CoreReady) return;
        if (tab.IsNewTab || tab.IsInternal || tab.IsSuspended) return;
        if (!IsWebPageUrl(tab.Url)) return;
        var on = _settings.ForceDarkPages ? "true" : "false";
        var script = """
        (function () {
          var id = "__astraForceDark";
          var old = document.getElementById(id);
          if (old) old.remove();
          if (!__ON__) return;
          try {
            var parse = function (c) {
              var m = /rgba?\(\s*(\d+)[,\s]+(\d+)[,\s]+(\d+)(?:[,\s\/]+([\d.]+))?\s*\)/.exec(c || "");
              if (!m) return null;
              if (m[4] !== undefined && parseFloat(m[4]) < 0.5) return null;
              return [+m[1], +m[2], +m[3]];
            };
            var root = document.documentElement;
            if (!root) return;
            var bg = null;
            try { if (document.body) bg = parse(getComputedStyle(document.body).backgroundColor); } catch (e) {}
            if (!bg) { try { bg = parse(getComputedStyle(root).backgroundColor); } catch (e) {} }
            if (!bg) {
              var cs = "";
              try { cs = String(getComputedStyle(root).colorScheme || ""); } catch (e) {}
              if (cs.toLowerCase().indexOf("dark") >= 0) return;
              bg = [255, 255, 255];
            }
            var lum = (0.2126 * bg[0] + 0.7152 * bg[1] + 0.0722 * bg[2]) / 255;
            if (lum < 0.5) return;
            var st = document.createElement("style");
            st.id = id;
            st.textContent = "html{filter:invert(1) hue-rotate(180deg) brightness(.92) contrast(.92) !important;background:#fff !important}" +
              "img,video,picture,canvas,iframe,[style*=\"background-image\"]{filter:invert(1) hue-rotate(180deg) !important}";
            (document.head || root).appendChild(st);
          } catch (e) {}
        })();
        """.Replace("__ON__", on);
        await ExecuteScriptSafe(tab, script);
    }

    // ───────────────────────────── «Мой поток» — заметки ─────────────────────────────

    private void ApplyNotesLayout(bool save)
    {
        if (save) SettingsStore.Save(_settings);
        if (NotesColumn == null || NotesPanel == null) return;
        var show = _settings.NotesOpen && !_isContentFullscreen;
        if (show && !_notesLoaded) LoadNotesFromDisk();
        NotesColumn.Width = new GridLength(show ? NotesPanelWidth : 0);
        NotesPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (MenuNotesCheck != null)
            MenuNotesCheck.Visibility = _settings.NotesOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ToggleNotesPanel()
    {
        _settings.NotesOpen = !_settings.NotesOpen;
        ApplyNotesLayout(true);
        UpdateGxUi();
        UpdateToolbarButtons();
        if (_settings.NotesOpen && !_isContentFullscreen)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    NotesBox.Focus();
                    NotesBox.CaretIndex = NotesBox.Text.Length;
                    NotesBox.ScrollToEnd();
                }
                catch { }
            }), DispatcherPriority.ApplicationIdle);
        }
        else if (_activeTab != null && !_activeTab.IsClosed)
        {
            FocusTabContentSoon(_activeTab);
        }
    }

    private void MenuNotes_Click(object sender, RoutedEventArgs e)
    {
        ToggleNotesPanel();
    }

    private void NotesCloseBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!_settings.NotesOpen) return;
        _settings.NotesOpen = false;
        ApplyNotesLayout(true);
        UpdateGxUi();
        UpdateToolbarButtons();
        if (_activeTab != null && !_activeTab.IsClosed) FocusTabContentSoon(_activeTab);
    }

    private void LoadNotesFromDisk()
    {
        _notesLoaded = true;
        try
        {
            if (File.Exists(NotesFilePath) || File.Exists(NotesFilePath + ".bak"))
            {
                _notesLoading = true;
                try
                {
                    NotesBox.Text = AtomicFile.ReadAllTextOrNull(NotesFilePath)
                                    ?? AtomicFile.ReadAllTextOrNull(NotesFilePath + ".bak")
                                    ?? "";
                }
                finally { _notesLoading = false; }
            }
        }
        catch (Exception ex)
        {
            App.Log("NOTES LOAD: " + ex.Message);
        }
        UpdateNotesCount();
    }

    private void UpdateNotesCount()
    {
        try
        {
            var len = NotesBox.Text?.Length ?? 0;
            NotesCount.Text = len > 0 ? len + " симв." : "";
        }
        catch { }
    }

    private void SaveNotesToDisk()
    {
        if (!_notesLoaded) return;
        try
        {
            Directory.CreateDirectory(SettingsStore.DataDir);
            AtomicFile.WriteAllText(NotesFilePath, NotesBox.Text ?? "");
        }
        catch (Exception ex)
        {
            App.Log("NOTES SAVE: " + ex.Message);
        }
    }

    private void SaveNotesNow()
    {
        try { _notesSaveTimer?.Stop(); _notesClearTimer?.Stop(); } catch { }
        SaveNotesToDisk();
    }

    private void NotesBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_notesLoading) return;
        UpdateNotesCount();
        if (!_notesLoaded) return;
        _notesSaveTimer?.Stop();
        _notesSaveTimer?.Start();
    }

    private void NotesInsertLinkBtn_Click(object sender, RoutedEventArgs e)
    {
        var tab = _activeTab;
        if (tab == null || tab.IsClosed) return;
        var url = AddressResolver.DisplayUrl(tab.Url);
        if (string.IsNullOrWhiteSpace(url)) url = tab.IsNewTab ? "astra://newtab" : tab.Url;
        if (string.IsNullOrWhiteSpace(url)) return;
        var title = string.IsNullOrWhiteSpace(tab.Title) ? url : tab.Title.Trim();
        var text = NotesBox.Text ?? "";
        if (text.Length > 0)
        {
            if (!text.EndsWith("\n", StringComparison.Ordinal)) text += "\r\n";
            text += "\r\n";
        }
        NotesBox.Text = text + title + "\r\n" + url + "\r\n";
        NotesBox.CaretIndex = NotesBox.Text.Length;
        NotesBox.ScrollToEnd();
        _notesSaveTimer?.Stop();
        _notesSaveTimer?.Start();
        NotesBox.Focus();
    }

    private void DisarmNotesClear()
    {
        _notesClearArmed = false;
        if (NotesClearBtn?.Content is TextBlock tb) tb.Text = "Очистить";
    }

    private void NotesClearBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(NotesBox.Text)) return;
        if (!_notesClearArmed)
        {
            _notesClearArmed = true;
            if (NotesClearBtn?.Content is TextBlock tb) tb.Text = "Точно очистить?";
            _notesClearTimer?.Stop();
            _notesClearTimer?.Start();
            return;
        }
        _notesClearTimer?.Stop();
        DisarmNotesClear();
        NotesBox.Text = "";
        NotesBox.Focus();
    }

    // ───────────────────────────── очистка данных ─────────────────────────────

    private void MenuClearData_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        _ = CreateTabAsync(InternalUrl("clear"), activate: true);
    }

    private static bool JsonBoolProp(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object &&
        obj.TryGetProperty(name, out var v) &&
        v.ValueKind == JsonValueKind.True;

    private async Task PushClearStateAsync(BrowserTab tab, string? done = null, bool ok = true)
    {
        if (tab.IsClosed || !tab.CoreReady || !tab.IsInternal) return;
        try
        {
            var payload = new Dictionary<string, object?>
            {
                ["view"] = "clear",
                ["history"] = HistoryStore.Count,
                ["downloads"] = _downloads.Items.Count,
                ["reading"] = ReadingListStore.Count
            };
            // Менеджер данных сайтов: список сайтов с cookies и их количество.
            var snapshot = await GetSiteDataSnapshotAsync();
            if (!tab.IsClosed)
            {
                payload["sites"] = snapshot.Sites.Select(s => new Dictionary<string, object?>
                {
                    ["site"] = s.Site,
                    ["cookies"] = s.Cookies
                }).ToList();
                payload["cookiesTotal"] = snapshot.TotalCookies;
                if (!string.IsNullOrEmpty(snapshot.Error)) payload["sitesError"] = snapshot.Error;
            }
            if (done != null)
            {
                payload["done"] = done;
                payload["doneOk"] = ok;
            }
            var json = JsonSerializer.Serialize(payload);
            await ExecuteScriptSafe(tab, $"window.__astraInternal && window.__astraInternal({json});");
        }
        catch (Exception ex)
        {
            App.Log("CLEAR STATE: " + ex.Message);
        }
    }

    private async Task HandleClearDataGxAsync(BrowserTab tab, JsonElement root)
    {
        var kinds = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("kinds", out var k) && k.ValueKind == JsonValueKind.Object
            ? k
            : default;
        var clearHistory = JsonBoolProp(kinds, "history");
        var clearDownloads = JsonBoolProp(kinds, "downloads");
        var clearReading = JsonBoolProp(kinds, "reading");
        var clearCache = JsonBoolProp(kinds, "cache");
        var clearSite = JsonBoolProp(kinds, "siteData");

        if (!clearHistory && !clearDownloads && !clearReading && !clearCache && !clearSite)
        {
            await PushClearStateAsync(tab, "Выберите хотя бы один пункт", ok: false);
            return;
        }

        var parts = new List<string>();
        if (clearHistory) { HistoryStore.Clear(); parts.Add("история"); }
        if (clearDownloads) { _downloads.ClearHistory(); parts.Add("история загрузок"); }
        if (clearReading) { ReadingListStore.ClearAll(); parts.Add("список для чтения"); }

        var webKinds = (CoreWebView2BrowsingDataKinds)0;
        if (clearHistory) webKinds |= CoreWebView2BrowsingDataKinds.BrowsingHistory;
        if (clearDownloads) webKinds |= CoreWebView2BrowsingDataKinds.DownloadHistory;
        if (clearCache)
        {
            webKinds |= CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage;
            parts.Add("кэш");
        }
        if (clearSite)
        {
            webKinds |= CoreWebView2BrowsingDataKinds.Cookies | CoreWebView2BrowsingDataKinds.AllSite;
            parts.Add("cookies и данные сайтов");
        }

        string? webError = null;
        if (webKinds != 0)
        {
            try
            {
                var result = await ClearAllProfilesAsync(webKinds);
                if (!result.ok) webError = result.error;
            }
            catch (Exception ex)
            {
                webError = ex.Message;
                App.Log("CLEAR DATA: " + ex.Message);
            }
        }

        var ok = webError == null;
        var doneText = ok
            ? "Очищено: " + string.Join(", ", parts)
            : "Часть данных не удалось очистить: " + webError;

        UpdateReadingUi();
        if (clearReading) _ = PushReadingListToAllAsync();
        if (clearHistory)
        {
            foreach (var t in _tabs.ToList())
                if (!t.IsClosed && t.IsNewTab && t.CoreReady) _ = ApplyNewTabStateAsync(t);
        }

        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || !t.CoreReady || !t.IsInternal) continue;
            var view = AddressResolver.InternalViewOf(t.Url);
            if (string.Equals(view, "clear", StringComparison.OrdinalIgnoreCase))
                _ = ReferenceEquals(t, tab) ? PushClearStateAsync(t, doneText, ok) : PushClearStateAsync(t);
            else if (view is "history" or "downloads" or "bookmarks" or "reading")
                _ = PushInternalStateAsync(t);
        }

        if (!tab.IsClosed && ReferenceEquals(tab, _activeTab))
            ShowPageToast(tab, ok ? "Выбранные данные очищены" : "Очистка завершена с ошибкой");
    }
}
