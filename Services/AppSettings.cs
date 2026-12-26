using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Astra.Services;

public sealed class SearchEngineEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Шаблон адреса поиска с обязательным {query}.</summary>
    public string Template { get; set; } = "";
    /// <summary>Короткое ключевое слово для поиска из адресной строки («gh запрос» или «!gh запрос»).</summary>
    public string Keyword { get; set; } = "";
}

public sealed class AppSettings
{
    /// <summary>Версия схемы settings.json; 2 — единые настройки ASTRA 1.2.4.</summary>
    public int SchemaVersion { get; set; } = 2;
    public string Theme { get; set; } = "dark";
    public string Accent { get; set; } = "#c7a76b";
    /// <summary>Вариант иконки ASTRA (окно, панель задач и знак на новой вкладке): classic, steel, sapphire, aurora, eclipse, iris, pulsar.</summary>
    public string AppIcon { get; set; } = "classic";
    public bool Anim { get; set; } = true;
    /// <summary>Плотность интерфейса: compact, normal, spacious.</summary>
    public string Density { get; set; } = "normal";
    /// <summary>Скрытые кнопки панели инструментов (id: back, forward, reload, home, bookmarks, downloads, translate, shield, quicktabs, menu, ...).</summary>
    public List<string> HiddenToolbarButtons { get; set; } = new();
    /// <summary>Положение вкладок: top (сверху), left (слева), right (справа).</summary>
    public string TabPosition { get; set; } = "";
    /// <summary>Старое поле вертикальных вкладок; синхронизируется с TabPosition.</summary>
    public bool VerticalTabs { get; set; } = false;
    public string Engine { get; set; } = "yandex";
    /// <summary>Пользовательские поисковые системы (менеджер поиска в настройках).</summary>
    public List<SearchEngineEntry> CustomSearchEngines { get; set; } = new();
    // ── новая вкладка ──
    public bool NewTabClock { get; set; } = true;
    public bool NewTabDate { get; set; } = true;
    public bool NewTabSearch { get; set; } = true;
    public bool NewTabTiles { get; set; } = true;
    public bool NewTabEye { get; set; } = true;
    /// <summary>Характер движения ASCII-глаза: smooth, classic, lively, sleepy, focus.</summary>
    public string NewTabEyeMode { get; set; } = "smooth";
    /// <summary>Размер ASCII-глаза на новой вкладке в процентах (70–125).</summary>
    public int NewTabEyeSize { get; set; } = 100;
    /// <summary>Набор символов ASCII-глаза: digits, math, braille, blocks, runes, signs.</summary>
    public string NewTabEyeGlyphSet { get; set; } = "digits";
    /// <summary>Частота слежения глаза за курсором, fps: 60, 45 или 30.</summary>
    public int NewTabEyeFps { get; set; } = 60;
    public bool NewTabSnow { get; set; } = false;
    public bool NewTabAnimations { get; set; } = true;
    // ── снег 1.2.4: общий выключатель — NewTabSnow; снежинки и сугробы настраиваются отдельно ──
    public bool SnowFlakes { get; set; } = true;
    /// <summary>Сугробы (общий выключатель для всех мест).</summary>
    public bool SnowDrifts { get; set; } = true;
    public bool SnowDriftSearch { get; set; } = true;
    public bool SnowDriftTiles { get; set; } = false;
    public bool SnowDriftAddress { get; set; } = false;
    public bool SnowDriftBottom { get; set; } = false;
    public bool SnowErase { get; set; } = true;
    /// <summary>Густота снежинок: low, normal, high.</summary>
    public string SnowDensity { get; set; } = "normal";
    /// <summary>Версия настроек снега: 3 — снег по умолчанию выключен; старые профили один раз получают новые значения.</summary>
    public int SnowVersion { get; set; } = 3;
    // ── боковая панель Firefox-типа ──
    public bool SidebarOpen { get; set; } = false;
    public string SidebarMode { get; set; } = "bookmarks";
    public string SidebarSide { get; set; } = "left";
    public double SidebarWidth { get; set; } = 320;
    // ── режим чтения ──
    public string ReaderTheme { get; set; } = "auto";
    public double ReaderFontSize { get; set; } = 17;
    public int ReaderWidth { get; set; } = 720;
    /// <summary>Старый переключатель панели закладок; нужен только для миграции в BookmarksBarMode.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? BookmarksBarVisible { get; set; }
    /// <summary>Режим панели закладок: newtab (только на новой вкладке), always, never.</summary>
    public string BookmarksBarMode { get; set; } = "newtab";
    /// <summary>Автосон фоновых вкладок через N минут (0 — выключен).</summary>
    public int AutoSleepMinutes { get; set; } = 30;
    /// <summary>Лимитер памяти ASTRA в МБ (0 — выключен).</summary>
    public int MemoryLimitMb { get; set; } = 0;
    /// <summary>Тёмная тема для светлых сайтов.</summary>
    public bool ForceDarkPages { get; set; } = false;
    /// <summary>Тёплый экран — мягкий ночной фильтр для страниц.</summary>
    public bool NightMode { get; set; } = false;
    /// <summary>Карточка-превью вкладки при наведении (заголовок, адрес, группа, статусы).</summary>
    public bool TabPreviews { get; set; } = true;
    /// <summary>Цвет интерфейса под сайт: акцент и панели подстраиваются под meta theme-color.</summary>
    public bool SiteThemeColor { get; set; } = true;
    /// <summary>Дерево вкладок в боковой ленте: ссылки открываются дочерними, ветки сворачиваются и закрываются.</summary>
    public bool TabTree { get; set; } = true;
    /// <summary>Открыта боковая панель «Мой поток» (заметки).</summary>
    public bool NotesOpen { get; set; } = false;
    public List<string> DoNotTranslateSites { get; set; } = new();
    public bool PasswordAutofill { get; set; } = true;
    public bool PasswordSavePrompt { get; set; } = true;
    public bool UserscriptsEnabled { get; set; } = true;
    public bool UserscriptCookies { get; set; } = false;
    public Dictionary<string, double> ZoomLevels { get; set; } = new();
    /// <summary>Активное рабочее пространство.</summary>
    public string ActiveWorkspaceId { get; set; } = "";
    /// <summary>Скорость видео по хосту сайта.</summary>
    public Dictionary<string, double> VideoSpeeds { get; set; } = new();
    /// <summary>Жесты мышью правой кнопкой.</summary>
    public bool MouseGestures { get; set; } = true;
    /// <summary>Скорость чтения вслух (0.5–2.0).</summary>
    public double ReadAloudRate { get; set; } = 1.0;
    /// <summary>Переназначенные горячие клавиши: действие → сочетание (пустая строка — отключено).</summary>
    public Dictionary<string, string> Shortcuts { get; set; } = new();
    /// <summary>Переопределения разрешений сайтов: ключ "host|kind" → "allow" | "block".</summary>
    public Dictionary<string, string> SitePermissions { get; set; } = new();
    /// <summary>Firefox-подобный режим «только HTTPS»: http-переходы поднимаются до https (localhost исключён).</summary>
    public bool HttpsOnly { get; set; } = false;
    /// <summary>Сигналы конфиденциальности Global Privacy Control (Sec-GPC) и Do Not Track (DNT).</summary>
    public bool PrivacySignals { get; set; } = true;
    /// <summary>Helium-подобное скрытие баннеров cookie и согласий на сайтах.</summary>
    public bool CookieBannerHiding { get; set; } = true;
    /// <summary>Блокировка фоновых ping-маяков: атрибут ping у ссылок и navigator.sendBeacon.</summary>
    public bool BlockPings { get; set; } = false;
    /// <summary>Opera GX-подобный лимитер скорости сети в КБ/с (0 — выключен).</summary>
    public int NetworkLimitKbps { get; set; } = 0;
    /// <summary>Режим энергосбережения: уменьшает анимации на страницах и живой слой новой вкладки.</summary>
    public bool BatterySaver { get; set; } = false;
    /// <summary>Chrome-подобное «Выключить звук на сайте»: список хостов, звук которых всегда выключен.</summary>
    public List<string> MutedSites { get; set; } = new();
    /// <summary>Очищать выбранные данные при закрытии браузера.</summary>
    public bool ClearOnExit { get; set; } = false;
    /// <summary>Очистка при выходе: cookies и данные сайтов.</summary>
    public bool ClearOnExitSiteData { get; set; } = true;
    /// <summary>Очистка при выходе: кэш и CacheStorage.</summary>
    public bool ClearOnExitCache { get; set; } = true;
    /// <summary>Очистка при выходе: история просмотров.</summary>
    public bool ClearOnExitHistory { get; set; } = false;
    /// <summary>Неизвестные ключи settings.json сохраняются как есть (прямая совместимость профилей).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class SessionState
{
    public List<string> Urls { get; set; } = new();
    public int ActiveIndex { get; set; }
    /// <summary>Сколько первых вкладок сессии были закреплены.</summary>
    public int PinnedCount { get; set; }
    /// <summary>Группы вкладок (острова) активного пространства. Необязательно — старые session.json читаются как есть.</summary>
    public List<TabGroupState>? Groups { get; set; }
    /// <summary>Параллельно Urls: id группы вкладки или пустая строка. Старые файлы могут не содержать поле.</summary>
    public List<string>? TabGroupIds { get; set; }
    /// <summary>Параллельно Urls: индекс родительской вкладки в дереве (-1 — корень).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<int>? TabParents { get; set; }
    /// <summary>Параллельно Urls: ветка вкладки свёрнута в дереве.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<bool>? TabCollapsed { get; set; }
}

/// <summary>Группа вкладок («остров»).</summary>
public sealed class TabGroupState
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Группа";
    public string Color { get; set; } = "#7f97b3";
    public bool Collapsed { get; set; }
}

public sealed class HistoryEntry
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public long VisitedAt { get; set; }
}

public sealed class BookmarkEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public long AddedAt { get; set; }
}

/// <summary>Страница, отложенная в «Список для чтения».</summary>
public sealed class ReadingItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public long AddedAt { get; set; }
    /// <summary>0 — ещё не прочитано; иначе время, когда открыли из списка.</summary>
    public long ReadAt { get; set; }
}

/// <summary>Рабочее пространство: именованный набор вкладок.</summary>
public sealed class WorkspaceEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Пространство";
    /// <summary>Идентификатор изолированного профиля-контейнера пространства (пусто — общий профиль).</summary>
    public string ContainerId { get; set; } = "";
    public List<string> Urls { get; set; } = new();
    public int ActiveIndex { get; set; }
    public int PinnedCount { get; set; }
    public List<TabGroupState>? Groups { get; set; }
    public List<string>? TabGroupIds { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<int>? TabParents { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<bool>? TabCollapsed { get; set; }
    public long CreatedAt { get; set; }
}

/// <summary>
/// Правила и безопасная нормализация групп вкладок: единый список приглушённых цветов,
/// лимит групп, проверка имён/цветов и согласованности параллельного списка id.
/// </summary>
public static class TabGroupDefaults
{
    public const int MaxGroups = 8;
    public const int MaxNameLength = 24;
    public const string DefaultColor = "#7f97b3";

    public static readonly string[] ColorKeys =
    {
        "#7f97b3", "#6f9b9b", "#93a891", "#c7a76b", "#c58f72",
        "#b3838b", "#9189b0", "#a29c66", "#96718f", "#8b8579"
    };

    public static readonly string[] ColorNames =
    {
        "Сталь", "Волна", "Шалфей", "Латунь", "Терракота",
        "Роза", "Лаванда", "Олива", "Слива", "Графит"
    };

    private static readonly Regex HexRegex = new("^#[0-9a-f]{6}$", RegexOptions.Compiled);

    public static string NormalizeColor(string? color)
    {
        var c = (color ?? "").Trim().ToLowerInvariant();
        return ColorKeys.Contains(c) ? c : DefaultColor;
    }

    public static string ColorName(string? color)
    {
        var c = NormalizeColor(color);
        var i = Array.IndexOf(ColorKeys, c);
        return i >= 0 ? ColorNames[i] : ColorNames[0];
    }

    /// <summary>
    /// Приводит группы и параллельный список id к согласованному виду:
    /// закреплённые вкладки не группируются, id без группы и пустые группы отбрасываются.
    /// </summary>
    public static (List<TabGroupState> Groups, List<string> TabGroupIds) Sanitize(
        List<TabGroupState>? rawGroups, List<string>? rawIds, int urlCount, int pinnedCount)
    {
        urlCount = Math.Clamp(urlCount, 0, 30);
        pinnedCount = Math.Clamp(pinnedCount, 0, urlCount);

        var groups = new List<TabGroupState>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (rawGroups != null)
        {
            foreach (var g in rawGroups)
            {
                if (g == null || groups.Count >= MaxGroups) continue;
                var id = (g.Id ?? "").Trim();
                if (id.Length == 0 || id.Length > 64 || !seen.Add(id)) continue;
                var name = Regex.Replace((g.Name ?? "").Trim(), @"\s+", " ");
                if (name.Length == 0) name = "Группа";
                if (name.Length > MaxNameLength) name = name[..MaxNameLength].TrimEnd();
                groups.Add(new TabGroupState
                {
                    Id = id,
                    Name = name,
                    Color = NormalizeColor(g.Color),
                    Collapsed = g.Collapsed
                });
            }
        }

        var valid = new HashSet<string>(groups.Select(g => g.Id), StringComparer.Ordinal);
        var ids = new List<string>(urlCount);
        for (var i = 0; i < urlCount; i++)
        {
            var id = i < pinnedCount || rawIds == null || i >= rawIds.Count ? "" : (rawIds[i] ?? "").Trim();
            if (id.Length == 0 || !valid.Contains(id)) id = "";
            ids.Add(id);
        }

        var used = new HashSet<string>(ids.Where(x => x.Length > 0), StringComparer.Ordinal);
        groups = groups.Where(g => used.Contains(g.Id)).ToList();
        return (groups, ids);
    }
}

/// <summary>Закрытая вкладка для списка «Недавно закрытые» (переживает перезапуск браузера).</summary>
public sealed class ClosedTabState
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public long ClosedAt { get; set; }
}

/// <summary>
/// Настройки ASTRA хранятся в %APPDATA%\ASTRA, в портативном профиле ASTRA-Data рядом с exe
/// (маркер portable.flag) или в каталоге из ASTRA_DATA_DIR для изолированных тестов.
/// При первом запуске допускается однократный перенос темы/акцента/анимаций из старого профиля (только чтение).
/// </summary>
public static class SettingsStore
{
    private static readonly string? PortableDataDir = ResolvePortableDataDir();
    public static string DataDir { get; } = ResolveDataDir();

    /// <summary>Портативный профиль: данные лежат рядом с ASTRA.exe в папке ASTRA-Data (маркер portable.flag).</summary>
    public static bool IsPortable =>
        PortableDataDir != null && string.Equals(DataDir, PortableDataDir, StringComparison.OrdinalIgnoreCase);

    private static string? ResolvePortableDataDir()
    {
        try
        {
            var env = Environment.GetEnvironmentVariable("ASTRA_PORTABLE");
            if (string.Equals(env, "0", StringComparison.OrdinalIgnoreCase)) return null;
            var enabled = env == "1" ||
                File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag"));
            if (!enabled) return null;
            var dir = Path.Combine(AppContext.BaseDirectory, "ASTRA-Data");
            Directory.CreateDirectory(dir);
            // Установленная в Program Files копия может быть только для чтения — тогда честно
            // откатываемся в %APPDATA%, чтобы браузер всё равно запустился.
            var probe = Path.Combine(dir, ".write-test-" + Environment.ProcessId);
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return dir;
        }
        catch
        {
            return null;
        }
    }

    private static string ResolveDataDir()
    {
        var over = Environment.GetEnvironmentVariable("ASTRA_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(over)) return over;
        if (PortableDataDir != null) return PortableDataDir;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ASTRA");
    }

    public static string SettingsPath => Path.Combine(DataDir, "settings.json");
    public static string SessionPath => Path.Combine(DataDir, "session.json");
    public static string WebViewDataDir => Path.Combine(DataDir, "WebView2");
    public static string TempDir => Path.Combine(DataDir, "tmp");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static AppSettings Load()
    {
        Directory.CreateDirectory(DataDir);
        // Основной файл, затем .bak (если основной повреждён или отсутствует после сбоя записи).
        foreach (var candidate in new[] { SettingsPath, SettingsPath + ".bak" })
        {
            var text = AtomicFile.ReadAllTextOrNull(candidate);
            if (text == null) continue;
            try
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(text, JsonOpts);
                if (loaded == null) continue;
                // Старые настройки хранили только bool BookmarksBarVisible:
                // true → «всегда», false/нет → «только на новой вкладке».
                var hasMode = false;
                var hasSchema = false;
                var hasTabPosition = false;
                var hasSnowVersion = false;
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in doc.RootElement.EnumerateObject())
                        {
                            if (string.Equals(prop.Name, "BookmarksBarMode", StringComparison.OrdinalIgnoreCase)) hasMode = true;
                            else if (string.Equals(prop.Name, "SchemaVersion", StringComparison.OrdinalIgnoreCase)) hasSchema = true;
                            else if (string.Equals(prop.Name, "TabPosition", StringComparison.OrdinalIgnoreCase)) hasTabPosition = true;
                            else if (string.Equals(prop.Name, "SnowVersion", StringComparison.OrdinalIgnoreCase)) hasSnowVersion = true;
                        }
                    }
                }
                catch { }
                if (!hasMode)
                    loaded.BookmarksBarMode = loaded.BookmarksBarVisible == true ? "always" : "newtab";
                // Миграция 1.2.3 → 1.2.4: старый bool verticalTabs становится положением вкладок left.
                if (!hasTabPosition && string.IsNullOrWhiteSpace(loaded.TabPosition))
                    loaded.TabPosition = loaded.VerticalTabs ? "left" : "top";
                // Снег 1.2.4: у старых профилей ключи SnowDrifts/SnowPlow/SnowIntensity относились
                // к другой реализации; новые поля получают значения по умолчанию (сугроб — только на поиске).
                var snowMigrated = false;
                if (!hasSnowVersion || loaded.SnowVersion < 2)
                {
                    loaded.SnowVersion = 2;
                    loaded.SnowFlakes = true;
                    loaded.SnowDrifts = true;
                    loaded.SnowDriftSearch = true;
                    loaded.SnowDriftTiles = false;
                    loaded.SnowDriftAddress = false;
                    loaded.SnowDriftBottom = false;
                    loaded.SnowErase = true;
                    loaded.SnowDensity = "normal";
                    snowMigrated = true;
                }
                // Снег 1.2.6: по умолчанию выключен. Старые профили один раз выключают его при обновлении;
                // если пользователь включит снег вручную, SnowVersion=3 сохранится и выбор не сбросится.
                if (!hasSnowVersion || loaded.SnowVersion < 3)
                {
                    loaded.SnowVersion = 3;
                    loaded.NewTabSnow = false;
                    snowMigrated = true;
                }
                loaded.BookmarksBarVisible = null;
                var rawAccent = (loaded.Accent ?? "").Trim().ToLowerInvariant();
                var sanitized = Sanitize(loaded);
                // Если акцент пришёл из старой палитры (или был битым), либо файл восстановлен
                // из резервной копии, либо это миграция старой схемы — сохраняем нормализованный вариант.
                if (candidate != SettingsPath)
                    AtomicFile.WriteAllText(SettingsPath, text, updateBackup: false);
                if (sanitized.Accent != rawAccent || candidate != SettingsPath || !hasSchema || !hasMode || !hasTabPosition || snowMigrated)
                    Save(sanitized);
                return sanitized;
            }
            catch
            {
                // пробуем следующий кандидат; повреждённый файл уйдёт в .corrupt ниже
            }
        }
        if (File.Exists(SettingsPath)) AtomicFile.Quarantine(SettingsPath);

        var migrated = TryMigrateLegacy();
        var settings = migrated ?? new AppSettings();
        settings = Sanitize(settings);
        Save(settings);
        return settings;
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            AtomicFile.WriteAllText(SettingsPath, JsonSerializer.Serialize(Sanitize(settings), JsonOpts));
        }
        catch
        {
            // запись настроек не должна ронять браузер
        }
    }

    public static SessionState? LoadSession()
    {
        try
        {
            if (!File.Exists(SessionPath) && !File.Exists(SessionPath + ".bak")) return null;
            var s = AtomicFile.ReadJson(SessionPath, text => JsonSerializer.Deserialize<SessionState>(text, JsonOpts));
            if (s?.Urls == null) return null;
            s.Urls = s.Urls.Where(u => !string.IsNullOrWhiteSpace(u)).Take(30).ToList();
            if (s.Urls.Count == 0) return null;
            s.ActiveIndex = Math.Clamp(s.ActiveIndex, 0, s.Urls.Count - 1);
            s.PinnedCount = Math.Clamp(s.PinnedCount, 0, s.Urls.Count);
            var (groups, groupIds) = TabGroupDefaults.Sanitize(s.Groups, s.TabGroupIds, s.Urls.Count, s.PinnedCount);
            s.Groups = groups.Count > 0 ? groups : null;
            s.TabGroupIds = groupIds.Any(x => x.Length > 0) ? groupIds : null;
            return s;
        }
        catch
        {
            return null;
        }
    }

    public static void SaveSession(SessionState session)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            AtomicFile.WriteAllText(SessionPath, JsonSerializer.Serialize(session, JsonOpts));
        }
        catch
        {
            // ignore
        }
    }

    // Прежняя неоновая палитра (голубой/графит/янтарь/аметист) → спокойная тёплая:
    // латунь / кость / терракота / шалфей. Старые профили мягко переезжают при загрузке.
    private static readonly (string Old, string New)[] LegacyAccents =
    {
        ("#4fd1ff", "#c7a76b"),
        ("#e7e9ec", "#ded6c6"),
        ("#ffb86b", "#c58f72"),
        ("#b9a2ff", "#93a891"),
    };

    public static string NormalizeEyeMode(string? mode)
    {
        var m = (mode ?? "").Trim().ToLowerInvariant();
        if (m is "old" or "legacy") return "classic";
        return m is "classic" or "lively" or "sleepy" or "focus" ? m : "smooth";
    }

    public static string NormalizeEyeGlyphSet(string? id)
    {
        var v = (id ?? "").Trim().ToLowerInvariant();
        return v is "math" or "braille" or "blocks" or "runes" or "signs" ? v : "digits";
    }

    public static int NormalizeEyeFps(int fps) => fps is 45 or 30 ? fps : 60;

    public static string NormalizeAppIcon(string? id)
    {
        var v = (id ?? "").Trim().ToLowerInvariant();
        return v is "steel" or "sapphire" or "aurora" or "eclipse" or "iris" or "pulsar" ? v : "classic";
    }

    public static int NormalizeEyeSize(int value)
    {
        if (value <= 0) return 100;
        return Math.Clamp(value, 70, 125);
    }

    public static string NormalizeAccent(string? value)
    {
        var a = (value ?? "").Trim().ToLowerInvariant();
        if (!Regex.IsMatch(a, "^#[0-9a-f]{6}$")) return "#c7a76b";
        foreach (var (oldHex, newHex) in LegacyAccents)
            if (a == oldHex) return newHex;
        return a;
    }

    public static AppSettings Sanitize(AppSettings s)
    {
        s.SchemaVersion = 2;
        s.Theme = s.Theme is "light" or "amoled" or "dark" ? s.Theme : "dark";
        s.Accent = NormalizeAccent(s.Accent);
        s.AppIcon = NormalizeAppIcon(s.AppIcon);
        // Анимации новой вкладки — тот же переключатель, что и «Плавные переходы» (единый anim).
        s.NewTabAnimations = s.Anim;
        s.Density = s.Density is "compact" or "spacious" ? s.Density : "normal";
        s.TabPosition = s.TabPosition is "left" or "right" or "top" ? s.TabPosition : (s.VerticalTabs ? "left" : "top");
        s.VerticalTabs = s.TabPosition != "top";
        s.HiddenToolbarButtons ??= new List<string>();
        var allowedButtons = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "back", "forward", "reload", "home", "bookmarks", "downloads", "translate", "shield",
            "quicktabs", "menu", "reader", "reading", "notes", "split", "screenshot", "theme"
        };
        s.HiddenToolbarButtons = s.HiddenToolbarButtons
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim().ToLowerInvariant())
            .Where(allowedButtons.Contains)
            .Distinct()
            .ToList();
        // Пользовательские поисковые системы: чистим id/шаблоны/ключи, не даём дублей.
        s.CustomSearchEngines ??= new List<SearchEngineEntry>();
        var cleanEngines = new List<SearchEngineEntry>();
        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "yandex", "google", "ddg" };
        var usedKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "yandex", "ya", "google", "g", "ddg", "duckduckgo" };
        foreach (var raw in s.CustomSearchEngines)
        {
            if (raw == null || cleanEngines.Count >= 24) continue;
            var name = Regex.Replace((raw.Name ?? "").Trim(), @"\s+", " ");
            if (name.Length == 0) continue;
            if (name.Length > 32) name = name[..32].TrimEnd();
            var template = (raw.Template ?? "").Trim();
            if (template.Length == 0 || template.Length > 512) continue;
            if (!template.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                !template.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) continue;
            if (!template.Contains("{query}", StringComparison.OrdinalIgnoreCase))
                template += (template.Contains('?') ? "&" : "?") + "q={query}";
            var id = Regex.Replace((raw.Id ?? "").Trim().ToLowerInvariant(), @"[^a-z0-9_-]", "-").Trim('-');
            if (id.Length == 0 || id.Length > 24 || !usedIds.Add(id))
            {
                id = "custom-" + Guid.NewGuid().ToString("N")[..8];
                usedIds.Add(id);
            }
            var keyword = Regex.Replace((raw.Keyword ?? "").Trim().ToLowerInvariant(), @"[^a-z0-9а-яё_-]", "");
            if (keyword.Length > 20) keyword = keyword[..20];
            if (keyword.Length > 0 && !usedKeywords.Add(keyword))
            {
                keyword = "";
            }
            cleanEngines.Add(new SearchEngineEntry { Id = id, Name = name, Template = template, Keyword = keyword });
        }
        s.CustomSearchEngines = cleanEngines;
        s.Engine = NormalizeEngine(s.Engine, cleanEngines);
        s.NewTabClock = s.NewTabClock;
        s.NewTabEyeMode = NormalizeEyeMode(s.NewTabEyeMode);
        s.NewTabEyeSize = NormalizeEyeSize(s.NewTabEyeSize);
        s.NewTabEyeGlyphSet = NormalizeEyeGlyphSet(s.NewTabEyeGlyphSet);
        s.NewTabEyeFps = NormalizeEyeFps(s.NewTabEyeFps);
        s.SnowDensity = s.SnowDensity is "low" or "high" ? s.SnowDensity : "normal";
        s.SnowVersion = 3;
        s.SidebarMode = s.SidebarMode is "history" or "reading" ? s.SidebarMode : "bookmarks";
        s.SidebarSide = s.SidebarSide == "right" ? "right" : "left";
        s.SidebarWidth = double.IsFinite(s.SidebarWidth) ? Math.Clamp(Math.Round(s.SidebarWidth), 220, 560) : 320;
        s.ReaderTheme = s.ReaderTheme is "light" or "dark" ? s.ReaderTheme : "auto";
        s.ReaderFontSize = double.IsFinite(s.ReaderFontSize) ? Math.Clamp(Math.Round(s.ReaderFontSize, 1), 14, 26) : 17;
        s.ReaderWidth = Math.Clamp(s.ReaderWidth <= 0 ? 720 : s.ReaderWidth, 520, 1100);
        s.BookmarksBarMode = s.BookmarksBarMode is "always" or "never" ? s.BookmarksBarMode : "newtab";
        s.BookmarksBarVisible = null;
        s.DoNotTranslateSites ??= new List<string>();
        s.DoNotTranslateSites = s.DoNotTranslateSites
            .Where(h => !string.IsNullOrWhiteSpace(h))
            .Select(h => h.Trim().ToLowerInvariant())
            .Distinct()
            .Take(500)
            .ToList();
        s.ZoomLevels ??= new Dictionary<string, double>();
        var z = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in s.ZoomLevels)
        {
            if (string.IsNullOrWhiteSpace(kv.Key) || double.IsNaN(kv.Value) || double.IsInfinity(kv.Value)) continue;
            var v = Math.Clamp(kv.Value, 0.25, 5.0);
            if (z.Count < 300) z[kv.Key.Trim().ToLowerInvariant()] = Math.Round(v, 3);
        }
        s.ZoomLevels = z;
        s.ActiveWorkspaceId = (s.ActiveWorkspaceId ?? "").Trim();
        if (s.ActiveWorkspaceId.Length > 64) s.ActiveWorkspaceId = s.ActiveWorkspaceId[..64];
        s.VideoSpeeds ??= new Dictionary<string, double>();
        var speeds = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in s.VideoSpeeds)
        {
            var key = (kv.Key ?? "").Trim().ToLowerInvariant();
            if (key.Length == 0 || double.IsNaN(kv.Value) || double.IsInfinity(kv.Value)) continue;
            var v = Math.Clamp(kv.Value, 0.25, 4.0);
            if (Math.Abs(v - 1.0) < 0.005) continue;
            if (speeds.Count < 300) speeds[key] = Math.Round(v, 2);
        }
        s.VideoSpeeds = speeds;
        s.ReadAloudRate = double.IsFinite(s.ReadAloudRate) ? Math.Clamp(Math.Round(s.ReadAloudRate, 2), 0.5, 2.0) : 1.0;
        s.Shortcuts = ShortcutCatalog.SanitizeOverrides(s.Shortcuts);
        s.SitePermissions ??= new Dictionary<string, string>();
        var perms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in s.SitePermissions)
        {
            var key = (kv.Key ?? "").Trim().ToLowerInvariant();
            var val = (kv.Value ?? "").Trim().ToLowerInvariant();
            if (key.Length == 0 || key.Length > 160) continue;
            if (val != "allow" && val != "block") continue;
            if (perms.Count >= 500) break;
            perms[key] = val;
        }
        s.SitePermissions = perms;
        if (s.AutoSleepMinutes < 0) s.AutoSleepMinutes = 0;
        if (s.AutoSleepMinutes > 720) s.AutoSleepMinutes = 720;
        if (s.MemoryLimitMb < 0) s.MemoryLimitMb = 0;
        if (s.MemoryLimitMb > 131072) s.MemoryLimitMb = 131072;
        if (s.NetworkLimitKbps < 0) s.NetworkLimitKbps = 0;
        if (s.NetworkLimitKbps > 102400) s.NetworkLimitKbps = 102400;
        s.MutedSites ??= new List<string>();
        s.MutedSites = s.MutedSites
            .Where(h => !string.IsNullOrWhiteSpace(h))
            .Select(h => h.Trim().ToLowerInvariant())
            .Where(h => h.Length <= 255)
            .Distinct()
            .Take(500)
            .ToList();
        return s;
    }

    /// <summary>Сброс выбранного раздела настроек к значениям по умолчанию (полный сброс — scope = all).</summary>
    public static void ResetSection(AppSettings s, string scope)
    {
        var d = Sanitize(new AppSettings());
        switch ((scope ?? "").Trim().ToLowerInvariant())
        {
            case "appearance":
                s.Theme = d.Theme; s.Accent = d.Accent; s.AppIcon = d.AppIcon; s.Density = d.Density;
                s.NightMode = d.NightMode; s.ForceDarkPages = d.ForceDarkPages;
                break;
            case "toolbar":
                s.TabPosition = d.TabPosition; s.VerticalTabs = d.VerticalTabs; s.HiddenToolbarButtons = new();
                s.TabPreviews = d.TabPreviews; s.SiteThemeColor = d.SiteThemeColor; s.TabTree = d.TabTree; s.BookmarksBarMode = d.BookmarksBarMode;
                s.AutoSleepMinutes = d.AutoSleepMinutes; s.MemoryLimitMb = d.MemoryLimitMb;
                break;
            case "search":
                s.Engine = d.Engine; s.CustomSearchEngines = new();
                break;
            case "privacy":
                s.HttpsOnly = d.HttpsOnly; s.PrivacySignals = d.PrivacySignals; s.CookieBannerHiding = d.CookieBannerHiding;
                s.BlockPings = d.BlockPings; s.NetworkLimitKbps = d.NetworkLimitKbps; s.BatterySaver = d.BatterySaver;
                break;
            case "cleardata":
                s.ClearOnExit = d.ClearOnExit; s.ClearOnExitSiteData = d.ClearOnExitSiteData;
                s.ClearOnExitCache = d.ClearOnExitCache; s.ClearOnExitHistory = d.ClearOnExitHistory;
                break;
            case "newtab":
                s.NewTabClock = d.NewTabClock; s.NewTabDate = d.NewTabDate; s.NewTabSearch = d.NewTabSearch;
                s.NewTabTiles = d.NewTabTiles; s.NewTabEye = d.NewTabEye; s.NewTabEyeMode = d.NewTabEyeMode; s.NewTabEyeSize = d.NewTabEyeSize;
                s.NewTabEyeGlyphSet = d.NewTabEyeGlyphSet; s.NewTabEyeFps = d.NewTabEyeFps;
                s.NewTabSnow = d.NewTabSnow;
                s.NewTabAnimations = d.NewTabAnimations; s.Anim = d.Anim;
                s.SnowFlakes = d.SnowFlakes; s.SnowDrifts = d.SnowDrifts;
                s.SnowDriftSearch = d.SnowDriftSearch; s.SnowDriftTiles = d.SnowDriftTiles;
                s.SnowDriftAddress = d.SnowDriftAddress; s.SnowDriftBottom = d.SnowDriftBottom;
                s.SnowErase = d.SnowErase; s.SnowDensity = d.SnowDensity;
                break;
            case "advanced":
                s.SidebarOpen = d.SidebarOpen; s.SidebarMode = d.SidebarMode; s.SidebarSide = d.SidebarSide;
                s.SidebarWidth = d.SidebarWidth; s.ReaderTheme = d.ReaderTheme; s.ReaderFontSize = d.ReaderFontSize;
                s.ReaderWidth = d.ReaderWidth;
                break;
            case "shortcuts":
                s.Shortcuts = new();
                break;
            case "all":
                var ws = s.ActiveWorkspaceId;
                var extra = s.Extra;
                var zoom = s.ZoomLevels;
                var speeds = s.VideoSpeeds;
                var perms = s.SitePermissions;
                var muted = s.MutedSites;
                var dnt = s.DoNotTranslateSites;
                var userScripts = s.UserscriptsEnabled;
                var gestures = s.MouseGestures;
                var readAloud = s.ReadAloudRate;
                s.Theme = d.Theme; s.Accent = d.Accent; s.AppIcon = d.AppIcon; s.Anim = d.Anim; s.Engine = d.Engine; s.Density = d.Density;
                s.HiddenToolbarButtons = new(); s.CustomSearchEngines = new(); s.TabPosition = d.TabPosition; s.VerticalTabs = false;
                s.NewTabClock = true; s.NewTabDate = true; s.NewTabSearch = true; s.NewTabTiles = true; s.NewTabEye = true;
                s.NewTabEyeMode = d.NewTabEyeMode; s.NewTabEyeSize = d.NewTabEyeSize; s.NewTabEyeGlyphSet = d.NewTabEyeGlyphSet;
                s.NewTabEyeFps = d.NewTabEyeFps;
                s.NewTabSnow = false; s.NewTabAnimations = true;
                s.SnowFlakes = true; s.SnowDrifts = true; s.SnowDriftSearch = true; s.SnowDriftTiles = false;
                s.SnowDriftAddress = false; s.SnowDriftBottom = false; s.SnowErase = true; s.SnowDensity = "normal";
                s.SidebarOpen = false; s.SidebarMode = "bookmarks"; s.SidebarSide = "left"; s.SidebarWidth = 320;
                s.ReaderTheme = "auto"; s.ReaderFontSize = 17; s.ReaderWidth = 720;
                s.BookmarksBarMode = d.BookmarksBarMode; s.AutoSleepMinutes = d.AutoSleepMinutes; s.MemoryLimitMb = d.MemoryLimitMb;
                s.ForceDarkPages = false; s.NightMode = false; s.TabPreviews = true; s.SiteThemeColor = true; s.TabTree = true;
                s.HttpsOnly = false; s.PrivacySignals = true; s.CookieBannerHiding = true; s.BlockPings = false; s.BatterySaver = false;
                s.NetworkLimitKbps = 0; s.ClearOnExit = false; s.ClearOnExitSiteData = true; s.ClearOnExitCache = true; s.ClearOnExitHistory = false;
                s.ActiveWorkspaceId = ws; s.Extra = extra; s.ZoomLevels = zoom; s.VideoSpeeds = speeds; s.SitePermissions = perms;
                s.MutedSites = muted; s.DoNotTranslateSites = dnt; s.UserscriptsEnabled = userScripts; s.MouseGestures = gestures; s.ReadAloudRate = readAloud;
                s.Shortcuts = new();
                break;
        }
    }

    public static string NormalizeEngine(string? engine, IReadOnlyList<SearchEngineEntry>? custom)
    {
        var id = (engine ?? "").Trim().ToLowerInvariant();
        if (id is "yandex" or "google" or "ddg") return id;
        if (custom != null && custom.Any(e => e != null && string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)))
            return id;
        return "yandex";
    }

    private static AppSettings? TryMigrateLegacy()
    {
        try
        {
            var oldPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Orvyn", "store.json");
            if (!File.Exists(oldPath)) return null;

            using var doc = JsonDocument.Parse(File.ReadAllText(oldPath));
            if (!doc.RootElement.TryGetProperty("settings", out var st) || st.ValueKind != JsonValueKind.Object)
                return null;

            var result = new AppSettings();
            if (st.TryGetProperty("theme", out var theme) && theme.ValueKind == JsonValueKind.String)
            {
                var t = theme.GetString();
                result.Theme = t is "light" or "amoled" or "dark" ? t : "dark";
            }
            if (st.TryGetProperty("accent", out var accent) && accent.ValueKind == JsonValueKind.String)
            {
                var a = accent.GetString() ?? "";
                if (Regex.IsMatch(a, "^#[0-9a-fA-F]{6}$")) result.Accent = a.ToLowerInvariant();
            }
            if (st.TryGetProperty("anim", out var anim) &&
                (anim.ValueKind == JsonValueKind.True || anim.ValueKind == JsonValueKind.False))
            {
                result.Anim = anim.GetBoolean();
            }
            if (st.TryGetProperty("search_engine", out var eng) && eng.ValueKind == JsonValueKind.String)
            {
                var e = (eng.GetString() ?? "").ToLowerInvariant();
                result.Engine = e switch
                {
                    "google" => "google",
                    "duckduckgo" or "ddg" => "ddg",
                    "yandex" or "ya" => "yandex",
                    _ => result.Engine
                };
            }
            return result;
        }
        catch
        {
            return null;
        }
    }
}

public static class HistoryStore
{
    private static readonly object Sync = new();
    private static List<HistoryEntry> _items = null!;
    private static bool _sealed;
    private static string FilePath => Path.Combine(SettingsStore.DataDir, "history.json");
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = false };

    private static void EnsureLoaded()
    {
        if (_items != null) return;
        try
        {
            _items = AtomicFile.ReadJson(FilePath, text => JsonSerializer.Deserialize<List<HistoryEntry>>(text)) ?? new();
        }
        catch { _items = new(); }
    }

    public static void Add(string url, string title)
    {
        if (string.IsNullOrWhiteSpace(url) || !(url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))) return;
        lock (Sync)
        {
            if (_sealed) return;
            EnsureLoaded();
            // SPA-переходы не плодим: обновляем время у последней записи с тем же адресом
            var last = _items.Count > 0 ? _items[^1] : null;
            if (last != null && string.Equals(last.Url, url, StringComparison.OrdinalIgnoreCase))
            {
                last.VisitedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (!string.IsNullOrWhiteSpace(title)) last.Title = title;
            }
            else
            {
                _items.Add(new HistoryEntry
                {
                    Url = url,
                    Title = string.IsNullOrWhiteSpace(title) ? HostOf(url) : title.Trim(),
                    VisitedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                });
            }
            if (_items.Count > 10000) _items.RemoveRange(0, _items.Count - 10000);
            SaveLocked();
        }
    }

    /// <summary>Пакетное добавление (импорт/синхронизация). Возвращает (добавлено, пропущено).</summary>
    public static (int added, int skipped) AddMany(IEnumerable<HistoryEntry> entries)
    {
        int added = 0, skipped = 0;
        lock (Sync)
        {
            if (_sealed) return (0, 0);
            EnsureLoaded();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var byUrl = new Dictionary<string, HistoryEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in _items)
            {
                if (!byUrl.TryGetValue(e.Url, out var cur) || e.VisitedAt > cur.VisitedAt) byUrl[e.Url] = e;
            }
            var seen = new HashSet<string>(byUrl.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (var raw in entries)
            {
                if (raw == null) continue;
                var url = (raw.Url ?? "").Trim();
                if (!(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) { skipped++; continue; }
                var ts = raw.VisitedAt;
                if (ts <= 0 || ts > now + 86400000L) ts = now;
                if (ts < 946684800000L) ts = now; // до 2000 года — явно битая метка
                var title = string.IsNullOrWhiteSpace(raw.Title) ? HostOf(url) : raw.Title.Trim();
                if (seen.Contains(url))
                {
                    var existing = byUrl[url];
                    if (ts > existing.VisitedAt) { existing.VisitedAt = ts; if (!string.IsNullOrWhiteSpace(raw.Title)) existing.Title = title; }
                    skipped++;
                    continue;
                }
                var entry = new HistoryEntry { Url = url, Title = title, VisitedAt = ts };
                byUrl[url] = entry;
                seen.Add(url);
                added++;
            }
            if (added > 0)
            {
                _items = byUrl.Values.OrderBy(x => x.VisitedAt).ToList();
                if (_items.Count > 10000) _items.RemoveRange(0, _items.Count - 10000);
                SaveLocked();
            }
        }
        return (added, skipped);
    }

    public static void UpdateTitle(string url, string title)
    {
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(title)) return;
        lock (Sync)
        {
            if (_sealed) return;
            EnsureLoaded();
            var e = _items.LastOrDefault(x => string.Equals(x.Url, url, StringComparison.OrdinalIgnoreCase));
            if (e == null || e.Title == title) return;
            e.Title = title.Trim();
            SaveLocked();
        }
    }

    public static List<HistoryEntry> Recent(int limit = 200)
    {
        lock (Sync)
        {
            EnsureLoaded();
            return _items.AsEnumerable().Reverse().Take(limit).ToList();
        }
    }

    public static int Count
    {
        get
        {
            lock (Sync)
            {
                EnsureLoaded();
                return _items.Count;
            }
        }
    }

    public static void Clear()
    {
        lock (Sync)
        {
            EnsureLoaded();
            _items.Clear();
            SaveLocked();
        }
    }

    /// <summary>
    /// Очистка истории при выходе: после неё история закрывается на запись, чтобы
    /// запоздавшие события навигации во время ожидания WebView2 не вернули записи.
    /// </summary>
    public static void SealAndClear()
    {
        lock (Sync)
        {
            _sealed = true;
            EnsureLoaded();
            _items.Clear();
            SaveLocked();
        }
    }

    /// <summary>Частые и недавние сайты для плиток новой вкладки, когда список ярлыков пуст.</summary>
    public static List<TopSiteEntry> TopSites(int limit = 8)
    {
        lock (Sync)
        {
            EnsureLoaded();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return _items
                .Where(e => Uri.TryCreate(e.Url, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https"))
                .GroupBy(e => HostKey(e.Url))
                .Select(g =>
                {
                    var last = g.OrderByDescending(x => x.VisitedAt).First();
                    var score = g.Count() * 10.0 + Math.Max(0, 7 - (now - last.VisitedAt) / 86400000.0);
                    return new { score, url = last.Url, title = last.Title, host = HostOf(last.Url) };
                })
                .OrderByDescending(x => x.score)
                .Take(limit)
                .Select(x => new TopSiteEntry { Url = x.url, Title = x.title, Host = x.host })
                .ToList();
        }
    }

    private static string HostKey(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant() : url;
    private static string HostOf(string url)
    {
        try { return new Uri(url).Host; } catch { return url; }
    }

    private static void SaveLocked()
    {
        try
        {
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(_items, Opts));
        }
        catch { /* ignore */ }
    }
}

public sealed class TopSiteEntry
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string Host { get; set; } = "";
}

public static class BookmarksStore
{
    private static readonly object Sync = new();
    private static List<BookmarkEntry> _items = null!;
    private static string FilePath => Path.Combine(SettingsStore.DataDir, "bookmarks.json");
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    private static void EnsureLoaded()
    {
        if (_items != null) return;
        try
        {
            _items = AtomicFile.ReadJson(FilePath, text => JsonSerializer.Deserialize<List<BookmarkEntry>>(text)) ?? new();
        }
        catch { _items = new(); }
    }

    /// <summary>
    /// При первом запуске (файла закладок ещё нет) создаём стартовый набор быстрых закладок:
    /// Gmail, YouTube, Карты, Перевести.
    /// </summary>
    public static void EnsureDefaults()
    {
        lock (Sync)
        {
            if (_items != null || File.Exists(FilePath))
            {
                EnsureLoaded();
                return;
            }
            try
            {
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                _items = new List<BookmarkEntry>
                {
                    new() { Title = "Gmail", Url = "https://accounts.google.com/b/0/AddMailService", AddedAt = now },
                    new() { Title = "YouTube", Url = "https://youtube.com/", AddedAt = now + 1 },
                    new() { Title = "Карты", Url = "https://maps.google.com/", AddedAt = now + 2 },
                    new() { Title = "Перевести", Url = "https://translate.google.com/", AddedAt = now + 3 }
                };
                SaveLocked();
            }
            catch { _items = new(); }
        }
    }

    public static List<BookmarkEntry> All()
    {
        lock (Sync)
        {
            EnsureLoaded();
            return _items.Select(x => new BookmarkEntry { Id = x.Id, Title = x.Title, Url = x.Url, AddedAt = x.AddedAt }).ToList();
        }
    }

    public static bool Contains(string url)
    {
        lock (Sync)
        {
            EnsureLoaded();
            return _items.Any(x => string.Equals(x.Url, url, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Есть ли закладка на этот хост (для дискового кэша родных иконок сайтов).</summary>
    public static bool ContainsHost(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        var host = uri.Host.ToLowerInvariant();
        if (host.Length == 0) return false;
        lock (Sync)
        {
            EnsureLoaded();
            return _items.Any(x =>
                Uri.TryCreate(x.Url, UriKind.Absolute, out var bu) &&
                string.Equals(bu.Host.ToLowerInvariant(), host, StringComparison.Ordinal));
        }
    }

    /// <summary>Добавляет закладку или убирает её, если уже есть. Возвращает true, если теперь она добавлена.</summary>
    public static bool Toggle(string url, string title)
    {
        if (string.IsNullOrWhiteSpace(url) || !(url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))) return false;
        lock (Sync)
        {
            EnsureLoaded();
            var existing = _items.FirstOrDefault(x => string.Equals(x.Url, url, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                _items.Remove(existing);
                SaveLocked();
                return false;
            }
            _items.Add(new BookmarkEntry
            {
                Title = string.IsNullOrWhiteSpace(title) ? new Uri(url).Host : title.Trim(),
                Url = url,
                AddedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            });
            if (_items.Count > 500) _items.RemoveRange(0, _items.Count - 500);
            SaveLocked();
            return true;
        }
    }

    public static void Remove(string id)
    {
        lock (Sync)
        {
            EnsureLoaded();
            _items.RemoveAll(x => x.Id == id);
            SaveLocked();
        }
    }

    /// <summary>Пакетное добавление закладок с дедупликацией по URL.</summary>
    public static (int added, int skipped) AddMany(IEnumerable<BookmarkEntry> entries)
    {
        int added = 0, skipped = 0;
        lock (Sync)
        {
            EnsureLoaded();
            var seen = new HashSet<string>(_items.Select(x => x.Url), StringComparer.OrdinalIgnoreCase);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (var raw in entries)
            {
                if (raw == null) continue;
                var url = (raw.Url ?? "").Trim();
                if (!(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) { skipped++; continue; }
                if (!seen.Add(url)) { skipped++; continue; }
                long addedAt = raw.AddedAt;
                if (addedAt < 946684800000L || addedAt > now + 86400000L) addedAt = now;
                string title;
                try { title = string.IsNullOrWhiteSpace(raw.Title) ? new Uri(url).Host : raw.Title.Trim(); }
                catch { title = url; }
                _items.Add(new BookmarkEntry { Title = title, Url = url, AddedAt = addedAt });
                added++;
            }
            if (added > 0)
            {
                if (_items.Count > 5000) _items.RemoveRange(0, _items.Count - 5000);
                SaveLocked();
            }
        }
        return (added, skipped);
    }

    private static void SaveLocked()
    {
        try
        {
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(_items, Opts));
        }
        catch { /* ignore */ }
    }
}

public static class ReadingListStore
{
    private static readonly object Sync = new();
    private static List<ReadingItem>? _items;
    private static string FilePath => Path.Combine(SettingsStore.DataDir, "reading.json");
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    private static void EnsureLoaded()
    {
        if (_items != null) return;
        try
        {
            _items = AtomicFile.ReadJson(FilePath, text => JsonSerializer.Deserialize<List<ReadingItem>>(text)) ?? new();
            _items.RemoveAll(x => x == null || string.IsNullOrWhiteSpace(x.Url));
        }
        catch { _items = new(); }
    }

    private static ReadingItem Clone(ReadingItem x) => new()
    {
        Id = x.Id, Title = x.Title, Url = x.Url, AddedAt = x.AddedAt, ReadAt = x.ReadAt
    };

    public static List<ReadingItem> All()
    {
        lock (Sync)
        {
            EnsureLoaded();
            return _items!.OrderByDescending(x => x.AddedAt).Select(Clone).ToList();
        }
    }

    public static int Count
    {
        get
        {
            lock (Sync) { EnsureLoaded(); return _items!.Count; }
        }
    }

    public static bool Contains(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        lock (Sync)
        {
            EnsureLoaded();
            return _items!.Any(x => string.Equals(x.Url, url, StringComparison.OrdinalIgnoreCase));
        }
    }

    public static ReadingItem? Find(string id)
    {
        lock (Sync)
        {
            EnsureLoaded();
            var item = _items!.FirstOrDefault(x => x.Id == id);
            return item == null ? null : Clone(item);
        }
    }

    /// <summary>Добавляет страницу в список или убирает её, если уже есть. True — добавлена.</summary>
    public static bool Toggle(string url, string title)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            !(url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
            return false;
        lock (Sync)
        {
            EnsureLoaded();
            var items = _items!;
            var existing = items.FirstOrDefault(x => string.Equals(x.Url, url, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                items.Remove(existing);
                SaveLocked();
                return false;
            }
            var cleanTitle = string.IsNullOrWhiteSpace(title) ? url : title.Trim();
            items.Add(new ReadingItem
            {
                Title = cleanTitle.Length > 300 ? cleanTitle[..300] : cleanTitle,
                Url = url,
                AddedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            });
            if (items.Count > 300) items.RemoveRange(0, items.Count - 300);
            SaveLocked();
            return true;
        }
    }

    public static void Remove(string id)
    {
        lock (Sync)
        {
            EnsureLoaded();
            if (_items!.RemoveAll(x => x.Id == id) > 0) SaveLocked();
        }
    }

    public static void ClearAll()
    {
        lock (Sync)
        {
            EnsureLoaded();
            if (_items!.Count > 0)
            {
                _items.Clear();
                SaveLocked();
            }
        }
    }

    public static void SetRead(string id, bool read)
    {
        lock (Sync)
        {
            EnsureLoaded();
            var item = _items!.FirstOrDefault(x => x.Id == id);
            if (item == null) return;
            var next = read ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : 0;
            if (item.ReadAt == next || (read && item.ReadAt > 0)) return;
            item.ReadAt = next;
            SaveLocked();
        }
    }

    private static void SaveLocked()
    {
        try
        {
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(_items, Opts));
        }
        catch { /* ignore */ }
    }
}

/// <summary>Рабочие пространства: workspaces.json рядом с настройками.</summary>
public static class WorkspacesStore
{
    public const int MaxItems = 20;
    public const int MaxUrls = 30;
    private static readonly object Sync = new();
    private static string FilePath => Path.Combine(SettingsStore.DataDir, "workspaces.json");
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    /// <summary>Возвращает null, если файла ещё нет (первый запуск — можно перенести старую сессию).</summary>
    public static List<WorkspaceEntry>? Load()
    {
        lock (Sync)
        {
            try
            {
                if (!File.Exists(FilePath) && !File.Exists(FilePath + ".bak")) return null;
                var items = AtomicFile.ReadJson(FilePath, text => JsonSerializer.Deserialize<List<WorkspaceEntry>>(text, Opts));
                if (items == null) return null;
                var clean = new List<WorkspaceEntry>();
                var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var w in items)
                {
                    if (w == null) continue;
                    var id = string.IsNullOrWhiteSpace(w.Id) ? Guid.NewGuid().ToString("N") : w.Id.Trim();
                    if (id.Length > 64) id = id[..64];
                    if (!ids.Add(id)) { id = Guid.NewGuid().ToString("N"); ids.Add(id); }
                    var name = (w.Name ?? "").Trim();
                    if (name.Length == 0) name = "Пространство";
                    if (name.Length > 36) name = name[..36];
                    var urls = (w.Urls ?? new List<string>())
                        .Where(u => !string.IsNullOrWhiteSpace(u))
                        .Select(u => u.Trim())
                        .Take(MaxUrls)
                        .ToList();
                    var pinnedCount = Math.Clamp(w.PinnedCount, 0, urls.Count);
                    var (groups, groupIds) = TabGroupDefaults.Sanitize(w.Groups, w.TabGroupIds, urls.Count, pinnedCount);
                    var containerId = Regex.Replace((w.ContainerId ?? "").Trim().ToLowerInvariant(), @"[^a-z0-9_-]", "");
                    if (containerId.Length > 24) containerId = containerId[..24];
                    clean.Add(new WorkspaceEntry
                    {
                        Id = id,
                        Name = name,
                        ContainerId = containerId,
                        Urls = urls,
                        ActiveIndex = urls.Count == 0 ? 0 : Math.Clamp(w.ActiveIndex, 0, urls.Count - 1),
                        PinnedCount = pinnedCount,
                        Groups = groups.Count > 0 ? groups : null,
                        TabGroupIds = groupIds.Any(x => x.Length > 0) ? groupIds : null,
                        CreatedAt = w.CreatedAt
                    });
                    if (clean.Count >= MaxItems) break;
                }
                return clean;
            }
            catch { return null; }
        }
    }

    public static void Save(IEnumerable<WorkspaceEntry> items)
    {
        lock (Sync)
        {
            try
            {
                Directory.CreateDirectory(SettingsStore.DataDir);
                var capped = items.Where(x => x != null).Take(MaxItems).ToList();
                AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(capped, Opts));
            }
            catch { /* ignore */ }
        }
    }
}

/// <summary>Недавно закрытые вкладки: closedtabs.json (до 25 записей).</summary>
public static class ClosedTabsStore
{
    public const int MaxItems = 25;
    private static readonly object Sync = new();
    private static string FilePath => Path.Combine(SettingsStore.DataDir, "closedtabs.json");
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static List<ClosedTabState> Load()
    {
        lock (Sync)
        {
            try
            {
                if (!File.Exists(FilePath) && !File.Exists(FilePath + ".bak")) return new();
                var items = AtomicFile.ReadJson(FilePath, text => JsonSerializer.Deserialize<List<ClosedTabState>>(text, Opts)) ?? new();
                var list = items
                    .Where(x => x != null && !string.IsNullOrWhiteSpace(x.Url))
                    .Select(x => new ClosedTabState
                    {
                        Url = x.Url.Trim(),
                        Title = (x.Title ?? "").Trim(),
                        ClosedAt = x.ClosedAt
                    })
                    .ToList();
                if (list.Count > MaxItems) list.RemoveRange(0, list.Count - MaxItems);
                return list;
            }
            catch { return new(); }
        }
    }

    public static void Save(IEnumerable<ClosedTabState> items)
    {
        lock (Sync)
        {
            try
            {
                Directory.CreateDirectory(SettingsStore.DataDir);
                var list = items
                    .Where(x => x != null && !string.IsNullOrWhiteSpace(x.Url))
                    .TakeLast(MaxItems)
                    .ToList();
                AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(list, Opts));
            }
            catch { /* ignore */ }
        }
    }
}

public static class SearchEngines
{
    public static readonly (string Id, string Name, string Template)[] BuiltIn =
    {
        ("yandex", "Яндекс", "https://yandex.ru/search/?text={query}"),
        ("google", "Google", "https://www.google.com/search?q={query}"),
        ("ddg", "DuckDuckGo", "https://duckduckgo.com/?q={query}")
    };

    public static string SearchUrl(string engine, string query) => SearchUrl(engine, query, null);

    public static string SearchUrl(string engine, string query, IReadOnlyList<SearchEngineEntry>? custom)
    {
        var id = (engine ?? "").Trim().ToLowerInvariant();
        var escaped = Uri.EscapeDataString(query ?? "");
        if (custom != null)
        {
            var c = custom.FirstOrDefault(e => e != null && string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
            if (c != null && !string.IsNullOrWhiteSpace(c.Template))
            {
                var tpl = c.Template.Replace("{query}", escaped, StringComparison.OrdinalIgnoreCase);
                return tpl;
            }
        }
        return id switch
        {
            "google" => "https://www.google.com/search?q=" + escaped,
            "ddg" => "https://duckduckgo.com/?q=" + escaped,
            _ => "https://yandex.ru/search/?text=" + escaped
        };
    }

    /// <summary>Все поисковые системы: встроенные + пользовательские (для менеджера и новой вкладки).</summary>
    public static List<SearchEngineEntry> All(IReadOnlyList<SearchEngineEntry>? custom)
    {
        var list = BuiltIn.Select(b => new SearchEngineEntry { Id = b.Id, Name = b.Name, Template = b.Template, Keyword = b.Id == "google" ? "g" : b.Id == "ddg" ? "ddg" : "ya" }).ToList();
        if (custom != null)
        {
            foreach (var c in custom)
                if (c != null && !string.IsNullOrWhiteSpace(c.Id) && list.All(x => !string.Equals(x.Id, c.Id, StringComparison.OrdinalIgnoreCase)))
                    list.Add(new SearchEngineEntry { Id = c.Id, Name = c.Name, Template = c.Template, Keyword = c.Keyword });
        }
        return list;
    }

    /// <summary>Поиск по ключевому слову («gh запрос» или «!gh запрос») среди пользовательских и встроенных систем.</summary>
    public static bool TryKeywordSearch(string raw, IReadOnlyList<SearchEngineEntry>? custom, out string url)
    {
        url = "";
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return false;
        var firstSpace = text.IndexOfAny(new[] { ' ', '\t' });
        if (firstSpace <= 0 || firstSpace >= text.Length - 1) return false;
        var token = text[..firstSpace];
        var query = text[(firstSpace + 1)..].Trim();
        if (query.Length == 0) return false;
        var bang = token.StartsWith('!');
        if (bang) token = token[1..];
        token = token.ToLowerInvariant();
        if (token.Length == 0) return false;
        // !bang обрабатывается BangSearch раньше; здесь — ключевые слова поисковых систем.
        if (custom != null)
        {
            foreach (var c in custom)
            {
                if (c == null || string.IsNullOrWhiteSpace(c.Keyword)) continue;
                if (string.Equals(c.Keyword, token, StringComparison.OrdinalIgnoreCase))
                {
                    url = SearchUrl(c.Id, query, custom);
                    return true;
                }
            }
        }
        foreach (var b in BuiltIn)
        {
            var kw = b.Id == "yandex" ? "ya" : b.Id == "google" ? "g" : "ddg";
            if (token == kw || token == b.Id)
            {
                url = SearchUrl(b.Id, query, custom);
                return true;
            }
        }
        return false;
    }
}

/// <summary>Преобразование введённого в адресную строку текста в URL или поисковый запрос.</summary>
public static class AddressResolver
{
    public const string NewTabDisplay = "astra://newtab";
    public const string NewTabVirtualHost = "astra.newtab";

    private static readonly Regex SchemeRegex = new("^[a-z][a-z0-9+.-]*://", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex LocalhostRegex = new(@"^(localhost|127\.0\.0\.1|\[::1\])(:\d+)?(/.*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DomainRegex = new(@"^[^\s/]+\.[a-zа-яё]{2,}(:\d+)?(/.*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DomainCyrRegex = new(@"^[^\s/]+\.(рф|рус)(/.*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Ipv4Regex = new(@"^(\d{1,3}\.){3}\d{1,3}(:\d+)?(/.*)?$", RegexOptions.Compiled);

    public static bool IsNewTabUri(string? url) =>
        !string.IsNullOrEmpty(url) &&
        url.StartsWith("https://" + NewTabVirtualHost + "/newtab.html", StringComparison.OrdinalIgnoreCase);

    public static bool IsInternalUri(string? url) =>
        !string.IsNullOrEmpty(url) &&
        (url.StartsWith("https://" + NewTabVirtualHost + "/internal.html", StringComparison.OrdinalIgnoreCase) ||
         url.StartsWith("https://" + NewTabVirtualHost + "/hub.html", StringComparison.OrdinalIgnoreCase) ||
         url.StartsWith("https://" + NewTabVirtualHost + "/clear.html", StringComparison.OrdinalIgnoreCase));

    public static bool IsAstraUri(string? url) => IsNewTabUri(url) || IsInternalUri(url);

    public static bool IsLegacyNewTab(string? url) =>
        string.Equals(url?.TrimEnd('/'), "astra://newtab", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(url?.TrimEnd('/'), "astra://newtab/index.html", StringComparison.OrdinalIgnoreCase);

    public static string NewTabUrl => "https://" + NewTabVirtualHost + "/newtab.html";
    public static string InternalUrl(string view, string? extra = null)
    {
        var file = view is "history" or "downloads" or "bookmarks" or "reading" ? "internal.html" : view == "clear" ? "clear.html" : "hub.html";
        return "https://" + NewTabVirtualHost + "/" + file + "?view=" + Uri.EscapeDataString(view) + (string.IsNullOrEmpty(extra) ? "" : "&" + extra);
    }

    public static string InternalViewOf(string? url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        try
        {
            int q = url.IndexOf('?');
            if (q < 0) return "";
            var query = url[(q + 1)..];
            int hash = query.IndexOf('#');
            if (hash >= 0) query = query[..hash];
            return System.Web.HttpUtility.ParseQueryString(query)["view"] ?? "";
        }
        catch { return ""; }
    }

    public static string? RouteAstra(string raw)
    {
        var r = (raw ?? "").Trim().TrimEnd('/').ToLowerInvariant();
        if (r.StartsWith("astra://")) r = r[8..];
        else if (r.StartsWith("astra:")) r = r[6..];
        else return null;
        return r switch
        {
            "history" => InternalUrl("history"),
            "downloads" => InternalUrl("downloads"),
            "bookmarks" => InternalUrl("bookmarks"),
            "reading" or "readinglist" or "readlater" => InternalUrl("reading"),
            "clear" or "cleardata" or "cleaner" or "gxcleaner" => InternalUrl("clear"),
            "extensions" or "userscripts" or "addons" => InternalUrl("extensions"),
            "passwords" or "vault" => InternalUrl("passwords"),
            "import" or "sync" => InternalUrl("import"),
            _ => null
        };
    }

    public static string DisplayUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        if (IsNewTabUri(url) || IsLegacyNewTab(url)) return NewTabDisplay;
        if (IsInternalUri(url))
        {
            var view = InternalViewOf(url);
            if (view is "history" or "downloads" or "bookmarks" or "reading" or "clear" or "extensions" or "passwords" or "import") return "astra://" + view;
            return "astra://";
        }
        if (url.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase)) return "";
        return url;
    }

    public static string? Resolve(string input, string engine, string newTabUrl) =>
        Resolve(input, engine, newTabUrl, null);

    public static string? Resolve(string input, string engine, string newTabUrl, IReadOnlyList<SearchEngineEntry>? custom)
    {
        var raw = (input ?? "").Trim();
        if (raw.Length == 0) return null;
        // Быстрые команды «!bang»: !w, !gh, !yt… — сразу к результатам нужного сайта.
        if (BangSearch.TryResolve(raw, out var bangUrl)) return bangUrl;
        // Ключевые слова поисковых систем («gh запрос» / «!gh запрос»), включая пользовательские.
        if (SearchEngines.TryKeywordSearch(raw, custom, out var kwUrl)) return kwUrl;

        if (string.Equals(raw, "astra://newtab", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(raw, "astra://newtab/", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(raw, "about:newtab", StringComparison.OrdinalIgnoreCase))
            return newTabUrl;
        if (string.Equals(raw, "astra://settings", StringComparison.OrdinalIgnoreCase))
            return AppendQuery(newTabUrl, "panel=settings");
        if (raw.StartsWith("astra://", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("astra:", StringComparison.OrdinalIgnoreCase))
        {
            var routed = RouteAstra(raw);
            if (routed != null) return routed;
            return newTabUrl;
        }

        if (raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return Uri.TryCreate(raw, UriKind.Absolute, out var abs) ? abs.AbsoluteUri : null;

        if (SchemeRegex.IsMatch(raw)) return SearchEngines.SearchUrl(engine, raw, custom);
        if (raw.Any(char.IsWhiteSpace)) return SearchEngines.SearchUrl(engine, raw, custom);

        if (LocalhostRegex.IsMatch(raw) || Ipv4Regex.IsMatch(raw))
            return Uri.TryCreate("http://" + raw, UriKind.Absolute, out var local) ? local.AbsoluteUri : SearchEngines.SearchUrl(engine, raw, custom);

        if (DomainRegex.IsMatch(raw) || DomainCyrRegex.IsMatch(raw))
        {
            var candidate = "https://" + raw;
            if (Uri.TryCreate(candidate, UriKind.Absolute, out var web) && web.Host.Contains('.'))
                return web.AbsoluteUri;
        }

        return SearchEngines.SearchUrl(engine, raw, custom);
    }

    /// <summary>URL, пришедший не из адресной строки (командная строка, сессия, ссылка).</summary>
    public static string? ResolveExternal(string input, string newTabUrl)
    {
        var raw = (input ?? "").Trim();
        if (raw.Length == 0) return null;
        if (IsLegacyNewTab(raw)) return newTabUrl;
        if (IsNewTabUri(raw) || IsInternalUri(raw)) return raw;
        if (string.Equals(raw, "astra://newtab", StringComparison.OrdinalIgnoreCase)) return newTabUrl;
        if (raw.StartsWith("astra://", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("astra:", StringComparison.OrdinalIgnoreCase))
        {
            var routed = RouteAstra(raw);
            if (routed != null) return routed;
        }
        if (raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return Uri.TryCreate(raw, UriKind.Absolute, out var abs) ? abs.AbsoluteUri : null;
        if (LocalhostRegex.IsMatch(raw) || Ipv4Regex.IsMatch(raw))
            return Uri.TryCreate("http://" + raw, UriKind.Absolute, out var local) ? local.AbsoluteUri : null;
        if (DomainRegex.IsMatch(raw) || DomainCyrRegex.IsMatch(raw))
            return Uri.TryCreate("https://" + raw, UriKind.Absolute, out var web) ? web.AbsoluteUri : null;
        return null;
    }

    public static string AppendQuery(string url, string query)
    {
        return url + (url.Contains('?') ? "&" : "?") + query;
    }

    public static string BuildNewTabUrl(AppSettings s, bool openPanel = false, bool isPrivate = false)
    {
        var url = "https://" + NewTabVirtualHost + "/newtab.html?theme=" + Uri.EscapeDataString(s.Theme) +
                  "&accent=" + Uri.EscapeDataString(s.Accent) +
                  "&anim=" + (s.Anim ? "1" : "0") +
                  "&engine=" + Uri.EscapeDataString(s.Engine) +
                  "&v=" + s.SchemaVersion;
        if (openPanel) url += "&panel=settings";
        if (isPrivate) url += "&private=1";
        return url;
    }
}
