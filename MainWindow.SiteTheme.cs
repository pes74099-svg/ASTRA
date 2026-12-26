using System.Text.Json;
using System.Windows.Media;

namespace Astra;

/// <summary>
/// Цвет интерфейса под сайт (meta name="theme-color"): акцент и панели браузера
/// подстраиваются под цвет активной страницы. Отключается настройкой SiteThemeColor.
/// </summary>
public partial class MainWindow
{
    private string? _siteThemeHex;

    private void SyncActiveSiteTint()
    {
        var tab = _activeTab;
        var next = _settings.SiteThemeColor && tab != null && !tab.IsNewTab && !tab.IsInternal && IsWebUrl(tab.Url)
            ? tab.SiteThemeColor
            : null;
        if (next == _siteThemeHex) return;
        _siteThemeHex = next;
        ApplyChromeTheme();
    }

    private void HandleSiteThemeColorMessage(BrowserTab tab, JsonElement root, string? source)
    {
        if (tab.IsNewTab || tab.IsInternal || !IsWebUrl(tab.Url) || !IsSamePageOrigin(tab, source)) return;
        var color = root.TryGetProperty("color", out var c) && c.ValueKind == JsonValueKind.String
            ? (c.GetString() ?? "").Trim().ToLowerInvariant()
            : "";
        if (color.Length != 0 && !HexColorRegex.IsMatch(color)) return;
        var next = color.Length == 0 ? null : color;
        if (tab.SiteThemeColor == next) return;
        tab.SiteThemeColor = next;
        if (ReferenceEquals(tab, _activeTab)) SyncActiveSiteTint();
    }

    private static void TintChromeForSite(Color tint, bool light, bool amoled,
        ref Color bg, ref Color border, ref Color tabActive, ref Color hover, ref Color press,
        ref Color surface, ref Color surface2, ref Color panel, ref Color addressBg)
    {
        bg = Mix(bg, tint, light ? 0.10 : amoled ? 0.15 : 0.18);
        border = Mix(border, tint, light ? 0.26 : 0.34);
        tabActive = Mix(tabActive, tint, light ? 0.14 : 0.20);
        hover = Mix(hover, tint, light ? 0.20 : 0.26);
        press = Mix(press, tint, light ? 0.26 : 0.32);
        surface = Mix(surface, tint, light ? 0.08 : 0.12);
        surface2 = Mix(surface2, tint, light ? 0.12 : 0.16);
        panel = Mix(panel, tint, light ? 0.08 : 0.10);
        addressBg = Mix(addressBg, tint, light ? 0.10 : 0.14);
    }
}
