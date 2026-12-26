using System.Text.Json;
using Astra.Services;

namespace Astra;

public partial class MainWindow
{
    // ───────────────────────────── Ластик элементов ─────────────────────────────
    // Страничный скрипт по команде хоста включает выбор элемента: клик скрывает
    // выбранный узел и присылает CSS-селектор. Хост хранит правила по сайту в
    // features/eraser.json (для обычных вкладок) и присылает их скрипту после
    // загрузки страницы. Приватные вкладки ничего не сохраняют и не получают
    // сохранённые правила.

    private const int EraserMaxRules = 1000;
    private const int EraserMaxPerSite = 300;

    private List<EraserRule> _eraserRules = new();
    private bool _eraserLoaded;

    private void InitEraserFeature()
    {
        try
        {
            _eraserRules = FeatureStore.LoadEraserRules()
                .Where(r => r != null && !string.IsNullOrWhiteSpace(r.Site) && IsValidEraserSelector(r.Selector))
                .ToList();
        }
        catch (Exception ex)
        {
            App.Log("ERASER INIT: " + ex.Message);
            _eraserRules = new();
        }
        _eraserLoaded = true;
    }

    private void EnsureEraserLoaded()
    {
        if (_eraserLoaded) return;
        InitEraserFeature();
    }

    private static string EraserSiteKey(string? url)
    {
        try
        {
            if (!Uri.TryCreate(url ?? "", UriKind.Absolute, out var uri)) return "";
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return "";
            return (uri.Scheme + "://" + uri.Authority).ToLowerInvariant();
        }
        catch { return ""; }
    }

    private static bool IsValidEraserSelector(string? selector)
    {
        if (string.IsNullOrWhiteSpace(selector)) return false;
        if (selector.Length > 512) return false;
        foreach (var c in selector)
        {
            if (char.IsControl(c) || c == '{' || c == '}' || c == ';') return false;
        }
        return true;
    }

    private void HandleEraserHide(BrowserTab tab, JsonElement root)
    {
        if (tab.IsClosed || tab.IsPrivate || !IsWebUrl(tab.Url)) return;
        EnsureEraserLoaded();
        var selector = root.TryGetProperty("selector", out var se) && se.ValueKind == JsonValueKind.String
            ? (se.GetString() ?? "").Trim() : "";
        if (!IsValidEraserSelector(selector)) return;
        var site = EraserSiteKey(tab.Url);
        if (site.Length == 0) return;
        var label = root.TryGetProperty("label", out var le) && le.ValueKind == JsonValueKind.String
            ? (le.GetString() ?? "").Trim() : "";
        if (label.Length > 80) label = label[..80];

        var existing = _eraserRules.FirstOrDefault(r =>
            string.Equals(r.Site, site, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(r.Selector, selector, StringComparison.Ordinal));
        if (existing != null)
        {
            existing.Label = label;
            FeatureStore.SaveDeferred("eraser", _eraserRules);
            return;
        }

        var siteCount = _eraserRules.Count(r => string.Equals(r.Site, site, StringComparison.OrdinalIgnoreCase));
        if (siteCount >= EraserMaxPerSite)
        {
            var oldest = _eraserRules.Where(r => string.Equals(r.Site, site, StringComparison.OrdinalIgnoreCase))
                .OrderBy(r => r.CreatedAt).FirstOrDefault();
            if (oldest != null) _eraserRules.Remove(oldest);
        }
        if (_eraserRules.Count >= EraserMaxRules)
        {
            var oldest = _eraserRules.OrderBy(r => r.CreatedAt).FirstOrDefault();
            if (oldest != null) _eraserRules.Remove(oldest);
        }

        _eraserRules.Add(new EraserRule
        {
            Site = site,
            Selector = selector,
            Label = label,
            CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });
        FeatureStore.SaveDeferred("eraser", _eraserRules);
    }

    private void HandleEraserUndo(BrowserTab tab, JsonElement root)
    {
        if (tab.IsClosed || tab.IsPrivate || !IsWebUrl(tab.Url)) return;
        EnsureEraserLoaded();
        var selector = root.TryGetProperty("selector", out var se) && se.ValueKind == JsonValueKind.String
            ? (se.GetString() ?? "").Trim() : "";
        if (!IsValidEraserSelector(selector)) return;
        var site = EraserSiteKey(tab.Url);
        if (site.Length == 0) return;
        var removed = _eraserRules.RemoveAll(r =>
            string.Equals(r.Site, site, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(r.Selector, selector, StringComparison.Ordinal));
        if (removed > 0) FeatureStore.SaveDeferred("eraser", _eraserRules);
    }

    private void StartEraserPickForTab(BrowserTab? tab)
    {
        if (!_featuresReady || !_featureFlags.Eraser) return;
        if (tab == null || tab.IsClosed || !IsFeatureTabWeb(tab)) return;
        SendFeatureMessage(tab, new { __astraFeat = true, type = "eraserPick" });
    }

    private int EraserRuleCountForTab(BrowserTab tab)
    {
        if (tab.IsPrivate) return 0;
        EnsureEraserLoaded();
        var site = EraserSiteKey(tab.Url);
        if (site.Length == 0) return 0;
        return _eraserRules.Count(r => string.Equals(r.Site, site, StringComparison.OrdinalIgnoreCase));
    }

    private void ClearEraserRulesForSite(BrowserTab tab)
    {
        if (tab.IsClosed || tab.IsPrivate || !IsWebUrl(tab.Url)) return;
        EnsureEraserLoaded();
        var site = EraserSiteKey(tab.Url);
        if (site.Length == 0) return;
        var removed = _eraserRules.RemoveAll(r => string.Equals(r.Site, site, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            FeatureStore.SaveDeferred("eraser", _eraserRules);
            ShowPageToast(tab, "Скрытые элементы возвращены: " + removed);
        }
        SendFeatureMessage(tab, new { __astraFeat = true, type = "eraserRules", rules = Array.Empty<string>() });
    }

    private Task SyncEraserRulesToTabAsync(BrowserTab tab)
    {
        try
        {
            if (!_featuresReady || !_featureFlags.Eraser) return Task.CompletedTask;
            if (tab == null || tab.IsClosed || !tab.CoreReady || tab.IsPrivate || !IsFeatureTabWeb(tab)) return Task.CompletedTask;
            EnsureEraserLoaded();
            var site = EraserSiteKey(tab.Url);
            if (site.Length == 0) return Task.CompletedTask;
            var rules = _eraserRules
                .Where(r => string.Equals(r.Site, site, StringComparison.OrdinalIgnoreCase) && IsValidEraserSelector(r.Selector))
                .Select(r => r.Selector)
                .Distinct(StringComparer.Ordinal)
                .Take(EraserMaxPerSite)
                .ToList();
            SendFeatureMessage(tab, new { __astraFeat = true, type = "eraserRules", rules });
        }
        catch (Exception ex)
        {
            App.Log("ERASER SYNC: " + ex.Message);
        }
        return Task.CompletedTask;
    }
}
