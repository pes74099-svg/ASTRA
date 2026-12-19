using Microsoft.Web.WebView2.Core;

namespace Astra.Services;

/// <summary>
/// Встроенная защита ASTRA Protect: блокирует рекламные/трекерные хосты и пути
/// на сетевом уровне (CoreWebView2.WebResourceRequested) и не даёт рекламным
/// попапам открывать вкладки. Обычные сайты и видеоплееры не затрагиваются.
/// </summary>
public static class AdblockEngine
{
    private static readonly string[] HostSuffixes =
    {
        // Реклама и трекеры общего назначения
        "doubleclick.net",
        "googlesyndication.com",
        "googleadservices.com",
        "adservice.google.com",
        "2mdn.net",
        "moatads.com",
        "adsafeprotected.com",
        "doubleverify.com",
        "serving-sys.com",
        "google-analytics.com",
        "googletagmanager.com",
        "googletagservices.com",
        "amazon-adsystem.com",
        "adsrvr.org",
        "adnxs.com",
        "pubmatic.com",
        "rubiconproject.com",
        "openx.net",
        "casalemedia.com",
        "criteo.com",
        "criteo.net",
        "taboola.com",
        "outbrain.com",
        "mgid.com",
        "adfox.ru",
        "adfox.yandex.ru",
        "yandexadexchange.net",
        "an.yandex.ru",
        "ads.vk.com",
        "ad.mail.ru",
        "top-fwz1.mail.ru",
        "mc.yandex.ru",
        "adshostnet.com",
        "propellerads.com",
        "onclickads.net",
        "popads.net",
        "popcash.net",
        "adsterra.com",
        "hilltopads.net",
        "exoclick.com",
        "juicyads.com",
        "trafficjunky.com",
        "ero-advertising.com",
        "tsyndicate.com",
        "adskeeper.com",
        "adskeeper.co.uk",
        "sape.ru",
        "kadam.net",
        "rtb.com.ru",
        "advmaker.net",
        "marketgid.com",
        "lentainform.com",
        "smi2.ru",
        "smi2.net",
        "buzzoola.com",
        "adriver.ru",
        "ad.adriver.ru",
        // Попандер/трекеры, замеченные возле Cinemar
        "agl007.site",
        "temptcdn.com",
        "cvt-s2.agl007.site"
    };

    private static readonly (string HostSuffix, string PathPart)[] PathRules =
    {
        ("yandex.ru", "/ads/"),
        ("yastatic.net", "/partner-code-bundles/"),
        ("yastatic.net", "/s3/partner-code-bundles/"),
        // YouTube: рекламные вставки, трекинг показов и запросы midroll-рекламы.
        // Видеопоток googlevideo.com не трогаем — иначе сломается воспроизведение.
        ("youtube.com", "/pagead/"),
        ("youtube.com", "/api/stats/ads"),
        ("youtube.com", "/api/stats/atr"),
        ("youtube.com", "/api/stats/adbreak"),
        ("youtube.com", "/ptracking"),
        ("youtube.com", "/get_midroll_info"),
        ("google.com", "/adsense/"),
        ("google.com", "/pagead/")
    };

    public static bool ShouldBlock(Uri uri, CoreWebView2WebResourceContext context)
    {
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        var host = uri.Host.ToLowerInvariant();
        if (host.Length == 0) return false;

        foreach (var suffix in HostSuffixes)
        {
            if (host == suffix || host.EndsWith("." + suffix, StringComparison.Ordinal))
                return true;
        }

        var pathAndQuery = uri.PathAndQuery.ToLowerInvariant();
        foreach (var (hostSuffix, pathPart) in PathRules)
        {
            if ((host == hostSuffix || host.EndsWith("." + hostSuffix, StringComparison.Ordinal)) &&
                pathAndQuery.Contains(pathPart, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public static bool ShouldBlockUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && ShouldBlock(uri, CoreWebView2WebResourceContext.Other);
    }
}
