using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Astra.Services;
using Microsoft.Web.WebView2.Core;

namespace Astra;

public partial class MainWindow
{
    // ───────────────────────────── Подглядывание (Shift+клик) ─────────────────────────────
    // Страничный скрипт перехватывает Shift+клик по ссылке и присылает адрес с секретом
    // вкладки. Хост открывает лёгкий предпросмотр в плавающей карточке поверх страницы:
    // отдельный WebView2 (для приватной вкладки — InPrivate), без истории, загрузок и
    // сохранения в сессию. Esc закрывает, кнопка открывает адрес обычной вкладкой.

    private const string PeekEscapeScript = """
(function () {
  try {
    window.addEventListener("keydown", function (e) {
      if (e.key === "Escape" || e.keyCode === 27) {
        try { window.chrome.webview.postMessage({ __astraPeekClose: 1 }); } catch (_) {}
      }
    }, true);
  } catch (_) {}
})();
""";

    private Grid? _peekRoot;
    private Border? _peekCard;
    private SafeWebView2? _peekView;
    private CoreWebView2? _peekCore;
    private BrowserTab? _peekSourceTab;
    private TextBlock? _peekTitleText;
    private TextBlock? _peekUrlText;
    private string _peekUrl = "";
    private string _peekTitle = "";
    private int _peekSeq;
    private long _peekOpenedTick;

    private void HandlePeekMessage(BrowserTab tab, JsonElement root)
    {
        if (!_featuresReady || !_featureFlags.Peek || tab.IsClosed) return;
        if (!root.TryGetProperty("url", out var urlEl) || urlEl.ValueKind != JsonValueKind.String) return;
        var url = (urlEl.GetString() ?? "").Trim();
        if (url.Length == 0 || url.Length > 8192) return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return;
        var now = Environment.TickCount64;
        // Повторный скрипт после включения функции может прислать то же событие дважды.
        if (_peekRoot != null && ReferenceEquals(_peekSourceTab, tab) &&
            string.Equals(_peekUrl, url, StringComparison.Ordinal) && now - _peekOpenedTick < 700) return;
        var title = root.TryGetProperty("title", out var titleEl) && titleEl.ValueKind == JsonValueKind.String
            ? (titleEl.GetString() ?? "") : "";
        OpenPeek(tab, url, title);
    }

    private void OpenPeek(BrowserTab source, string url, string titleHint = "")
    {
        if (!_featuresReady || !_featureFlags.Peek || _isClosing || _env == null) return;
        if (source == null || source.IsClosed) return;
        if (url.Length > 8192 || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return;

        ClosePeek(focusBack: false);
        _peekSourceTab = source;
        _peekUrl = url;
        _peekTitle = string.IsNullOrWhiteSpace(titleHint) ? HostOfFeatureUrl(url) : titleHint.Trim();
        _peekOpenedTick = Environment.TickCount64;
        var seq = ++_peekSeq;

        var host = new Grid
        {
            Background = new SolidColorBrush(Color.FromArgb(0x55, 0, 0, 0)),
            Focusable = true
        };
        Grid.SetColumnSpan(host, 3);
        Panel.SetZIndex(host, 900);
        host.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            ClosePeek();
        };
        host.MouseLeftButtonDown += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, host)) ClosePeek();
        };

        var card = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            ClipToBounds = true,
            Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 5, Direction = 270, Opacity = 0.4, Color = Colors.Black }
        };
        card.SetResourceReference(Border.BackgroundProperty, "PanelBg");
        card.SetResourceReference(Border.BorderBrushProperty, "ChromeBorder");

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var head = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(14, 0, 8, 0) };
        head.SetResourceReference(Border.BorderBrushProperty, "ChromeBorder");
        var headGrid = new Grid();
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var titleTb = new TextBlock
        {
            Text = _peekTitle,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
        titleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        AutomationProperties.SetAutomationId(titleTb, "PeekTitle");
        var urlTb = new TextBlock
        {
            Text = _peekUrl,
            FontSize = 10.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Margin = new Thickness(0, 1, 0, 0)
        };
        urlTb.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        texts.Children.Add(titleTb);
        texts.Children.Add(urlTb);
        headGrid.Children.Add(texts);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var openBtn = new Button
        {
            Content = "Открыть во вкладке",
            Style = TryFindResource("PillButtonStyle") as Style,
            Height = 28,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(0, 0, 4, 0),
            FontSize = 12,
            ToolTip = "Открыть ссылку обычной вкладкой"
        };
        AutomationProperties.SetAutomationId(openBtn, "PeekOpenTab");
        try { openBtn.SetResourceReference(Control.ForegroundProperty, "AccentInkBrush"); } catch { }
        openBtn.Click += (_, e) =>
        {
            e.Handled = true;
            OpenPeekAsTab();
        };
        buttons.Children.Add(openBtn);

        var closeBtn = new Button
        {
            Content = "×",
            Width = 28,
            Height = 28,
            FontSize = 16,
            Style = TryFindResource("IconButtonStyle") as Style,
            ToolTip = "Закрыть предпросмотр (Esc)"
        };
        AutomationProperties.SetAutomationId(closeBtn, "PeekClose");
        try { closeBtn.SetResourceReference(Control.ForegroundProperty, "MutedBrush"); } catch { }
        closeBtn.Click += (_, e) =>
        {
            e.Handled = true;
            ClosePeek();
        };
        buttons.Children.Add(closeBtn);
        Grid.SetColumn(buttons, 1);
        headGrid.Children.Add(buttons);
        head.Child = headGrid;
        layout.Children.Add(head);

        var view = new SafeWebView2
        {
            Focusable = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        try
        {
            view.DefaultBackgroundColor = _settings.Theme == "light"
                ? System.Drawing.Color.FromArgb(255, 255, 255, 255)
                : (_settings.Theme == "amoled" ? System.Drawing.Color.FromArgb(255, 0, 0, 0) : System.Drawing.Color.FromArgb(255, 14, 14, 12));
        }
        catch { }
        Grid.SetRow(view, 1);
        layout.Children.Add(view);

        card.Child = layout;
        host.Children.Add(card);
        try { ContentHost.Children.Add(host); } catch { return; }

        _peekRoot = host;
        _peekCard = card;
        _peekView = view;
        _peekTitleText = titleTb;
        _peekUrlText = urlTb;
        FitPeekCard();
        try { ContentHost.SizeChanged += PeekHost_SizeChanged; } catch { }
        try { host.Focus(); } catch { }
        _ = InitializePeekViewAsync(view, source, url, seq);
    }

    private async Task InitializePeekViewAsync(SafeWebView2 view, BrowserTab source, string url, int seq)
    {
        try
        {
            var env = _env;
            CoreWebView2ControllerOptions? opts = null;
            if (source.IsPrivate)
            {
                // Приватная вкладка — только InPrivate-контроллер, иначе предпросмотр попал бы в обычный профиль.
                opts = _env!.CreateCoreWebView2ControllerOptions();
                opts.IsInPrivateModeEnabled = true;
            }
            else
            {
                var containerId = SanitizeContainerId(source.ContainerId);
                if (containerId.Length > 0)
                {
                    env = await GetEnvironmentForContainerAsync(containerId);
                    if (env == null)
                    {
                        if (seq == _peekSeq) ShowPeekError("Изолированный профиль пространства недоступен");
                        return;
                    }
                }
            }
            if (seq != _peekSeq || !ReferenceEquals(_peekView, view) || _isClosing) return;

            if (opts != null) await view.EnsureCoreWebView2Async(env, opts);
            else await view.EnsureCoreWebView2Async(env);

            if (seq != _peekSeq || !ReferenceEquals(_peekView, view) || _isClosing)
            {
                try { DisposeTabView(view); } catch { }
                return;
            }

            var core = view.CoreWebView2;
            _peekCore = core;
            ConfigurePeekCore(view, core, source, seq);
            try
            {
                await core.AddScriptToExecuteOnDocumentCreatedAsync(PeekEscapeScript);
                await core.AddScriptToExecuteOnDocumentCreatedAsync("window.__astraPrivacyCfg = " + PrivacyConfigJson() + ";\n" + BrowserScripts.PrivacyScript);
            }
            catch (Exception ex) { App.Log("PEEK SCRIPTS: " + ex.Message); }
            if (seq != _peekSeq || _isClosing) return;
            core.Navigate(url);
        }
        catch (Exception ex)
        {
            App.Log("PEEK INIT: " + ex.Message);
            if (seq == _peekSeq && ReferenceEquals(_peekView, view)) ShowPeekError("Не удалось открыть предпросмотр");
        }
    }

    private void ConfigurePeekCore(SafeWebView2 view, CoreWebView2 core, BrowserTab source, int seq)
    {
        try
        {
            var s = core.Settings;
            s.AreDevToolsEnabled = false;
            s.AreDefaultContextMenusEnabled = false;
            s.AreBrowserAcceleratorKeysEnabled = false;
            s.IsStatusBarEnabled = false;
            s.IsSwipeNavigationEnabled = false;
            s.IsZoomControlEnabled = true;
            s.IsWebMessageEnabled = true;
            s.IsScriptEnabled = true;
            s.IsPasswordAutosaveEnabled = false;
            s.IsGeneralAutofillEnabled = false;
        }
        catch { }

        try
        {
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
            {
                try { OnPeekWebResourceRequested(core, e); } catch { }
            };
            core.NavigationStarting += (_, e) =>
            {
                if (seq != _peekSeq || _isClosing) { e.Cancel = true; return; }
                try
                {
                    var target = e.Uri ?? "";
                    if (target.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase)) return;
                    if (!Uri.TryCreate(target, UriKind.Absolute, out var u) ||
                        (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
                    {
                        e.Cancel = true;
                        return;
                    }
                    if (TryGetHttpsOnlyUpgrade(target, out var httpsUrl))
                    {
                        e.Cancel = true;
                        _ = Dispatcher.BeginInvoke(new Action(() =>
                        {
                            try
                            {
                                if (seq == _peekSeq && ReferenceEquals(_peekCore, core) && !_isClosing)
                                    core.Navigate(httpsUrl);
                            }
                            catch { }
                        }));
                        return;
                    }
                    _peekUrl = target;
                    UpdatePeekHeader(target, HostOfFeatureUrl(target));
                }
                catch { e.Cancel = true; }
            };
            core.SourceChanged += (_, _) =>
            {
                if (seq != _peekSeq) return;
                try
                {
                    var src = core.Source;
                    if (!string.IsNullOrEmpty(src) && !src.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase))
                    {
                        _peekUrl = src;
                        UpdatePeekHeader(src, null);
                    }
                }
                catch { }
            };
            core.DocumentTitleChanged += (_, _) =>
            {
                if (seq != _peekSeq) return;
                try
                {
                    var t = core.DocumentTitle;
                    if (!string.IsNullOrWhiteSpace(t))
                    {
                        _peekTitle = t.Trim();
                        UpdatePeekHeader(null, _peekTitle);
                    }
                }
                catch { }
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (seq != _peekSeq) return;
                if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                    ShowPeekError("Не удалось загрузить страницу");
            };
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                try
                {
                    if (!e.IsUserInitiated) return;
                    var target = e.Uri ?? "";
                    if (!Uri.TryCreate(target, UriKind.Absolute, out var nu) ||
                        (nu.Scheme != Uri.UriSchemeHttp && nu.Scheme != Uri.UriSchemeHttps)) return;
                    var srcTab = source;
                    var priv = srcTab.IsPrivate;
                    ClosePeek(focusBack: false);
                    if (!srcTab.IsClosed) _ = OpenTabFromAsync(srcTab, nu.AbsoluteUri, priv);
                    else _ = CreateTabAsync(nu.AbsoluteUri, activate: true, isPrivate: priv);
                }
                catch { }
            };
            core.PermissionRequested += (_, e) =>
            {
                try
                {
                    e.State = CoreWebView2PermissionState.Deny;
                    e.Handled = true;
                    e.SavesInProfile = false;
                }
                catch { }
            };
            try
            {
                core.DownloadStarting += (_, e) =>
                {
                    try { e.Cancel = true; e.Handled = true; } catch { }
                };
            }
            catch { }
            core.WebMessageReceived += (_, e) =>
            {
                if (seq != _peekSeq) return;
                try
                {
                    var json = e.WebMessageAsJson;
                    if (string.IsNullOrWhiteSpace(json)) return;
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        JsonElement closeEl;
                        if (doc.RootElement.TryGetProperty("__astraPeekClose", out closeEl)) ClosePeek();
                    }
                }
                catch { }
            };
            core.ProcessFailed += (_, _) =>
            {
                if (seq == _peekSeq) ShowPeekError("Предпросмотр недоступен");
            };
        }
        catch (Exception ex) { App.Log("PEEK CONFIGURE: " + ex.Message); }
    }

    private void OnPeekWebResourceRequested(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            var uriText = e.Request.Uri;
            if (!Uri.TryCreate(uriText, UriKind.Absolute, out var uri)) return;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return;
            if (uri.Scheme == Uri.UriSchemeHttp && e.ResourceContext == CoreWebView2WebResourceContext.Document &&
                _settings.HttpsOnly && TryBuildHttpsOnlyUpgrade(uriText, out var httpsUrl))
            {
                e.Response = core.Environment.CreateWebResourceResponse(
                    new MemoryStream(Array.Empty<byte>()), 307, "Temporary Redirect",
                    "Location: " + httpsUrl + "\r\nCache-Control: no-store");
                return;
            }
            if (_settings.PrivacySignals)
            {
                try
                {
                    e.Request.Headers.SetHeader("Sec-GPC", "1");
                    e.Request.Headers.SetHeader("DNT", "1");
                }
                catch { }
            }
            if (!AdblockEngine.ShouldBlock(uri, e.ResourceContext)) return;
            if (AdblockEngine.IsYouTubeAdBreak(uri))
            {
                e.Response = core.Environment.CreateWebResourceResponse(
                    new MemoryStream(AdblockEngine.EmptyJsonResponse, writable: false), 200, "OK",
                    "Content-Type: application/json; charset=utf-8\r\nCache-Control: no-store");
            }
            else
            {
                e.Response = core.Environment.CreateWebResourceResponse(
                    new MemoryStream(Array.Empty<byte>()), 403, "Blocked by ASTRA Protect",
                    "Content-Type: text/plain; charset=utf-8");
            }
        }
        catch { }
    }

    private void PeekHost_SizeChanged(object sender, SizeChangedEventArgs e) => FitPeekCard();

    private void FitPeekCard()
    {
        try
        {
            if (_peekCard == null) return;
            var w = ContentHost != null && ContentHost.ActualWidth > 0 ? ContentHost.ActualWidth : ActualWidth;
            var h = ContentHost != null && ContentHost.ActualHeight > 0 ? ContentHost.ActualHeight : ActualHeight;
            _peekCard.Width = Math.Max(280, Math.Min(960, w - 56));
            _peekCard.Height = Math.Max(200, Math.Min(680, h - 56));
        }
        catch { }
    }

    private void UpdatePeekHeader(string? url, string? title)
    {
        try
        {
            if (url != null && _peekUrlText != null) _peekUrlText.Text = url;
            if (title != null && _peekTitleText != null) _peekTitleText.Text = title;
        }
        catch { }
    }

    private void ShowPeekError(string message)
    {
        try { if (_peekTitleText != null) _peekTitleText.Text = message; } catch { }
    }

    private void OpenPeekAsTab()
    {
        var source = _peekSourceTab;
        var url = _peekUrl;
        ClosePeek(focusBack: false);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return;
        if (source != null && !source.IsClosed)
            _ = OpenTabFromAsync(source, u.AbsoluteUri, source.IsPrivate);
        else
            _ = CreateTabAsync(u.AbsoluteUri, activate: true);
    }

    private void ClosePeek(bool focusBack = true)
    {
        _peekSeq++;
        try { if (ContentHost != null) ContentHost.SizeChanged -= PeekHost_SizeChanged; } catch { }
        var view = _peekView;
        _peekView = null;
        _peekCore = null;
        var root = _peekRoot;
        _peekRoot = null;
        _peekCard = null;
        _peekSourceTab = null;
        _peekTitleText = null;
        _peekUrlText = null;
        _peekUrl = "";
        _peekTitle = "";
        if (root != null)
        {
            try { root.Children.Clear(); } catch { }
            try { ContentHost?.Children.Remove(root); } catch { }
        }
        if (view != null)
        {
            try { DisposeTabView(view); } catch { }
        }
        if (focusBack && !_isClosing)
        {
            try { FocusActiveContent(); } catch { }
        }
    }
}
