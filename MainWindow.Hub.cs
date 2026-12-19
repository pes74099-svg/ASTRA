using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using Astra.Services;
using Microsoft.Web.WebView2.Core;

namespace Astra;

/// <summary>
/// Внутренние страницы-хаб (расширения, пароли, импорт данных) и менеджер паролей на страницах.
/// </summary>
public partial class MainWindow
{
    private static readonly HashSet<string> HubActions = new(StringComparer.Ordinal)
    {
        "extCatalog", "extInstallUrl", "extInstallCode", "extCatalogInstall", "extConfirm", "extCancel",
        "extToggle", "extDelete", "extUpdate", "extUpdateAll", "extClearError",
        "pwdSave", "pwdDelete", "pwdGenerate", "pwdImportCsv", "pwdClearAll",
        "setSetting", "openUrl", "importScan", "importRun"
    };

    private const int CatalogPageSize = 24;
    private readonly Dictionary<Guid, string> _tabPreviewTokens = new();
    private string _catalogQuery = "";
    private int _catalogPage;
    private string _extBusy = "";
    private List<BrowserProfileInfo> _importProfiles = new();
    private readonly List<Dictionary<string, object?>> _importResults = new();
    private bool _importScanning;
    private bool _importScanStarted;
    private string _importBusyText = "";

    private static bool IsHubAction(string action) => HubActions.Contains(action);

    private static string JsonStr(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "") : "";

    private static bool JsonBool(JsonElement root, string name, bool fallback = false)
    {
        if (!root.TryGetProperty(name, out var v)) return fallback;
        if (v.ValueKind == JsonValueKind.True) return true;
        if (v.ValueKind == JsonValueKind.False) return false;
        return fallback;
    }

    private static int JsonInt(JsonElement root, string name, int fallback = 0)
    {
        if (root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)) return n;
        return fallback;
    }

    // ───────────────────────────── состояние хаба ─────────────────────────────

    private IEnumerable<BrowserTab> HubTabs(string view) =>
        _tabs.Where(t => !t.IsClosed && t.CoreReady && t.IsInternal && AddressResolver.InternalViewOf(t.Url) == view).ToList();

    private Dictionary<string, object?> HubSettingsDto() => new()
    {
        ["userscriptsEnabled"] = _settings.UserscriptsEnabled,
        ["userscriptCookies"] = _settings.UserscriptCookies,
        ["passwordAutofill"] = _settings.PasswordAutofill,
        ["passwordSavePrompt"] = _settings.PasswordSavePrompt
    };

    private static object BuildInstalledDto(UserScriptRecord s)
    {
        var code = s.Code ?? "";
        return new
        {
            id = s.Id, name = s.Name, version = s.Version, description = s.Description, author = s.Author,
            enabled = s.Enabled, source = s.Source, sourceUrl = s.SourceUrl, updateUrl = s.UpdateUrl,
            downloadUrl = s.DownloadUrl, catalogId = s.CatalogId,
            matches = s.Matches, includes = s.Includes, excludes = s.Excludes, excludeMatches = s.ExcludeMatches,
            grants = s.Grants, connects = s.Connects,
            requires = s.Requires.Select(r => new { url = r.Url, ok = !string.IsNullOrEmpty(r.Code) }).ToList(),
            resources = s.Resources.Count,
            matchesCount = s.Matches.Count,
            runAt = string.IsNullOrEmpty(s.RunAt) ? "document-idle" : s.RunAt,
            noFrames = s.NoFrames,
            valuesCount = s.Values.Count,
            codeBytes = Encoding.UTF8.GetByteCount(code),
            installedAt = s.InstalledAt, updatedAt = s.UpdatedAt,
            lastError = s.LastError, lastErrorAt = s.LastErrorAt
        };
    }

    private static Dictionary<string, object?> BuildPreviewDto(InstallPreview p) => new()
    {
        ["token"] = p.Token, ["id"] = p.Id, ["name"] = p.Name, ["namespace"] = p.Namespace, ["version"] = p.Version,
        ["description"] = p.Description, ["author"] = p.Author,
        ["matches"] = p.Matches, ["includes"] = p.Includes, ["excludes"] = p.Excludes, ["excludeMatches"] = p.ExcludeMatches,
        ["grants"] = p.Grants, ["connects"] = p.Connects, ["requires"] = p.Requires, ["resourceCount"] = p.ResourceCount,
        ["runAt"] = p.RunAt, ["noFrames"] = p.NoFrames, ["isUpdate"] = p.IsUpdate, ["existingId"] = p.ExistingId,
        ["existingVersion"] = p.ExistingVersion, ["sourceUrl"] = p.SourceUrl, ["source"] = p.Source, ["codeBytes"] = p.CodeBytes
    };

    private static string CatalogCodeUrl(CatalogScript c)
    {
        if (!string.IsNullOrEmpty(c.CodeUrl)) return c.CodeUrl;
        return "https://update.greasyfork.org/scripts/" + c.Id.ToString(CultureInfo.InvariantCulture) + "/script.user.js";
    }

    private object BuildCatalogDto()
    {
        var all = UserscriptService.LoadCatalog().Scripts;
        IEnumerable<CatalogScript> filtered = all;
        var query = (_catalogQuery ?? "").Trim();
        if (query.Length > 0)
        {
            var terms = query.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            filtered = filtered.Where(s =>
            {
                var hay = ((s.Name ?? "") + " " + (s.Description ?? "") + " " + (s.Author ?? "") + " " +
                           string.Join(" ", s.Tags ?? new List<string>()) + " " + s.Id.ToString(CultureInfo.InvariantCulture)).ToLowerInvariant();
                foreach (var term in terms) if (!hay.Contains(term, StringComparison.Ordinal)) return false;
                return true;
            });
        }
        var list = filtered.ToList();
        var pages = Math.Max(1, (int)Math.Ceiling(list.Count / (double)CatalogPageSize));
        _catalogPage = Math.Clamp(_catalogPage, 0, pages - 1);
        var items = list.Skip(_catalogPage * CatalogPageSize).Take(CatalogPageSize).Select(c => new
        {
            id = c.Id, name = c.Name, description = c.Description, author = c.Author, version = c.Version,
            rating = c.Rating, total = c.Total, daily = c.Daily, tags = c.Tags ?? new List<string>(),
            codeUrl = CatalogCodeUrl(c), url = c.Url
        }).ToList();
        return new { items, total = list.Count, q = query, page = _catalogPage, pageSize = CatalogPageSize };
    }

    private Dictionary<string, object?> BuildHubPayload(string view)
    {
        var payload = new Dictionary<string, object?>
        {
            ["view"] = view,
            ["settings"] = HubSettingsDto()
        };
        switch (view)
        {
            case "extensions":
                payload["installed"] = UserscriptService.All().Select(BuildInstalledDto).ToList();
                payload["catalog"] = BuildCatalogDto();
                payload["busy"] = _extBusy;
                break;
            case "passwords":
                payload["entries"] = PasswordStore.All();
                payload["available"] = PasswordStore.Available;
                payload["pwdError"] = PasswordStore.Error;
                break;
            case "import":
                payload["profiles"] = _importProfiles;
                payload["scanning"] = _importScanning;
                payload["importBusy"] = _importBusyText;
                payload["results"] = _importResults.Select(r => new Dictionary<string, object?>(r)).ToList();
                break;
        }
        return payload;
    }

    private async Task PushHubStateAsync(BrowserTab tab, Dictionary<string, object?>? extras = null)
    {
        if (tab.IsClosed || !tab.CoreReady || !tab.IsInternal) return;
        var view = AddressResolver.InternalViewOf(tab.Url);
        if (view is not ("extensions" or "passwords" or "import")) return;
        try
        {
            var payload = BuildHubPayload(view);
            if (extras != null)
                foreach (var kv in extras) payload[kv.Key] = kv.Value;
            var json = JsonSerializer.Serialize(payload, CamelOpts);
            await ExecuteScriptSafe(tab, $"window.__astraInternal && window.__astraInternal({json});");
        }
        catch (Exception ex)
        {
            App.Log("HUB STATE: " + ex.Message);
        }
    }

    private async Task BroadcastHubAsync(string view, Dictionary<string, object?>? extras = null)
    {
        foreach (var t in HubTabs(view))
            await PushHubStateAsync(t, extras is null ? null : new Dictionary<string, object?>(extras));
    }

    private async Task BroadcastAllHubAsync()
    {
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || !t.CoreReady || !t.IsInternal) continue;
            var v = AddressResolver.InternalViewOf(t.Url);
            if (v is "extensions" or "passwords" or "import") await PushHubStateAsync(t);
        }
    }

    private async Task RefreshPasswordsUiAsync(BrowserTab tab, Dictionary<string, object?>? extras)
    {
        await PushHubStateAsync(tab, extras);
        foreach (var other in HubTabs("passwords"))
            if (!ReferenceEquals(other, tab)) await PushHubStateAsync(other);
    }

    private static Dictionary<string, object?> Toast(string text, bool error = false) =>
        new() { ["text"] = text, ["kind"] = error ? "error" : "" };

    private void OnInternalReady(BrowserTab tab)
    {
        if (tab.IsClosed) return;
        if (AddressResolver.InternalViewOf(tab.Url) == "import") EnsureImportScan();
    }

    // ───────────────────────────── действия хаба ─────────────────────────────

    private async void HandleHubAction(BrowserTab tab, JsonElement root, string action)
    {
        if (tab.IsClosed || !tab.IsInternal)
        {
            App.Log("HUB ACTION отклонено: вкладка не является внутренней (" + action + ")");
            return;
        }
        try
        {
            switch (action)
            {
                case "extCatalog": await HubExtCatalogAsync(tab, root); break;
                case "extInstallUrl": await HubExtInstallUrlAsync(tab, root); break;
                case "extInstallCode": await HubExtInstallCodeAsync(tab, root); break;
                case "extCatalogInstall": await HubExtCatalogInstallAsync(tab, root); break;
                case "extConfirm": await HubExtConfirmAsync(tab, root); break;
                case "extCancel": await HubExtCancelAsync(tab, root); break;
                case "extToggle": await HubExtToggleAsync(tab, root); break;
                case "extDelete": await HubExtDeleteAsync(tab, root); break;
                case "extUpdate": await HubExtUpdateAsync(tab, root); break;
                case "extUpdateAll": await HubExtUpdateAllAsync(tab); break;
                case "extClearError": await HubExtClearErrorAsync(tab, root); break;
                case "pwdSave": await HubPwdSaveAsync(tab, root); break;
                case "pwdDelete": await HubPwdDeleteAsync(tab, root); break;
                case "pwdGenerate": await HubPwdGenerateAsync(tab, root); break;
                case "pwdImportCsv": await HubPwdImportCsvAsync(tab, root); break;
                case "pwdClearAll": await HubPwdClearAllAsync(tab); break;
                case "setSetting": await HubSetSettingAsync(tab, root); break;
                case "openUrl": HubOpenUrl(root); break;
                case "importScan": EnsureImportScan(force: true); break;
                case "importRun": await HubImportRunAsync(tab, root); break;
            }
        }
        catch (Exception ex)
        {
            App.Log("HUB ACTION " + action + ": " + ex);
            if (!tab.IsClosed && action.StartsWith("ext", StringComparison.Ordinal))
            {
                _extBusy = "";
                await PushHubStateAsync(tab, new() { ["toast"] = Toast("Ошибка: " + ex.Message, true) });
            }
        }
    }

    // ── расширения ──

    private async Task HubExtCatalogAsync(BrowserTab tab, JsonElement root)
    {
        _catalogQuery = JsonStr(root, "q").Trim();
        if (_catalogQuery.Length > 120) _catalogQuery = _catalogQuery[..120];
        _catalogPage = Math.Max(0, JsonInt(root, "page"));
        await PushHubStateAsync(tab);
    }

    private async Task ShowExtPreviewAsync(BrowserTab tab, string code, string sourceUrl, string source, string catalogId)
    {
        var (preview, perr) = UserscriptService.PrepareInstall(code, sourceUrl, source, catalogId);
        _extBusy = "";
        if (preview == null)
        {
            await PushHubStateAsync(tab, new() { ["toast"] = Toast(perr.Length > 0 ? perr : "Не удалось разобрать скрипт", true) });
            return;
        }
        _tabPreviewTokens[tab.Id] = preview.Token;
        await PushHubStateAsync(tab, new() { ["preview"] = BuildPreviewDto(preview) });
    }

    private async Task HubExtInstallUrlAsync(BrowserTab tab, JsonElement root)
    {
        var raw = JsonStr(root, "url").Trim();
        if (raw.Length == 0 || raw.Length > 2048)
        {
            await PushHubStateAsync(tab, new() { ["toast"] = Toast("Укажите корректную ссылку на скрипт", true) });
            return;
        }
        var norm = UserscriptService.NormalizeInstallUrl(raw, out var nerr);
        if (nerr.Length > 0)
        {
            await PushHubStateAsync(tab, new() { ["toast"] = Toast(nerr, true) });
            return;
        }
        _extBusy = "Загрузка скрипта…";
        await PushHubStateAsync(tab);
        var (code, ferr) = await UserscriptService.FetchScriptCodeAsync(norm);
        if (ferr.Length > 0)
        {
            _extBusy = "";
            await PushHubStateAsync(tab, new() { ["toast"] = Toast(ferr, true) });
            return;
        }
        await ShowExtPreviewAsync(tab, code, norm, "url", "");
    }

    private async Task HubExtCatalogInstallAsync(BrowserTab tab, JsonElement root)
    {
        var cs = UserscriptService.FindCatalogScript(JsonStr(root, "id"));
        if (cs == null)
        {
            await PushHubStateAsync(tab, new() { ["toast"] = Toast("Скрипт не найден в каталоге", true) });
            return;
        }
        var url = CatalogCodeUrl(cs);
        _extBusy = "Загрузка «" + (string.IsNullOrWhiteSpace(cs.Name) ? "скрипта" : cs.Name) + "»…";
        await PushHubStateAsync(tab);
        var (code, ferr) = await UserscriptService.FetchScriptCodeAsync(url);
        if (ferr.Length > 0)
        {
            _extBusy = "";
            await PushHubStateAsync(tab, new() { ["toast"] = Toast(ferr, true) });
            return;
        }
        await ShowExtPreviewAsync(tab, code, url, "catalog", cs.Id.ToString(CultureInfo.InvariantCulture));
    }

    private async Task HubExtInstallCodeAsync(BrowserTab tab, JsonElement root)
    {
        var code = JsonStr(root, "code");
        if (code.Length == 0)
        {
            await PushHubStateAsync(tab, new() { ["toast"] = Toast("Пустой код скрипта", true) });
            return;
        }
        if (code.Length > 2 * 1024 * 1024)
        {
            await PushHubStateAsync(tab, new() { ["toast"] = Toast("Скрипт больше 2 МБ", true) });
            return;
        }
        var source = JsonStr(root, "source") == "file" ? "file" : "paste";
        await ShowExtPreviewAsync(tab, code, "", source, "");
    }

    private async Task HubExtConfirmAsync(BrowserTab tab, JsonElement root)
    {
        var token = JsonStr(root, "token");
        if (token.Length == 0 || token.Length > 64) return;
        if (_tabPreviewTokens.TryGetValue(tab.Id, out var mapped) && mapped == token)
            _tabPreviewTokens.Remove(tab.Id);
        var (rec, warnings, err) = await UserscriptService.CommitInstallAsync(token);
        if (rec == null)
        {
            await PushHubStateAsync(tab, new()
            {
                ["preview"] = null,
                ["toast"] = Toast("Не удалось установить: " + (err.Length > 0 ? err : "неизвестная ошибка"), true)
            });
            return;
        }
        await RefreshExtensionInjectionsAsync();
        var text = warnings.Count > 0
            ? "Расширение «" + rec.Name + "» установлено, но: " + warnings[0]
            : "Расширение «" + rec.Name + "» установлено";
        foreach (var other in HubTabs("extensions"))
            if (!ReferenceEquals(other, tab)) await PushHubStateAsync(other);
        await PushHubStateAsync(tab, new() { ["preview"] = null, ["toast"] = Toast(text) });
    }

    private async Task HubExtCancelAsync(BrowserTab tab, JsonElement root)
    {
        var token = JsonStr(root, "token");
        if (token.Length > 0) UserscriptService.CancelPending(token);
        if (_tabPreviewTokens.TryGetValue(tab.Id, out var mapped) && mapped == token)
        {
            _tabPreviewTokens.Remove(tab.Id);
            await PushHubStateAsync(tab, new() { ["preview"] = null });
        }
    }

    private async Task HubExtToggleAsync(BrowserTab tab, JsonElement root)
    {
        var id = JsonStr(root, "id");
        var enabled = JsonBool(root, "enabled", true);
        if (!UserscriptService.SetEnabled(id, enabled))
        {
            await PushHubStateAsync(tab, new() { ["toast"] = Toast("Расширение не найдено", true) });
            return;
        }
        if (!enabled) _gmMenus.RemoveAll(m => m.ScriptId == id);
        await RefreshExtensionInjectionsAsync();
        await BroadcastHubAsync("extensions");
    }

    private async Task HubExtDeleteAsync(BrowserTab tab, JsonElement root)
    {
        var id = JsonStr(root, "id");
        if (!UserscriptService.Remove(id))
        {
            await BroadcastHubAsync("extensions");
            return;
        }
        _gmMenus.RemoveAll(m => m.ScriptId == id);
        await RefreshExtensionInjectionsAsync();
        foreach (var other in HubTabs("extensions"))
            await PushHubStateAsync(other, ReferenceEquals(other, tab) ? new() { ["toast"] = Toast("Расширение удалено") } : null);
    }

    private async Task HubExtClearErrorAsync(BrowserTab tab, JsonElement root)
    {
        UserscriptService.ClearError(JsonStr(root, "id"));
        await BroadcastHubAsync("extensions");
    }

    private async Task HubExtUpdateAsync(BrowserTab tab, JsonElement root)
    {
        var id = JsonStr(root, "id");
        var existing = UserscriptService.Get(id);
        if (existing == null) return;
        _extBusy = "Обновление «" + existing.Name + "»…";
        await PushHubStateAsync(tab);
        var (rec, warnings, err) = await UserscriptService.UpdateScriptAsync(id);
        _extBusy = "";
        if (rec == null)
        {
            await PushHubStateAsync(tab, new() { ["toast"] = Toast("Обновление не удалось: " + err, true) });
            return;
        }
        await RefreshExtensionInjectionsAsync();
        var same = string.Equals(existing.Version ?? "", rec.Version ?? "", StringComparison.Ordinal);
        var text = warnings.Count > 0
            ? "Обновлено, но: " + warnings[0]
            : (same ? "Обновлений нет · версия " + (rec.Version ?? "") : "Обновлено до версии " + (rec.Version ?? ""));
        foreach (var other in HubTabs("extensions"))
            if (!ReferenceEquals(other, tab)) await PushHubStateAsync(other);
        await PushHubStateAsync(tab, new() { ["toast"] = Toast(text) });
    }

    private async Task HubExtUpdateAllAsync(BrowserTab tab)
    {
        var all = UserscriptService.All().Where(s => s.Enabled &&
            (!string.IsNullOrWhiteSpace(s.SourceUrl) || !string.IsNullOrWhiteSpace(s.UpdateUrl) || !string.IsNullOrWhiteSpace(s.DownloadUrl))).ToList();
        if (all.Count == 0)
        {
            await PushHubStateAsync(tab, new() { ["toast"] = Toast("Нет расширений с источником обновления") });
            return;
        }
        int updated = 0, failed = 0, index = 0;
        foreach (var s in all)
        {
            index++;
            _extBusy = $"Проверка обновлений {index}/{all.Count}: {s.Name}…";
            await PushHubStateAsync(tab);
            var before = s.Version ?? "";
            var (rec, warnings, err) = await UserscriptService.UpdateScriptAsync(s.Id);
            if (rec != null) { if (!string.Equals(before, rec.Version ?? "", StringComparison.Ordinal)) updated++; }
            else failed++;
        }
        _extBusy = "";
        await RefreshExtensionInjectionsAsync();
        foreach (var other in HubTabs("extensions"))
            if (!ReferenceEquals(other, tab)) await PushHubStateAsync(other);
        var text = updated > 0
            ? $"Обновлено расширений: {updated}" + (failed > 0 ? $", не удалось: {failed}" : "")
            : (failed > 0 ? $"Не удалось проверить: {failed} из {all.Count}" : "Все расширения уже обновлены");
        await PushHubStateAsync(tab, new() { ["toast"] = Toast(text, failed > 0 && updated == 0) });
    }

    // ── пароли ──

    private async Task HubPwdSaveAsync(BrowserTab tab, JsonElement root)
    {
        var id = JsonStr(root, "id");
        var url = JsonStr(root, "url").Trim();
        var user = JsonStr(root, "username").Trim();
        var pass = JsonStr(root, "password");
        var title = JsonStr(root, "title").Trim();
        var note = JsonStr(root, "note").Trim();
        string? error = null;
        if (url.Length == 0 || url.Length > 2048) error = "Укажите адрес сайта или ссылку";
        else if (pass.Length == 0) error = "Введите пароль";
        else if (pass.Length > 4096) error = "Слишком длинный пароль";
        else if (user.Length > 256) error = "Слишком длинный логин";
        else if (title.Length > 120) title = title[..120];
        else if (note.Length > 500) note = note[..500];
        if (error == null)
        {
            bool ok;
            if (id.Length > 0)
            {
                ok = PasswordStore.Update(id, url, user, pass, title, note);
                if (!ok) error = "Не удалось обновить запись — проверьте адрес сайта";
            }
            else
            {
                ok = PasswordStore.AddOrUpdate(url, user, pass, title, note, "manual") != null;
                if (!ok) error = "Не удалось сохранить — проверьте адрес сайта и пароль";
            }
        }
        if (error != null)
        {
            await RefreshPasswordsUiAsync(tab, new() { ["editorResult"] = new { ok = false, error } });
            return;
        }
        await RefreshPasswordsUiAsync(tab, new() { ["editorResult"] = new { ok = true } });
    }

    private async Task HubPwdDeleteAsync(BrowserTab tab, JsonElement root)
    {
        PasswordStore.Remove(JsonStr(root, "id"));
        await RefreshPasswordsUiAsync(tab, null);
    }

    private async Task HubPwdGenerateAsync(BrowserTab tab, JsonElement root)
    {
        var length = Math.Clamp(JsonInt(root, "length", 20), 8, 64);
        var symbols = JsonBool(root, "symbols", true);
        var pwd = PasswordStore.GeneratePassword(length, symbols);
        await PushHubStateAsync(tab, new() { ["generated"] = new { value = pwd } });
    }

    private async Task HubPwdImportCsvAsync(BrowserTab tab, JsonElement root)
    {
        var text = JsonStr(root, "text");
        if (text.Length > 25 * 1024 * 1024)
        {
            await PushHubStateAsync(tab, new() { ["csvResult"] = new { ok = false, error = "Файл больше 25 МБ" } });
            return;
        }
        if (text.Trim().Length == 0)
        {
            await PushHubStateAsync(tab, new() { ["csvResult"] = new { ok = false, error = "Вставьте содержимое CSV-файла или выберите файл" } });
            return;
        }
        var list = PasswordStore.ParseCsv(text, out var perr);
        if (perr.Length > 0 || list.Count == 0)
        {
            await PushHubStateAsync(tab, new() { ["csvResult"] = new { ok = false, error = perr.Length > 0 ? perr : "В CSV не найдено записей с паролями и http(s)-адресами" } });
            return;
        }
        var (added, updated, skipped) = PasswordStore.ImportMany(list);
        await RefreshPasswordsUiAsync(tab, new()
        {
            ["csvResult"] = new { ok = true },
            ["toast"] = Toast($"Импорт CSV: добавлено {added}, обновлено {updated}, пропущено {skipped}")
        });
    }

    private async Task HubPwdClearAllAsync(BrowserTab tab)
    {
        PasswordStore.Clear();
        await RefreshPasswordsUiAsync(tab, new() { ["toast"] = Toast("Хранилище паролей очищено") });
    }

    // ── настройки и общие действия ──

    private async Task HubSetSettingAsync(BrowserTab tab, JsonElement root)
    {
        var key = JsonStr(root, "key");
        var value = JsonBool(root, "value", false);
        var changed = false;
        switch (key)
        {
            case "userscriptsEnabled":
                if (_settings.UserscriptsEnabled != value) { _settings.UserscriptsEnabled = value; changed = true; if (!value) _gmMenus.Clear(); }
                break;
            case "userscriptCookies":
                if (_settings.UserscriptCookies != value) { _settings.UserscriptCookies = value; changed = true; }
                break;
            case "passwordAutofill":
                if (_settings.PasswordAutofill != value) { _settings.PasswordAutofill = value; changed = true; }
                break;
            case "passwordSavePrompt":
                if (_settings.PasswordSavePrompt != value) { _settings.PasswordSavePrompt = value; changed = true; }
                break;
            default:
                await PushHubStateAsync(tab);
                return;
        }
        if (changed)
        {
            SettingsStore.Save(_settings);
            if (key == "userscriptsEnabled")
            {
                if (value) _settings.UserscriptsEnabled = true;
                await RefreshExtensionInjectionsAsync();
            }
        }
        await BroadcastAllHubAsync();
    }

    private void HubOpenUrl(JsonElement root)
    {
        var raw = JsonStr(root, "url").Trim();
        if (raw.Length == 0 || raw.Length > 2048) return;
        if (!raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return;
        _ = CreateTabAsync(uri.AbsoluteUri, activate: true);
    }

    private void MenuExtensions_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        _ = CreateTabAsync(InternalUrl("extensions"), activate: true);
    }

    private void MenuPasswords_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        _ = CreateTabAsync(InternalUrl("passwords"), activate: true);
    }

    private void MenuImport_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        _ = CreateTabAsync(InternalUrl("import"), activate: true);
    }

    // ───────────────────────────── импорт данных ─────────────────────────────

    private void EnsureImportScan(bool force = false)
    {
        if (_importScanning || _importBusyText.Length > 0) return;
        if (_importScanStarted && !force) return;
        _importScanStarted = true;
        _ = RunImportScanAsync();
    }

    private async Task RunImportScanAsync()
    {
        _importScanning = true;
        await BroadcastHubAsync("import");
        try
        {
            var list = await Task.Run(() => BrowserImportService.Detect());
            _importProfiles = list ?? new List<BrowserProfileInfo>();
        }
        catch (Exception ex)
        {
            App.Log("IMPORT SCAN: " + ex);
            _importProfiles = new List<BrowserProfileInfo>();
        }
        _importScanning = false;
        await BroadcastHubAsync("import");
    }

    private async Task HubImportRunAsync(BrowserTab tab, JsonElement root)
    {
        if (_importBusyText.Length > 0) return;
        if (_importScanning)
        {
            await PushHubStateAsync(tab, new() { ["toast"] = Toast("Дождитесь окончания сканирования профилей", true) });
            return;
        }
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (root.TryGetProperty("profileIds", out var idsEl) && idsEl.ValueKind == JsonValueKind.Array)
            foreach (var el in idsEl.EnumerateArray())
                if (el.ValueKind == JsonValueKind.String) { var s = el.GetString(); if (!string.IsNullOrEmpty(s)) ids.Add(s); }
        var opt = new ImportOptions
        {
            History = JsonBool(root, "history"),
            Bookmarks = JsonBool(root, "bookmarks"),
            Passwords = JsonBool(root, "passwords"),
            Cookies = JsonBool(root, "cookies")
        };
        var targets = _importProfiles.Where(p => ids.Contains(p.Id)).ToList();
        if (targets.Count == 0)
        {
            await PushHubStateAsync(tab, new() { ["toast"] = Toast("Выберите хотя бы один профиль", true) });
            return;
        }
        if (!(opt.History || opt.Bookmarks || opt.Passwords || opt.Cookies))
        {
            await PushHubStateAsync(tab, new() { ["toast"] = Toast("Отметьте хотя бы одну категорию данных", true) });
            return;
        }
        _importResults.Clear();
        await RunImportAsync(tab, targets, opt);
    }

    private async Task RunImportAsync(BrowserTab tab, List<BrowserProfileInfo> targets, ImportOptions opt)
    {
        _importBusyText = "Подготовка импорта…";
        try
        {
            await BroadcastHubAsync("import");
            for (var i = 0; i < targets.Count; i++)
            {
                var profile = targets[i];
                _importBusyText = $"Импорт {i + 1} из {targets.Count}: {profile.Browser} · {profile.ProfileName}…";
                await BroadcastHubAsync("import");
                ImportResult res;
                try { res = await Task.Run(() => BrowserImportService.Import(profile, opt)); }
                catch (Exception ex)
                {
                    res = new ImportResult();
                    res.Warnings.Add("Ошибка импорта: " + ex.Message);
                }
                var warnings = res.Warnings.ToList();
                var dto = new Dictionary<string, object?>
                {
                    ["browser"] = profile.Browser,
                    ["profileName"] = profile.ProfileName,
                    ["bookmarksAdded"] = 0, ["bookmarksSkipped"] = 0,
                    ["historyAdded"] = 0, ["historySkipped"] = 0,
                    ["loginsAdded"] = 0, ["loginsUpdated"] = 0, ["loginsSkipped"] = 0,
                    ["cookiesAdded"] = 0,
                    ["lockedLogins"] = res.LockedLogins,
                    ["lockedCookies"] = res.LockedCookies,
                    ["warnings"] = warnings,
                    ["error"] = ""
                };
                try
                {
                    if (opt.Bookmarks)
                    {
                        var (added, skipped) = BookmarksStore.AddMany(res.Bookmarks);
                        dto["bookmarksAdded"] = added;
                        dto["bookmarksSkipped"] = skipped;
                    }
                    if (opt.History)
                    {
                        var (added, skipped) = HistoryStore.AddMany(res.History);
                        dto["historyAdded"] = added;
                        dto["historySkipped"] = skipped;
                    }
                    if (opt.Passwords && res.Logins.Count > 0)
                    {
                        var (added, updated, skipped) = PasswordStore.ImportMany(res.Logins);
                        dto["loginsAdded"] = added;
                        dto["loginsUpdated"] = updated;
                        dto["loginsSkipped"] = skipped;
                    }
                    if (opt.Cookies && res.Cookies.Count > 0)
                    {
                        var (okCount, failCount) = await ApplyImportedCookiesAsync(tab, res.Cookies);
                        dto["cookiesAdded"] = okCount;
                        if (failCount > 0)
                            warnings.Add($"Cookies: {failCount} записей не удалось применить (ограничения домена или формата).");
                    }
                }
                catch (Exception ex)
                {
                    dto["error"] = ex.Message;
                }
                _importResults.Add(dto);
                await BroadcastHubAsync("import");
            }
        }
        finally
        {
            _importBusyText = "";
            try { UpdateBookmarksBarItems(); } catch { }
            try { UpdateBookmarkUi(); } catch { }
            await BroadcastHubAsync("import");
            await BroadcastHubAsync("passwords");
            _ = SyncInternalViewsAsync("history", "bookmarks", "clear");
            _ = RefreshNewTabTopAsync();
            if (!tab.IsClosed)
            {
                int tb = 0, th = 0, tp = 0, tc = 0;
                foreach (var r in _importResults)
                {
                    tb += Convert.ToInt32(r["bookmarksAdded"] ?? 0);
                    th += Convert.ToInt32(r["historyAdded"] ?? 0);
                    tp += Convert.ToInt32(r["loginsAdded"] ?? 0) + Convert.ToInt32(r["loginsUpdated"] ?? 0);
                    tc += Convert.ToInt32(r["cookiesAdded"] ?? 0);
                }
                var parts = new List<string>();
                if (tb > 0) parts.Add("закладки +" + tb);
                if (th > 0) parts.Add("история +" + th);
                if (tp > 0) parts.Add("пароли +" + tp);
                if (tc > 0) parts.Add("cookies +" + tc);
                var text = "Импорт завершён" + (parts.Count > 0 ? ": " + string.Join(", ", parts) : " — новых данных нет");
                await PushHubStateAsync(tab, new() { ["toast"] = Toast(text) });
            }
        }
    }

    private async Task<(int added, int failed)> ApplyImportedCookiesAsync(BrowserTab tab, List<ImportedCookie> cookies)
    {
        if (tab.IsClosed || !tab.CoreReady) return (0, cookies.Count);
        var added = 0;
        var failed = 0;
        var count = 0;
        try
        {
            var manager = tab.Core.CookieManager;
            foreach (var c in cookies)
            {
                try
                {
                    var domain = (c.Domain ?? "").Trim();
                    var name = c.Name ?? "";
                    if (domain.Length == 0 || name.Length == 0) { failed++; continue; }
                    var path = string.IsNullOrWhiteSpace(c.Path) ? "/" : c.Path.Trim();
                    var cookie = manager.CreateCookie(name, c.Value ?? "", domain, path);
                    if (cookie == null) { failed++; continue; }
                    try { cookie.IsSecure = c.Secure; } catch { }
                    try { cookie.IsHttpOnly = c.HttpOnly; } catch { }
                    var ss = (c.SameSite ?? "lax").ToLowerInvariant();
                    var kind = ss == "strict" ? CoreWebView2CookieSameSiteKind.Strict
                        : ss == "none" ? CoreWebView2CookieSameSiteKind.None
                        : CoreWebView2CookieSameSiteKind.Lax;
                    if (kind == CoreWebView2CookieSameSiteKind.None && !c.Secure) kind = CoreWebView2CookieSameSiteKind.Lax;
                    try { cookie.SameSite = kind; } catch { }
                    if (c.ExpiresUnix > 0)
                    {
                        try { cookie.Expires = DateTimeOffset.FromUnixTimeSeconds(c.ExpiresUnix).UtcDateTime; } catch { }
                    }
                    manager.AddOrUpdateCookie(cookie);
                    added++;
                }
                catch { failed++; }
                if ((++count % 250) == 0) await Task.Yield();
            }
        }
        catch (Exception ex)
        {
            App.Log("IMPORT COOKIES: " + ex.Message);
        }
        return (added, failed);
    }

    // ───────────────────────────── пароли на страницах ─────────────────────────────

    private static string NewVaultSecret() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    private static bool SecretEquals(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        var ba = Encoding.UTF8.GetBytes(a);
        var bb = Encoding.UTF8.GetBytes(b);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    private static string NormalizeHttpSource(BrowserTab tab, string? source)
    {
        var s = (source ?? "").Trim();
        if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return Uri.TryCreate(s, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) ? u.AbsoluteUri : "";
        var url = tab.Url ?? "";
        return url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? url : "";
    }

    private void ClearPendingVaultOffer(BrowserTab tab)
    {
        tab.PendingVaultUser = "";
        tab.PendingVaultPass = "";
        tab.PendingVaultOrigin = "";
        tab.PendingVaultAt = 0;
        tab.PendingVaultReshow = false;
    }

    /// <summary>
    /// После входа форма часто уводит на другую страницу того же сайта — показываем
    /// отложенное предложение сохранить пароль уже на новой странице (один раз).
    /// </summary>
    private void HandleVaultNavigationCompleted(BrowserTab tab, bool success)
    {
        if (tab.IsClosed || tab.IsPrivate) return;
        if (tab.PendingVaultAt == 0) return;
        var age = Environment.TickCount64 - tab.PendingVaultAt;
        if (age < 0 || age > 300000) { ClearPendingVaultOffer(tab); return; }
        if (!success) return;
        var url = tab.Url ?? "";
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (tab.IsInternal || tab.IsNewTab) ClearPendingVaultOffer(tab);
            return;
        }
        if (!string.Equals(UserscriptService.CanonOrigin(url), tab.PendingVaultOrigin, StringComparison.OrdinalIgnoreCase))
        {
            ClearPendingVaultOffer(tab);
            return;
        }
        if (!tab.PendingVaultReshow) return;
        tab.PendingVaultReshow = false;
        var dataJson = JsonSerializer.Serialize(new
        {
            username = tab.PendingVaultUser,
            password = tab.PendingVaultPass,
            origin = tab.PendingVaultOrigin
        }, CamelOpts);
        _ = ExecuteScriptSafe(tab, $"window.__astraVaultPrompt && window.__astraVaultPrompt({dataJson});");
    }

    private void HandleVaultMessage(BrowserTab tab, string type, JsonElement root, string source)
    {
        if (tab.IsClosed || tab.IsPrivate || string.IsNullOrEmpty(tab.VaultSecret)) return;
        if (!root.TryGetProperty("vk", out var vkEl) || vkEl.ValueKind != JsonValueKind.String) return;
        if (!SecretEquals(vkEl.GetString() ?? "", tab.VaultSecret)) return;
        var pageUrl = NormalizeHttpSource(tab, source);
        if (pageUrl.Length == 0) return;

        switch (type)
        {
            case "vaultQuery":
            {
                if (!root.TryGetProperty("reqId", out var ridEl) || ridEl.ValueKind != JsonValueKind.Number || !ridEl.TryGetInt32(out var reqId)) return;
                object data;
                if (!_settings.PasswordAutofill)
                {
                    data = new { available = PasswordStore.Available, autofill = false, entries = Array.Empty<object>() };
                }
                else
                {
                    var entries = PasswordStore.MatchForUrl(pageUrl).Take(8)
                        .Select(e => new { id = e.Id, username = e.Username, password = e.Password, origin = e.Origin }).ToList();
                    data = new { available = PasswordStore.Available, autofill = true, entries };
                }
                var dataJson = JsonSerializer.Serialize(data, CamelOpts);
                _ = ExecuteScriptSafe(tab, $"window.__astraVaultDeliver && window.__astraVaultDeliver({reqId}, {dataJson});");
                break;
            }
            case "vaultUsed":
            {
                var id = JsonStr(root, "id");
                if (id.Length == 0 || id.Length > 64) return;
                if (PasswordStore.MatchForUrl(pageUrl).Any(e => e.Id == id)) PasswordStore.MarkUsed(id);
                break;
            }
            case "vaultOffer":
            {
                if (!_settings.PasswordSavePrompt || !PasswordStore.Available) return;
                var username = JsonStr(root, "username");
                var password = JsonStr(root, "password");
                if (password.Length == 0 || password.Length > 4096 || username.Length > 512) return;
                if (PasswordStore.HasLogin(pageUrl, username, password, out var same) && same) return;
                string origin;
                try
                {
                    var u = new Uri(pageUrl);
                    origin = u.Scheme + "://" + u.Authority;
                }
                catch { return; }
                tab.PendingVaultUser = username;
                tab.PendingVaultPass = password;
                tab.PendingVaultOrigin = origin;
                tab.PendingVaultAt = Environment.TickCount64;
                tab.PendingVaultReshow = true;
                var dataJson = JsonSerializer.Serialize(new { username, password, origin }, CamelOpts);
                _ = ExecuteScriptSafe(tab, $"window.__astraVaultPrompt && window.__astraVaultPrompt({dataJson});");
                break;
            }
            case "vaultSaveConfirm":
            {
                if (tab.PendingVaultAt == 0) return;
                var age = Environment.TickCount64 - tab.PendingVaultAt;
                if (age < 0 || age > 300000) { ClearPendingVaultOffer(tab); return; }
                var username = JsonStr(root, "username");
                var password = JsonStr(root, "password");
                if (!string.Equals(password, tab.PendingVaultPass, StringComparison.Ordinal) ||
                    !string.Equals(username, tab.PendingVaultUser, StringComparison.Ordinal))
                    return;
                // Подтверждение принимаем только со страницы того же происхождения, где было предложение.
                if (pageUrl.Length > 0 &&
                    !string.Equals(UserscriptService.CanonOrigin(pageUrl), tab.PendingVaultOrigin, StringComparison.OrdinalIgnoreCase))
                    return;
                var origin = tab.PendingVaultOrigin;
                ClearPendingVaultOffer(tab);
                if (origin.Length == 0 || password.Length == 0) return;
                var title = "";
                try { title = new Uri(origin).Host; } catch { }
                var saved = PasswordStore.AddOrUpdate(origin, username, password, title, "", "autofill");
                if (saved == null)
                {
                    _ = ExecuteScriptSafe(tab, "window.__astraVaultToast && window.__astraVaultToast(\"Не удалось сохранить пароль\");");
                    return;
                }
                _ = BroadcastHubAsync("passwords");
                break;
            }
            case "vaultDismiss":
            {
                if (tab.PendingVaultAt == 0) return;
                // Скрыть предложение можно только со страницы того же происхождения.
                if (pageUrl.Length > 0 &&
                    !string.Equals(UserscriptService.CanonOrigin(pageUrl), tab.PendingVaultOrigin, StringComparison.OrdinalIgnoreCase))
                    return;
                ClearPendingVaultOffer(tab);
                break;
            }
            case "vaultOpen":
                OpenPasswordsHub();
                break;
        }
    }

    private void OpenPasswordsHub()
    {
        foreach (var t in _tabs)
        {
            if (t.IsClosed || !t.IsInternal) continue;
            if (AddressResolver.InternalViewOf(t.Url) == "passwords")
            {
                SetActiveTab(t, true);
                return;
            }
        }
        _ = CreateTabAsync(InternalUrl("passwords"), activate: true);
    }
}
