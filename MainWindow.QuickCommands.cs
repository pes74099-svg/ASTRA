using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Astra.Services;

namespace Astra;

/// <summary>Быстрые команды (F2 / Ctrl+K): единая командная строка по возможностям браузера, вкладкам, закладкам и истории.</summary>
public partial class MainWindow
{
    private sealed class QuickCommandItem
    {
        public string Group { get; init; } = "";
        public string Glyph { get; init; } = "›";
        public string Title { get; init; } = "";
        public string Sub { get; init; } = "";
        public string Hint { get; init; } = "";
        public string Keywords { get; init; } = "";
        public Action? Run { get; init; }
    }

    private List<QuickCommandItem> _quickCommands = new();
    private readonly List<QuickCommandItem> _quickVisible = new();
    private int _quickIndex = -1;

    private static readonly string[] QuickGroupOrder = { "Команды", "Вкладки", "Закладки", "История", "В сети" };

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat) return;
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None && _isContentFullscreen)
        {
            // Esc при фокусе на хроме (адресная строка/меню) в полноэкранном режиме:
            // выходим из полноэкранного видео и возвращаем панели.
            e.Handled = true;
            RequestPageExitFullscreen();
            SetContentFullscreen(false);
            return;
        }
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None && TryCancelTabInteraction())
        {
            e.Handled = true;
            return;
        }
        var mods = Keyboard.Modifiers;
        if ((mods & ModifierKeys.Alt) != 0) return;
        var ctrl = (mods & ModifierKeys.Control) != 0;
        var shift = (mods & ModifierKeys.Shift) != 0;
        if (!ctrl && !shift && e.Key == Key.F2)
        {
            e.Handled = true;
            OpenQuickCommands();
        }
        else if (ctrl && !shift && e.Key == Key.K)
        {
            e.Handled = true;
            OpenQuickCommands();
        }
        else if (ctrl && !shift && e.Key == Key.B)
        {
            e.Handled = true;
            ToggleSidebar();
        }
        else if (ctrl && shift && e.Key == Key.D4)
        {
            e.Handled = true;
            StartRegionScreenshot();
        }
        else if (mods == ModifierKeys.None && e.Key == Key.F11)
        {
            e.Handled = true;
            ToggleFullscreenMode();
        }
        else if (ctrl && !shift && e.Key == Key.P)
        {
            e.Handled = true;
            PrintActivePage();
        }
        else if (ctrl && (e.Key == Key.F5 || (shift && e.Key == Key.R)))
        {
            e.Handled = true;
            _ = HardReloadActiveTabAsync();
        }
    }

    private void MenuQuickCommands_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        OpenQuickCommands();
    }

    private void OpenQuickCommands()
    {
        if (QuickCommandsPopup == null) return;
        if (QuickCommandsPopup.IsOpen) { QuickCommandsPopup.IsOpen = false; return; }
        HideLinkPreview();
        CloseOmnibox();
        HideSiteInfoPopup();
        HideReadAloudPopup();
        HideQrPopup();
        if (MenuPopup.IsOpen) MenuPopup.IsOpen = false;
        if (TabSearchPopup.IsOpen) TabSearchPopup.IsOpen = false;
        if (VideoSpeedPopup != null && VideoSpeedPopup.IsOpen) VideoSpeedPopup.IsOpen = false;
        if (GesturesPopup != null && GesturesPopup.IsOpen) GesturesPopup.IsOpen = false;

        BuildQuickCommands();
        _quickIndex = 0;
        QuickCommandsBox.Text = "";
        RenderQuickCommands("");
        QuickCommandsPopup.HorizontalOffset = Math.Max(8, (ContentHost.ActualWidth - 560) / 2 - 4);
        QuickCommandsPopup.IsOpen = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!QuickCommandsPopup.IsOpen) return;
            try
            {
                QuickCommandsBox.Focus();
                Keyboard.Focus(QuickCommandsBox);
                QuickCommandsBox.SelectAll();
            }
            catch { }
        }), DispatcherPriority.Input);
    }

    private void ToggleMouseGestures()
    {
        _settings.MouseGestures = !_settings.MouseGestures;
        SettingsStore.Save(_settings);
        UpdateGesturesUi();
        PushGestureSettingsToAllTabs();
        var t = _activeTab;
        if (t != null && !t.IsClosed)
            ShowPageToast(t, _settings.MouseGestures ? "Жесты мышью включены" : "Жесты мышью выключены");
    }

    private void SetTheme(string theme)
    {
        if (_settings.Theme == theme) return;
        _settings.Theme = theme;
        SettingsStore.Save(_settings);
        ApplyChromeTheme();
        BroadcastSettingsToNewTabs();
    }

    private void BuildQuickCommands()
    {
        var list = new List<QuickCommandItem>();
        void Add(string group, string glyph, string title, string sub, string hint, Action run, string keywords = "")
            => list.Add(new QuickCommandItem { Group = group, Glyph = glyph, Title = title, Sub = sub, Hint = hint, Run = run, Keywords = keywords });

        const string cmd = "Команды";

        // ── вкладки и навигация ──
        Add(cmd, "+", "Новая вкладка", "Открыть чистую страницу", "Ctrl+T", () => _ = CreateTabAsync(NewTabUrl(), activate: true), "new tab novaya vkladka");
        Add(cmd, "◐", "Приватная вкладка", "Открыть без сохранения истории", "Ctrl+Shift+N", () => _ = CreateTabAsync(AddressResolver.BuildNewTabUrl(_settings, false, isPrivate: true), activate: true, isPrivate: true), "private privatnaya incognito");
        Add(cmd, "→", "Адресная строка", "Ввести адрес или запрос", "Ctrl+L", FocusAddressBar, "address url omnibox adres");
        Add(cmd, "⌕", "Поиск по вкладкам", "Найти открытую вкладку", "Ctrl+Shift+A", OpenTabSearch, "tab search poisk vkladki");
        Add(cmd, "⌕", "Найти на странице", "Поиск текста на сайте", "Ctrl+F", OpenFindPopup, "find page poisk stranica");
        Add(cmd, "↺", "Восстановить закрытую вкладку", "Вернуть последнюю закрытую", "Ctrl+Shift+T", ReopenClosedTab, "reopen undo restore");
        Add(cmd, "↺", "Недавно закрытые вкладки", "Список закрытых вкладок", "история", () => MenuClosedTabs_Click(this, new RoutedEventArgs()), "closed tabs zakrytye");
        Add(cmd, "▦", "Рабочие пространства", "Именованные наборы вкладок", "Ctrl+Shift+K", OpenWorkspacePopup, "workspaces prostranstva");
        Add(cmd, "≡", "Список вкладок", "Все открытые вкладки", "", () => MenuBtn_Click(this, new RoutedEventArgs()), "tabs vkladki menu");
        Add(cmd, "▣", "Создать группу вкладок", "Объединить текущую вкладку в «остров»", _activeTab != null && !_activeTab.IsPinned && _tabGroups.Count < TabGroupDefaults.MaxGroups ? "" : "недоступно", () =>
        {
            var t = _activeTab;
            if (t != null && !t.IsClosed && !t.IsPinned) OpenGroupEditorForNew(t, t.TabVisual);
        }, "group island gruppa ostrov");

        // ── рабочее пространство окна ──
        Add(cmd, "◫", "Разделить экран", "Две страницы рядом", "Ctrl+Shift+X", ToggleSplitScreen, "split view razdelenie");
        Add(cmd, "✎", "Заметки", "Боковая панель «Мой поток»", "Ctrl+Shift+M", ToggleNotesPanel, "notes zapiski flow");
        Add(cmd, "▥", "Вкладки слева", "Вертикальные вкладки в боковой панели", "Ctrl+Shift+E", ToggleVerticalTabs, "vertical tabs vertikalnye");
        Add(cmd, "▤", "Боковая панель", "Закладки, история и список для чтения", "Ctrl+B", ToggleSidebar, "sidebar panel bokovaya panel");
        Add(cmd, "◐", "Тема: светлая", "Белый интерфейс", _settings.Theme == "light" ? "выбрана" : "", () => SetTheme("light"), "theme light svetlaya belaya");
        Add(cmd, "◑", "Тема: тёмная", "Тёмный графит", _settings.Theme == "dark" ? "выбрана" : "", () => SetTheme("dark"), "theme dark temnaya");
        Add(cmd, "●", "Тема: AMOLED", "Чёрный с экономией энергии", _settings.Theme == "amoled" ? "выбрана" : "", () => SetTheme("amoled"), "theme amoled black chernaya");
        Add(cmd, "◑", "Следующая тема", "Переключить оформление", "", () => SetTheme(_settings.Theme == "light" ? "dark" : _settings.Theme == "dark" ? "amoled" : "light"), "theme cycle tema");
        Add(cmd, "↔", _settings.MouseGestures ? "Выключить жесты мышью" : "Включить жесты мышью", "Жесты правой кнопкой по странице", _settings.MouseGestures ? "вкл" : "выкл", ToggleMouseGestures, "gestures zhesty");

        // ── закладки, чтение, страница ──
        Add(cmd, "★", "Добавить или убрать закладку", "Для текущей страницы", "Ctrl+D", ToggleBookmarkForActiveTab, "bookmark zakladka star");
        Add(cmd, "▤", "Панель закладок", "Сменить положение панели", "Ctrl+Shift+B", CycleBookmarksBarMode, "bookmarks bar panel zakladki");
        Add(cmd, "◷", "Читать позже", "Добавить или убрать из списка", "Ctrl+Shift+L", ToggleReadLaterForActiveTab, "read later chtenie");
        Add(cmd, "◷", "Открыть список для чтения", "Отложенные страницы", "", OpenReadingList, "reading list spisok chtenie");
        Add(cmd, "♪", "Читать вслух", "Озвучить текущую страницу", "Ctrl+Shift+O", OpenReadAloudPopup, "read aloud ozvuchit golos");
        Add(cmd, "▤", "Режим чтения", "Очистить страницу от лишнего", "Ctrl+Alt+R", () => ReaderBtn_Click(this, new RoutedEventArgs()), "reader rezhim chteniya");
        Add(cmd, "⇄", "Перевести страницу", "Перевод на русский", "", () => TranslateBtn_Click(this, new RoutedEventArgs()), "translate perevod");
        {
            var webTab = _activeTab != null && !_activeTab.IsClosed && IsWebPageUrl(_activeTab.Url) ? _activeTab : null;
            var muteHost = webTab != null ? HostOfUrl(webTab.Url) : "";
            if (muteHost.Length > 0)
            {
                var siteMuted = IsSiteMuted(webTab!.Url);
                Add(cmd, "♪", siteMuted ? "Включить звук на сайте" : "Выключить звук на сайте", muteHost, siteMuted ? "сайт выключен" : "сайт звучит", () => ToggleSiteMuteForTab(webTab), "mute site zvuk sait");
            }
            Add(cmd, "H", _settings.HttpsOnly ? "Выключить «только HTTPS»" : "Включить «только HTTPS»", "Перевод http-адресов на https (localhost исключён)", _settings.HttpsOnly ? "вкл" : "выкл", ToggleHttpsOnlySetting, "https only tolko zashita");
            Add(cmd, "◉", _settings.PrivacySignals ? "Выключить сигналы GPC и DNT" : "Включить сигналы GPC и DNT", "Заголовки Sec-GPC и DNT для сайтов", _settings.PrivacySignals ? "вкл" : "выкл", TogglePrivacySignalsSetting, "privacy signals gpc dnt");
            Add(cmd, "⊘", _settings.CookieBannerHiding ? "Выключить скрытие cookie-баннеров" : "Включить скрытие cookie-баннеров", "Убирать окна согласий и разблокировать прокрутку", _settings.CookieBannerHiding ? "вкл" : "выкл", ToggleCookieBannerSetting, "cookie banner cookies bannery");
            Add(cmd, "◎", _settings.BlockPings ? "Выключить блокировку ping-маяков" : "Включить блокировку ping-маяков", "Атрибут ping ссылок и navigator.sendBeacon", _settings.BlockPings ? "вкл" : "выкл", ToggleBlockPingsSetting, "ping beacon mayaki");
            Add(cmd, "◐", _settings.BatterySaver ? "Выключить энергосбережение" : "Включить энергосбережение", "Меньше анимаций на страницах и новой вкладке", _settings.BatterySaver ? "вкл" : "выкл", ToggleBatterySaverSetting, "battery saver energosberezhenie");
            Add(cmd, "⇅", "Лимитер скорости сети", "Текущий: " + FormatNetLimit(_settings.NetworkLimitKbps), "переключить", CycleNetworkLimitSetting, "network limit limiter skorost seti");
        }
        Add(cmd, "»", "Скорость видео", "Замедлить или ускорить ролик", "Ctrl+Shift+U", OpenVideoSpeedPopup, "video speed skorost");
        Add(cmd, "⧉", "Мини-плеер", "Видео поверх других окон", "Ctrl+Shift+P", () => _ = TogglePipForActiveTabAsync(), "picture in picture pip");
        Add(cmd, "▩", "QR-код страницы", "Показать и сохранить PNG", "", OpenQrPopup, "qr code");
        Add(cmd, "▣", "Снимок страницы", "Сохранить всю страницу в PNG", "Ctrl+Shift+S", () => _ = CapturePageScreenshotAsync(), "screenshot page snimok");
        Add(cmd, "⬚", "Снимок области", "Выделить участок страницы", "Ctrl+Shift+4", StartRegionScreenshot, "screenshot area region snimok oblasti");
        Add(cmd, "⎙", "Печать…", "Диалог печати текущей страницы", "Ctrl+P", PrintActivePage, "print pechat");
        Add(cmd, "⎙", "Сохранить в PDF", "Печать страницы в файл", "", () => _ = SavePagePdfAsync(), "pdf print pechat");
        Add(cmd, "⤓", "Сохранить страницу", "Веб-архив одним файлом", "Ctrl+S", () => _ = SavePageMhtmlAsync(), "save page mhtml arhiv");
        Add(cmd, "↻", "Обновить без кэша", "Перезагрузить страницу с сервера", "Ctrl+Shift+R", () => _ = HardReloadActiveTabAsync(), "hard reload obnovit cache kes");
        Add(cmd, "⤢", "Полноэкранный режим", "Скрыть панели и развернуть окно", "F11", ToggleFullscreenMode, "fullscreen polny ekran F11");
        Add(cmd, "+", "Увеличить масштаб", "Страница крупнее", "Ctrl+=", () => ZoomActive(1), "zoom in masshtab");
        Add(cmd, "−", "Уменьшить масштаб", "Страница мельче", "Ctrl+-", () => ZoomActive(-1), "zoom out masshtab");
        Add(cmd, "0", "Сбросить масштаб", "Масштаб 100%", "Ctrl+0", ZoomResetActive, "zoom reset masshtab");

        // ── разделы браузера ──
        Add(cmd, "↺", "История", "Посещённые страницы", "Ctrl+H", () => _ = CreateTabAsync(InternalUrl("history"), activate: true), "history istoriya");
        Add(cmd, "↓", "Загрузки", "Скачанные файлы", "Ctrl+J", () => _ = CreateTabAsync(InternalUrl("downloads"), activate: true), "downloads zagruzki");
        Add(cmd, "★", "Менеджер закладок", "Все закладки", "", () => _ = CreateTabAsync(InternalUrl("bookmarks"), activate: true), "bookmarks zakladki");
        Add(cmd, "⌫", "Очистить данные", "История, кэш, куки", "Ctrl+Shift+Del", () => _ = CreateTabAsync(InternalUrl("clear"), activate: true), "clear data ochistit");
        Add(cmd, "⬡", "Расширения и скрипты", "Пользовательские скрипты", "", () => _ = CreateTabAsync(InternalUrl("extensions"), activate: true), "extensions userscripts rasshireniya");
        Add(cmd, "⚿", "Пароли", "Хранилище паролей", "", () => _ = CreateTabAsync(InternalUrl("passwords"), activate: true), "passwords paroli");
        Add(cmd, "⇄", "Импорт данных", "Из других браузеров", "", () => _ = CreateTabAsync(InternalUrl("import"), activate: true), "import eksport");
        Add(cmd, "⚙", "Настройки ASTRA", "Оформление и поведение", "", () => _ = OpenNewTabSettingsAsync(), "settings nastroyki");

        // ── открытые вкладки ──
        var orderedTabs = new List<BrowserTab>();
        if (_activeTab != null && !_activeTab.IsClosed) orderedTabs.Add(_activeTab);
        foreach (var t in _tabs) if (!t.IsClosed && !ReferenceEquals(t, _activeTab)) orderedTabs.Add(t);
        foreach (var t in orderedTabs.Take(30))
        {
            var captured = t;
            list.Add(new QuickCommandItem
            {
                Group = "Вкладки",
                Glyph = FallbackGlyph(t),
                Title = string.IsNullOrWhiteSpace(t.Title) ? (t.IsNewTab ? "Новая вкладка" : "Без названия") : t.Title!,
                Sub = AddressResolver.DisplayUrl(t.Url),
                Hint = ReferenceEquals(t, _activeTab) ? "текущая" : "вкладка",
                Keywords = "tab vkladka",
                Run = () =>
                {
                    if (captured.IsClosed) return;
                    SetActiveTab(captured, true);
                    try { captured.TabVisual.BringIntoView(); } catch { }
                }
            });
        }

        // ── закладки ──
        try
        {
            foreach (var b in BookmarksStore.All().Where(x => !string.IsNullOrWhiteSpace(x.Url)).Take(40))
            {
                var url = b.Url;
                list.Add(new QuickCommandItem
                {
                    Group = "Закладки",
                    Glyph = "★",
                    Title = string.IsNullOrWhiteSpace(b.Title) ? AddressResolver.DisplayUrl(b.Url) : b.Title,
                    Sub = AddressResolver.DisplayUrl(b.Url),
                    Hint = "закладка",
                    Keywords = "bookmark zakladka",
                    Run = () => _ = CreateTabAsync(url, activate: true)
                });
            }
        }
        catch { }

        // ── история ──
        try
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in HistoryStore.Recent(300))
            {
                if (string.IsNullOrWhiteSpace(h.Url) || !seen.Add(h.Url)) continue;
                var url = h.Url;
                list.Add(new QuickCommandItem
                {
                    Group = "История",
                    Glyph = "↺",
                    Title = string.IsNullOrWhiteSpace(h.Title) ? AddressResolver.DisplayUrl(h.Url) : h.Title,
                    Sub = AddressResolver.DisplayUrl(h.Url),
                    Hint = FormatClosedAgo(h.VisitedAt),
                    Keywords = "history istoriya",
                    Run = () => _ = CreateTabAsync(url, activate: true)
                });
                if (seen.Count >= 40) break;
            }
        }
        catch { }

        _quickCommands = list;
    }

    private static string QuickEngineName(string engine) => engine switch
    {
        "google" => "Google",
        "ddg" => "DuckDuckGo",
        _ => "Яндексе"
    };

    private static string QuickShorten(string text, int max)
    {
        text = (text ?? "").Trim();
        return text.Length <= max ? text : text[..(max - 1)] + "…";
    }

    private void NavigateQuickCommand(string url)
    {
        var t = _activeTab;
        if (t == null || t.IsClosed || !t.CoreReady)
        {
            _ = CreateTabAsync(url, activate: true);
            return;
        }
        NavigateTab(t, url);
        FocusActiveContent();
    }

    private void RenderQuickCommands(string query)
    {
        if (QuickCommandsList == null) return;
        var q = (query ?? "").Trim();
        var terms = q.Length == 0 ? Array.Empty<string>() : q.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);

        var visible = new List<QuickCommandItem>();
        foreach (var group in QuickGroupOrder)
        {
            if (group == "В сети") continue;
            if (q.Length == 0 && group != "Команды" && group != "Вкладки") continue;
            foreach (var it in _quickCommands)
            {
                if (it.Group != group) continue;
                if (terms.Length > 0)
                {
                    var hay = (it.Title + " " + it.Sub + " " + it.Keywords + " " + it.Group + " " + it.Hint).ToLowerInvariant();
                    var ok = true;
                    foreach (var term in terms) if (!hay.Contains(term, StringComparison.Ordinal)) { ok = false; break; }
                    if (!ok) continue;
                }
                visible.Add(it);
                if (visible.Count >= 80) break;
            }
            if (visible.Count >= 80) break;
        }

        // Интернет-переходы для введённого запроса.
        if (q.Length >= 2 && visible.Count < 84)
        {
            if (BangSearch.TryResolve(q, out var bangUrl, out var bangTitle, out var bangQuery))
            {
                var url = bangUrl;
                visible.Add(new QuickCommandItem
                {
                    Group = "В сети",
                    Glyph = "!",
                    Title = "Искать «" + QuickShorten(bangQuery, 36) + "» в " + bangTitle,
                    Sub = QuickShorten(url, 62),
                    Hint = "!bang",
                    Run = () => NavigateQuickCommand(url)
                });
            }
            else
            {
                var direct = AddressResolver.ResolveExternal(q, NewTabUrl());
                if (direct != null)
                {
                    var url = direct;
                    visible.Add(new QuickCommandItem
                    {
                        Group = "В сети",
                        Glyph = "↗",
                        Title = "Открыть «" + QuickShorten(q, 46) + "»",
                        Sub = QuickShorten(url, 62),
                        Hint = "перейти",
                        Run = () => NavigateQuickCommand(url)
                    });
                }
                var searchUrl = SearchEngines.SearchUrl(_settings.Engine, q);
                visible.Add(new QuickCommandItem
                {
                    Group = "В сети",
                    Glyph = "⌕",
                    Title = "Искать «" + QuickShorten(q, 44) + "» в " + QuickEngineName(_settings.Engine),
                    Sub = QuickShorten(q, 62),
                    Hint = "поиск",
                    Run = () => NavigateQuickCommand(searchUrl)
                });
            }
        }

        _quickVisible.Clear();
        _quickVisible.AddRange(visible);
        if (_quickVisible.Count == 0) _quickIndex = -1;
        else _quickIndex = Math.Clamp(_quickIndex < 0 ? 0 : _quickIndex, 0, _quickVisible.Count - 1);

        QuickCommandsList.Children.Clear();
        QuickCommandsEmpty.Visibility = _quickVisible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_quickVisible.Count == 0)
        {
            QuickCommandsEmpty.Text = q.Length == 0 ? "Нет доступных команд" : "Ничего не найдено · попробуйте изменить запрос";
            QuickCommandsHint.Text = "";
            return;
        }

        string lastGroup = "";
        for (var i = 0; i < _quickVisible.Count; i++)
        {
            var it = _quickVisible[i];
            if (it.Group != lastGroup)
            {
                lastGroup = it.Group;
                var header = new TextBlock
                {
                    Text = it.Group.ToUpperInvariant(),
                    FontSize = 9.5,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(9, i == 0 ? 2 : 10, 6, 4)
                };
                header.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                QuickCommandsList.Children.Add(header);
            }

            var row = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(9, 5, 10, 5),
                Margin = new Thickness(0, 1, 0, 1),
                BorderThickness = new Thickness(1),
                BorderBrush = Brushes.Transparent,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Tag = i
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var glyph = new TextBlock
            {
                Text = it.Glyph,
                FontSize = 12.5,
                Width = 20,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            Grid.SetColumn(glyph, 0);
            grid.Children.Add(glyph);

            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock
            {
                Text = it.Title,
                FontSize = 12.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            texts.Children.Add(title);
            if (!string.IsNullOrWhiteSpace(it.Sub))
            {
                var sub = new TextBlock
                {
                    Text = it.Sub,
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

            if (!string.IsNullOrWhiteSpace(it.Hint))
            {
                var hint = new TextBlock
                {
                    Text = it.Hint,
                    FontSize = 10.5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 2, 0)
                };
                hint.SetResourceReference(TextBlock.ForegroundProperty, "FaintBrush");
                Grid.SetColumn(hint, 2);
                grid.Children.Add(hint);
            }

            row.Child = grid;
            var captured = it;
            row.MouseLeftButtonUp += (_, e) => { e.Handled = true; ExecuteQuickCommand(captured); };
            row.MouseEnter += (_, _) =>
            {
                if (row.Tag is int idx && idx != _quickIndex)
                {
                    _quickIndex = idx;
                    UpdateQuickHighlight();
                }
            };
            QuickCommandsList.Children.Add(row);
        }

        UpdateQuickHighlight();
    }

    private void UpdateQuickHighlight()
    {
        if (QuickCommandsList == null) return;
        foreach (var child in QuickCommandsList.Children)
        {
            if (child is not Border row || row.Tag is not int idx) continue;
            if (idx == _quickIndex)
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
        if (QuickCommandsHint != null)
            QuickCommandsHint.Text = _quickVisible.Count == 0 ? "" : $"{_quickIndex + 1} из {_quickVisible.Count}";
    }

    private void MoveQuickCommandsSelection(int delta)
    {
        if (_quickVisible.Count == 0) return;
        _quickIndex = ((_quickIndex + delta) % _quickVisible.Count + _quickVisible.Count) % _quickVisible.Count;
        UpdateQuickHighlight();
        try
        {
            if (_quickIndex >= 0 && _quickIndex < QuickCommandsList.Children.Count &&
                QuickCommandsList.Children[_quickIndex] is FrameworkElement fe)
                fe.BringIntoView();
        }
        catch { }
    }

    private void ExecuteQuickCommand(QuickCommandItem? item)
    {
        if (item?.Run == null) return;
        var run = item.Run;
        QuickCommandsPopup.IsOpen = false;
        try { QuickCommandsBox.Text = ""; } catch { }
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try { run(); }
            catch (Exception ex) { App.Log("QUICK COMMAND: " + ex.Message); }
        }), DispatcherPriority.Input);
    }

    private void QuickCommandsBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (QuickCommandsPopup == null || !QuickCommandsPopup.IsOpen) return;
        _quickIndex = 0;
        RenderQuickCommands(QuickCommandsBox.Text);
    }

    private void QuickCommandsBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            QuickCommandsPopup.IsOpen = false;
            FocusActiveContent();
        }
        else if (e.Key == Key.Down || (e.Key == Key.Tab && (Keyboard.Modifiers & ModifierKeys.Shift) == 0))
        {
            e.Handled = true;
            MoveQuickCommandsSelection(1);
        }
        else if (e.Key == Key.Up || (e.Key == Key.Tab && (Keyboard.Modifiers & ModifierKeys.Shift) != 0))
        {
            e.Handled = true;
            MoveQuickCommandsSelection(-1);
        }
        else if (e.Key == Key.PageDown)
        {
            e.Handled = true;
            MoveQuickCommandsSelection(6);
        }
        else if (e.Key == Key.PageUp)
        {
            e.Handled = true;
            MoveQuickCommandsSelection(-6);
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (_quickIndex >= 0 && _quickIndex < _quickVisible.Count)
                ExecuteQuickCommand(_quickVisible[_quickIndex]);
        }
    }
}
