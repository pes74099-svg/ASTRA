using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Astra.Services;

public sealed class BrowserProfileInfo
{
    public string Id { get; set; } = "";
    public string Browser { get; set; } = "";
    public string Glyph { get; set; } = "?";
    public string ProfileName { get; set; } = "";
    public string Kind { get; set; } = "chromium"; // chromium | firefox
    public string ProfileDir { get; set; } = "";
    public string UserDataDir { get; set; } = "";
    public int HistoryCount { get; set; }
    public int BookmarkCount { get; set; }
    public int LoginCount { get; set; }
    public int LockedLoginCount { get; set; }
    public int CookieCount { get; set; }
    public int LockedCookieCount { get; set; }
    public bool HasHistory => HistoryCount > 0;
    public bool HasBookmarks => BookmarkCount > 0;
    public bool HasPasswords => LoginCount > 0;
    public bool HasCookies => CookieCount > 0;
    public string Note { get; set; } = "";
}

public sealed class ImportOptions
{
    public bool History { get; set; } = true;
    public bool Bookmarks { get; set; } = true;
    public bool Passwords { get; set; }
    public bool Cookies { get; set; }
}

public sealed class ImportedCookie
{
    public string Domain { get; set; } = "";
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public string Path { get; set; } = "/";
    public bool Secure { get; set; }
    public bool HttpOnly { get; set; }
    public string SameSite { get; set; } = "lax";
    public long ExpiresUnix { get; set; }
}

public sealed class ImportResult
{
    public List<BookmarkEntry> Bookmarks { get; } = new();
    public List<HistoryEntry> History { get; } = new();
    public List<ImportedLogin> Logins { get; } = new();
    public List<ImportedCookie> Cookies { get; } = new();
    public List<string> Warnings { get; } = new();
    public int LockedLogins { get; set; }
    public int LockedCookies { get; set; }
}

/// <summary>
/// Импорт данных из установленных браузеров (Chromium-семейство и Firefox).
/// Читает только копии баз во временной папке, оригиналы не изменяет.
/// Пароли Chromium v10/v11 — AES-256-GCM с ключом из Local State (DPAPI);
/// пароли Firefox — NSS key4.db (PBES2/PBKDF2) + SDR из logins.json.
/// Защищённые привязкой к устройству v20 честно помечаются как недоступные.
/// </summary>
public static class BrowserImportService
{
    private const long WebKitEpochDeltaMicros = 11644473600000000L;

    // ───────────────────────────── обнаружение профилей ─────────────────────────────

    public static List<BrowserProfileInfo> Detect()
    {
        var list = new List<BrowserProfileInfo>();
        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            AddChromium(list, "Google Chrome", "C", Path.Combine(local, "Google", "Chrome", "User Data"));
            AddChromium(list, "Microsoft Edge", "E", Path.Combine(local, "Microsoft", "Edge", "User Data"));
            AddChromium(list, "Brave", "B", Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data"));
            AddChromium(list, "Vivaldi", "V", Path.Combine(local, "Vivaldi", "User Data"));
            AddChromium(list, "Yandex Browser", "Y", Path.Combine(local, "Yandex", "YandexBrowser", "User Data"));
            AddChromium(list, "Chromium", "C", Path.Combine(local, "Chromium", "User Data"));
            AddChromium(list, "Opera", "O", Path.Combine(roaming, "Opera Software", "Opera Stable"));
            AddChromium(list, "Opera GX", "O", Path.Combine(roaming, "Opera Software", "Opera GX Stable"));
            AddFirefox(list, roaming);
        }
        catch (Exception ex)
        {
            App.Log("IMPORT DETECT: " + ex.Message);
        }
        // на всякий случай убираем дубли по пути
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return list.Where(p => seen.Add(p.ProfileDir)).ToList();
    }

    private static string ProfileId(string kind, string dir)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(kind + "|" + dir.ToLowerInvariant()));
        return kind[0] + ":" + Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    private static void AddChromium(List<BrowserProfileInfo> list, string browser, string glyph, string root)
    {
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;
        var dirs = new List<string>();
        if (LooksLikeChromiumProfile(root)) dirs.Add(root);
        try
        {
            foreach (var d in Directory.GetDirectories(root))
            {
                var name = Path.GetFileName(d);
                if (name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase) || name.Equals("Default", StringComparison.OrdinalIgnoreCase))
                {
                    if (LooksLikeChromiumProfile(d)) dirs.Add(d);
                }
            }
        }
        catch { }
        dirs = dirs.OrderBy(d => Path.GetFileName(d).Equals("Default", StringComparison.OrdinalIgnoreCase) ? 0 :
            int.TryParse(Path.GetFileName(d).Replace("Profile ", ""), out var n) ? n + 1 : 999).ToList();
        foreach (var dir in dirs)
        {
            var fileName = Path.GetFileName(dir);
            var display = ReadChromiumProfileName(dir) ?? (fileName.Equals("Default", StringComparison.OrdinalIgnoreCase) ? "Default" : fileName);
            var info = new BrowserProfileInfo
            {
                Id = ProfileId("chromium", dir), Browser = browser, Glyph = glyph, Kind = "chromium",
                ProfileDir = dir, UserDataDir = root, ProfileName = display
            };
            FillChromiumCounts(info);
            list.Add(info);
        }
    }

    private static bool LooksLikeChromiumProfile(string dir)
    {
        try
        {
            return File.Exists(Path.Combine(dir, "Bookmarks")) || File.Exists(Path.Combine(dir, "History")) ||
                   File.Exists(Path.Combine(dir, "Login Data")) || File.Exists(Path.Combine(dir, "Network", "Cookies")) ||
                   File.Exists(Path.Combine(dir, "Cookies"));
        }
        catch { return false; }
    }

    private static string? ReadChromiumProfileName(string dir)
    {
        try
        {
            var p = Path.Combine(dir, "Preferences");
            if (!File.Exists(p)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(p));
            if (doc.RootElement.TryGetProperty("profile", out var prof) && prof.ValueKind == JsonValueKind.Object &&
                prof.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
            {
                var v = (name.GetString() ?? "").Trim();
                if (v.Length > 0) return v;
            }
        }
        catch { }
        return null;
    }

    private static void AddFirefox(List<BrowserProfileInfo> list, string roaming)
    {
        var ffRoot = Path.Combine(roaming, "Mozilla", "Firefox");
        var profilesDir = Path.Combine(ffRoot, "Profiles");
        if (!Directory.Exists(profilesDir)) return;
        var defaults = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var iniName in new[] { "installs.ini", "profiles.ini" })
            {
                var ini = Path.Combine(ffRoot, iniName);
                if (!File.Exists(ini)) continue;
                foreach (var line in File.ReadLines(ini))
                {
                    var t = line.Trim();
                    if (t.StartsWith("Default=", StringComparison.OrdinalIgnoreCase) || t.StartsWith("Path=", StringComparison.OrdinalIgnoreCase))
                    {
                        var v = t[(t.IndexOf('=') + 1)..].Trim().Replace('/', '\\');
                        var seg = v.Split('\\', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
                        if (!string.IsNullOrEmpty(seg)) defaults.Add(seg);
                    }
                }
            }
        }
        catch { }

        foreach (var dir in Directory.GetDirectories(profilesDir))
        {
            var hasData = File.Exists(Path.Combine(dir, "places.sqlite")) || File.Exists(Path.Combine(dir, "logins.json")) ||
                          File.Exists(Path.Combine(dir, "cookies.sqlite")) || File.Exists(Path.Combine(dir, "key4.db"));
            if (!hasData) continue;
            var info = new BrowserProfileInfo
            {
                Id = ProfileId("firefox", dir), Browser = "Mozilla Firefox", Glyph = "F", Kind = "firefox",
                ProfileDir = dir, UserDataDir = ffRoot,
                ProfileName = Path.GetFileName(dir) + (defaults.Contains(Path.GetFileName(dir)) ? " · основной" : "")
            };
            FillFirefoxCounts(info);
            list.Add(info);
        }
    }

    // ───────────────────────────── подсчёт записей ─────────────────────────────

    private static void FillChromiumCounts(BrowserProfileInfo info)
    {
        var dir = info.ProfileDir;
        try { info.BookmarkCount = Math.Min(5000, CountChromiumBookmarks(Path.Combine(dir, "Bookmarks"))); } catch { }
        try
        {
            var hp = Path.Combine(dir, "History");
            if (File.Exists(hp))
            {
                using var copy = TempSqliteCopy.Create(hp, SettingsStore.TempDir);
                using var db = copy.Open();
                info.HistoryCount = Convert.ToInt32(db.Scalar("SELECT COUNT(*) FROM urls WHERE url LIKE 'http%'") ?? 0);
            }
        }
        catch { }
        try
        {
            var lp = Path.Combine(dir, "Login Data");
            if (File.Exists(lp))
            {
                using var copy = TempSqliteCopy.Create(lp, SettingsStore.TempDir);
                using var db = copy.Open();
                info.LoginCount = Convert.ToInt32(db.Scalar("SELECT COUNT(*) FROM logins WHERE length(password_value) > 0") ?? 0);
                // substr() от BLOB возвращает BLOB, поэтому сравниваем hex-представление первых трёх байт ('v20')
                info.LockedLoginCount = Convert.ToInt32(db.Scalar("SELECT COUNT(*) FROM logins WHERE length(password_value) > 0 AND hex(substr(password_value,1,3)) = '763230'") ?? 0);
            }
        }
        catch { }
        try
        {
            var cp = ChromiumCookiesPath(dir);
            if (cp != null)
            {
                using var copy = TempSqliteCopy.Create(cp, SettingsStore.TempDir);
                using var db = copy.Open();
                info.CookieCount = Convert.ToInt32(db.Scalar("SELECT COUNT(*) FROM cookies") ?? 0);
                try { info.LockedCookieCount = Convert.ToInt32(db.Scalar("SELECT COUNT(*) FROM cookies WHERE coalesce(value,'') = '' AND length(encrypted_value) >= 3 AND hex(substr(encrypted_value,1,3)) = '763230'") ?? 0); } catch { }
            }
        }
        catch { }
        var notes = new List<string>();
        if (info.LockedLoginCount > 0)
            notes.Add($"{info.LockedLoginCount} паролей защищены привязкой к устройству (v20) — для них используйте экспорт CSV из браузера.");
        if (info.LockedCookieCount > 0)
            notes.Add($"{info.LockedCookieCount} cookies защищены привязкой к устройству (v20) и не переносятся.");
        info.Note = string.Join(" ", notes);
    }

    private static void FillFirefoxCounts(BrowserProfileInfo info)
    {
        var dir = info.ProfileDir;
        try
        {
            var pp = Path.Combine(dir, "places.sqlite");
            if (File.Exists(pp))
            {
                using var copy = TempSqliteCopy.Create(pp, SettingsStore.TempDir);
                using var db = copy.Open();
                info.HistoryCount = Convert.ToInt32(db.Scalar("SELECT COUNT(*) FROM moz_places WHERE hidden = 0 AND url LIKE 'http%'") ?? 0);
                info.BookmarkCount = Math.Min(5000, Convert.ToInt32(db.Scalar("SELECT COUNT(*) FROM moz_bookmarks b JOIN moz_places p ON p.id = b.fk WHERE b.type = 1 AND p.url LIKE 'http%'") ?? 0));
            }
        }
        catch { }
        try
        {
            var lp = Path.Combine(dir, "logins.json");
            if (File.Exists(lp))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(lp));
                if (doc.RootElement.TryGetProperty("logins", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    info.LoginCount = arr.GetArrayLength();
            }
        }
        catch { }
        try
        {
            var cp = Path.Combine(dir, "cookies.sqlite");
            if (File.Exists(cp))
            {
                using var copy = TempSqliteCopy.Create(cp, SettingsStore.TempDir);
                using var db = copy.Open();
                info.CookieCount = Convert.ToInt32(db.Scalar("SELECT COUNT(*) FROM moz_cookies") ?? 0);
            }
        }
        catch { }
        if (info.LoginCount > 0)
            info.Note = "Пароли Firefox читаются локально; если установлен основной пароль — потребуется экспорт CSV.";
    }

    private static string? ChromiumCookiesPath(string profileDir)
    {
        var n = Path.Combine(profileDir, "Network", "Cookies");
        if (File.Exists(n)) return n;
        var old = Path.Combine(profileDir, "Cookies");
        return File.Exists(old) ? old : null;
    }

    private static string? FindLocalState(string userDataDir, string profileDir)
    {
        foreach (var dir in new[] { userDataDir, profileDir, Path.GetDirectoryName(profileDir) ?? "", Path.GetDirectoryName(Path.GetDirectoryName(profileDir) ?? "") ?? "" })
        {
            if (string.IsNullOrEmpty(dir)) continue;
            var p = Path.Combine(dir, "Local State");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    // ───────────────────────────── импорт ─────────────────────────────

    public static ImportResult Import(BrowserProfileInfo profile, ImportOptions opt)
    {
        var res = new ImportResult();
        if (profile.Kind == "firefox") ImportFirefox(profile, opt, res);
        else ImportChromium(profile, opt, res);
        return res;
    }

    private static void ImportChromium(BrowserProfileInfo profile, ImportOptions opt, ImportResult res)
    {
        var dir = profile.ProfileDir;
        if (opt.Bookmarks)
        {
            try
            {
                var bp = Path.Combine(dir, "Bookmarks");
                if (File.Exists(bp)) ParseChromiumBookmarks(bp, res.Bookmarks);
            }
            catch (Exception ex) { res.Warnings.Add($"{profile.Browser}: закладки не прочитаны ({ex.Message})"); }
        }
        if (opt.History)
        {
            try
            {
                var hp = Path.Combine(dir, "History");
                if (File.Exists(hp))
                {
                    using var copy = TempSqliteCopy.Create(hp, SettingsStore.TempDir);
                    using var db = copy.Open();
                    var rows = db.Query("SELECT url, title, last_visit_time FROM urls WHERE url LIKE 'http%' ORDER BY last_visit_time DESC LIMIT 5000");
                    foreach (var r in rows)
                    {
                        var url = Convert.ToString(r[0]) ?? "";
                        if (!IsWebUrl(url)) continue;
                        var title = (Convert.ToString(r[1]) ?? "").Trim();
                        var ts = r[2] is long l ? l : 0;
                        res.History.Add(new HistoryEntry { Url = url, Title = title.Length > 0 ? title : HostOf(url), VisitedAt = ChromiumTimeToUnixMs(ts) });
                    }
                }
            }
            catch (Exception ex) { res.Warnings.Add($"{profile.Browser}: история не прочитана ({ex.Message})"); }
        }

        byte[]? key32 = null;
        bool keyTried = false;
        byte[]? GetKey()
        {
            if (keyTried) return key32;
            keyTried = true;
            try
            {
                var ls = FindLocalState(profile.UserDataDir, profile.ProfileDir);
                if (ls != null)
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(ls));
                    if (doc.RootElement.TryGetProperty("os_crypt", out var oc) && oc.ValueKind == JsonValueKind.Object &&
                        oc.TryGetProperty("encrypted_key", out var ek) && ek.ValueKind == JsonValueKind.String)
                    {
                        var blob = Convert.FromBase64String(ek.GetString() ?? "");
                        if (blob.Length > 5 && Encoding.ASCII.GetString(blob, 0, 5) == "DPAPI")
                        {
                            var dp = new byte[blob.Length - 5];
                            Array.Copy(blob, 5, dp, 0, dp.Length);
                            var raw = NativeCrypto.DpapiUnprotect(dp);
                            if (raw.Length == 32) key32 = raw;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                res.Warnings.Add($"{profile.Browser}: ключ шифрования недоступен ({ex.Message})");
            }
            return key32;
        }

        if (opt.Passwords)
        {
            try
            {
                var lp = Path.Combine(dir, "Login Data");
                if (File.Exists(lp))
                {
                    using var copy = TempSqliteCopy.Create(lp, SettingsStore.TempDir);
                    using var db = copy.Open();
                    List<object?[]> rows;
                    try { rows = db.Query("SELECT origin_url, action_url, username_value, password_value FROM logins WHERE length(password_value) > 0"); }
                    catch { rows = db.Query("SELECT origin_url, '', username_value, password_value FROM logins WHERE length(password_value) > 0"); }
                    foreach (var r in rows)
                    {
                        var origin = (Convert.ToString(r[0]) ?? "").Trim();
                        if (!PasswordStore.TryParseUrl(origin, false, out _, out var host, out _, out var abs)) continue;
                        var username = Convert.ToString(r[2]) ?? "";
                        string? pass = null;
                        var blob = r[3] as byte[];
                        var text = r[3] as string;
                        if (blob != null && blob.Length > 0)
                        {
                            if (blob.Length >= 3 && blob[0] == (byte)'v' && blob[1] == (byte)'2' && blob[2] == (byte)'0')
                            {
                                res.LockedLogins++;
                                continue;
                            }
                            if (blob.Length >= 3 && blob[0] == (byte)'v' && blob[1] == (byte)'1' && (blob[2] == (byte)'0' || blob[2] == (byte)'1'))
                            {
                                byte[] plain;
                                var k = GetKey();
                                if (k != null && NativeCrypto.TryDecryptChromiumV10(blob, k, out plain))
                                    pass = Encoding.UTF8.GetString(plain);
                                else if (NativeCrypto.TryDecryptChromiumLegacyCbc(blob, out plain))
                                    pass = Encoding.UTF8.GetString(plain);
                            }
                            else
                            {
                                try { pass = Encoding.UTF8.GetString(NativeCrypto.DpapiUnprotect(blob)); } catch { }
                            }
                        }
                        else if (!string.IsNullOrEmpty(text))
                        {
                            pass = text;
                        }
                        if (string.IsNullOrEmpty(pass)) continue;
                        res.Logins.Add(new ImportedLogin
                        {
                            Origin = abs, Url = abs, Title = host, Username = username, Password = pass, Source = profile.Browser
                        });
                    }
                }
            }
            catch (Exception ex) { res.Warnings.Add($"{profile.Browser}: пароли не прочитаны ({ex.Message})"); }
        }

        if (opt.Cookies)
        {
            try
            {
                var cp = ChromiumCookiesPath(dir);
                if (cp != null)
                {
                    byte[]? key = GetKey();
                    using var copy = TempSqliteCopy.Create(cp, SettingsStore.TempDir);
                    using var db = copy.Open();
                    int dbVersion = 0;
                    try
                    {
                        var v = db.Scalar("SELECT value FROM meta WHERE key = 'version'");
                        int.TryParse(Convert.ToString(v), out dbVersion);
                    }
                    catch { }
                    List<object?[]> rows;
                    try { rows = db.Query("SELECT host_key, name, value, encrypted_value, path, expires_utc, is_secure, is_httponly, samesite FROM cookies LIMIT 8000"); }
                    catch { rows = db.Query("SELECT host_key, name, value, encrypted_value, path, expires_utc, is_secure, is_httponly, -1 FROM cookies LIMIT 8000"); }
                    var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    foreach (var r in rows)
                    {
                        var host = (Convert.ToString(r[0]) ?? "").Trim();
                        var name = Convert.ToString(r[1]) ?? "";
                        var plainValue = Convert.ToString(r[2]) ?? "";
                        var enc = r[3] as byte[] ?? Array.Empty<byte>();
                        var path = (Convert.ToString(r[4]) ?? "/").Trim();
                        if (path.Length == 0) path = "/";
                        var expUtc = r[5] is long el ? el : 0;
                        var secure = r[6] is long s && s != 0;
                        var httpOnly = r[7] is long h && h != 0;
                        var sameSiteInt = r[8] is long ss ? (int)ss : -1;
                        if (host.Length == 0 || name.Length == 0) continue;
                        var value = plainValue;
                        if (value.Length == 0 && enc.Length > 0)
                        {
                            if (enc.Length >= 3 && enc[0] == (byte)'v' && enc[1] == (byte)'2' && enc[2] == (byte)'0')
                            {
                                res.LockedCookies++;
                                continue;
                            }
                            byte[] plain = Array.Empty<byte>();
                            bool ok = false;
                            if (enc.Length >= 3 && enc[0] == (byte)'v' && enc[1] == (byte)'1' && (enc[2] == (byte)'0' || enc[2] == (byte)'1'))
                            {
                                if (key != null) ok = NativeCrypto.TryDecryptChromiumV10(enc, key, out plain);
                                if (!ok) ok = NativeCrypto.TryDecryptChromiumLegacyCbc(enc, out plain);
                            }
                            else
                            {
                                try { plain = NativeCrypto.DpapiUnprotect(enc); ok = true; } catch { }
                            }
                            if (!ok) continue;
                            // Chrome 130+ (БД версии >= 24) добавляет к открытому тексту SHA256(host_key)
                            if (dbVersion >= 24 && plain.Length >= 32)
                            {
                                var digest = SHA256.HashData(Encoding.UTF8.GetBytes(host));
                                bool prefix = true;
                                for (int i = 0; i < 32; i++) if (plain[i] != digest[i]) { prefix = false; break; }
                                if (prefix)
                                {
                                    var stripped = new byte[plain.Length - 32];
                                    Array.Copy(plain, 32, stripped, 0, stripped.Length);
                                    plain = stripped;
                                }
                            }
                            value = Encoding.UTF8.GetString(plain);
                        }
                        if (value.Length == 0) continue;
                        long expiresUnix = 0;
                        if (expUtc > 0)
                        {
                            expiresUnix = (expUtc - WebKitEpochDeltaMicros) / 1_000_000L;
                            if (expiresUnix <= nowUnix) continue;
                        }
                        var sameSite = sameSiteInt switch
                        {
                            0 => "none",
                            1 => "lax",
                            2 => "strict",
                            _ => "lax"
                        };
                        if (sameSite == "none" && !secure) secure = true;
                        res.Cookies.Add(new ImportedCookie
                        {
                            Domain = host, Name = name, Value = value, Path = path, Secure = secure, HttpOnly = httpOnly,
                            SameSite = sameSite, ExpiresUnix = expiresUnix
                        });
                    }
                }
            }
            catch (Exception ex) { res.Warnings.Add($"{profile.Browser}: куки не прочитаны ({ex.Message})"); }
        }
    }

    private static void ImportFirefox(BrowserProfileInfo profile, ImportOptions opt, ImportResult res)
    {
        var dir = profile.ProfileDir;
        if (opt.Bookmarks || opt.History)
        {
            try
            {
                var pp = Path.Combine(dir, "places.sqlite");
                if (File.Exists(pp))
                {
                    using var copy = TempSqliteCopy.Create(pp, SettingsStore.TempDir);
                    using var db = copy.Open();
                    if (opt.Bookmarks)
                    {
                        var rows = db.Query("SELECT COALESCE(NULLIF(b.title, ''), p.title, p.url) AS t, p.url, b.dateAdded " +
                                            "FROM moz_bookmarks b JOIN moz_places p ON p.id = b.fk " +
                                            "WHERE b.type = 1 AND p.url LIKE 'http%' ORDER BY b.dateAdded DESC LIMIT 5000");
                        foreach (var r in rows)
                        {
                            var url = Convert.ToString(r[1]) ?? "";
                            if (!IsWebUrl(url)) continue;
                            var title = (Convert.ToString(r[0]) ?? "").Trim();
                            var added = r[2] is long d ? d / 1000 : 0;
                            res.Bookmarks.Add(new BookmarkEntry { Url = url, Title = title.Length > 0 ? title : HostOf(url), AddedAt = added > 0 ? added : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
                        }
                    }
                    if (opt.History)
                    {
                        var rows = db.Query("SELECT url, title, last_visit_date FROM moz_places WHERE hidden = 0 AND url LIKE 'http%' AND last_visit_date IS NOT NULL ORDER BY last_visit_date DESC LIMIT 5000");
                        foreach (var r in rows)
                        {
                            var url = Convert.ToString(r[0]) ?? "";
                            if (!IsWebUrl(url)) continue;
                            var title = (Convert.ToString(r[1]) ?? "").Trim();
                            var ts = r[2] is long u ? u / 1000 : 0;
                            res.History.Add(new HistoryEntry { Url = url, Title = title.Length > 0 ? title : HostOf(url), VisitedAt = ts > 0 ? ts : 0 });
                        }
                    }
                }
            }
            catch (Exception ex) { res.Warnings.Add($"Firefox: закладки/история не прочитаны ({ex.Message})"); }
        }

        if (opt.Passwords)
        {
            try
            {
                var loginsPath = Path.Combine(dir, "logins.json");
                var key4Path = Path.Combine(dir, "key4.db");
                if (File.Exists(loginsPath) && File.Exists(key4Path))
                    ReadFirefoxLogins(profile, loginsPath, key4Path, res);
                else if (File.Exists(loginsPath))
                    res.Warnings.Add("Firefox: не найден key4.db — пароли не расшифровать.");
            }
            catch (Exception ex) { res.Warnings.Add($"Firefox: пароли не прочитаны ({ex.Message})"); }
        }

        if (opt.Cookies)
        {
            try
            {
                var cp = Path.Combine(dir, "cookies.sqlite");
                if (File.Exists(cp))
                {
                    using var copy = TempSqliteCopy.Create(cp, SettingsStore.TempDir);
                    using var db = copy.Open();
                    List<object?[]> rows;
                    try
                    {
                        rows = db.Query("SELECT host, name, value, path, expiry, isSecure, isHttpOnly, sameSite, originAttributes FROM moz_cookies LIMIT 8000");
                    }
                    catch
                    {
                        rows = db.Query("SELECT host, name, value, path, expiry, isSecure, isHttpOnly, sameSite, '' FROM moz_cookies LIMIT 8000");
                    }
                    var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    foreach (var r in rows)
                    {
                        var host = (Convert.ToString(r[0]) ?? "").Trim();
                        var name = Convert.ToString(r[1]) ?? "";
                        var value = Convert.ToString(r[2]) ?? "";
                        var path = (Convert.ToString(r[3]) ?? "/").Trim();
                        var expiryMs = r[4] is long e ? e : 0;
                        var secure = r[5] is long s && s != 0;
                        var httpOnly = r[6] is long h && h != 0;
                        var sameSiteInt = r[7] is long ss ? (int)ss : 256;
                        var oa = Convert.ToString(r[8]) ?? "";
                        if (host.Length == 0 || name.Length == 0) continue;
                        if (oa.IndexOf("partitionKey", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        long expiresUnix = 0;
                        if (expiryMs > 0)
                        {
                            expiresUnix = expiryMs / 1000;
                            if (expiresUnix <= nowUnix) continue;
                        }
                        var sameSite = sameSiteInt switch { 0 => "none", 1 => "lax", 2 => "strict", _ => "lax" };
                        if (sameSite == "none" && !secure) secure = true;
                        res.Cookies.Add(new ImportedCookie
                        {
                            Domain = host, Name = name, Value = value, Path = path.Length > 0 ? path : "/",
                            Secure = secure, HttpOnly = httpOnly, SameSite = sameSite, ExpiresUnix = expiresUnix
                        });
                    }
                }
            }
            catch (Exception ex) { res.Warnings.Add($"Firefox: куки не прочитаны ({ex.Message})"); }
        }
    }

    private static void ReadFirefoxLogins(BrowserProfileInfo profile, string loginsPath, string key4Path, ImportResult res)
    {
        byte[]? masterKey = null;
        int totalLogins = 0;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(loginsPath));
            if (!doc.RootElement.TryGetProperty("logins", out var arr) || arr.ValueKind != JsonValueKind.Array) return;
            totalLogins = arr.GetArrayLength();
            if (totalLogins == 0) return;

            using (var copy = TempSqliteCopy.Create(key4Path, SettingsStore.TempDir))
            using (var db = copy.Open())
            {
                var meta = db.Query("SELECT item1, item2 FROM metadata WHERE id = 'password'");
                if (meta.Count == 0) throw new InvalidOperationException("в key4.db нет записи password");
                var globalSalt = meta[0][0] as byte[] ?? Array.Empty<byte>();
                var item2 = meta[0][1] as byte[] ?? Array.Empty<byte>();
                if (!NativeCrypto.TryDecryptFirefoxPbe(item2, globalSalt, Array.Empty<byte>(), out var check) ||
                    Encoding.UTF8.GetString(check).IndexOf("password-check", StringComparison.Ordinal) < 0)
                {
                    res.LockedLogins += totalLogins;
                    res.Warnings.Add("Firefox: установлен основной пароль — пароли защищены. Экспортируйте их в CSV (about:logins → Меню → Экспорт) и импортируйте CSV в ASTRA.");
                    return;
                }
                var rows = db.Query("SELECT a11, a102 FROM nssPrivate WHERE a11 IS NOT NULL");
                // сначала запись с каноническим идентификатором ключа SDR, затем остальные
                var ordered = rows.OrderBy(r => (r[1] as byte[]) != null && (r[1] as byte[])!.AsSpan().SequenceEqual(NativeCrypto.FirefoxSdrKeyId) ? 0 : 1).ToList();
                foreach (var r in ordered)
                {
                    if (r[0] is not byte[] a11) continue;
                    if (NativeCrypto.TryDecryptFirefoxPbe(a11, globalSalt, Array.Empty<byte>(), out var key) && key.Length >= 24)
                    {
                        masterKey = key;
                        break;
                    }
                }
            }

            if (masterKey == null)
            {
                res.LockedLogins += totalLogins;
                res.Warnings.Add("Firefox: не удалось извлечь ключ NSS из key4.db (возможно, задан основной пароль). Используйте экспорт CSV.");
                return;
            }

            int failed = 0;
            foreach (var el in arr.EnumerateArray())
            {
                try
                {
                    var hostname = el.TryGetProperty("hostname", out var hn) && hn.ValueKind == JsonValueKind.String ? hn.GetString() ?? "" : "";
                    if (!PasswordStore.TryParseUrl(hostname, false, out _, out var host, out _, out var abs)) continue;
                    if (!el.TryGetProperty("encryptedUsername", out var eu) || !el.TryGetProperty("encryptedPassword", out var ep)) continue;
                    var isUser = Convert.FromBase64String(eu.GetString() ?? "");
                    var isPass = Convert.FromBase64String(ep.GetString() ?? "");
                    if (!NativeCrypto.TryDecryptFirefoxSdr(isUser, masterKey, out var userPlain) ||
                        !NativeCrypto.TryDecryptFirefoxSdr(isPass, masterKey, out var passPlain))
                    {
                        failed++;
                        continue;
                    }
                    var user = Encoding.UTF8.GetString(userPlain);
                    var pass = Encoding.UTF8.GetString(passPlain);
                    if (string.IsNullOrEmpty(pass)) continue;
                    res.Logins.Add(new ImportedLogin
                    {
                        Origin = abs, Url = abs, Title = host, Username = user, Password = pass, Source = "Mozilla Firefox"
                    });
                }
                catch { failed++; }
            }
            if (failed > 0) res.Warnings.Add($"Firefox: {failed} записей паролей не удалось расшифровать.");
        }
        catch (Exception ex)
        {
            res.Warnings.Add("Firefox: " + ex.Message);
        }
    }

    // ───────────────────────────── парсинг закладок Chromium ─────────────────────────────

    private static int CountChromiumBookmarks(string path)
    {
        if (!File.Exists(path)) return 0;
        int count = 0;
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        if (doc.RootElement.TryGetProperty("roots", out var roots) && roots.ValueKind == JsonValueKind.Object)
        {
            foreach (var root in roots.EnumerateObject())
                CountChromiumNode(root.Value, ref count, null);
        }
        return count;
    }

    private static void CountChromiumNode(JsonElement node, ref int count, List<BookmarkEntry>? output)
    {
        if (node.ValueKind != JsonValueKind.Object) return;
        var type = node.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : "";
        if (type == "url")
        {
            var url = node.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() ?? "" : "";
            if (!IsWebUrl(url)) return;
            count++;
            if (output != null && output.Count < 5000)
            {
                var name = node.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? (n.GetString() ?? "").Trim() : "";
                long added = 0;
                if (node.TryGetProperty("date_added", out var da) && da.ValueKind == JsonValueKind.String)
                    long.TryParse(da.GetString(), out added);
                var addedMs = added > 0 ? ChromiumTimeToUnixMs(added) : 0;
                output.Add(new BookmarkEntry
                {
                    Url = url, Title = name.Length > 0 ? name : HostOf(url),
                    AddedAt = addedMs > 0 ? addedMs : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                });
            }
            return;
        }
        if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
        {
            foreach (var c in children.EnumerateArray()) CountChromiumNode(c, ref count, output);
        }
    }

    private static void ParseChromiumBookmarks(string path, List<BookmarkEntry> output)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        if (!doc.RootElement.TryGetProperty("roots", out var roots) || roots.ValueKind != JsonValueKind.Object) return;
        var count = 0;
        foreach (var root in roots.EnumerateObject())
        {
            if (root.Value.ValueKind == JsonValueKind.Object && root.Value.TryGetProperty("children", out _))
                CountChromiumNode(root.Value, ref count, output);
            else if (root.Value.ValueKind == JsonValueKind.Object && root.Value.TryGetProperty("type", out var t) && t.GetString() == "url")
                CountChromiumNode(root.Value, ref count, output);
        }
    }

    // ───────────────────────────── утилиты ─────────────────────────────

    private static bool IsWebUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url) &&
        (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    private static string HostOf(string url)
    {
        try { return new Uri(url).Host; } catch { return url; }
    }

    private static long ChromiumTimeToUnixMs(long webkitMicros)
    {
        if (webkitMicros <= 0) return 0;
        var ms = (webkitMicros - WebKitEpochDeltaMicros) / 1000;
        if (ms < 315532800000L || ms > DateTimeOffset.UtcNow.AddDays(2).ToUnixTimeMilliseconds()) return 0;
        return ms;
    }
}
