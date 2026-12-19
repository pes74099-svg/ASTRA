using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Astra.Services;

public sealed class ScriptRequire
{
    public string Url { get; set; } = "";
    public string Code { get; set; } = "";
}

public sealed class ScriptResource
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string? Text { get; set; }
    public string? B64 { get; set; }
}

public sealed class UserScriptRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public Dictionary<string, string> Names { get; set; } = new();
    public string Namespace { get; set; } = "";
    public string Version { get; set; } = "";
    public string Description { get; set; } = "";
    public Dictionary<string, string> Descriptions { get; set; } = new();
    public string Author { get; set; } = "";
    public List<string> Matches { get; set; } = new();
    public List<string> Includes { get; set; } = new();
    public List<string> Excludes { get; set; } = new();
    public List<string> ExcludeMatches { get; set; } = new();
    public List<string> Grants { get; set; } = new();
    public List<string> Connects { get; set; } = new();
    public List<ScriptRequire> Requires { get; set; } = new();
    public List<ScriptResource> Resources { get; set; } = new();
    public string RunAt { get; set; } = "document-idle";
    public bool NoFrames { get; set; }
    public string Icon { get; set; } = "";
    public string HomepageUrl { get; set; } = "";
    public string SupportUrl { get; set; } = "";
    public string UpdateUrl { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
    public string License { get; set; } = "";
    public string Header { get; set; } = "";
    public string Code { get; set; } = "";
    public string FileName { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public string CatalogId { get; set; } = "";
    public string Source { get; set; } = "manual";
    public bool Enabled { get; set; } = true;
    public long InstalledAt { get; set; }
    public long UpdatedAt { get; set; }
    public string LastError { get; set; } = "";
    public long LastErrorAt { get; set; }
    public Dictionary<string, JsonElement> Values { get; set; } = new();
}

public sealed class CatalogScript
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Author { get; set; } = "";
    public string Version { get; set; } = "";
    public double Rating { get; set; }
    public long Total { get; set; }
    public int Daily { get; set; }
    public string Created { get; set; } = "";
    public string Updated { get; set; } = "";
    public List<string> Tags { get; set; } = new();
    [JsonPropertyName("code_url")]
    public string CodeUrl { get; set; } = "";
    public string Url { get; set; } = "";
}

public sealed class CatalogFile
{
    public int Version { get; set; }
    public string Source { get; set; } = "";
    public string Generated { get; set; } = "";
    public int Count { get; set; }
    public List<CatalogScript> Scripts { get; set; } = new();
}

public sealed class PendingInstall
{
    public string Token { get; set; } = "";
    public UserScriptRecord Record { get; set; } = null!;
    public bool IsUpdate { get; set; }
    public string ExistingId { get; set; } = "";
    public string Source { get; set; } = "";
    public string SourceUrl { get; set; } = "";
}

public sealed class InstallPreview
{
    public string Token { get; set; } = "";
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Namespace { get; set; } = "";
    public string Version { get; set; } = "";
    public string Description { get; set; } = "";
    public string Author { get; set; } = "";
    public List<string> Matches { get; set; } = new();
    public List<string> Includes { get; set; } = new();
    public List<string> Excludes { get; set; } = new();
    public List<string> ExcludeMatches { get; set; } = new();
    public List<string> Grants { get; set; } = new();
    public List<string> Connects { get; set; } = new();
    public List<string> Requires { get; set; } = new();
    public int ResourceCount { get; set; }
    public string RunAt { get; set; } = "document-idle";
    public bool NoFrames { get; set; }
    public bool IsUpdate { get; set; }
    public string ExistingId { get; set; } = "";
    public string ExistingVersion { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public string Source { get; set; } = "";
    public int CodeBytes { get; set; }
}

/// <summary>
/// Улучшенная система расширений ASTRA: менеджер пользовательских скриптов (совместим с Tampermonkey/Violentmonkey),
/// каталог Greasy Fork, проверка разрешений перед установкой, GM_* мост, обновления и хранилище значений.
/// </summary>
public static class UserscriptService
{
    private static readonly object Sync = new();
    private static List<UserScriptRecord>? _scripts;
    private static List<CatalogScript>? _catalog;
    private static string _runtimeJs = "";
    private static bool _runtimeLoaded;
    private static readonly byte[] Secret = RandomNumberGenerator.GetBytes(32);
    private static readonly ConcurrentDictionary<string, PendingInstall> Pending = new();
    private static readonly Dictionary<string, long> LastErrorSaved = new();
    private const int MaxScriptBytes = 2 * 1024 * 1024;
    private const int MaxValueBytes = 5 * 1024 * 1024;

    private static readonly JsonSerializerOptions StoreOpts = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions CamelOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = null
    };

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = false
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "text/javascript, application/javascript, text/html, application/json, */*;q=0.8");
        return client;
    }

    // ───────────────────────────── каталог ─────────────────────────────

    public static string AssetDir()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Assets");
        if (File.Exists(Path.Combine(dir, "newtab.html"))) return dir;
        var alt = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Assets"));
        return Directory.Exists(alt) ? alt : dir;
    }

    public static CatalogFile LoadCatalog()
    {
        lock (Sync)
        {
            if (_catalog != null) return new CatalogFile { Count = _catalog.Count, Scripts = _catalog.ToList() };
            try
            {
                var p = Path.Combine(AssetDir(), "userscripts-catalog.json");
                if (File.Exists(p))
                {
                    var c = JsonSerializer.Deserialize<CatalogFile>(File.ReadAllText(p), StoreOpts) ?? new CatalogFile();
                    _catalog = c.Scripts ?? new List<CatalogScript>();
                    return new CatalogFile { Version = c.Version, Source = c.Source, Generated = c.Generated, Count = _catalog.Count, Scripts = _catalog.ToList() };
                }
            }
            catch (Exception ex) { App.Log("CATALOG: " + ex.Message); }
            _catalog = new List<CatalogScript>();
            return new CatalogFile();
        }
    }

    public static CatalogScript? FindCatalogScript(string id)
    {
        if (!int.TryParse(id, out var n)) return null;
        LoadCatalog();
        lock (Sync) return _catalog?.FirstOrDefault(s => s.Id == n);
    }

    // ───────────────────────────── хранилище ─────────────────────────────

    private static string StorePath => Path.Combine(SettingsStore.DataDir, "userscripts", "index.json");

    private static void EnsureLoaded()
    {
        if (_scripts != null) return;
        try
        {
            if (File.Exists(StorePath))
            {
                _scripts = JsonSerializer.Deserialize<List<UserScriptRecord>>(File.ReadAllText(StorePath), StoreOpts) ?? new();
                foreach (var s in _scripts) NormalizeLoaded(s);
            }
            else _scripts = new();
        }
        catch (Exception ex)
        {
            App.Log("USERSCRIPTS LOAD: " + ex.Message);
            _scripts = new List<UserScriptRecord>();
        }
    }

    private static void NormalizeLoaded(UserScriptRecord s)
    {
        s.Names ??= new(); s.Descriptions ??= new(); s.Matches ??= new(); s.Includes ??= new(); s.Excludes ??= new();
        s.ExcludeMatches ??= new(); s.Grants ??= new(); s.Connects ??= new(); s.Requires ??= new(); s.Resources ??= new();
        s.Values ??= new();
        if (string.IsNullOrEmpty(s.RunAt)) s.RunAt = "document-idle";
        if (string.IsNullOrEmpty(s.Id)) s.Id = ComputeId(s.Namespace, s.Name, s.SourceUrl);
        foreach (var r in s.Resources)
        {
            if (r.Name == null) r.Name = "";
            if (r.Url == null) r.Url = "";
        }
        foreach (var r in s.Requires)
        {
            r.Url ??= ""; r.Code ??= "";
        }
    }

    private static void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            var tmp = StorePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_scripts ?? new List<UserScriptRecord>(), StoreOpts), new UTF8Encoding(false));
            File.Move(tmp, StorePath, true);
        }
        catch (Exception ex) { App.Log("USERSCRIPTS SAVE: " + ex.Message); }
    }

    private static UserScriptRecord Clone(UserScriptRecord s)
    {
        var json = JsonSerializer.Serialize(s, StoreOpts);
        var c = JsonSerializer.Deserialize<UserScriptRecord>(json, StoreOpts)!;
        NormalizeLoaded(c);
        return c;
    }

    public static List<UserScriptRecord> All()
    {
        lock (Sync)
        {
            EnsureLoaded();
            return _scripts!.OrderByDescending(s => s.Enabled).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).Select(Clone).ToList();
        }
    }

    public static UserScriptRecord? Get(string id)
    {
        lock (Sync)
        {
            EnsureLoaded();
            var s = _scripts!.FirstOrDefault(x => x.Id == id);
            return s == null ? null : Clone(s);
        }
    }

    public static int EnabledCount
    {
        get { lock (Sync) { EnsureLoaded(); return _scripts!.Count(s => s.Enabled); } }
    }

    public static bool SetEnabled(string id, bool enabled)
    {
        lock (Sync)
        {
            EnsureLoaded();
            var s = _scripts!.FirstOrDefault(x => x.Id == id);
            if (s == null) return false;
            s.Enabled = enabled;
            SaveLocked();
            return true;
        }
    }

    public static bool Remove(string id)
    {
        lock (Sync)
        {
            EnsureLoaded();
            var removed = _scripts!.RemoveAll(x => x.Id == id) > 0;
            if (removed) SaveLocked();
            return removed;
        }
    }

    // ───────────────────────────── разбор метаданных ─────────────────────────────

    private static bool IsLocale(string s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        var parts = s.Split('-');
        if (parts[0].Length != 2 || !parts[0].All(char.IsAsciiLetter)) return false;
        return parts.Skip(1).All(p => p.Length is >= 2 and <= 8 && p.All(char.IsAsciiLetterOrDigit));
    }

    private static (string key, string? locale) SplitMetaKey(string key)
    {
        int idx = key.IndexOf(':');
        if (idx > 0 && IsLocale(key[(idx + 1)..])) return (key[..idx].ToLowerInvariant(), key[(idx + 1)..].ToLowerInvariant());
        return (key.ToLowerInvariant(), null);
    }

    public static UserScriptRecord? ParseScript(string source, out string error)
    {
        error = "";
        var text = (source ?? "").TrimStart('\uFEFF');
        if (text.Trim().Length == 0) { error = "Пустой код скрипта"; return null; }
        if (Encoding.UTF8.GetByteCount(text) > MaxScriptBytes) { error = "Скрипт больше 2 МБ"; return null; }

        var rec = new UserScriptRecord { Code = text, RunAt = "document-idle" };
        bool inHeader = false, sawHeader = false;
        var header = new StringBuilder();
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var t = line.Trim();
            var body = t.StartsWith("//", StringComparison.Ordinal) ? t[2..].TrimStart() : t;
            if (body.StartsWith("/*", StringComparison.Ordinal)) body = body[2..].TrimStart();
            if (body.EndsWith("*/", StringComparison.Ordinal)) body = body[..^2].TrimEnd();
            if (!sawHeader)
            {
                if (body.Contains("==UserScript==", StringComparison.Ordinal)) { inHeader = true; sawHeader = true; header.AppendLine(line); }
                continue;
            }
            if (body.Contains("==/UserScript==", StringComparison.Ordinal)) break;
            if (!inHeader) break;
            header.AppendLine(line);
            if (!body.StartsWith('@')) continue;
            var rest = body[1..].Trim();
            if (rest.Length == 0) continue;
            string key, value;
            int sp = rest.IndexOfAny(new[] { ' ', '\t' });
            if (sp < 0) { key = rest; value = ""; }
            else { key = rest[..sp].Trim(); value = rest[(sp + 1)..].Trim(); }
            if (key.Equals("noframes", StringComparison.OrdinalIgnoreCase)) { rec.NoFrames = true; continue; }
            if (value.Length == 0) continue;
            var (baseKey, locale) = SplitMetaKey(key);
            switch (baseKey)
            {
                case "name":
                    if (locale != null) rec.Names[locale] = value; else rec.Name = value;
                    break;
                case "namespace": rec.Namespace = value; break;
                case "version": rec.Version = value; break;
                case "description":
                    if (locale != null) rec.Descriptions[locale] = value; else rec.Description = value;
                    break;
                case "author": rec.Author = value; break;
                case "match": rec.Matches.Add(value); break;
                case "include": rec.Includes.Add(value); break;
                case "exclude": rec.Excludes.Add(value); break;
                case "exclude-match": rec.ExcludeMatches.Add(value); break;
                case "run-at":
                    var ra = value.ToLowerInvariant();
                    if (ra is "document-start" or "document-body" or "document-end" or "document-idle") rec.RunAt = ra;
                    break;
                case "grant":
                    var g = value.Trim();
                    if (!g.Equals("none", StringComparison.OrdinalIgnoreCase) && !rec.Grants.Contains(g, StringComparer.OrdinalIgnoreCase))
                        rec.Grants.Add(g);
                    break;
                case "connect":
                    if (!rec.Connects.Contains(value, StringComparer.OrdinalIgnoreCase)) rec.Connects.Add(value);
                    break;
                case "require":
                    var reqUrl = value.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                    if (reqUrl.Length > 0 && rec.Requires.Count < 12) rec.Requires.Add(new ScriptRequire { Url = reqUrl });
                    break;
                case "resource":
                    var sp2 = value.IndexOfAny(new[] { ' ', '\t' });
                    if (sp2 > 0 && rec.Resources.Count < 20)
                    {
                        var rn = value[..sp2].Trim();
                        var ru = value[(sp2 + 1)..].Trim();
                        if (rn.Length > 0 && ru.Length > 0) rec.Resources.Add(new ScriptResource { Name = rn, Url = ru });
                    }
                    break;
                case "icon": rec.Icon = value; break;
                case "homepageurl": rec.HomepageUrl = value; break;
                case "supporturl": rec.SupportUrl = value; break;
                case "updateurl": rec.UpdateUrl = value; break;
                case "downloadurl": rec.DownloadUrl = value; break;
                case "license": rec.License = value; break;
            }
        }
        if (!sawHeader) { error = "Не найден блок метаданных ==UserScript=="; return null; }
        rec.Header = header.ToString();
        if (string.IsNullOrWhiteSpace(rec.Name))
        {
            if (rec.Names.Count > 0) rec.Name = rec.Names.Values.First();
            else { error = "В заголовке не указано имя (@name)"; return null; }
        }
        rec.Name = rec.Name.Trim();
        if (rec.Matches.Count == 0 && rec.Includes.Count == 0)
        {
            error = "В заголовке нет ни одного @match или @include — скрипт не знал бы, где запускаться";
            return null;
        }
        if (rec.Description.Length > 600) rec.Description = rec.Description[..600] + "…";
        rec.Id = ComputeId(rec.Namespace, rec.Name, rec.DownloadUrl.Length > 0 ? rec.DownloadUrl : rec.UpdateUrl);
        rec.FileName = SafeFileName(rec.Name) + ".user.js";
        return rec;
    }

    private static string SafeFileName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (var c in name.Trim())
            sb.Append(bad.Contains(c) || c == ' ' ? '-' : char.ToLowerInvariant(c));
        var s = Regex.Replace(sb.ToString(), "-+", "-").Trim('-');
        if (s.Length == 0) s = "script";
        return s.Length > 48 ? s[..48] : s;
    }

    public static string ComputeId(string ns, string name, string sourceUrl = "")
    {
        var basis = (!string.IsNullOrWhiteSpace(ns) ? ns.Trim() : (!string.IsNullOrWhiteSpace(sourceUrl) ? sourceUrl.Trim() : "astra")) + "\n" + (name ?? "").Trim();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(basis));
        return "u" + Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    // ───────────────────────────── сопоставление URL ─────────────────────────────

    private static bool GlobMatch(string text, string pattern)
    {
        int ti = 0, pi = 0, star = -1, mark = 0;
        while (ti < text.Length)
        {
            if (pi < pattern.Length && pattern[pi] == text[ti]) { ti++; pi++; }
            else if (pi < pattern.Length && pattern[pi] == '*') { star = pi; mark = ti; pi++; }
            else if (star >= 0) { pi = star + 1; mark++; ti = mark; }
            else return false;
        }
        while (pi < pattern.Length && pattern[pi] == '*') pi++;
        return pi == pattern.Length;
    }

    private static bool HostMatch(string pattern, string host)
    {
        var p = (pattern ?? "").ToLowerInvariant();
        if (p == "*") return true;
        if (p.StartsWith("*.", StringComparison.Ordinal))
        {
            var rest = p[2..];
            return host == rest || host.EndsWith("." + rest, StringComparison.Ordinal);
        }
        return p == host;
    }

    private static bool MatchPattern(string pattern, string url)
    {
        var p = (pattern ?? "").Trim();
        if (p.Length == 0) return false;
        if (p == "<all_urls>") return url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("file://", StringComparison.OrdinalIgnoreCase);
        var m = Regex.Match(p, @"^(\*|https?|file|ftp)://([^/]*)(/.*)?$", RegexOptions.IgnoreCase);
        if (!m.Success) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        var scheme = u.Scheme.ToLowerInvariant();
        var ps = m.Groups[1].Value.ToLowerInvariant();
        if (!((ps == "*" && (scheme == "http" || scheme == "https")) || ps == scheme)) return false;
        var path = u.PathAndQuery;
        var pp = m.Groups[3].Success && m.Groups[3].Value.Length > 0 ? m.Groups[3].Value : "/";
        if (scheme == "file") return GlobMatch(path, pp);
        var ph = m.Groups[2].Value.ToLowerInvariant();
        var host = u.Host.ToLowerInvariant();
        bool hostOk;
        if (ph.Contains(':'))
        {
            var hostPort = host + (u.IsDefaultPort ? "" : ":" + u.Port);
            hostOk = HostMatch(ph, hostPort);
        }
        else hostOk = HostMatch(ph, host);
        return hostOk && GlobMatch(path, pp);
    }

    private static bool IncludeMatch(string pattern, string url)
    {
        var p = (pattern ?? "").Trim();
        if (p.Length >= 2 && p[0] == '/' && p[^1] == '/')
        {
            try { return Regex.IsMatch(url, p[1..^1]); } catch { return false; }
        }
        return GlobMatch(url, p);
    }

    public static bool MatchesUrl(UserScriptRecord s, string? url)
    {
        if (string.IsNullOrEmpty(url)) return false;
        var httpLike = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("file://", StringComparison.OrdinalIgnoreCase);
        if (!httpLike) return false;
        bool ok = false;
        foreach (var m in s.Matches) if (MatchPattern(m, url)) { ok = true; break; }
        if (!ok) foreach (var inc in s.Includes) if (IncludeMatch(inc, url)) { ok = true; break; }
        if (!ok) return false;
        foreach (var ex in s.Excludes) if (IncludeMatch(ex, url)) return false;
        foreach (var ex in s.ExcludeMatches) if (MatchPattern(ex, url)) return false;
        return true;
    }

    public static List<string> ScriptsForUrl(string? url)
    {
        lock (Sync)
        {
            EnsureLoaded();
            return _scripts!.Where(s => s.Enabled && MatchesUrl(s, url)).Select(s => s.Name).ToList();
        }
    }

    public static bool ConnectAllows(UserScriptRecord meta, string targetHost, string pageHost)
    {
        var host = (targetHost ?? "").ToLowerInvariant();
        if (host.Length == 0) return false;
        if (string.Equals(host, pageHost, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var raw in meta.Connects)
        {
            var p = (raw ?? "").Trim().ToLowerInvariant();
            if (p.Length == 0) continue;
            if (p == "*") return true;
            if (p.StartsWith("*.", StringComparison.Ordinal))
            {
                var rest = p[2..];
                if (host == rest || host.EndsWith("." + rest, StringComparison.Ordinal)) return true;
            }
            else if (host == p || host.EndsWith("." + p, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    public static string HostOf(string? url)
    {
        try { return new Uri(url ?? "").Host.ToLowerInvariant(); } catch { return ""; }
    }

    public static string CanonOrigin(string? url)
    {
        try
        {
            var u = new Uri(url ?? "");
            if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return "";
            return u.Scheme.ToLowerInvariant() + "://" + u.Host.ToLowerInvariant() + (u.IsDefaultPort ? "" : ":" + u.Port);
        }
        catch { return ""; }
    }

    // ───────────────────────────── установка и обновление ─────────────────────────────

    public static string NormalizeInstallUrl(string input, out string error)
    {
        error = "";
        var raw = (input ?? "").Trim();
        if (raw.Length == 0) { error = "Укажите ссылку на скрипт"; return ""; }
        if (!raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        { error = "Ссылка должна начинаться с https://"; return ""; }
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var u)) { error = "Некорректная ссылка"; return ""; }
        var host = u.Host.ToLowerInvariant();
        if (host == "greasyfork.org" || host.EndsWith(".greasyfork.org") || host == "sleazyfork.org")
        {
            var m = Regex.Match(u.AbsolutePath, @"/scripts/(\d+)");
            if (m.Success) return "https://update.greasyfork.org/scripts/" + m.Groups[1].Value + "/script.user.js";
        }
        return u.AbsoluteUri;
    }

    private static async Task<byte[]> FetchBytesAsync(string url, int maxBytes, int timeoutSec, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSec, 3, 60)));
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using var stream = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buf = new byte[16384];
        while (true)
        {
            int n = await stream.ReadAsync(buf.AsMemory(0, buf.Length), cts.Token).ConfigureAwait(false);
            if (n <= 0) break;
            if (ms.Length + n > maxBytes) throw new InvalidOperationException("файл больше допустимого размера");
            ms.Write(buf, 0, n);
        }
        return ms.ToArray();
    }

    public static async Task<(string code, string error)> FetchScriptCodeAsync(string url)
    {
        try
        {
            var norm = NormalizeInstallUrl(url, out var err);
            if (err.Length > 0) return ("", err);
            var bytes = await FetchBytesAsync(norm, MaxScriptBytes, 25).ConfigureAwait(false);
            var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            if (text.Length == 0) return ("", "Сервер вернул пустой файл");
            return (text, "");
        }
        catch (Exception ex) { return ("", "Не удалось загрузить скрипт: " + ex.Message); }
    }

    public static (InstallPreview? preview, string error) PrepareInstall(string code, string sourceUrl, string source, string catalogId = "")
    {
        try
        {
            var rec = ParseScript(code, out var err);
            if (rec == null) return (null, err);
            if (string.IsNullOrEmpty(rec.UpdateUrl) && !string.IsNullOrWhiteSpace(sourceUrl)) rec.UpdateUrl = sourceUrl;
            if (string.IsNullOrEmpty(rec.DownloadUrl) && !string.IsNullOrWhiteSpace(sourceUrl)) rec.DownloadUrl = sourceUrl;
            rec.SourceUrl = sourceUrl ?? "";
            rec.CatalogId = catalogId ?? "";
            rec.Source = source;
            lock (Sync)
            {
                EnsureLoaded();
                var existing = _scripts!.FirstOrDefault(s => s.Id == rec.Id) ??
                               (!string.IsNullOrEmpty(sourceUrl) ? _scripts!.FirstOrDefault(s => !string.IsNullOrEmpty(s.SourceUrl) && string.Equals(s.SourceUrl, sourceUrl, StringComparison.OrdinalIgnoreCase)) : null);
                var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
                var pending = new PendingInstall
                {
                    Token = token, Record = rec, IsUpdate = existing != null, ExistingId = existing?.Id ?? "", Source = source, SourceUrl = sourceUrl ?? ""
                };
                Pending[token] = pending;
                // ограничиваем число ожидающих подтверждений
                if (Pending.Count > 30)
                {
                    foreach (var k in Pending.Keys.Take(Pending.Count - 20)) Pending.TryRemove(k, out _);
                }
                var preview = BuildPreview(pending, existing);
                return (preview, "");
            }
        }
        catch (Exception ex) { return (null, "Не удалось разобрать скрипт: " + ex.Message); }
    }

    private static InstallPreview BuildPreview(PendingInstall p, UserScriptRecord? existing)
    {
        var r = p.Record;
        return new InstallPreview
        {
            Token = p.Token, Id = existing?.Id ?? r.Id, Name = r.Name, Namespace = r.Namespace, Version = r.Version,
            Description = r.Description, Author = r.Author, Matches = r.Matches.ToList(), Includes = r.Includes.ToList(),
            Excludes = r.Excludes.ToList(), ExcludeMatches = r.ExcludeMatches.ToList(), Grants = r.Grants.ToList(),
            Connects = r.Connects.ToList(), Requires = r.Requires.Select(q => q.Url).ToList(), ResourceCount = r.Resources.Count,
            RunAt = r.RunAt, NoFrames = r.NoFrames, IsUpdate = existing != null, ExistingId = existing?.Id ?? "",
            ExistingVersion = existing?.Version ?? "", SourceUrl = p.SourceUrl, Source = p.Source, CodeBytes = Encoding.UTF8.GetByteCount(r.Code)
        };
    }

    public static PendingInstall? GetPending(string token)
    {
        if (string.IsNullOrEmpty(token)) return null;
        return Pending.TryGetValue(token, out var p) ? p : null;
    }

    public static void CancelPending(string token)
    {
        if (!string.IsNullOrEmpty(token)) Pending.TryRemove(token, out _);
    }

    public static async Task<(UserScriptRecord? record, List<string> warnings, string error)> CommitInstallAsync(string token)
    {
        if (!Pending.TryGetValue(token ?? "", out var pending)) return (null, new List<string>(), "Установка устарела — запросите предпросмотр заново");
        Pending.TryRemove(token!, out _);
        var rec = pending.Record;
        var warnings = new List<string>();

        var reqTasks = rec.Requires.Select(async r =>
        {
            try
            {
                var norm = NormalizeInstallUrl(r.Url, out var e);
                if (e.Length > 0) { warnings.Add("require " + r.Url + ": " + e); return; }
                var bytes = await FetchBytesAsync(norm, MaxScriptBytes, 15).ConfigureAwait(false);
                r.Code = Encoding.UTF8.GetString(bytes);
            }
            catch (Exception ex) { warnings.Add("Не загружен @require " + ShortUrl(r.Url) + ": " + ex.Message); }
        }).ToList();
        var resTasks = rec.Resources.Select(async res =>
        {
            try
            {
                var norm = NormalizeInstallUrl(res.Url, out var e);
                if (e.Length > 0) { warnings.Add("resource " + res.Name + ": " + e); return; }
                var bytes = await FetchBytesAsync(norm, 2 * 1024 * 1024, 15).ConfigureAwait(false);
                var ext = Path.GetExtension(Uri.TryCreate(norm, UriKind.Absolute, out var u) ? u.AbsolutePath : "").ToLowerInvariant();
                bool binary = ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".ico" or ".woff" or ".woff2" or ".ttf" or ".otf" or ".mp3" or ".mp4";
                if (binary) res.B64 = Convert.ToBase64String(bytes);
                else res.Text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            }
            catch (Exception ex) { warnings.Add("Не загружен @resource " + res.Name + ": " + ex.Message); }
        }).ToList();
        await Task.WhenAll(reqTasks.Concat(resTasks)).ConfigureAwait(false);

        lock (Sync)
        {
            EnsureLoaded();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var existing = _scripts!.FirstOrDefault(s => s.Id == pending.ExistingId)
                           ?? _scripts!.FirstOrDefault(s => s.Id == rec.Id)
                           ?? (!string.IsNullOrEmpty(pending.SourceUrl) ? _scripts!.FirstOrDefault(s => string.Equals(s.SourceUrl, pending.SourceUrl, StringComparison.OrdinalIgnoreCase)) : null);
            if (existing != null)
            {
                var keepId = existing.Id;
                var keepInstalled = existing.InstalledAt > 0 ? existing.InstalledAt : now;
                var keepEnabled = existing.Enabled;
                var keepValues = existing.Values;
                rec.Id = keepId;
                rec.InstalledAt = keepInstalled;
                rec.Enabled = keepEnabled;
                rec.Values = keepValues;
                rec.UpdatedAt = now;
                // при обновлении сохраняем уже загруженные @require/@resource, если новые не скачались
                for (int i = 0; i < rec.Requires.Count; i++)
                    if (string.IsNullOrEmpty(rec.Requires[i].Code) && i < existing.Requires.Count && existing.Requires[i].Url == rec.Requires[i].Url)
                        rec.Requires[i].Code = existing.Requires[i].Code;
                foreach (var nr in rec.Resources)
                    if (nr.Text == null && nr.B64 == null)
                    {
                        var old = existing.Resources.FirstOrDefault(x => x.Name == nr.Name && x.Url == nr.Url);
                        if (old != null) { nr.Text = old.Text; nr.B64 = old.B64; }
                    }
                var idx = _scripts!.IndexOf(existing);
                _scripts[idx] = rec;
            }
            else
            {
                rec.Id = rec.Id is { Length: > 0 } ? rec.Id : ComputeId(rec.Namespace, rec.Name, pending.SourceUrl);
                rec.InstalledAt = now;
                rec.UpdatedAt = now;
                rec.Enabled = true;
                rec.Values = new Dictionary<string, JsonElement>();
                _scripts!.Add(rec);
            }
            SaveLocked();
            return (Clone(rec), warnings, "");
        }
    }

    public static async Task<(UserScriptRecord? record, List<string> warnings, string error)> UpdateScriptAsync(string id)
    {
        UserScriptRecord? current;
        lock (Sync) { EnsureLoaded(); current = _scripts!.FirstOrDefault(s => s.Id == id); if (current != null) current = Clone(current); }
        if (current == null) return (null, new List<string>(), "Скрипт не найден");
        var url = !string.IsNullOrWhiteSpace(current.SourceUrl) ? current.SourceUrl : (!string.IsNullOrWhiteSpace(current.DownloadUrl) ? current.DownloadUrl : current.UpdateUrl);
        if (string.IsNullOrWhiteSpace(url)) return (null, new List<string>(), "У скрипта не указан источник обновления");
        var (code, err) = await FetchScriptCodeAsync(url).ConfigureAwait(false);
        if (err.Length > 0) return (null, new List<string>(), err);
        var (preview, perr) = PrepareInstall(code, url, string.IsNullOrEmpty(current.Source) ? "url" : current.Source, current.CatalogId);
        if (preview == null) return (null, new List<string>(), perr);
        // обновляем именно этот скрипт, даже если метаданные поменяли имя
        if (Pending.TryGetValue(preview.Token, out var p))
        {
            p.ExistingId = current.Id;
            p.IsUpdate = true;
        }
        return await CommitInstallAsync(preview.Token).ConfigureAwait(false);
    }

    private static string ShortUrl(string url) => url.Length <= 48 ? url : url[..45] + "…";

    // ───────────────────────────── значения GM_* и ошибки ─────────────────────────────

    public static (bool ok, string error) SetValue(string scriptId, string key, JsonElement value)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 256) return (false, "некорректный ключ");
        lock (Sync)
        {
            EnsureLoaded();
            var s = _scripts!.FirstOrDefault(x => x.Id == scriptId);
            if (s == null) return (false, "скрипт не найден");
            var old = s.Values.TryGetValue(key, out var ov) ? ov : default;
            s.Values[key] = value.Clone();
            if (JsonSerializer.SerializeToUtf8Bytes(s.Values, CamelOpts).Length > MaxValueBytes)
            {
                if (old.ValueKind != JsonValueKind.Undefined) s.Values[key] = old; else s.Values.Remove(key);
                return (false, "хранилище скрипта переполнено (лимит 5 МБ)");
            }
            SaveLocked();
            return (true, "");
        }
    }

    public static bool DeleteValue(string scriptId, string key)
    {
        lock (Sync)
        {
            EnsureLoaded();
            var s = _scripts!.FirstOrDefault(x => x.Id == scriptId);
            if (s == null) return false;
            if (!s.Values.Remove(key)) return false;
            SaveLocked();
            return true;
        }
    }

    public static void RecordError(string scriptId, string message)
    {
        var msg = (message ?? "script error").Trim();
        if (msg.Length > 500) msg = msg[..500];
        lock (Sync)
        {
            EnsureLoaded();
            var s = _scripts!.FirstOrDefault(x => x.Id == scriptId);
            if (s == null) return;
            s.LastError = msg;
            s.LastErrorAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var now = Environment.TickCount64;
            if (!LastErrorSaved.TryGetValue(scriptId, out var last) || now - last > 4000)
            {
                LastErrorSaved[scriptId] = now;
                SaveLocked();
            }
        }
    }

    // ───────────────────────────── сборка внедряемого бандла ─────────────────────────────

    private static string TokenFor(string scriptId)
    {
        using var h = new HMACSHA256(Secret);
        return Convert.ToHexString(h.ComputeHash(Encoding.UTF8.GetBytes(scriptId))).ToLowerInvariant();
    }

    public static bool VerifyToken(string scriptId, string token)
    {
        if (string.IsNullOrEmpty(scriptId) || string.IsNullOrEmpty(token)) return false;
        var expected = Encoding.ASCII.GetBytes(TokenFor(scriptId));
        var got = Encoding.ASCII.GetBytes(token.ToLowerInvariant());
        return expected.Length == got.Length && CryptographicOperations.FixedTimeEquals(expected, got);
    }

    private static string LoadRuntimeJs()
    {
        if (_runtimeLoaded) return _runtimeJs;
        _runtimeLoaded = true;
        try
        {
            var p = Path.Combine(AssetDir(), "ext-runtime.js");
            if (File.Exists(p)) _runtimeJs = File.ReadAllText(p, Encoding.UTF8);
        }
        catch (Exception ex) { App.Log("EXT RUNTIME: " + ex.Message); }
        return _runtimeJs;
    }

    public static string? ScriptTokenForHost(string scriptId) => TokenFor(scriptId);

    /// <summary>Готовит JS-бандл (рантайм + включённые скрипты) для AddScriptToExecuteOnDocumentCreatedAsync.</summary>
    public static string? BuildInjectionScript(bool extensionsEnabled)
    {
        if (!extensionsEnabled) return null;
        var runtime = LoadRuntimeJs();
        if (string.IsNullOrEmpty(runtime)) return null;
        List<object> payload;
        lock (Sync)
        {
            EnsureLoaded();
            var enabled = _scripts!.Where(s => s.Enabled && (s.Matches.Count > 0 || s.Includes.Count > 0) && !string.IsNullOrWhiteSpace(s.Code)).ToList();
            if (enabled.Count == 0) return null;
            payload = enabled.Select(s =>
            {
                var resources = new Dictionary<string, object>();
                foreach (var r in s.Resources)
                {
                    if (string.IsNullOrEmpty(r.Name)) continue;
                    if (r.B64 != null) resources[r.Name] = new { b64 = r.B64 };
                    else resources[r.Name] = new { text = r.Text ?? "" };
                }
                return (object)new
                {
                    id = s.Id, name = s.Name, names = s.Names, @namespace = s.Namespace, version = s.Version,
                    description = s.Description, descriptions = s.Descriptions, author = s.Author,
                    matches = s.Matches, includes = s.Includes, excludes = s.Excludes, excludeMatches = s.ExcludeMatches,
                    runAt = s.RunAt, grants = s.Grants, connects = s.Connects, noframes = s.NoFrames,
                    icon = s.Icon, license = s.License, homepage = s.HomepageUrl, support = s.SupportUrl,
                    updateUrl = s.UpdateUrl, downloadUrl = s.DownloadUrl,
                    requires = s.Requires.Where(q => !string.IsNullOrEmpty(q.Code)).Select(q => q.Code).ToList(),
                    resources,
                    values = s.Values,
                    code = s.Code, file = s.FileName, token = TokenFor(s.Id)
                };
            }).ToList();
        }
        var json = JsonSerializer.Serialize(payload, CamelOpts);
        var secretLiteral = JsonSerializer.Serialize(Convert.ToBase64String(Secret));
        return runtime + "\n;if(location.hostname!=='astra.newtab'){window.__astraGmBoot(" + json + "," + secretLiteral + ");}\n";
    }

    /// <summary>JS-вызов доставки события в рантайм скриптов конкретной вкладки (секрет не покидает хост).</summary>
    public static string BuildDispatchScript(object payload)
    {
        var json = JsonSerializer.Serialize(payload, CamelOpts);
        var secretLiteral = JsonSerializer.Serialize(Convert.ToBase64String(Secret));
        return "window.__astraGmDispatch && window.__astraGmDispatch(" + secretLiteral + "," + json + ");";
    }

    public static bool ClearError(string id)
    {
        lock (Sync)
        {
            EnsureLoaded();
            var s = _scripts!.FirstOrDefault(x => x.Id == id);
            if (s == null) return false;
            if (s.LastError.Length == 0 && s.LastErrorAt == 0) return true;
            s.LastError = "";
            s.LastErrorAt = 0;
            SaveLocked();
            return true;
        }
    }
}
