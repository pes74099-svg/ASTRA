using System.Net;
using System.Text.Json;
using System.Windows;
using Astra.Services;
using Microsoft.Web.WebView2.Core;

namespace Astra;

/// <summary>
/// Менеджер cookies и данных сайтов (через CDP Storage.getCookies / Storage.clearDataForOrigin
/// и CookieManager), а также очистка выбранных данных при выходе из браузера.
/// </summary>
public partial class MainWindow
{
    private sealed class SiteDataInfo
    {
        public string Site { get; init; } = "";
        public int Cookies { get; init; }
    }

    private sealed class CdpCookieInfo
    {
        public string Name { get; init; } = "";
        public string Domain { get; init; } = "";
        public string Path { get; init; } = "/";
    }

    private static readonly HashSet<string> MultiLabelPublicSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "co.uk", "org.uk", "ac.uk", "gov.uk", "me.uk",
        "com.au", "net.au", "org.au", "co.jp", "ne.jp", "or.jp",
        "com.br", "com.cn", "net.cn", "org.cn", "com.tr", "com.mx",
        "com.ar", "com.co", "com.pe", "com.ua", "com.ru", "net.ru", "org.ru",
        "com.kz", "com.by", "co.by", "co.kr", "or.kr", "co.in", "net.in", "org.in",
        "co.nz", "co.za", "com.sg", "com.hk", "com.tw", "co.il", "com.my",
        "com.vn", "co.id", "com.pk", "com.eg", "com.sa", "com.ng",
        "github.io", "pages.dev", "vercel.app", "netlify.app", "appspot.com", "blogspot.com", "herokuapp.com"
    };

    private bool _closeCleanupStarted;
    private bool _closeCleanupDone;

    private static string NormalizeCookieDomain(string? domain) =>
        (domain ?? "").Trim().TrimStart('.').TrimEnd('.').ToLowerInvariant();

    /// <summary>Приводит хост (включая поддомены) к ключу сайта: example.com, example.co.uk, 127.0.0.1.</summary>
    private static string SiteKeyForHost(string? host)
    {
        var h = (host ?? "").Trim().Trim('.', '[', ']').ToLowerInvariant();
        if (h.Length == 0 || h.Length > 255) return "";
        if (IPAddress.TryParse(h, out _)) return h;
        if (h == "localhost" || h.EndsWith(".localhost", StringComparison.Ordinal)) return h;
        var parts = h.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 2) return string.Join('.', parts);
        var lastTwo = parts[^2] + "." + parts[^1];
        if (MultiLabelPublicSuffixes.Contains(lastTwo) && parts.Length >= 3)
            return parts[^3] + "." + lastTwo;
        return lastTwo;
    }

    private static string NormalizeSiteForClear(string? raw)
    {
        var value = (raw ?? "").Trim().ToLowerInvariant();
        if (value.Length == 0) return "";
        if (value.Contains("://", StringComparison.Ordinal) && Uri.TryCreate(value, UriKind.Absolute, out var uri))
            value = uri.Host;
        value = value.Trim('.', '[', ']');
        if (value.StartsWith("www.", StringComparison.Ordinal)) value = value[4..];
        if (value.Length == 0 || value.Length > 255) return "";
        foreach (var ch in value)
        {
            if (!(char.IsLetterOrDigit(ch) || ch == '.' || ch == '-' || ch == ':')) return "";
        }
        return SiteKeyForHost(value);
    }

    private CoreWebView2? FindReadyCore()
    {
        if (_activeTab != null && !_activeTab.IsClosed && _activeTab.CoreReady)
        {
            try { return _activeTab.Core; } catch { }
        }
        foreach (var t in _tabs)
        {
            if (t.IsClosed || !t.CoreReady || t.IsSuspended) continue;
            try { return t.Core; } catch { }
        }
        foreach (var t in _tabs)
        {
            if (t.IsClosed || !t.CoreReady) continue;
            try { return t.Core; } catch { }
        }
        return null;
    }

    private static async Task<List<CdpCookieInfo>> ReadAllCookiesAsync(CoreWebView2 core)
    {
        var json = await core.CallDevToolsProtocolMethodAsync("Storage.getCookies", "{}");
        var result = new List<CdpCookieInfo>();
        if (string.IsNullOrWhiteSpace(json)) return result;
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("cookies", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return result;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in arr.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object) continue;
            var name = c.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? (n.GetString() ?? "") : "";
            var domain = c.TryGetProperty("domain", out var d) && d.ValueKind == JsonValueKind.String ? (d.GetString() ?? "") : "";
            var path = c.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String ? (p.GetString() ?? "/") : "/";
            if (name.Length == 0 || domain.Length == 0) continue;
            var key = name + "\u0001" + domain + "\u0001" + path;
            if (!seen.Add(key)) continue;
            result.Add(new CdpCookieInfo { Name = name, Domain = domain, Path = string.IsNullOrEmpty(path) ? "/" : path });
        }
        return result;
    }

    private async Task<(List<SiteDataInfo> Sites, int TotalCookies, string Error)> GetSiteDataSnapshotAsync()
    {
        var profiles = CollectReadyProfiles();
        if (profiles.Count == 0) return (new List<SiteDataInfo>(), 0, "Нет активной вкладки WebView2");
        var grouped = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var total = 0;
        var errors = new List<string>();
        foreach (var (containerId, core) in profiles)
        {
            try
            {
                var cookies = await ReadAllCookiesAsync(core);
                total += cookies.Count;
                foreach (var c in cookies)
                {
                    var site = SiteKeyForHost(NormalizeCookieDomain(c.Domain));
                    if (site.Length == 0) continue;
                    grouped[site] = grouped.TryGetValue(site, out var count) ? count + 1 : 1;
                }
            }
            catch (Exception ex)
            {
                errors.Add(ex.Message);
                App.Log("SITE DATA LIST [" + (containerId.Length > 0 ? containerId : "default") + "]: " + ex.Message);
            }
        }
        var sites = grouped
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Take(500)
            .Select(kv => new SiteDataInfo { Site = kv.Key, Cookies = kv.Value })
            .ToList();
        var error = total == 0 && grouped.Count == 0 && errors.Count > 0 ? string.Join("; ", errors.Take(2)) : "";
        return (sites, total, error);
    }

    private static string OriginForHost(string scheme, string host)
    {
        var h = host.Trim().Trim('[', ']');
        if (h.Contains(':', StringComparison.Ordinal) && !h.StartsWith('[')) h = "[" + h + "]";
        return scheme + "://" + h;
    }

    private static void AddOriginForUrl(HashSet<string> origins, string site, string? rawUrl)
    {
        if (origins.Count >= 64) return;
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var u)) return;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return;
        if (!string.Equals(SiteKeyForHost(u.Host), site, StringComparison.OrdinalIgnoreCase)) return;
        try { origins.Add(u.GetLeftPart(UriPartial.Authority)); } catch { }
    }

    private List<string> BuildSiteOrigins(string site, IEnumerable<CdpCookieInfo> matchingCookies)
    {
        var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { site };
        if (!IPAddress.TryParse(site, out _) && site != "localhost" && !site.EndsWith(".localhost", StringComparison.Ordinal))
            hosts.Add("www." + site);
        foreach (var c in matchingCookies)
        {
            var h = NormalizeCookieDomain(c.Domain);
            if (h.Length > 0) hosts.Add(h);
        }

        var origins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in hosts)
        {
            origins.Add(OriginForHost("https", h));
            origins.Add(OriginForHost("http", h));
        }

        // Точные origin'ы с портами (важно для localhost/127.0.0.1) и поддомены берём из открытых вкладок и истории.
        try
        {
            foreach (var t in _tabs)
            {
                if (t.IsClosed) continue;
                AddOriginForUrl(origins, site, t.Url);
            }
        }
        catch { }
        try
        {
            foreach (var item in HistoryStore.Recent(1200))
            {
                AddOriginForUrl(origins, site, item.Url);
                if (origins.Count >= 64) break;
            }
        }
        catch { }

        return origins.Take(64).ToList();
    }

    private async Task HandleSiteDataRefreshAsync(BrowserTab tab)
    {
        if (tab.IsClosed) return;
        await PushClearStateAsync(tab);
    }

    private async Task HandleClearSiteDataAsync(BrowserTab tab, string? rawSite)
    {
        if (tab.IsClosed) return;
        var site = NormalizeSiteForClear(rawSite);
        if (site.Length == 0)
        {
            await PushClearStateAsync(tab, "Некорректный адрес сайта", ok: false);
            return;
        }
        var profiles = CollectReadyProfiles();
        if (profiles.Count == 0)
        {
            await PushClearStateAsync(tab, "Не удалось получить доступ к данным сайтов", ok: false);
            return;
        }

        var removed = 0;
        var storageCleared = 0;
        var errors = 0;
        // Чистим сайт во всех открытых профилях: общий профиль и каждый контейнер отдельно.
        foreach (var (containerId, core) in profiles)
        {
            try
            {
                var cookies = await ReadAllCookiesAsync(core);
                var matching = cookies
                    .Where(c => string.Equals(SiteKeyForHost(NormalizeCookieDomain(c.Domain)), site, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var manager = core.Profile.CookieManager;
                foreach (var c in matching)
                {
                    try
                    {
                        manager.DeleteCookiesWithDomainAndPath(c.Name, c.Domain, c.Path);
                        removed++;
                    }
                    catch (Exception ex)
                    {
                        errors++;
                        App.Log("SITE DATA COOKIE: " + ex.Message);
                    }
                }

                foreach (var origin in BuildSiteOrigins(site, matching))
                {
                    if (tab.IsClosed) break;
                    try
                    {
                        var payload = JsonSerializer.Serialize(new { origin, storageTypes = "all" });
                        await core.CallDevToolsProtocolMethodAsync("Storage.clearDataForOrigin", payload);
                        storageCleared++;
                    }
                    catch (Exception ex)
                    {
                        errors++;
                        App.Log("SITE DATA ORIGIN " + origin + ": " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                errors++;
                App.Log("SITE DATA CLEAR [" + (containerId.Length > 0 ? containerId : "default") + "] " + site + ": " + ex.Message);
            }
        }

        var ok = errors == 0 || removed > 0 || storageCleared > 0;
        var done = ok
            ? "Данные сайта " + site + " очищены" + (removed > 0 ? " · cookies: " + removed : "")
            : "Не удалось очистить данные сайта " + site;
        App.Log("SITE DATA CLEAR site=" + site + " cookies=" + removed + " origins=" + storageCleared + " errors=" + errors + " ok=" + (ok ? "1" : "0"));
        await PushClearStateAsync(tab, done, ok);
        foreach (var other in _tabs.ToList())
        {
            if (other.IsClosed || ReferenceEquals(other, tab) || !other.IsInternal) continue;
            if (string.Equals(AddressResolver.InternalViewOf(other.Url), "clear", StringComparison.OrdinalIgnoreCase))
                await PushClearStateAsync(other);
        }
        if (ok && !tab.IsClosed && ReferenceEquals(tab, _activeTab))
            ShowPageToast(tab, "Данные сайта " + site + " очищены");
    }

    private async Task HandleClearAllSiteDataAsync(BrowserTab tab)
    {
        if (tab.IsClosed) return;
        if (CollectReadyProfiles().Count == 0 && CollectContainerIds().Count == 0)
        {
            await PushClearStateAsync(tab, "Не удалось получить доступ к данным сайтов", ok: false);
            return;
        }
        var ok = true;
        var siteKinds = CoreWebView2BrowsingDataKinds.Cookies | CoreWebView2BrowsingDataKinds.AllSite;
        try
        {
            var result = await ClearAllProfilesAsync(siteKinds);
            ok = result.ok;
        }
        catch (Exception ex)
        {
            ok = false;
            App.Log("SITE DATA CLEAR ALL: " + ex.Message);
        }
        App.Log("SITE DATA CLEAR ALL ok=" + (ok ? "1" : "0"));
        await PushClearStateAsync(tab, ok ? "Все cookies и данные сайтов очищены" : "Не удалось очистить данные сайтов", ok);
        foreach (var other in _tabs.ToList())
        {
            if (other.IsClosed || ReferenceEquals(other, tab) || !other.IsInternal) continue;
            if (string.Equals(AddressResolver.InternalViewOf(other.Url), "clear", StringComparison.OrdinalIgnoreCase))
                await PushClearStateAsync(other);
        }
        if (ok && !tab.IsClosed && ReferenceEquals(tab, _activeTab))
            ShowPageToast(tab, "Cookies и данные сайтов очищены");
    }

    // ───────────────────────────── очистка при выходе ─────────────────────────────

    private bool HasClearOnExitWork() =>
        _settings.ClearOnExit &&
        (_settings.ClearOnExitSiteData || _settings.ClearOnExitCache || _settings.ClearOnExitHistory);

    private async Task RunClearOnExitBeforeCloseAsync()
    {
        try
        {
            await PerformClearOnExitAsync();
        }
        catch (Exception ex)
        {
            App.Log("CLEAR ON EXIT: " + ex.Message);
        }
        finally
        {
            _closeCleanupDone = true;
            try
            {
                if (Dispatcher.CheckAccess())
                {
                    try { Close(); } catch { }
                }
                else
                {
                    await Dispatcher.InvokeAsync(() =>
                    {
                        try { Close(); } catch { }
                    });
                }
            }
            catch
            {
                try { Close(); } catch { }
            }
        }
    }

    private async Task PerformClearOnExitAsync()
    {
        var webKinds = (CoreWebView2BrowsingDataKinds)0;
        var parts = new List<string>();
        if (_settings.ClearOnExitHistory)
        {
            HistoryStore.SealAndClear();
            webKinds |= CoreWebView2BrowsingDataKinds.BrowsingHistory;
            parts.Add("история");
        }
        if (_settings.ClearOnExitCache)
        {
            webKinds |= CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage;
            parts.Add("кэш");
        }
        if (_settings.ClearOnExitSiteData)
        {
            webKinds |= CoreWebView2BrowsingDataKinds.Cookies | CoreWebView2BrowsingDataKinds.AllSite;
            parts.Add("cookies и данные сайтов");
        }
        if (webKinds == 0)
        {
            App.Log("CLEAR ON EXIT: нечего очищать");
            return;
        }

        if (CollectReadyProfiles().Count > 0 || CollectContainerIds().Count > 0)
        {
            try
            {
                // ClearAllProfilesAsync сначала пишет маркеры всем профилям, поэтому даже
                // при таймауте очистка добьётся до первой навигации при следующем запуске.
                var clearTask = ClearAllProfilesAsync(webKinds);
                var finished = await Task.WhenAny(clearTask, Task.Delay(6000));
                if (finished == clearTask)
                {
                    var result = await clearTask;
                    if (!result.ok) App.Log("CLEAR ON EXIT: " + result.error);
                }
                else
                {
                    App.Log("CLEAR ON EXIT: таймаут WebView2");
                }
            }
            catch (Exception ex)
            {
                App.Log("CLEAR ON EXIT WEBVIEW: " + ex.Message);
            }
        }
        else
        {
            // Профилей нет в памяти — всё равно помечаем, чтобы очистить при следующем запуске.
            MarkDefaultPendingClear(webKinds);
            MarkAllContainersPending(webKinds);
            App.Log("CLEAR ON EXIT: WebView2 ещё не готов");
        }
        App.Log("CLEAR ON EXIT done: " + string.Join(", ", parts));
    }

    /// <summary>Best-effort очистка, когда закрытие нельзя отменить (завершение сеанса Windows).</summary>
    private void BeginUncancellableCloseCleanup()
    {
        if (!_settings.ClearOnExit || _closeCleanupDone) return;
        _closeCleanupDone = true;
        var webKinds = (CoreWebView2BrowsingDataKinds)0;
        if (_settings.ClearOnExitHistory)
        {
            try { HistoryStore.SealAndClear(); } catch { }
            webKinds |= CoreWebView2BrowsingDataKinds.BrowsingHistory;
        }
        if (_settings.ClearOnExitCache) webKinds |= CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage;
        if (_settings.ClearOnExitSiteData) webKinds |= CoreWebView2BrowsingDataKinds.Cookies | CoreWebView2BrowsingDataKinds.AllSite;
        if (webKinds == 0) return;
        try
        {
            _ = ClearAllProfilesAsync(webKinds);
        }
        catch (Exception ex)
        {
            App.Log("CLEAR ON EXIT FAST: " + ex.Message);
        }
    }
}
