using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Astra.Services;
using Microsoft.Web.WebView2.Core;
using IOPath = System.IO.Path;

namespace Astra;

/// <summary>
/// Мост пользовательских скриптов (GM_*), внедрение бандлов на вкладки и динамические пункты меню.
/// Все сообщения со страницы проверяются: HMAC-токен скрипта, включённость, соответствие URL,
/// @connect для сетевых запросов, ограничения размера и времени.
/// </summary>
public partial class MainWindow
{
    private sealed class GmMenuEntry
    {
        public Guid TabId { get; init; }
        public string ScriptId { get; init; } = "";
        public string ScriptName { get; init; } = "";
        public string MenuId { get; init; } = "";
        public string Caption { get; init; } = "";
    }

    private const int GmMaxXhrBytes = 8 * 1024 * 1024;
    private const long GmMaxDownloadBytes = 256L * 1024 * 1024;
    private const int GmMaxRedirects = 5;

    private readonly List<GmMenuEntry> _gmMenus = new();
    private readonly HashSet<Guid> _gmOpenedTabIds = new();
    private static readonly SemaphoreSlim GmXhrGate = new(6, 6);
    private static readonly SemaphoreSlim GmDownloadGate = new(3, 3);
    private static readonly HttpClient GmHttp = CreateGmHttpClient();
    private DispatcherTimer? _extRefreshTimer;

    // Значения GM_* попадают в бандл, внедряемый при создании документа: после их изменения
    // обновляем бандлы вкладок (с небольшой задержкой, чтобы серия записей не плодила переинъекции).
    private void ScheduleExtensionRefresh()
    {
        if (_extRefreshTimer == null)
        {
            _extRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _extRefreshTimer.Tick += (_, _) =>
            {
                _extRefreshTimer!.Stop();
                _ = RefreshExtensionInjectionsAsync();
            };
        }
        _extRefreshTimer.Stop();
        _extRefreshTimer.Start();
    }

    private static HttpClient CreateGmHttpClient()
    {
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { }
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        try
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        }
        catch { }
        return client;
    }

    // ───────────────────────────── внедрение бандлов ─────────────────────────────

    private async Task ApplyTabInjectionsAsync(BrowserTab tab)
    {
        if (tab.IsClosed || !tab.CoreReady) return;
        await tab.InjectionGate.WaitAsync();
        try
        {
            if (tab.IsClosed || !tab.CoreReady) return;
            var core = tab.Core;

            // Пользовательские скрипты (только обычные вкладки).
            string? extBundle = null;
            if (!tab.IsPrivate && _settings.UserscriptsEnabled)
            {
                try { extBundle = UserscriptService.BuildInjectionScript(true); }
                catch (Exception ex) { App.Log("EXT BUILD: " + ex.Message); }
            }
            if (!string.Equals(extBundle, tab.ExtBundle, StringComparison.Ordinal))
            {
                if (!string.IsNullOrEmpty(tab.ExtScriptId))
                {
                    try { core.RemoveScriptToExecuteOnDocumentCreated(tab.ExtScriptId); } catch { }
                    tab.ExtScriptId = null;
                }
                tab.ExtBundle = extBundle;
                if (!string.IsNullOrEmpty(extBundle))
                {
                    try { tab.ExtScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(extBundle); }
                    catch (Exception ex)
                    {
                        App.Log("EXT INJECT: " + ex.Message);
                        tab.ExtBundle = null;
                        tab.ExtScriptId = null;
                    }
                }
            }

            // Менеджер паролей на страницах (обычные вкладки, только http/https, только верхний фрейм).
            string? vaultBundle = null;
            if (!tab.IsPrivate)
            {
                if (string.IsNullOrEmpty(tab.VaultSecret)) tab.VaultSecret = NewVaultSecret();
                vaultBundle = VaultScripts.BuildScript(JsonSerializer.Serialize(tab.VaultSecret));
            }
            if (!string.Equals(vaultBundle, tab.VaultBundle, StringComparison.Ordinal))
            {
                if (!string.IsNullOrEmpty(tab.VaultScriptId))
                {
                    try { core.RemoveScriptToExecuteOnDocumentCreated(tab.VaultScriptId); } catch { }
                    tab.VaultScriptId = null;
                }
                tab.VaultBundle = vaultBundle;
                if (!string.IsNullOrEmpty(vaultBundle))
                {
                    try { tab.VaultScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(vaultBundle); }
                    catch (Exception ex)
                    {
                        App.Log("VAULT INJECT: " + ex.Message);
                        tab.VaultBundle = null;
                        tab.VaultScriptId = null;
                    }
                }
            }
        }
        finally
        {
            try { tab.InjectionGate.Release(); } catch { }
        }
    }

    private async Task RefreshExtensionInjectionsAsync()
    {
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || !t.CoreReady) continue;
            try { await ApplyTabInjectionsAsync(t); }
            catch (Exception ex) { App.Log("EXT REFRESH: " + ex.Message); }
        }
    }

    private void AttachTabFrame(BrowserTab tab, CoreWebView2Frame frame)
    {
        try
        {
            frame.WebMessageReceived += (_, e) =>
            {
                if (tab.IsClosed || tab.IsPrivate) return;
                try
                {
                    var json = e.WebMessageAsJson;
                    if (string.IsNullOrWhiteSpace(json)) return;
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) return;
                    if (root.TryGetProperty("rb", out var rbEl) && rbEl.ValueKind == JsonValueKind.String && rbEl.GetString() == "gm")
                    {
                        HandleGmMessage(tab, root, e.Source, script => { _ = ExecuteFrameScriptSafe(frame, script); });
                    }
                }
                catch (Exception ex)
                {
                    App.Log("FRAME MESSAGE: " + ex.Message);
                }
            };
        }
        catch { }
    }

    private static async Task ExecuteFrameScriptSafe(CoreWebView2Frame frame, string script)
    {
        try { await frame.ExecuteScriptAsync(script); }
        catch { }
    }

    // ───────────────────────────── сообщения GM_* ─────────────────────────────

    private void HandleGmMessage(BrowserTab tab, JsonElement root, string? source, Action<string> send)
    {
        if (tab.IsClosed || tab.IsPrivate || !_settings.UserscriptsEnabled) return;

        var scriptId = JsonStr(root, "script");
        var token = JsonStr(root, "token");
        if (scriptId.Length == 0 || scriptId.Length > 128) return;
        if (!UserscriptService.VerifyToken(scriptId, token)) return;

        var script = UserscriptService.Get(scriptId);
        if (script == null || !script.Enabled) return;

        var pageUrl = NormalizeHttpSource(tab, source);
        if (pageUrl.Length == 0) return;
        if (!UserscriptService.MatchesUrl(script, pageUrl)) return;

        var pageHost = UserscriptService.HostOf(pageUrl);
        var pageOrigin = UserscriptService.CanonOrigin(pageUrl);
        if (pageHost.Length == 0) return;

        var op = JsonStr(root, "op");
        switch (op)
        {
            case "setValue":
            {
                var key = JsonStr(root, "key");
                if (key.Length == 0 || key.Length > 256) return;
                var value = root.TryGetProperty("value", out var valEl) ? valEl.Clone() : JsonSerializer.SerializeToElement<object?>(null);
                var (ok, error) = UserscriptService.SetValue(scriptId, key, value);
                if (!ok) { App.Log("GM SETVALUE " + script.Name + ": " + error); return; }
                BroadcastGmValue(tab.Id, scriptId, key, value, false);
                ScheduleExtensionRefresh();
                break;
            }
            case "deleteValue":
            {
                var key = JsonStr(root, "key");
                if (key.Length == 0 || key.Length > 256) return;
                UserscriptService.DeleteValue(scriptId, key);
                BroadcastGmValue(tab.Id, scriptId, key, default, true);
                ScheduleExtensionRefresh();
                break;
            }
            case "error":
            {
                var message = JsonStr(root, "message");
                UserscriptService.RecordError(scriptId, message.Length > 0 ? message : "script error");
                break;
            }
            case "xhr":
                // JsonDocument, из которого получен root, освобождается сразу после выхода из
                // OnWebMessageReceived — асинхронному обработчику нужна собственная копия.
                _ = HandleGmXhrAsync(tab, script, pageUrl, pageHost, pageOrigin, root.Clone(), send);
                break;
            case "download":
                _ = HandleGmDownloadAsync(tab, script, pageUrl, pageHost, pageOrigin, root.Clone(), send);
                break;
            case "openTab":
                _ = HandleGmOpenTabAsync(root.Clone(), pageUrl, send);
                break;
            case "closeTab":
                HandleGmCloseTab(root);
                break;
            case "menu":
                HandleGmMenuAdd(tab, script, root);
                break;
            case "menuRemove":
                HandleGmMenuRemove(tab, scriptId, root);
                break;
        }
    }

    private void BroadcastGmValue(Guid exceptTabId, string scriptId, string key, JsonElement value, bool deleted)
    {
        try
        {
            var payloadScript = deleted
                ? UserscriptService.BuildDispatchScript(new { type = "value", script = scriptId, key, deleted = true })
                : UserscriptService.BuildDispatchScript(new { type = "value", script = scriptId, key, value, deleted = false });
            foreach (var t in _tabs.ToList())
            {
                if (t.IsClosed || !t.CoreReady || t.IsPrivate || t.Id == exceptTabId) continue;
                if (string.IsNullOrEmpty(t.ExtScriptId)) continue;
                _ = ExecuteScriptSafe(t, payloadScript);
            }
        }
        catch (Exception ex)
        {
            App.Log("GM VALUE BROADCAST: " + ex.Message);
        }
    }

    // ───────────────────────────── динамические пункты меню ─────────────────────────────

    private void ClearGmMenusForTab(BrowserTab tab)
    {
        try
        {
            var removed = _gmMenus.RemoveAll(m => m.TabId == tab.Id);
            if (removed > 0 && ReferenceEquals(tab, _activeTab) && MenuPopup != null && MenuPopup.IsOpen)
                RebuildGmMenu();
        }
        catch { }
    }

    private void HandleGmMenuAdd(BrowserTab tab, UserScriptRecord script, JsonElement root)
    {
        var id = JsonStr(root, "id");
        if (id.Length == 0 || id.Length > 64) return;
        var caption = JsonStr(root, "caption").Replace("\r", " ").Replace("\n", " ").Trim();
        if (caption.Length == 0) return;
        if (caption.Length > 80) caption = caption[..79] + "…";
        if (_gmMenus.Count(m => m.TabId == tab.Id) >= 30) return;
        _gmMenus.RemoveAll(m => m.TabId == tab.Id && m.ScriptId == script.Id && m.MenuId == id);
        _gmMenus.Add(new GmMenuEntry
        {
            TabId = tab.Id, ScriptId = script.Id, ScriptName = script.Name ?? "", MenuId = id, Caption = caption
        });
        if (ReferenceEquals(tab, _activeTab) && MenuPopup.IsOpen) RebuildGmMenu();
    }

    private void HandleGmMenuRemove(BrowserTab tab, string scriptId, JsonElement root)
    {
        var id = JsonStr(root, "id");
        if (id.Length == 0) return;
        var removed = _gmMenus.RemoveAll(m => m.TabId == tab.Id && m.ScriptId == scriptId && m.MenuId == id);
        if (removed > 0 && ReferenceEquals(tab, _activeTab) && MenuPopup.IsOpen) RebuildGmMenu();
    }

    private void RebuildGmMenu()
    {
        if (GmMenuPanel == null || GmMenuSeparator == null) return;
        try
        {
            GmMenuPanel.Children.Clear();
            var tab = _activeTab;
            var entries = tab == null ? new List<GmMenuEntry>() : _gmMenus.Where(m => m.TabId == tab.Id).ToList();
            GmMenuSeparator.Visibility = entries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (entries.Count == 0) return;

            foreach (var entry in entries.Take(24))
            {
                var captured = entry;
                var btn = new Button
                {
                    Style = (Style)FindResource("MenuItemStyle"),
                    Content = BuildGmMenuContent(entry),
                    ToolTip = entry.Caption
                };
                btn.Click += (_, e) =>
                {
                    e.Handled = true;
                    MenuPopup.IsOpen = false;
                    DispatchGmMenuCommand(captured);
                };
                GmMenuPanel.Children.Add(btn);
            }
        }
        catch (Exception ex)
        {
            App.Log("GM MENU: " + ex.Message);
        }
    }

    private FrameworkElement BuildGmMenuContent(GmMenuEntry entry)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new TextBlock
        {
            Text = "›",
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentInkBrush");
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);

        var caption = new TextBlock
        {
            Text = entry.Caption,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        Grid.SetColumn(caption, 1);
        grid.Children.Add(caption);

        if (!string.IsNullOrWhiteSpace(entry.ScriptName))
        {
            var name = new TextBlock
            {
                Text = entry.ScriptName,
                FontSize = 10.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
                MaxWidth = 116,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap
            };
            name.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            Grid.SetColumn(name, 2);
            grid.Children.Add(name);
        }
        return grid;
    }

    private void DispatchGmMenuCommand(GmMenuEntry entry)
    {
        var tab = _tabs.FirstOrDefault(t => t.Id == entry.TabId && !t.IsClosed && t.CoreReady);
        if (tab == null) return;
        var script = UserscriptService.BuildDispatchScript(new { type = "menuCommand", script = entry.ScriptId, id = entry.MenuId });
        _ = ExecuteScriptSafe(tab, script);
    }

    // ───────────────────────────── GM_openInTab / closeTab ─────────────────────────────

    private async Task HandleGmOpenTabAsync(JsonElement root, string pageUrl, Action<string> send)
    {
        var reqId = JsonStr(root, "reqId");
        if (reqId.Length == 0 || reqId.Length > 64) return;
        var raw = JsonStr(root, "url").Trim();
        var active = JsonBool(root, "active", true);

        string? url = null;
        if (raw.Length > 0 && raw.Length <= 2048)
        {
            if (Uri.TryCreate(raw, UriKind.Absolute, out var abs))
            {
                if (abs.Scheme == Uri.UriSchemeHttp || abs.Scheme == Uri.UriSchemeHttps) url = abs.AbsoluteUri;
            }
            else
            {
                try
                {
                    if (Uri.TryCreate(new Uri(pageUrl), raw, out var rel) &&
                        (rel.Scheme == Uri.UriSchemeHttp || rel.Scheme == Uri.UriSchemeHttps))
                        url = rel.AbsoluteUri;
                }
                catch { }
            }
        }

        string? id = null;
        try
        {
            if (url != null)
            {
                var newTab = await CreateTabAsync(url, activate: active);
                if (newTab != null)
                {
                    _gmOpenedTabIds.Add(newTab.Id);
                    id = newTab.Id.ToString();
                }
            }
        }
        catch (Exception ex)
        {
            App.Log("GM OPENTAB: " + ex.Message);
        }
        try { send(UserscriptService.BuildDispatchScript(new { type = "openTab", reqId, id })); }
        catch { }
    }

    private void HandleGmCloseTab(JsonElement root)
    {
        var id = JsonStr(root, "id");
        if (!Guid.TryParse(id, out var gid)) return;
        if (!_gmOpenedTabIds.Remove(gid)) return;
        var tab = _tabs.FirstOrDefault(t => t.Id == gid && !t.IsClosed);
        if (tab != null) CloseTab(tab);
    }

    // ───────────────────────────── GM_xmlhttpRequest ─────────────────────────────

    private static bool IsForbiddenGmRequestHeader(string name) => name.ToLowerInvariant() switch
    {
        "host" or "content-length" or "connection" or "transfer-encoding" or "upgrade" or "keep-alive"
            or "proxy-connection" or "te" or "trailer" or "cookie" or "accept-encoding" => true,
        _ => false
    };

    private static List<KeyValuePair<string, string>> ParseGmHeaders(JsonElement root)
    {
        var list = new List<KeyValuePair<string, string>>();
        if (!root.TryGetProperty("headers", out var h) || h.ValueKind != JsonValueKind.Object) return list;
        foreach (var p in h.EnumerateObject())
        {
            if (list.Count >= 64) break;
            var name = (p.Name ?? "").Trim();
            if (name.Length == 0 || name.Length > 128) continue;
            string val;
            switch (p.Value.ValueKind)
            {
                case JsonValueKind.String: val = p.Value.GetString() ?? ""; break;
                case JsonValueKind.Number: val = p.Value.GetRawText(); break;
                case JsonValueKind.True: val = "true"; break;
                case JsonValueKind.False: val = "false"; break;
                default: continue;
            }
            if (val.Length > 8192) val = val[..8192];
            list.Add(new KeyValuePair<string, string>(name, val));
        }
        return list;
    }

    private async Task<string> GetCookieHeaderAsync(BrowserTab tab, Uri uri)
    {
        try
        {
            if (tab.IsClosed || !tab.CoreReady) return "";
            var cookies = await tab.Core.CookieManager.GetCookiesAsync(uri.AbsoluteUri);
            if (cookies == null || cookies.Count == 0) return "";
            var sb = new StringBuilder();
            foreach (var c in cookies)
            {
                if (string.IsNullOrEmpty(c.Name)) continue;
                if (sb.Length > 0) sb.Append("; ");
                sb.Append(c.Name).Append('=').Append(c.Value ?? "");
                if (sb.Length > 16384) break;
            }
            return sb.ToString();
        }
        catch
        {
            return "";
        }
    }

    private static Dictionary<string, string> CollectResponseHeaders(HttpResponseMessage resp)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(HttpHeaders? hs)
        {
            if (hs == null) return;
            foreach (var kv in hs)
            {
                var key = kv.Key.ToLowerInvariant();
                if (key == "set-cookie") continue;
                var val = string.Join(", ", kv.Value);
                if (map.TryGetValue(key, out var prev)) map[key] = prev + ", " + val;
                else map[key] = val;
            }
        }
        Add(resp.Headers);
        Add(resp.Content?.Headers);
        return map;
    }

    private static string DecodeResponseText(byte[] bytes, string? charset)
    {
        if (bytes.Length == 0) return "";
        try
        {
            if (!string.IsNullOrWhiteSpace(charset))
            {
                var cs = charset.Trim().Trim('"');
                if (cs.Length > 0) return Encoding.GetEncoding(cs).GetString(bytes);
            }
        }
        catch { }
        return Encoding.UTF8.GetString(bytes);
    }

    private static void TryAddResponseHeader(HttpRequestMessage req, string name, string value)
    {
        if (string.Equals(name, "content-type", StringComparison.OrdinalIgnoreCase))
        {
            if (req.Content != null)
            {
                req.Content.Headers.Remove("Content-Type");
                req.Content.Headers.TryAddWithoutValidation("Content-Type", value);
            }
            return;
        }
        if (!req.Headers.TryAddWithoutValidation(name, value) && req.Content != null)
            req.Content.Headers.TryAddWithoutValidation(name, value);
    }

    private async Task HandleGmXhrAsync(BrowserTab tab, UserScriptRecord script, string pageUrl, string pageHost, string pageOrigin, JsonElement root, Action<string> send)
    {
        var reqId = JsonStr(root, "reqId");
        if (reqId.Length == 0 || reqId.Length > 64) return;
        void Emit(object payload) { try { send(UserscriptService.BuildDispatchScript(payload)); } catch { } }
        void Fail(string ev, string error) => Emit(new { type = "xhr", reqId, @event = ev, error = string.IsNullOrEmpty(error) ? ev : error });

        var gate = false;
        CancellationTokenSource? cts = null;
        try
        {
            var rawUrl = JsonStr(root, "url").Trim();
            if (rawUrl.Length == 0 || rawUrl.Length > 8192) { Fail("error", "invalid url"); return; }
            Uri? uri = null;
            if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out uri))
            {
                try
                {
                    if (Uri.TryCreate(new Uri(pageUrl), rawUrl, out var rel)) uri = rel;
                }
                catch { uri = null; }
            }
            if (uri == null || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                Fail("error", "invalid or unsupported url");
                return;
            }

            var methodText = JsonStr(root, "method").Trim().ToUpperInvariant();
            if (methodText.Length == 0) methodText = "GET";
            if (methodText.Length > 16 || methodText.Any(ch => !(ch >= 'A' && ch <= 'Z') && ch != '-' && ch != '_'))
            {
                Fail("error", "invalid method");
                return;
            }
            HttpMethod method;
            try { method = new HttpMethod(methodText); }
            catch { Fail("error", "invalid method"); return; }

            var data = JsonStr(root, "data");
            var body = data.Length > 0 ? Encoding.UTF8.GetBytes(data) : null;
            var reqHeaders = ParseGmHeaders(root);
            var cookiesWanted = JsonBool(root, "cookies", false);
            var user = JsonStr(root, "user");
            var pass = JsonStr(root, "password");
            if (user.Length > 256) user = user[..256];
            if (pass.Length > 256) pass = pass[..256];

            var timeoutMs = JsonInt(root, "timeout", 0);
            if (timeoutMs <= 0) timeoutMs = 30000;
            timeoutMs = Math.Clamp(timeoutMs, 1000, 30000);

            cts = new CancellationTokenSource(timeoutMs);
            await GmXhrGate.WaitAsync(cts.Token);
            gate = true;

            HttpResponseMessage? resp = null;
            HttpRequestMessage? req = null;
            var currentUri = uri;
            var currentMethod = method;
            var currentBody = body;
            try
            {
                for (var hop = 0; hop <= GmMaxRedirects; hop++)
                {
                    if (!UserscriptService.ConnectAllows(script, currentUri.Host, pageHost))
                    {
                        Fail("error", "GM_xmlhttpRequest: @connect не разрешает доступ к " + currentUri.Host);
                        return;
                    }

                    req?.Dispose();
                    req = new HttpRequestMessage(currentMethod, currentUri);
                    var hasBody = currentBody != null && currentBody.Length > 0 &&
                                  currentMethod != HttpMethod.Get && currentMethod != HttpMethod.Head && currentMethod != HttpMethod.Trace;
                    if (hasBody) req.Content = new ByteArrayContent(currentBody!);

                    var hasContentType = false;
                    var hasAuth = false;
                    foreach (var kv in reqHeaders)
                    {
                        if (IsForbiddenGmRequestHeader(kv.Key)) continue;
                        if (string.Equals(kv.Key, "content-type", StringComparison.OrdinalIgnoreCase))
                        {
                            if (req.Content != null)
                            {
                                req.Content.Headers.Remove("Content-Type");
                                hasContentType = req.Content.Headers.TryAddWithoutValidation("Content-Type", kv.Value);
                            }
                            continue;
                        }
                        if (string.Equals(kv.Key, "authorization", StringComparison.OrdinalIgnoreCase)) hasAuth = true;
                        TryAddResponseHeader(req, kv.Key, kv.Value);
                    }
                    if (req.Content != null && !hasContentType)
                        req.Content.Headers.TryAddWithoutValidation("Content-Type", "text/plain; charset=utf-8");
                    if (user.Length > 0 && !hasAuth)
                        req.Headers.TryAddWithoutValidation("Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + pass)));

                    if (cookiesWanted &&
                        (_settings.UserscriptCookies ||
                         string.Equals(UserscriptService.CanonOrigin(currentUri.AbsoluteUri), pageOrigin, StringComparison.OrdinalIgnoreCase)))
                    {
                        var cookieHeader = await GetCookieHeaderAsync(tab, currentUri);
                        if (cookieHeader.Length > 0) req.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
                    }

                    resp = await GmHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                    var code = (int)resp.StatusCode;
                    if ((code == 301 || code == 302 || code == 303 || code == 307 || code == 308) &&
                        resp.Headers.Location != null && hop < GmMaxRedirects)
                    {
                        ApplyResponseCookies(tab, currentUri, resp);
                        Uri? next = null;
                        try { next = resp.Headers.Location.IsAbsoluteUri ? resp.Headers.Location : new Uri(currentUri, resp.Headers.Location); }
                        catch { next = null; }
                        if (next == null || (next.Scheme != Uri.UriSchemeHttp && next.Scheme != Uri.UriSchemeHttps))
                        {
                            Fail("error", "invalid redirect");
                            return;
                        }
                        if (code == 303 || ((code == 301 || code == 302) && currentMethod == HttpMethod.Post))
                        {
                            currentMethod = HttpMethod.Get;
                            currentBody = null;
                        }
                        resp.Dispose();
                        resp = null;
                        currentUri = next;
                        continue;
                    }
                    break;
                }

                if (resp == null)
                {
                    Fail("error", "too many redirects");
                    return;
                }

                using (resp)
                {
                    ApplyResponseCookies(tab, currentUri, resp);
                    var respHeaders = CollectResponseHeaders(resp);
                    var status = (int)resp.StatusCode;
                    var statusText = resp.ReasonPhrase ?? "";
                    var finalUrl = currentUri.AbsoluteUri;
                    Emit(new { type = "xhr", reqId, @event = "headers", status, statusText, finalUrl, headers = respHeaders });

                    var total = resp.Content?.Headers.ContentLength ?? 0;
                    var responseType = JsonStr(root, "responseType").ToLowerInvariant();
                    var wantB64 = responseType is "arraybuffer" or "blob";
                    using var ms = new MemoryStream();
                    long loaded = 0;
                    long lastSent = 0;
                    long lastTick = 0;

                    if (resp.Content != null)
                    {
                        await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token);
                        var buf = new byte[32768];
                        while (true)
                        {
                            var n = await stream.ReadAsync(buf.AsMemory(0, buf.Length), cts.Token);
                            if (n <= 0) break;
                            loaded += n;
                            if (loaded > GmMaxXhrBytes)
                            {
                                Fail("error", "response too large");
                                return;
                            }
                            ms.Write(buf, 0, n);
                            if (total > 0 && loaded != lastSent)
                            {
                                var now = Environment.TickCount64;
                                if (now - lastTick >= 120 || loaded >= total)
                                {
                                    lastTick = now;
                                    lastSent = loaded;
                                    Emit(new { type = "xhr", reqId, @event = "progress", loaded, total });
                                }
                            }
                        }
                    }

                    var bytes = ms.ToArray();
                    var contentType = resp.Content?.Headers.ContentType?.ToString() ?? "";
                    var text = "";
                    var b64 = "";
                    if (wantB64) b64 = Convert.ToBase64String(bytes);
                    else text = DecodeResponseText(bytes, resp.Content?.Headers.ContentType?.CharSet);
                    Emit(new
                    {
                        type = "xhr", reqId, @event = "load", status, statusText, finalUrl, headers = respHeaders,
                        text, b64, contentType, loaded = (long)bytes.Length, total = total > 0 ? total : bytes.Length
                    });
                }
            }
            finally
            {
                resp?.Dispose();
                req?.Dispose();
            }
        }
        catch (OperationCanceledException) when (cts != null && cts.IsCancellationRequested)
        {
            Fail("timeout", "timeout");
        }
        catch (Exception ex)
        {
            Fail("error", ex.Message);
        }
        finally
        {
            if (gate) { try { GmXhrGate.Release(); } catch { } }
            cts?.Dispose();
        }
    }

    // ───────────────────────────── cookies из ответов GM_xhr ─────────────────────────────

    private void ApplyResponseCookies(BrowserTab tab, Uri requestUri, HttpResponseMessage resp)
    {
        try
        {
            if (tab.IsClosed || !tab.CoreReady) return;
            if (!resp.Headers.TryGetValues("Set-Cookie", out var values)) return;
            foreach (var raw in values)
            {
                if (string.IsNullOrWhiteSpace(raw) || raw.Length > 8192) continue;
                ApplySetCookie(tab, requestUri, raw);
            }
        }
        catch { }
    }

    private static string DefaultCookiePath(Uri uri)
    {
        var p = uri.AbsolutePath;
        if (string.IsNullOrEmpty(p) || p[0] != '/') return "/";
        var idx = p.LastIndexOf('/');
        return idx <= 0 ? "/" : p[..idx];
    }

    private void ApplySetCookie(BrowserTab tab, Uri requestUri, string header)
    {
        try
        {
            var parts = header.Split(';');
            if (parts.Length == 0) return;
            var first = parts[0];
            var eq = first.IndexOf('=');
            if (eq <= 0) return;
            var name = first[..eq].Trim();
            var value = first[(eq + 1)..].Trim();
            if (name.Length == 0 || name.Length > 256 || value.Length > 4096) return;

            var domain = requestUri.Host;
            var path = DefaultCookiePath(requestUri);
            var secure = false;
            var httpOnly = false;
            var sameSite = "";
            DateTime? expires = null;
            long maxAge = long.MinValue;

            for (var i = 1; i < parts.Length; i++)
            {
                var p = parts[i].Trim();
                if (p.Length == 0) continue;
                var pe = p.IndexOf('=');
                var key = (pe >= 0 ? p[..pe] : p).Trim().ToLowerInvariant();
                var val = pe >= 0 ? p[(pe + 1)..].Trim() : "";
                switch (key)
                {
                    case "domain":
                        if (val.Length > 0 && val.Length <= 255)
                        {
                            var d = val.TrimStart('.').ToLowerInvariant();
                            if (d.Length > 0) domain = d;
                        }
                        break;
                    case "path":
                        if (val.StartsWith('/') && val.Length <= 1024 && !val.Contains('\n') && !val.Contains('\r')) path = val;
                        break;
                    case "expires":
                        if (DateTime.TryParse(val, CultureInfo.InvariantCulture,
                                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt))
                            expires = dt;
                        break;
                    case "max-age":
                        if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ma)) maxAge = ma;
                        break;
                    case "secure":
                        secure = true;
                        break;
                    case "httponly":
                        httpOnly = true;
                        break;
                    case "samesite":
                        sameSite = val.ToLowerInvariant();
                        break;
                }
            }

            var manager = tab.Core.CookieManager;
            var cookie = manager.CreateCookie(name, value, domain, path);
            if (cookie == null) return;
            try { cookie.IsSecure = secure; } catch { }
            try { cookie.IsHttpOnly = httpOnly; } catch { }
            try
            {
                var kind = sameSite == "strict" ? CoreWebView2CookieSameSiteKind.Strict
                    : sameSite == "none" ? CoreWebView2CookieSameSiteKind.None
                    : CoreWebView2CookieSameSiteKind.Lax;
                if (kind == CoreWebView2CookieSameSiteKind.None && !secure) kind = CoreWebView2CookieSameSiteKind.Lax;
                cookie.SameSite = kind;
            }
            catch { }
            try
            {
                if (maxAge != long.MinValue)
                {
                    var now = DateTime.UtcNow;
                    expires = maxAge <= 0 ? now.AddDays(-1) : now.AddSeconds(Math.Min(maxAge, 400L * 24 * 3600));
                }
                if (expires.HasValue) cookie.Expires = expires.Value.ToUniversalTime();
            }
            catch { }
            manager.AddOrUpdateCookie(cookie);
        }
        catch { }
    }

    // ───────────────────────────── GM_download ─────────────────────────────

    private static string DownloadsDir()
    {
        try
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(profile)) return IOPath.Combine(profile, "Downloads");
        }
        catch { }
        return IOPath.Combine(SettingsStore.DataDir, "Downloads");
    }

    private static string SanitizeFileName(string? name, Uri uri)
    {
        var s = (name ?? "").Trim();
        if (s.Length == 0)
        {
            try { s = Uri.UnescapeDataString(IOPath.GetFileName(uri.AbsolutePath)); }
            catch { s = ""; }
        }
        s = s.Replace('\\', '_').Replace('/', '_');
        var invalid = IOPath.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (var ch in s)
        {
            if (ch < 32 || Array.IndexOf(invalid, ch) >= 0) sb.Append('_');
            else sb.Append(ch);
        }
        s = sb.ToString().Trim().TrimEnd('.');
        if (s.Length == 0 || s == "." || s == "..") s = "download";
        if (s.Length > 120)
        {
            var ext = IOPath.GetExtension(s);
            if (ext.Length > 20) ext = "";
            s = s[..(120 - ext.Length)] + ext;
        }
        var stem = IOPath.GetFileNameWithoutExtension(s).ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && char.IsDigit(stem[3])))
            s = "_" + s;
        return s;
    }

    private static string UniqueDownloadPath(string dir, string fileName)
    {
        var stem = IOPath.GetFileNameWithoutExtension(fileName);
        var ext = IOPath.GetExtension(fileName);
        var candidate = IOPath.Combine(dir, fileName);
        for (var i = 1; i < 1000 && File.Exists(candidate); i++)
            candidate = IOPath.Combine(dir, stem + " (" + i + ")" + ext);
        return candidate;
    }

    private async Task HandleGmDownloadAsync(BrowserTab tab, UserScriptRecord script, string pageUrl, string pageHost, string pageOrigin, JsonElement root, Action<string> send)
    {
        var reqId = JsonStr(root, "reqId");
        if (reqId.Length == 0 || reqId.Length > 64) return;
        void Emit(object payload) { try { send(UserscriptService.BuildDispatchScript(payload)); } catch { } }
        void Fail(string ev, string error) => Emit(new { type = "download", reqId, @event = ev, error = string.IsNullOrEmpty(error) ? ev : error });

        var gate = false;
        string? partPath = null;
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        try
        {
            var rawUrl = JsonStr(root, "url").Trim();
            if (rawUrl.Length == 0 || rawUrl.Length > 8192) { Fail("error", "invalid url"); return; }
            Uri? uri = null;
            if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out uri))
            {
                try
                {
                    if (Uri.TryCreate(new Uri(pageUrl), rawUrl, out var rel)) uri = rel;
                }
                catch { uri = null; }
            }
            if (uri == null || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                Fail("error", "invalid or unsupported url");
                return;
            }

            var reqHeaders = ParseGmHeaders(root);
            var sanitized = SanitizeFileName(JsonStr(root, "name"), uri);
            var dir = DownloadsDir();
            try { Directory.CreateDirectory(dir); } catch { }

            string? filePath;
            if (JsonBool(root, "saveAs", false))
            {
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "Сохранить файл",
                    FileName = sanitized,
                    InitialDirectory = dir,
                    OverwritePrompt = true,
                    AddExtension = true
                };
                if (dlg.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dlg.FileName))
                {
                    Fail("error", "canceled");
                    return;
                }
                filePath = dlg.FileName;
            }
            else
            {
                filePath = UniqueDownloadPath(dir, sanitized);
            }

            await GmDownloadGate.WaitAsync(cts.Token);
            gate = true;

            var currentUri = uri;
            var sendCookies = _settings.UserscriptCookies ||
                              string.Equals(UserscriptService.CanonOrigin(uri.AbsoluteUri), pageOrigin, StringComparison.OrdinalIgnoreCase);
            HttpResponseMessage? resp = null;
            HttpRequestMessage? dlReq = null;
            try
            {
                for (var hop = 0; hop <= GmMaxRedirects; hop++)
                {
                    if (!UserscriptService.ConnectAllows(script, currentUri.Host, pageHost))
                    {
                        Fail("error", "GM_download: @connect не разрешает доступ к " + currentUri.Host);
                        return;
                    }
                    dlReq?.Dispose();
                    dlReq = new HttpRequestMessage(HttpMethod.Get, currentUri);
                    foreach (var kv in reqHeaders)
                    {
                        if (IsForbiddenGmRequestHeader(kv.Key)) continue;
                        if (string.Equals(kv.Key, "content-type", StringComparison.OrdinalIgnoreCase)) continue;
                        dlReq.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                    }
                    if (sendCookies)
                    {
                        var cookieHeader = await GetCookieHeaderAsync(tab, currentUri);
                        if (cookieHeader.Length > 0) dlReq.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
                    }
                    resp = await GmHttp.SendAsync(dlReq, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                    var code = (int)resp.StatusCode;
                    if ((code == 301 || code == 302 || code == 303 || code == 307 || code == 308) &&
                        resp.Headers.Location != null && hop < GmMaxRedirects)
                    {
                        ApplyResponseCookies(tab, currentUri, resp);
                        Uri? next = null;
                        try { next = resp.Headers.Location.IsAbsoluteUri ? resp.Headers.Location : new Uri(currentUri, resp.Headers.Location); }
                        catch { next = null; }
                        if (next == null || (next.Scheme != Uri.UriSchemeHttp && next.Scheme != Uri.UriSchemeHttps))
                        {
                            Fail("error", "invalid redirect");
                            return;
                        }
                        resp.Dispose();
                        resp = null;
                        currentUri = next;
                        continue;
                    }
                    break;
                }

                if (resp == null)
                {
                    Fail("error", "too many redirects");
                    return;
                }

                using (resp)
                {
                    if (!resp.IsSuccessStatusCode)
                    {
                        Fail("error", "HTTP " + (int)resp.StatusCode);
                        return;
                    }
                    ApplyResponseCookies(tab, currentUri, resp);

                    var total = resp.Content?.Headers.ContentLength ?? 0;
                    partPath = filePath + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
                    await using (var src = resp.Content != null ? await resp.Content.ReadAsStreamAsync(cts.Token) : Stream.Null)
                    await using (var fs = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                    {
                        var buf = new byte[65536];
                        long loaded = 0;
                        long lastSent = 0;
                        long lastTick = 0;
                        while (true)
                        {
                            var n = await src.ReadAsync(buf.AsMemory(0, buf.Length), cts.Token);
                            if (n <= 0) break;
                            loaded += n;
                            if (loaded > GmMaxDownloadBytes) throw new InvalidOperationException("file too large");
                            await fs.WriteAsync(buf.AsMemory(0, n), cts.Token);
                            if (loaded != lastSent)
                            {
                                var now = Environment.TickCount64;
                                if (now - lastTick >= 150)
                                {
                                    lastTick = now;
                                    lastSent = loaded;
                                    Emit(new { type = "download", reqId, @event = "progress", loaded, total });
                                }
                            }
                        }
                        await fs.FlushAsync(cts.Token);
                        Emit(new { type = "download", reqId, @event = "progress", loaded, total = total > 0 ? total : loaded });
                    }
                    File.Move(partPath, filePath, true);
                    partPath = null;
                    Emit(new { type = "download", reqId, @event = "load", finalUrl = currentUri.AbsoluteUri, path = filePath });
                }
            }
            finally
            {
                resp?.Dispose();
                dlReq?.Dispose();
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            Fail("timeout", "timeout");
        }
        catch (Exception ex)
        {
            Fail("error", ex.Message);
        }
        finally
        {
            if (gate) { try { GmDownloadGate.Release(); } catch { } }
            if (partPath != null)
            {
                try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
            }
        }
    }
}
