using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Astra.Services;

namespace Astra;

/// <summary>
/// Единые настройки 1.2.4: плотность интерфейса, видимость кнопок панели, положение вкладок,
/// применение сбросов разделов и общий JSON для страниц новой вкладки.
/// </summary>
public partial class MainWindow
{
    private double _densityTitleRow = 40;
    private double _densityToolRow = 46;
    private double _densityTabHeight = 32;

    private bool DensityCompact => _settings.Density == "compact";
    private bool DensitySpacious => _settings.Density == "spacious";

    /// <summary>
    /// Плотность интерфейса: компактная / обычная / просторная.
    /// Меняет высоту строк заголовка и панели инструментов, вкладок, кнопок и пунктов меню.
    /// </summary>
    private void ApplyDensity()
    {
        try
        {
            var compact = DensityCompact;
            var spacious = DensitySpacious;
            var menuHeight = compact ? 29.0 : spacious ? 39.0 : 34.0;
            var iconSize = compact ? 28.0 : spacious ? 36.0 : 32.0;
            _densityTitleRow = compact ? 34 : spacious ? 46 : 40;
            _densityToolRow = compact ? 40 : spacious ? 52 : 46;
            _densityTabHeight = compact ? 28 : spacious ? 36 : 32;

            Resources["DensityMenuItemHeight"] = menuHeight;
            Resources["DensityIconSize"] = iconSize;

            if (TitleRow != null && !_isContentFullscreen)
                TitleRow.Height = new GridLength(_densityTitleRow);
            if (ToolRow != null && !_isContentFullscreen)
                ToolRow.Height = new GridLength(_densityToolRow);

            foreach (var tab in _tabs)
            {
                if (tab.IsClosed || tab.TabVisual == null) continue;
                tab.TabVisual.Height = _densityTabHeight;
                tab.TabVisual.Margin = new Thickness(0, Math.Max(2, (_densityTitleRow - _densityTabHeight) / 2.0), 2,
                    Math.Max(2, (_densityTitleRow - _densityTabHeight) / 2.0));
            }
        }
        catch (Exception ex)
        {
            App.Log("DENSITY: " + ex.Message);
        }
    }

    /// <summary>Скрывает/показывает кнопки панели инструментов по списку HiddenToolbarButtons.</summary>
    private void ApplyToolbarVisibility()
    {
        try
        {
            var hidden = new HashSet<string>(_settings.HiddenToolbarButtons ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            (string Id, FrameworkElement? Element)[] map =
            {
                ("back", BackBtn), ("forward", FwdBtn), ("reload", ReloadBtn), ("home", HomeBtn),
                ("quicktabs", QuickTabsBtn), ("translate", TranslateBtn), ("reader", ReaderBtn),
                ("bookmarks", BookmarksToolbarBtn), ("reading", ReadingToolbarBtn), ("notes", NotesToolbarBtn),
                ("split", SplitToolbarBtn), ("screenshot", ScreenshotToolbarBtn), ("shield", ShieldBtn),
                ("downloads", DownloadsBtn), ("theme", ThemeBtn), ("menu", MenuBtn)
            };
            foreach (var (id, element) in map)
            {
                if (element == null) continue;
                element.Visibility = hidden.Contains(id) ? Visibility.Collapsed : Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            App.Log("TOOLBAR VISIBILITY: " + ex.Message);
        }
    }

    /// <summary>Полный JSON настроек для window.__astraApplySettings в новых вкладках.</summary>
    private string SettingsJson() => JsonSerializer.Serialize(new
    {
        schemaVersion = _settings.SchemaVersion,
        theme = _settings.Theme,
        accent = _settings.Accent,
        appIcon = _settings.AppIcon,
        anim = _settings.Anim,
        density = _settings.Density,
        engine = _settings.Engine,
        customSearchEngines = _settings.CustomSearchEngines.Select(e => new { id = e.Id, name = e.Name, template = e.Template, keyword = e.Keyword }).ToList(),
        hiddenToolbarButtons = _settings.HiddenToolbarButtons,
        tabPosition = _settings.TabPosition,
        verticalTabs = _settings.VerticalTabs,
        nightMode = _settings.NightMode,
        forceDark = _settings.ForceDarkPages,
        autoSleepMinutes = _settings.AutoSleepMinutes,
        memoryLimitMb = _settings.MemoryLimitMb,
        bookmarksBarMode = _settings.BookmarksBarMode,
        tabPreviews = _settings.TabPreviews,
        siteThemeColor = _settings.SiteThemeColor,
        tabTree = _settings.TabTree,
        newTabClock = _settings.NewTabClock,
        newTabDate = _settings.NewTabDate,
        newTabSearch = _settings.NewTabSearch,
        newTabTiles = _settings.NewTabTiles,
        newTabEye = _settings.NewTabEye,
        newTabEyeMode = _settings.NewTabEyeMode,
        newTabEyeSize = _settings.NewTabEyeSize,
        newTabEyeGlyphSet = _settings.NewTabEyeGlyphSet,
        newTabEyeFps = _settings.NewTabEyeFps,
        newTabAnimations = _settings.NewTabAnimations,
        newTabSnow = _settings.NewTabSnow,
        snow = _settings.NewTabSnow,
        snowFlakes = _settings.SnowFlakes,
        snowDrifts = _settings.SnowDrifts,
        snowDriftSearch = _settings.SnowDriftSearch,
        snowDriftTiles = _settings.SnowDriftTiles,
        snowDriftAddress = _settings.SnowDriftAddress,
        snowDriftBottom = _settings.SnowDriftBottom,
        snowErase = _settings.SnowErase,
        snowDensity = _settings.SnowDensity,
        sidebarOpen = _settings.SidebarOpen,
        sidebarMode = _settings.SidebarMode,
        sidebarSide = _settings.SidebarSide,
        sidebarWidth = _settings.SidebarWidth,
        readerTheme = _settings.ReaderTheme,
        readerFontSize = _settings.ReaderFontSize,
        readerWidth = _settings.ReaderWidth,
        httpsOnly = _settings.HttpsOnly,
        privacySignals = _settings.PrivacySignals,
        cookieBanner = _settings.CookieBannerHiding,
        blockPings = _settings.BlockPings,
        batterySaver = _settings.BatterySaver,
        networkLimitKbps = _settings.NetworkLimitKbps,
        clearOnExit = _settings.ClearOnExit,
        clearOnExitSiteData = _settings.ClearOnExitSiteData,
        clearOnExitCache = _settings.ClearOnExitCache,
        clearOnExitHistory = _settings.ClearOnExitHistory,
        shortcuts = _settings.Shortcuts,
        shortcutCatalog = ShortcutCatalog.Definitions.Select(d => new
        {
            action = d.Action,
            label = d.Label,
            group = d.Group,
            defaultChord = d.DefaultChord
        }).ToList()
    });

    private void ApplyResetSettings(string scope)
    {
        scope = (scope ?? "").Trim().ToLowerInvariant();
        var oldCookie = _settings.CookieBannerHiding;
        var oldBlockPings = _settings.BlockPings;
        var oldNetLimit = _settings.NetworkLimitKbps;
        var oldBattery = _settings.BatterySaver;
        var oldForceDark = _settings.ForceDarkPages;
        var oldNight = _settings.NightMode;
        var oldTabPosition = _settings.TabPosition;
        var oldTabTree = _settings.TabTree;
        var oldDensity = _settings.Density;
        var oldAppIcon = _settings.AppIcon;
        var oldHidden = string.Join(",", _settings.HiddenToolbarButtons ?? new List<string>());
        var oldSidebar = SidebarSignature();
        var oldReader = ReaderSignature();
        var oldShortcuts = JsonSerializer.Serialize(_settings.Shortcuts);

        SettingsStore.ResetSection(_settings, scope);
        SettingsStore.Sanitize(_settings);
        SettingsStore.Save(_settings);

        if (oldShortcuts != JsonSerializer.Serialize(_settings.Shortcuts)) PushShortcutsToAllTabs();
        SyncActiveSiteTint();
        ApplyChromeTheme();
        ApplyDensity();
        if (oldAppIcon != _settings.AppIcon) ApplyAppIcon();
        if (oldHidden != string.Join(",", _settings.HiddenToolbarButtons ?? new List<string>())) ApplyToolbarVisibility();
        if (oldTabPosition != _settings.TabPosition) ApplyVerticalTabs(false);
        else if (oldTabTree != _settings.TabTree) RefreshTabStripOrder();
        if (oldSidebar != SidebarSignature()) ApplySidebar(false);
        if (oldReader != ReaderSignature()) _ = PushReaderConfigToAllTabsAsync();
        if (oldForceDark != _settings.ForceDarkPages)
            foreach (var tab in _tabs.ToList()) _ = ApplyForceDarkAfterNavigationAsync(tab);
        if (oldNight != _settings.NightMode)
            foreach (var tab in _tabs.ToList()) _ = ApplyNightModeAfterNavigationAsync(tab);
        ApplyPrivacySideEffects(oldCookie, oldBlockPings, oldNetLimit, oldBattery);
        ApplyBookmarksBarVisibility(false);
        ApplyNotesLayout(false);
        UpdateGxUi();
        UpdateTranslateUi();
        UpdateReadingUi();
        UpdateWorkspaceUi();
        BroadcastSettingsToNewTabs();
        RefreshSnowChrome();

        var resetJson = JsonSerializer.Serialize(new { scope });
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || !t.CoreReady || !t.IsNewTab) continue;
            _ = ExecuteScriptSafe(t, $"window.__astraAfterHostReset && window.__astraAfterHostReset({resetJson});");
        }
        var active = _activeTab;
        if (active != null && !active.IsClosed && active.CoreReady)
            ShowPageToast(active, scope == "all" ? "Настройки сброшены к значениям по умолчанию" : "Раздел настроек сброшен");
        App.Log("SETTINGS RESET scope=" + scope + " density=" + (oldDensity != _settings.Density ? "changed" : "same"));
    }

    private void HandleResetSettingsMessage(JsonElement root)
    {
        var scope = root.TryGetProperty("scope", out var sc) && sc.ValueKind == JsonValueKind.String ? (sc.GetString() ?? "") : "";
        switch (scope.Trim().ToLowerInvariant())
        {
            case "appearance":
            case "toolbar":
            case "search":
            case "privacy":
            case "cleardata":
            case "newtab":
            case "advanced":
            case "tiles":
            case "shortcuts":
                ApplyResetSettings(scope);
                break;
            case "all":
                ApplyResetSettings("all");
                break;
        }
    }

    // ───────────────────────────── режим чтения ─────────────────────────────

    private string ReaderSignature() => $"{_settings.ReaderTheme}|{_settings.ReaderFontSize:0.##}|{_settings.ReaderWidth}|{_settings.Theme}";

    private string ReaderConfigJson()
    {
        var autoTheme = _settings.Theme == "light" ? "light" : "dark";
        return JsonSerializer.Serialize(new
        {
            theme = _settings.ReaderTheme,
            fontSize = _settings.ReaderFontSize,
            width = _settings.ReaderWidth,
            autoTheme
        });
    }

    private async Task ApplyReaderConfigAsync(BrowserTab tab)
    {
        if (tab.IsClosed || !tab.CoreReady || tab.IsNewTab || tab.IsInternal) return;
        await ExecuteScriptSafe(tab, $"window.__astraReaderConfig && window.__astraReaderConfig({ReaderConfigJson()});");
    }

    private async Task PushReaderConfigToAllTabsAsync()
    {
        var json = ReaderConfigJson();
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || !t.CoreReady || t.IsNewTab || t.IsInternal) continue;
            await ExecuteScriptSafe(t, $"window.__astraReaderConfig && window.__astraReaderConfig({json});");
        }
    }

    private void MenuReader_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        var t = _activeTab;
        if (t == null || t.IsClosed || !t.ReaderAvailable)
        {
            if (t != null && !t.IsClosed) ShowPageToast(t, "Режим чтения недоступен на этой странице");
            return;
        }
        _ = ExecuteScriptSafe(t, "window.__astraToggleReader && window.__astraToggleReader();");
    }

    private static bool IsSamePageOrigin(BrowserTab tab, string? source)
    {
        // Fail-closed: при пустом Source нельзя отличить документ вкладки от чужого фрейма.
        if (string.IsNullOrWhiteSpace(source)) return false;
        try
        {
            return Uri.TryCreate(source, UriKind.Absolute, out var s) &&
                   Uri.TryCreate(tab.Url, UriKind.Absolute, out var t) &&
                   Uri.Compare(s, t, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;
        }
        catch { return false; }
    }

    private void HandleReaderPrefsMessage(JsonElement root, BrowserTab? source = null)
    {
        var changed = false;
        if (root.TryGetProperty("theme", out var th) && th.ValueKind == JsonValueKind.String)
        {
            var v = th.GetString();
            if (v is "auto" or "light" or "dark" && _settings.ReaderTheme != v) { _settings.ReaderTheme = v; changed = true; }
        }
        if (root.TryGetProperty("fontSize", out var fs) && fs.ValueKind == JsonValueKind.Number && fs.TryGetDouble(out var fsVal))
        {
            fsVal = double.IsFinite(fsVal) ? Math.Clamp(Math.Round(fsVal, 1), 14, 26) : 17;
            if (Math.Abs(_settings.ReaderFontSize - fsVal) > 0.05) { _settings.ReaderFontSize = fsVal; changed = true; }
        }
        if (root.TryGetProperty("width", out var w) && w.ValueKind == JsonValueKind.Number && w.TryGetInt32(out var wVal))
        {
            wVal = Math.Clamp(wVal, 520, 1100);
            if (_settings.ReaderWidth != wVal) { _settings.ReaderWidth = wVal; changed = true; }
        }
        if (!changed) return;
        SettingsStore.Sanitize(_settings);
        SettingsStore.Save(_settings);
        BroadcastSettingsToNewTabs();
        _ = PushReaderConfigToAllTabsAsync();
    }

    private static List<string> ParseStringArray(JsonElement root, string name)
    {
        var list = new List<string>();
        if (!root.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) continue;
            var s = (item.GetString() ?? "").Trim();
            if (s.Length > 0 && list.Count < 64) list.Add(s);
        }
        return list;
    }

    private static List<SearchEngineEntry> ParseSearchEngines(JsonElement root, string name)
    {
        var list = new List<SearchEngineEntry>();
        if (!root.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || list.Count >= 30) continue;
            string Str(string prop) => item.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "") : "";
            list.Add(new SearchEngineEntry
            {
                Id = Str("id"),
                Name = Str("name"),
                Template = Str("template"),
                Keyword = Str("keyword")
            });
        }
        return list;
    }
}
