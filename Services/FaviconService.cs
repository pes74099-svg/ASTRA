using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Astra.Services;

/// <summary>
/// Загрузчик favicon для панели закладок и плиток: сначала родная иконка сайта, полученная
/// из WebView2 (StoreNative, с дисковым кэшем для закладок), затем Google s2 и /favicon.ico.
/// </summary>
public static class FaviconService
{
    private static readonly HttpClient Http = CreateHttp();
    private static readonly ConcurrentDictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> Failed = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Task<ImageSource?>> Inflight = new(StringComparer.OrdinalIgnoreCase);

    private const string GmailIconUrl =
        "https://t3.gstatic.com/faviconV2?client=SOCIAL&type=FAVICON&fallback_opts=TYPE,SIZE,URL&url=https://mail.google.com&size=128";

    private static HttpClient CreateHttp()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        try
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
        }
        catch { }
        return client;
    }

    private static string? KeyForUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        var host = uri.Host.ToLowerInvariant();
        if (host.Length == 0) return null;
        if (host is "accounts.google.com" or "mail.google.com" or "gmail.com" ||
            (host == "google.com" && uri.AbsolutePath.StartsWith("/mail", StringComparison.OrdinalIgnoreCase)))
            return "gmail";
        return host;
    }

    private static string? IconUrlFor(string url) => KeyForUrl(url);

    private static string CacheDir => Path.Combine(SettingsStore.DataDir, "favicons");

    private static string CacheFile(string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Path.Combine(CacheDir, Convert.ToHexString(hash, 0, 16).ToLowerInvariant() + ".png");
    }

    public static ImageSource? TryGetCached(string url)
    {
        var key = KeyForUrl(url);
        if (key == null) return null;
        return Cache.TryGetValue(key, out var image) ? image : null;
    }

    public static bool IsFailed(string url)
    {
        var key = KeyForUrl(url);
        return key != null && Failed.ContainsKey(key);
    }

    /// <summary>URL иконки сайта для карточек новой вкладки (внешний сервис-фолбэк).</summary>
    public static string? FaviconUrlForUrl(string url)
    {
        var key = KeyForUrl(url);
        if (key == null) return null;
        if (key == "gmail") return GmailIconUrl;
        return "https://www.google.com/s2/favicons?domain=" + Uri.EscapeDataString(key) + "&sz=128";
    }

    /// <summary>
    /// Родная иконка сайта из WebView2 (валидный PNG). Кладём в память сразу, а на диск —
    /// только если иконка нужна закладке (persist=true, вызывается для не-приватных вкладок).
    /// </summary>
    public static bool StoreNative(string pageUrl, byte[] pngBytes, bool persist)
    {
        var key = KeyForUrl(pageUrl);
        if (key == null || pngBytes == null || pngBytes.Length < 16 || pngBytes.Length > 512 * 1024) return false;
        var image = Decode(pngBytes);
        if (image == null) return false;
        Cache[key] = image;
        Failed.TryRemove(key, out _);
        if (persist) _ = PersistNativeAsync(key, pngBytes);
        return true;
    }

    private static async Task PersistNativeAsync(string key, byte[] bytes)
    {
        try
        {
            await Task.Run(() =>
            {
                try
                {
                    Directory.CreateDirectory(CacheDir);
                    var path = CacheFile(key);
                    var tmp = path + ".tmp";
                    File.WriteAllBytes(tmp, bytes);
                    File.Move(tmp, path, true);
                }
                catch { }
            }).ConfigureAwait(false);
        }
        catch { }
    }

    private static ImageSource? TryLoadDisk(string key)
    {
        try
        {
            var path = CacheFile(key);
            if (!File.Exists(path)) return null;
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length < 16 || bytes.Length > 512 * 1024) return null;
            var image = Decode(bytes);
            if (image != null) Cache[key] = image;
            return image;
        }
        catch { return null; }
    }

    public static Task<ImageSource?> GetAsync(string url)
    {
        var key = KeyForUrl(url);
        if (key == null) return Task.FromResult<ImageSource?>(null);
        if (Cache.TryGetValue(key, out var cached)) return Task.FromResult<ImageSource?>(cached);
        if (Failed.ContainsKey(key)) return Task.FromResult<ImageSource?>(null);
        return Inflight.GetOrAdd(key, LoadCoreAsync);
    }

    private static IEnumerable<string> NetworkCandidates(string key)
    {
        if (key == "gmail")
        {
            yield return GmailIconUrl;
            yield break;
        }
        yield return "https://www.google.com/s2/favicons?domain=" + Uri.EscapeDataString(key) + "&sz=128";
        yield return "https://" + key + "/favicon.ico";
    }

    private static async Task<ImageSource?> LoadCoreAsync(string key)
    {
        try
        {
            var disk = TryLoadDisk(key);
            if (disk != null) return disk;
            foreach (var candidate in NetworkCandidates(key))
            {
                try
                {
                    using var response = await Http.GetAsync(candidate, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode) continue;
                    var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    if (bytes.Length < 16 || bytes.Length > 1024 * 1024) continue;
                    // Декодируем в родном разрешении, чтобы иконки оставались чёткими на HiDPI.
                    var image = Decode(bytes);
                    if (image == null) continue;
                    Cache[key] = image;
                    return image;
                }
                catch { }
            }
            Failed.TryAdd(key, 0);
            return null;
        }
        catch
        {
            Failed.TryAdd(key, 0);
            return null;
        }
        finally
        {
            Inflight.TryRemove(key, out _);
        }
    }

    private static ImageSource? Decode(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }
}
