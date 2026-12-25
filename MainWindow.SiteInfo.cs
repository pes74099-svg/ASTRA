using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Astra.Services;
using Microsoft.Web.WebView2.Core;

namespace Astra;

/// <summary>
/// Сведения о сайте по клику на замок в адресной строке: протокол, счётчик блокировок,
/// cookies и разрешения (камера, микрофон, геолокация, уведомления) с переопределениями,
/// а также удаление cookies и очистка данных сайта.
/// </summary>
public partial class MainWindow
{
    private static readonly (string Kind, string Label, CoreWebView2PermissionKind Api)[] SitePermDefs =
    {
        ("camera", "Камера", CoreWebView2PermissionKind.Camera),
        ("microphone", "Микрофон", CoreWebView2PermissionKind.Microphone),
        ("geolocation", "Геолокация", CoreWebView2PermissionKind.Geolocation),
        ("notifications", "Уведомления", CoreWebView2PermissionKind.Notifications),
    };

    private BrowserTab? _siteInfoTab;
    private string _siteInfoOrigin = "";
    private int _siteInfoCookiesRequestId;

    private void InitSiteInfo()
    {
        _settings.SitePermissions ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    private void LockBtn_Click(object sender, RoutedEventArgs e) => OpenSiteInfoPopup();

    private void HideSiteInfoPopup()
    {
        if (SiteInfoPopup != null && SiteInfoPopup.IsOpen) SiteInfoPopup.IsOpen = false;
    }

    private static string SitePermKey(string host, string kind) => host.Trim().ToLowerInvariant() + "|" + kind;

    private string GetStoredSitePerm(string host, string kind)
    {
        try
        {
            if (_settings.SitePermissions != null &&
                _settings.SitePermissions.TryGetValue(SitePermKey(host, kind), out var state) &&
                (state == "allow" || state == "block"))
                return state;
        }
        catch { }
        return "";
    }

    private static string SitePermLabel(string state) => state switch
    {
        "allow" => "Разрешить",
        "block" => "Запретить",
        _ => "Спросить"
    };

    private static string? SitePermKindName(CoreWebView2PermissionKind kind) => kind switch
    {
        CoreWebView2PermissionKind.Camera => "camera",
        CoreWebView2PermissionKind.Microphone => "microphone",
        CoreWebView2PermissionKind.Geolocation => "geolocation",
        CoreWebView2PermissionKind.Notifications => "notifications",
        _ => null
    };

    private static CoreWebView2PermissionKind? SitePermApiKind(string kind) => kind switch
    {
        "camera" => CoreWebView2PermissionKind.Camera,
        "microphone" => CoreWebView2PermissionKind.Microphone,
        "geolocation" => CoreWebView2PermissionKind.Geolocation,
        "notifications" => CoreWebView2PermissionKind.Notifications,
        _ => null
    };

    private void OpenSiteInfoPopup()
    {
        if (SiteInfoPopup == null || SiteInfoBorder == null) return;
        if (ConsumeTriggerToggleClose(SiteInfoPopup)) return;
        if (SiteInfoPopup.IsOpen) { SiteInfoPopup.IsOpen = false; return; }
        CloseOmnibox();
        HideLinkPreview();
        var tab = _activeTab;
        if (tab == null || tab.IsClosed) return;
        _siteInfoTab = tab;
        _siteInfoCookiesRequestId++;
        var url = tab.Url ?? "";

        if (IsWebPageUrl(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var origin = uri.GetLeftPart(UriPartial.Authority);
            _siteInfoOrigin = origin;
            var https = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
            var host = uri.Host + (uri.IsDefaultPort ? "" : ":" + uri.Port.ToString());
            SiteInfoHostText.Text = host;
            SiteInfoSchemeText.Text = https ? "Защищённое соединение · HTTPS" : "Соединение без шифрования · HTTP";
            SiteInfoSchemeText.SetResourceReference(TextBlock.ForegroundProperty, https ? "AccentInkBrush" : "MutedBrush");
            SiteInfoUrlText.Text = url;
            SiteInfoUrlText.ToolTip = url;
            SiteInfoStatsPanel.Visibility = Visibility.Visible;
            SiteInfoPermSection.Visibility = Visibility.Visible;
            SiteInfoDataActions.Visibility = Visibility.Visible;
            SiteInfoMinimalNote.Visibility = Visibility.Collapsed;
            SiteInfoBlockedText.Text = "Заблокировано: " + tab.BlockedCount;
            SiteInfoCookiesText.Text = "Cookies: …";
            SiteInfoDeleteCookiesBtn.IsEnabled = true;
            SiteInfoClearBtn.IsEnabled = true;
            RenderSiteInfoPermissions(tab, uri);
            SiteInfoPopup.HorizontalOffset = -8;
            SiteInfoPopup.IsOpen = true;
            FocusPopupElementSoon(SiteInfoBorder);
            _ = RefreshSiteInfoCookiesAsync(tab, origin);
            return;
        }

        _siteInfoOrigin = "";
        var display = AddressResolver.DisplayUrl(url);
        if (string.IsNullOrWhiteSpace(display)) display = url;
        var astra = IsAstraUrl(url) || tab.IsNewTab || tab.IsInternal;
        var pageHost = "Страница";
        if (astra) pageHost = "ASTRA";
        else if (Uri.TryCreate(url, UriKind.Absolute, out var mu) && !string.IsNullOrWhiteSpace(mu.Host)) pageHost = mu.Host;
        SiteInfoHostText.Text = pageHost;
        SiteInfoSchemeText.Text = astra ? "Внутренняя страница ASTRA" : "Локальная или служебная страница";
        SiteInfoSchemeText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        SiteInfoUrlText.Text = display;
        SiteInfoUrlText.ToolTip = url;
        SiteInfoStatsPanel.Visibility = Visibility.Collapsed;
        SiteInfoPermSection.Visibility = Visibility.Collapsed;
        SiteInfoDataActions.Visibility = Visibility.Collapsed;
        SiteInfoMinimalNote.Visibility = Visibility.Visible;
        SiteInfoPermissionsPanel.Children.Clear();
        SiteInfoPopup.HorizontalOffset = -8;
        SiteInfoPopup.IsOpen = true;
        FocusPopupElementSoon(SiteInfoBorder);
    }

    private void RenderSiteInfoPermissions(BrowserTab tab, Uri uri)
    {
        if (SiteInfoPermissionsPanel == null) return;
        SiteInfoPermissionsPanel.Children.Clear();
        var host = uri.Host.ToLowerInvariant();
        foreach (var def in SitePermDefs)
        {
            var state = GetStoredSitePerm(host, def.Kind);
            var row = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock
            {
                Text = def.Label,
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            Grid.SetColumn(label, 0);
            row.Children.Add(label);

            var stateText = new TextBlock
            {
                Text = SitePermLabel(state),
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stateText.SetResourceReference(TextBlock.ForegroundProperty,
                state == "allow" ? "AccentInkBrush" : state == "block" ? "TextBrush" : "MutedBrush");

            var btn = new Button
            {
                Style = (Style)FindResource("ChipButtonStyle"),
                Height = 26,
                MinWidth = 92,
                Margin = new Thickness(0),
                Padding = new Thickness(10, 0, 10, 0),
                Focusable = false,
                Tag = def.Kind,
                Content = stateText
            };
            btn.SetResourceReference(Control.BorderBrushProperty,
                state == "allow" ? "AccentBrush" : state == "block" ? "MutedBrush" : "ChromeBorder");
            btn.Click += SiteInfoPermBtn_Click;
            AutomationProperties.SetAutomationId(btn, "SiteInfoPerm_" + def.Kind);
            Grid.SetColumn(btn, 1);
            row.Children.Add(btn);
            SiteInfoPermissionsPanel.Children.Add(row);
        }
    }

    private async void SiteInfoPermBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string kind }) return;
        var tab = _siteInfoTab;
        if (tab == null || tab.IsClosed || !tab.CoreReady || SiteInfoPopup == null || !SiteInfoPopup.IsOpen) return;
        if (!IsWebPageUrl(tab.Url) || !Uri.TryCreate(tab.Url, UriKind.Absolute, out var uri)) return;
        var host = uri.Host.ToLowerInvariant();
        var origin = uri.GetLeftPart(UriPartial.Authority);
        if (!ReferenceEquals(tab, _activeTab))
        {
            HideSiteInfoPopup();
            return;
        }

        var key = SitePermKey(host, kind);
        var current = GetStoredSitePerm(host, kind);
        var next = current switch
        {
            "" => "allow",
            "allow" => "block",
            _ => ""
        };
        _settings.SitePermissions ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (next.Length == 0)
        {
            _settings.SitePermissions.Remove(key);
        }
        else
        {
            if (!_settings.SitePermissions.ContainsKey(key) && _settings.SitePermissions.Count >= 500)
            {
                var oldest = _settings.SitePermissions.Keys.FirstOrDefault(k => !string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrEmpty(oldest)) _settings.SitePermissions.Remove(oldest);
            }
            _settings.SitePermissions[key] = next;
        }
        SettingsStore.Save(_settings);
        RenderSiteInfoPermissions(tab, uri);

        try
        {
            var apiKind = SitePermApiKind(kind);
            if (apiKind.HasValue)
            {
                var apiState = next switch
                {
                    "allow" => CoreWebView2PermissionState.Allow,
                    "block" => CoreWebView2PermissionState.Deny,
                    _ => CoreWebView2PermissionState.Default
                };
                await tab.Core.Profile.SetPermissionStateAsync(apiKind.Value, origin, apiState);
            }
        }
        catch (Exception ex)
        {
            App.Log("SITE PERMISSION STATE: " + ex.Message);
        }
    }

    private void OnPermissionRequested(BrowserTab tab, CoreWebView2PermissionRequestedEventArgs e)
    {
        try
        {
            if (tab.IsClosed) return;
            // Множественные автоматические загрузки: отдельного диалога разрешений в ASTRA нет,
            // а каждая загрузка всё равно перехватывается DownloadManager и видна в «Загрузках».
            // Без этого WebView2 открывает скрытое окно permission-request-dialog и вторая
            // загрузка с того же сайта молча зависает.
            if (e.PermissionKind == CoreWebView2PermissionKind.MultipleAutomaticDownloads)
            {
                e.State = CoreWebView2PermissionState.Allow;
                e.Handled = true;
                e.SavesInProfile = false;
                return;
            }
            var kind = SitePermKindName(e.PermissionKind);
            if (kind == null) return;
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)) return;
            var state = GetStoredSitePerm(uri.Host, kind);
            if (state == "allow")
            {
                e.State = CoreWebView2PermissionState.Allow;
                e.Handled = true;
                e.SavesInProfile = false;
            }
            else if (state == "block")
            {
                e.State = CoreWebView2PermissionState.Deny;
                e.Handled = true;
                e.SavesInProfile = false;
            }
        }
        catch (Exception ex)
        {
            App.Log("PERMISSION REQUESTED: " + ex.Message);
        }
    }

    private async Task RefreshSiteInfoCookiesAsync(BrowserTab tab, string origin)
    {
        var req = ++_siteInfoCookiesRequestId;
        var count = -1;
        try
        {
            var cookies = await tab.Core.CookieManager.GetCookiesAsync(origin);
            count = cookies?.Count ?? 0;
        }
        catch (Exception ex)
        {
            App.Log("SITE COOKIES: " + ex.Message);
        }
        if (req != _siteInfoCookiesRequestId) return;
        if (tab.IsClosed || !ReferenceEquals(tab, _activeTab) || !ReferenceEquals(tab, _siteInfoTab)) return;
        if (SiteInfoPopup == null || !SiteInfoPopup.IsOpen) return;
        if (!string.Equals(_siteInfoOrigin, origin, StringComparison.OrdinalIgnoreCase)) return;
        if (SiteInfoCookiesText != null)
            SiteInfoCookiesText.Text = count >= 0 ? "Cookies: " + count : "Cookies: —";
    }

    private static async Task<int> DeleteSiteCookiesAsync(BrowserTab tab, string origin)
    {
        var deleted = 0;
        try
        {
            var cookies = await tab.Core.CookieManager.GetCookiesAsync(origin);
            if (cookies != null)
            {
                foreach (var cookie in cookies)
                {
                    try
                    {
                        tab.Core.CookieManager.DeleteCookie(cookie);
                        deleted++;
                    }
                    catch { }
                }
            }
        }
        catch (Exception ex)
        {
            App.Log("DELETE SITE COOKIES: " + ex.Message);
        }
        return deleted;
    }

    private static async Task ClearSiteStorageAsync(BrowserTab tab)
    {
        const string expr = "(async function(){var r={};try{localStorage.clear();r.local=true}catch(e){}" +
            "try{sessionStorage.clear();r.session=true}catch(e){}" +
            "try{if(window.caches){var ks=await caches.keys();for(var i=0;i<ks.length;i++){await caches.delete(ks[i]);}r.caches=ks.length}}catch(e){}" +
            "try{if(window.indexedDB&&indexedDB.databases){var ds=await indexedDB.databases();for(var j=0;j<ds.length;j++){var n=ds[j]&&ds[j].name;" +
            "if(n){await new Promise(function(res){try{var q=indexedDB.deleteDatabase(n);q.onsuccess=q.onerror=q.onblocked=function(){res()};}catch(e){res()}});}}}r.idb=true}catch(e){}return r;})()";
        try
        {
            var parameters = JsonSerializer.Serialize(new
            {
                expression = expr,
                userGesture = true,
                awaitPromise = true,
                returnByValue = true
            });
            await tab.Core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", parameters);
        }
        catch (Exception ex)
        {
            App.Log("CLEAR SITE STORAGE: " + ex.Message);
        }
    }

    private void SiteInfoCopyBtn_Click(object sender, RoutedEventArgs e)
    {
        var tab = _siteInfoTab ?? _activeTab;
        if (tab == null || tab.IsClosed) return;
        var text = AddressResolver.DisplayUrl(tab.Url);
        if (string.IsNullOrWhiteSpace(text)) text = tab.Url ?? "";
        try
        {
            Clipboard.SetText(text);
            ShowPageToast(tab, "Адрес скопирован");
        }
        catch (Exception ex)
        {
            App.Log("SITE COPY URL: " + ex.Message);
            ShowPageToast(tab, "Не удалось скопировать адрес");
        }
    }

    private async void SiteInfoDeleteCookiesBtn_Click(object sender, RoutedEventArgs e)
    {
        var tab = _siteInfoTab;
        if (tab == null || tab.IsClosed || !tab.CoreReady || !IsWebPageUrl(tab.Url)) return;
        if (!Uri.TryCreate(tab.Url, UriKind.Absolute, out var uri)) return;
        var origin = uri.GetLeftPart(UriPartial.Authority);
        SiteInfoDeleteCookiesBtn.IsEnabled = false;
        SiteInfoClearBtn.IsEnabled = false;
        try
        {
            var n = await DeleteSiteCookiesAsync(tab, origin);
            if (!tab.IsClosed && ReferenceEquals(tab, _activeTab) && ReferenceEquals(tab, _siteInfoTab) && SiteInfoPopup != null && SiteInfoPopup.IsOpen)
                ShowPageToast(tab, n > 0 ? "Cookies сайта удалены: " + n : "Cookies сайта не найдены");
            await RefreshSiteInfoCookiesAsync(tab, origin);
        }
        finally
        {
            if (SiteInfoDeleteCookiesBtn != null) SiteInfoDeleteCookiesBtn.IsEnabled = true;
            if (SiteInfoClearBtn != null) SiteInfoClearBtn.IsEnabled = true;
        }
    }

    private async void SiteInfoClearBtn_Click(object sender, RoutedEventArgs e)
    {
        var tab = _siteInfoTab;
        if (tab == null || tab.IsClosed || !tab.CoreReady || !IsWebPageUrl(tab.Url)) return;
        if (!Uri.TryCreate(tab.Url, UriKind.Absolute, out var uri)) return;
        var origin = uri.GetLeftPart(UriPartial.Authority);
        SiteInfoDeleteCookiesBtn.IsEnabled = false;
        SiteInfoClearBtn.IsEnabled = false;
        try
        {
            await DeleteSiteCookiesAsync(tab, origin);
            if (!tab.IsClosed && tab.CoreReady) await ClearSiteStorageAsync(tab);
            await RefreshSiteInfoCookiesAsync(tab, origin);
            if (!tab.IsClosed && ReferenceEquals(tab, _activeTab) && ReferenceEquals(tab, _siteInfoTab) && SiteInfoPopup != null && SiteInfoPopup.IsOpen)
                ShowPageToast(tab, "Данные сайта очищены");
        }
        finally
        {
            if (SiteInfoDeleteCookiesBtn != null) SiteInfoDeleteCookiesBtn.IsEnabled = true;
            if (SiteInfoClearBtn != null) SiteInfoClearBtn.IsEnabled = true;
        }
    }

    private void SiteInfoPopup_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        HideSiteInfoPopup();
        FocusActiveContent();
    }

    private void UpdateLockUi()
    {
        try
        {
            if (LockPath == null || LockBtn == null) return;
            var tab = _activeTab;
            var secure = tab != null && (IsAstraUrl(tab.Url) || (tab.Url?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ?? false));
            LockPath.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, secure ? "AccentInkBrush" : "MutedBrush");
            var tip = "Сведения о сайте";
            if (tab != null && !tab.IsClosed && IsWebPageUrl(tab.Url) && Uri.TryCreate(tab.Url, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
                tip = "Сведения о сайте: " + uri.Host;
            LockBtn.ToolTip = tip;
        }
        catch { }
    }
}
