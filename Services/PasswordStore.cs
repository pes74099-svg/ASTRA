using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Astra.Services;

public sealed class PasswordEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Origin { get; set; } = "";
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string Note { get; set; } = "";
    public string Source { get; set; } = "";
    public long CreatedAt { get; set; }
    public long UpdatedAt { get; set; }
    public long UsedAt { get; set; }
}

public sealed class ImportedLogin
{
    public string Origin { get; set; } = "";
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string Note { get; set; } = "";
    public string Source { get; set; } = "";
}

/// <summary>
/// Локальное хранилище паролей ASTRA.
/// Файл шифруется AES-256-GCM; ключ заворачивается через DPAPI (только текущий пользователь Windows).
/// Ничего не отправляется в сеть. Файл: %APPDATA%\ASTRA\vault.bin (или ASTRA_DATA_DIR).
/// </summary>
public static class PasswordStore
{
    private static readonly object Sync = new();
    private static List<PasswordEntry>? _entries;
    private static bool _unavailable;
    private static string _error = "";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ASTRA.PasswordVault.Key.v1");
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("ASTRAV1\n");
    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    private static string FilePath => Path.Combine(SettingsStore.DataDir, "vault.bin");

    public static bool Available
    {
        get { lock (Sync) { EnsureLoaded(); return !_unavailable; } }
    }

    public static string Error
    {
        get { lock (Sync) { EnsureLoaded(); return _error; } }
    }

    private static void EnsureLoaded()
    {
        if (_entries != null) return;
        _entries = new List<PasswordEntry>();
        if (!File.Exists(FilePath)) return;
        try
        {
            var raw = File.ReadAllBytes(FilePath);
            if (raw.Length < Magic.Length + 4 + 32 + 12 + 16 || !raw.AsSpan(0, Magic.Length).SequenceEqual(Magic))
                throw new CryptographicException("неизвестный формат хранилища");
            int off = Magic.Length;
            int keyLen = BitConverter.ToInt32(raw, off); off += 4;
            if (keyLen < 16 || keyLen > 4096 || off + keyLen + 12 + 16 > raw.Length)
                throw new CryptographicException("повреждён заголовок хранилища");
            var wrappedKey = raw.AsSpan(off, keyLen).ToArray(); off += keyLen;
            var key = NativeCrypto.DpapiUnprotect(wrappedKey, Entropy);
            if (key.Length != 32) throw new CryptographicException("неверный ключ");
            var nonce = raw.AsSpan(off, 12).ToArray(); off += 12;
            var tag = raw.AsSpan(off, 16).ToArray(); off += 16;
            var cipher = raw.AsSpan(off).ToArray();
            var plain = new byte[cipher.Length];
            using (var aes = new AesGcm(key, 16)) aes.Decrypt(nonce, cipher, tag, plain);
            var list = JsonSerializer.Deserialize<List<PasswordEntry>>(plain, Opts) ?? new();
            _entries = list.Where(e => e != null && !string.IsNullOrWhiteSpace(e.Password)).ToList();
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
        catch (Exception ex)
        {
            _unavailable = true;
            _error = "Хранилище паролей недоступно: " + ex.Message;
            _entries = new List<PasswordEntry>();
        }
    }

    /// <summary>Сбрасывает кэш (например, после внешнего изменения файла).</summary>
    public static void Reload()
    {
        lock (Sync) { _entries = null; _unavailable = false; _error = ""; }
    }

    private static bool SaveLocked()
    {
        if (_unavailable) return false;
        try
        {
            Directory.CreateDirectory(SettingsStore.DataDir);
            var plain = JsonSerializer.SerializeToUtf8Bytes(_entries ?? new List<PasswordEntry>(), Opts);
            var key = RandomNumberGenerator.GetBytes(32);
            var nonce = RandomNumberGenerator.GetBytes(12);
            var tag = new byte[16];
            var cipher = new byte[plain.Length];
            using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, plain, cipher, tag);
            var wrapped = NativeCrypto.DpapiProtect(key, Entropy);
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
            using var ms = new MemoryStream();
            ms.Write(Magic);
            ms.Write(BitConverter.GetBytes(wrapped.Length));
            ms.Write(wrapped);
            ms.Write(nonce);
            ms.Write(tag);
            ms.Write(cipher);
            var tmp = FilePath + ".tmp";
            File.WriteAllBytes(tmp, ms.ToArray());
            File.Move(tmp, FilePath, true);
            return true;
        }
        catch (Exception ex)
        {
            _error = "Не удалось сохранить хранилище паролей: " + ex.Message;
            return false;
        }
    }

    public static bool TryParseUrl(string? input, bool allowBareHost, out string origin, out string host, out int port, out string absoluteUrl)
    {
        origin = host = absoluteUrl = ""; port = -1;
        var raw = (input ?? "").Trim();
        if (raw.Length == 0) return false;
        if (allowBareHost && raw.IndexOf("://", StringComparison.Ordinal) < 0) raw = "https://" + raw;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        host = uri.Host.ToLowerInvariant();
        if (host.Length == 0) return false;
        port = uri.IsDefaultPort ? -1 : uri.Port;
        origin = uri.Scheme.ToLowerInvariant() + "://" + host + (port > 0 ? ":" + port : "");
        absoluteUrl = uri.AbsoluteUri;
        return true;
    }

    public static string HostKeyOf(string? url)
    {
        if (!TryParseUrl(url, true, out _, out var host, out var port, out _)) return "";
        return host + (port > 0 ? ":" + port : "");
    }

    private static string LoginKey(string origin, string username)
    {
        var hostKey = HostKeyOf(origin);
        return hostKey + "\n" + (username ?? "");
    }

    public static List<PasswordEntry> All()
    {
        lock (Sync)
        {
            EnsureLoaded();
            return _entries!.OrderBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(e => e.Username, StringComparer.CurrentCultureIgnoreCase)
                .Select(Clone).ToList();
        }
    }

    public static int Count
    {
        get { lock (Sync) { EnsureLoaded(); return _entries!.Count; } }
    }

    private static PasswordEntry Clone(PasswordEntry e) => new()
    {
        Id = e.Id, Origin = e.Origin, Url = e.Url, Title = e.Title, Username = e.Username,
        Password = e.Password, Note = e.Note, Source = e.Source, CreatedAt = e.CreatedAt,
        UpdatedAt = e.UpdatedAt, UsedAt = e.UsedAt
    };

    private static bool HostMatches(string savedHost, string pageHost)
    {
        if (string.Equals(savedHost, pageHost, StringComparison.OrdinalIgnoreCase)) return true;
        if (IPAddressLike(savedHost)) return false;
        return pageHost.EndsWith("." + savedHost, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IPAddressLike(string host)
    {
        if (host.Contains(':')) return true; // IPv6
        var parts = host.Split('.');
        return parts.Length == 4 && parts.All(p => int.TryParse(p, out var n) && n is >= 0 and <= 255);
    }

    /// <summary>Пароли, подходящие для страницы (точный хост или поддомен сохранённого хоста).</summary>
    public static List<PasswordEntry> MatchForUrl(string? pageUrl)
    {
        lock (Sync)
        {
            EnsureLoaded();
            if (_unavailable || _entries!.Count == 0) return new List<PasswordEntry>();
            if (!TryParseUrl(pageUrl, false, out _, out var pageHost, out var pagePort, out _)) return new List<PasswordEntry>();
            var result = new List<PasswordEntry>();
            foreach (var e in _entries)
            {
                if (!TryParseUrl(e.Origin, false, out _, out var savedHost, out var savedPort, out _)) continue;
                if (savedPort > 0 && pagePort > 0 && savedPort != pagePort) continue;
                if (savedPort > 0 && pagePort < 0) { /* порт сохранён явно, страница на 443/80 — не подставляем */ continue; }
                if (!HostMatches(savedHost, pageHost)) continue;
                result.Add(Clone(e));
            }
            return result.OrderByDescending(e => HostKeyOf(e.Origin).Length).ThenBy(e => e.Username).ToList();
        }
    }

    public static bool HasLogin(string pageUrl, string username, string password, out bool samePasswordExists)
    {
        samePasswordExists = false;
        lock (Sync)
        {
            EnsureLoaded();
            if (_unavailable || _entries!.Count == 0) return false;
            if (!TryParseUrl(pageUrl, false, out _, out var pageHost, out var pagePort, out _)) return false;
            var any = false;
            foreach (var e in _entries)
            {
                if (!TryParseUrl(e.Origin, false, out _, out var savedHost, out var savedPort, out _)) continue;
                if (savedPort > 0 && pagePort > 0 && savedPort != pagePort) continue;
                if (!HostMatches(savedHost, pageHost)) continue;
                if (!string.Equals(e.Username, username ?? "", StringComparison.Ordinal)) continue;
                any = true;
                if (e.Password == password) samePasswordExists = true;
            }
            return any;
        }
    }

    public static PasswordEntry? AddOrUpdate(string urlOrOrigin, string username, string password, string title = "", string note = "", string source = "manual")
    {
        if (string.IsNullOrEmpty(password)) return null;
        if (!TryParseUrl(urlOrOrigin, true, out var origin, out var host, out _, out var abs)) return null;
        lock (Sync)
        {
            EnsureLoaded();
            if (_unavailable) return null;
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var existing = _entries!.FirstOrDefault(e =>
            {
                if (!TryParseUrl(e.Origin, false, out _, out var eh, out var ep, out _)) return false;
                var hp = HostKeyOf(origin);
                var ehp = eh + (ep > 0 ? ":" + ep : "");
                return string.Equals(ehp, hp, StringComparison.OrdinalIgnoreCase) &&
                       string.Equals(e.Username, username ?? "", StringComparison.Ordinal);
            });
            if (existing != null)
            {
                existing.Password = password;
                existing.Username = username ?? "";
                if (!string.IsNullOrWhiteSpace(title)) existing.Title = title.Trim();
                if (!string.IsNullOrWhiteSpace(note)) existing.Note = note.Trim();
                existing.Origin = origin;
                existing.Url = abs;
                existing.UpdatedAt = now;
                SaveLocked();
                return Clone(existing);
            }
            var entry = new PasswordEntry
            {
                Origin = origin, Url = abs,
                Title = string.IsNullOrWhiteSpace(title) ? host : title.Trim(),
                Username = username ?? "", Password = password,
                Note = (note ?? "").Trim(), Source = source,
                CreatedAt = now, UpdatedAt = now
            };
            _entries!.Add(entry);
            SaveLocked();
            return Clone(entry);
        }
    }

    public static bool Update(string id, string urlOrOrigin, string username, string password, string title, string note)
    {
        if (string.IsNullOrEmpty(password)) return false;
        if (!TryParseUrl(urlOrOrigin, true, out var origin, out var host, out _, out var abs)) return false;
        lock (Sync)
        {
            EnsureLoaded();
            if (_unavailable) return false;
            var e = _entries!.FirstOrDefault(x => x.Id == id);
            if (e == null) return false;
            e.Origin = origin; e.Url = abs;
            e.Title = string.IsNullOrWhiteSpace(title) ? host : title.Trim();
            e.Username = username ?? "";
            e.Password = password;
            e.Note = (note ?? "").Trim();
            e.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return SaveLocked();
        }
    }

    public static bool Remove(string id)
    {
        lock (Sync)
        {
            EnsureLoaded();
            if (_unavailable) return false;
            var removed = _entries!.RemoveAll(x => x.Id == id) > 0;
            if (removed) SaveLocked();
            return removed;
        }
    }

    public static void Clear()
    {
        lock (Sync)
        {
            EnsureLoaded();
            if (_unavailable) return;
            _entries!.Clear();
            SaveLocked();
        }
    }

    public static void MarkUsed(string id)
    {
        lock (Sync)
        {
            EnsureLoaded();
            if (_unavailable) return;
            var e = _entries!.FirstOrDefault(x => x.Id == id);
            if (e == null) return;
            e.UsedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            SaveLocked();
        }
    }

    public static (int added, int updated, int skipped) ImportMany(IEnumerable<ImportedLogin> logins)
    {
        int added = 0, updated = 0, skipped = 0;
        lock (Sync)
        {
            EnsureLoaded();
            if (_unavailable) return (0, 0, 0);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (var l in logins)
            {
                if (string.IsNullOrEmpty(l.Password)) { skipped++; continue; }
                if (!TryParseUrl(l.Origin.Length > 0 ? l.Origin : l.Url, false, out var origin, out var host, out _, out var abs))
                {
                    // некоторые CSV содержат android:// или иные схемы — пропускаем
                    skipped++; continue;
                }
                var hostKey = HostKeyOf(origin);
                var existing = _entries!.FirstOrDefault(e =>
                    string.Equals(HostKeyOf(e.Origin), hostKey, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(e.Username, l.Username ?? "", StringComparison.Ordinal));
                if (existing != null)
                {
                    if (existing.Password == l.Password) { skipped++; continue; }
                    existing.Password = l.Password;
                    existing.UpdatedAt = now;
                    if (string.IsNullOrWhiteSpace(existing.Title) || existing.Title == host) existing.Title = string.IsNullOrWhiteSpace(l.Title) ? host : l.Title;
                    if (!string.IsNullOrWhiteSpace(l.Note)) existing.Note = l.Note.Trim();
                    existing.Source = l.Source;
                    updated++;
                    continue;
                }
                _entries!.Add(new PasswordEntry
                {
                    Origin = origin, Url = string.IsNullOrWhiteSpace(l.Url) ? abs : l.Url, Title = string.IsNullOrWhiteSpace(l.Title) ? host : l.Title.Trim(),
                    Username = l.Username ?? "", Password = l.Password, Note = (l.Note ?? "").Trim(), Source = l.Source,
                    CreatedAt = now, UpdatedAt = now
                });
                added++;
            }
            if (added + updated > 0) SaveLocked();
        }
        return (added, updated, skipped);
    }

    /// <summary>Разбор CSV (Chrome/Edge/Firefox/Bitwarden-подобные экспорты).</summary>
    public static List<ImportedLogin> ParseCsv(string text, out string error)
    {
        error = "";
        var result = new List<ImportedLogin>();
        var rows = ParseCsvRows(text ?? "");
        if (rows.Count < 2) { error = "CSV пуст или не содержит строк с паролями"; return result; }
        var header = rows[0].Select(h => (h ?? "").Trim().Trim('\uFEFF').ToLowerInvariant()).ToList();
        int Col(params string[] names)
        {
            foreach (var n in names)
            {
                var idx = header.IndexOf(n);
                if (idx >= 0) return idx;
            }
            return -1;
        }
        int urlCol = Col("url", "login_uri", "website", "origin", "uri");
        int userCol = Col("username", "login_username", "login", "user", "email");
        int passCol = Col("password", "login_password", "pass");
        int titleCol = Col("name", "title", "login_name");
        int noteCol = Col("note", "notes", "comment");
        if (passCol < 0) { error = "В CSV не найден столбец password"; return result; }
        int skipped = 0;
        for (int r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            string Get(int c) => c >= 0 && c < row.Count ? (row[c] ?? "") : "";
            var url = Get(urlCol).Trim();
            var user = Get(userCol).Trim();
            var pass = Get(passCol);
            if (pass.Length == 0) continue;
            if (url.Length == 0 || !TryParseUrl(url, false, out _, out _, out _, out _)) { skipped++; continue; }
            result.Add(new ImportedLogin
            {
                Origin = url, Url = url, Title = Get(titleCol).Trim(), Username = user,
                Password = pass, Note = Get(noteCol).Trim(), Source = "CSV"
            });
        }
        if (skipped > 0 && result.Count == 0) error = "В CSV не найдено поддерживаемых http(s)-записей";
        return result;
    }

    private static List<List<string>> ParseCsvRows(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else field.Append(c);
                continue;
            }
            if (c == '"') { inQuotes = true; continue; }
            if (c == ',') { row.Add(field.ToString()); field.Clear(); continue; }
            if (c == '\r') continue;
            if (c == '\n')
            {
                row.Add(field.ToString()); field.Clear();
                if (row.Any(v => v.Length > 0)) rows.Add(row);
                row = new List<string>();
                continue;
            }
            field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            if (row.Any(v => v.Length > 0)) rows.Add(row);
        }
        return rows;
    }

    public static string GeneratePassword(int length = 20, bool symbols = true)
    {
        length = Math.Clamp(length, 8, 128);
        const string lower = "abcdefghijkmnopqrstuvwxyz";
        const string upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        const string digits = "23456789";
        const string sym = "!@#$%^&*-_=+?";
        var pools = new List<string> { lower, upper, digits };
        if (symbols) pools.Add(sym);
        var all = string.Concat(pools);
        var chars = new List<char>(length);
        foreach (var p in pools) chars.Add(p[RandomNumberGenerator.GetInt32(p.Length)]);
        while (chars.Count < length) chars.Add(all[RandomNumberGenerator.GetInt32(all.Length)]);
        for (int i = chars.Count - 1; i > 0; i--)
        {
            int j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }
        return new string(chars.ToArray());
    }
}
