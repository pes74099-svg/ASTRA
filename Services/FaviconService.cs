using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Astra.Services;

/// <summary>
/// Загрузчик favicon для панели закладок: берёт иконки через сервис Google (для Gmail —
/// отдельная иконка Gmail), декодирует в замороженный BitmapImage и кэширует в памяти.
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

    private static string? IconUrlFor(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        var host = uri.Host.ToLowerInvariant();
        if (host is "accounts.google.com" or "mail.google.com" or "gmail.com" ||
            (host == "google.com" && uri.AbsolutePath.StartsWith("/mail", StringComparison.OrdinalIgnoreCase)))
            return GmailIconUrl;
        return "https://www.google.com/s2/favicons?domain=" + Uri.EscapeDataString(host) + "&sz=128";
    }

    public static ImageSource? TryGetCached(string url)
    {
        var key = IconUrlFor(url);
        if (key == null) return null;
        return Cache.TryGetValue(key, out var image) ? image : null;
    }

    public static bool IsFailed(string url)
    {
        var key = IconUrlFor(url);
        return key != null && Failed.ContainsKey(key);
    }

    /// <summary>URL иконки сайта для карточек новой вкладки и панели закладок.</summary>
    public static string? FaviconUrlForUrl(string url) => IconUrlFor(url);

    public static Task<ImageSource?> GetAsync(string url)
    {
        var key = IconUrlFor(url);
        if (key == null) return Task.FromResult<ImageSource?>(null);
        if (Cache.TryGetValue(key, out var cached)) return Task.FromResult<ImageSource?>(cached);
        if (Failed.ContainsKey(key)) return Task.FromResult<ImageSource?>(null);
        return Inflight.GetOrAdd(key, LoadCoreAsync);
    }

    private static async Task<ImageSource?> LoadCoreAsync(string key)
    {
        try
        {
            using var response = await Http.GetAsync(key, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                Failed.TryAdd(key, 0);
                return null;
            }
            var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (bytes.Length < 16 || bytes.Length > 1024 * 1024)
            {
                Failed.TryAdd(key, 0);
                return null;
            }
            // Декодируем в родном разрешении (источник 128px), чтобы иконки оставались
            // чёткими на HiDPI; на панели они показываются 16px с HighQuality-масштабированием.
            var image = Decode(bytes);
            if (image == null)
            {
                Failed.TryAdd(key, 0);
                return null;
            }
            Cache[key] = image;
            return image;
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
