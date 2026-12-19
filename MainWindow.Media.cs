using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Astra.Services;

namespace Astra;

/// <summary>
/// Медиа-возможности: мини-плеер (Picture-in-Picture),
/// скорость видео с запоминанием по сайту и предпросмотр ссылок в статусной строке.
/// </summary>
public partial class MainWindow
{
    private static readonly double[] VideoSpeedSteps = { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 2.5, 3.0, 4.0 };

    private void InitMediaFeatures()
    {
        RenderVideoSpeedButtons();
        try
        {
            if (LinkPreviewPopup != null)
                LinkPreviewPopup.Opened += (_, _) => MakePopupClickThrough(LinkPreviewBorder);
        }
        catch { }
        UpdateMediaUi();
    }

    // ───────────────────────────── мини-плеер (Picture-in-Picture) ─────────────────────────────

    private void MenuPip_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        _ = TogglePipForActiveTabAsync();
    }

    private void HandlePipState(BrowserTab tab, JsonElement root)
    {
        if (tab.IsClosed) return;
        tab.IsPipActive = root.TryGetProperty("active", out var a) && a.ValueKind == JsonValueKind.True;
        if (ReferenceEquals(tab, _activeTab)) UpdateMediaUi();
    }

    private async Task TogglePipForActiveTabAsync()
    {
        var tab = _activeTab;
        if (tab == null || tab.IsClosed || !tab.CoreReady) return;
        if (tab.IsNewTab || tab.IsInternal || !IsWebPageUrl(tab.Url))
        {
            ShowPageToast(tab, "Мини-плеер доступен только на веб-странице с видео");
            return;
        }
        try
        {
            // userGesture: true — requestPictureInPicture требует активации пользователя,
            // которой уже нет при вызове из меню WPF (в отличие от горячей клавиши в странице).
            const string expr = "(function(){try{if(!window.__astraPipWithToast)return {ok:false,error:'no-script'};return window.__astraPipWithToast();}catch(e){return {ok:false,error:String(e)};}})()";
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
            App.Log("PIP: " + ex.Message);
            if (!tab.IsClosed) ShowPageToast(tab, "Не удалось открыть мини-плеер");
        }
    }

    // ───────────────────────────── скорость видео ─────────────────────────────

    private static string FormatVideoSpeed(double rate) =>
        rate.ToString("0.##", CultureInfo.InvariantCulture) + "×";

    private static string VideoSpeedKeyOf(string? url) =>
        IsWebPageUrl(url) ? HostOf(url).ToLowerInvariant() : "";

    private double GetStoredVideoSpeed(string? url)
    {
        var key = VideoSpeedKeyOf(url);
        if (key.Length > 0 && _settings.VideoSpeeds != null && _settings.VideoSpeeds.TryGetValue(key, out var rate) &&
            !double.IsNaN(rate) && !double.IsInfinity(rate))
            return Math.Clamp(rate, 0.25, 4.0);
        return 1.0;
    }

    private void RenderVideoSpeedButtons()
    {
        if (VideoSpeedPanel == null) return;
        VideoSpeedPanel.Children.Clear();
        foreach (var rate in VideoSpeedSteps)
        {
            var label = new TextBlock { Text = FormatVideoSpeed(rate), FontSize = 12 };
            label.SetBinding(TextBlock.ForegroundProperty, new Binding("Foreground")
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1)
            });
            var chip = new Button
            {
                Style = (Style)FindResource("ChipButtonStyle"),
                Content = label,
                Tag = rate
            };
            chip.Click += VideoSpeedChip_Click;
            VideoSpeedPanel.Children.Add(chip);
        }
    }

    private void UpdateVideoSpeedChipHighlight(double rate)
    {
        if (VideoSpeedPanel == null) return;
        foreach (var child in VideoSpeedPanel.Children)
        {
            if (child is not Button chip || chip.Tag is not double r) continue;
            if (Math.Abs(r - rate) < 0.005)
            {
                chip.SetResourceReference(Control.BackgroundProperty, "HoverBrush");
                chip.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");
                chip.SetResourceReference(Control.ForegroundProperty, "AccentInkBrush");
            }
            else
            {
                chip.Background = Brushes.Transparent;
                chip.SetResourceReference(Control.BorderBrushProperty, "ChromeBorder");
                chip.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            }
        }
    }

    private void UpdateMediaUi()
    {
        try
        {
            var tab = _activeTab;
            if (MenuVideoSpeedHint != null)
                MenuVideoSpeedHint.Text = FormatVideoSpeed(GetStoredVideoSpeed(tab != null && !tab.IsClosed ? tab.Url : null));
            if (MenuPipHint != null)
                MenuPipHint.Text = tab != null && !tab.IsClosed && tab.IsPipActive ? "вкл" : "Ctrl+Shift+P";
        }
        catch { }
    }

    /// <summary>Применяет сохранённую для сайта скорость после загрузки страницы.</summary>
    private void ApplyStoredVideoSpeed(BrowserTab tab)
    {
        if (tab.IsClosed || !tab.CoreReady) return;
        if (!IsWebPageUrl(tab.Url)) return;
        var rate = GetStoredVideoSpeed(tab.Url);
        if (Math.Abs(rate - 1.0) > 0.005)
            _ = ExecuteScriptSafe(tab, $"window.__astraSetSpeed && window.__astraSetSpeed({rate.ToString("0.##", CultureInfo.InvariantCulture)});");
        if (ReferenceEquals(tab, _activeTab)) UpdateMediaUi();
    }

    private void SetVideoSpeedForActiveTab(double rate)
    {
        var tab = _activeTab;
        if (tab == null || tab.IsClosed || !tab.CoreReady) return;
        if (!IsWebPageUrl(tab.Url))
        {
            ShowPageToast(tab, "Скорость видео доступна только на веб-странице");
            return;
        }
        rate = Math.Clamp(Math.Round(rate, 2), 0.25, 4.0);
        var key = VideoSpeedKeyOf(tab.Url);
        if (key.Length > 0)
        {
            _settings.VideoSpeeds ??= new Dictionary<string, double>();
            if (Math.Abs(rate - 1.0) < 0.005) _settings.VideoSpeeds.Remove(key);
            else _settings.VideoSpeeds[key] = rate;
            SettingsStore.Save(_settings);
        }
        _ = ExecuteScriptSafe(tab, $"window.__astraSetSpeed && window.__astraSetSpeed({rate.ToString("0.##", CultureInfo.InvariantCulture)});");
        UpdateVideoSpeedChipHighlight(rate);
        UpdateMediaUi();
        ShowPageToast(tab, Math.Abs(rate - 1.0) < 0.005 ? "Скорость видео: обычная (1×)" : "Скорость видео: " + FormatVideoSpeed(rate));
    }

    private void VideoSpeedChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: double rate })
            SetVideoSpeedForActiveTab(rate);
    }

    private void MenuVideoSpeed_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        OpenVideoSpeedPopup();
    }

    private void OpenVideoSpeedPopup()
    {
        var tab = _activeTab;
        if (tab == null || tab.IsClosed || !tab.CoreReady) return;
        if (!IsWebPageUrl(tab.Url))
        {
            ShowPageToast(tab, "Скорость видео доступна только на веб-странице");
            return;
        }
        if (VideoSpeedPopup == null) return;
        if (VideoSpeedPopup.IsOpen) { VideoSpeedPopup.IsOpen = false; return; }
        HideLinkPreview();
        var rate = GetStoredVideoSpeed(tab.Url);
        if (VideoSpeedSiteText != null) VideoSpeedSiteText.Text = HostOf(tab.Url);
        UpdateVideoSpeedChipHighlight(rate);
        VideoSpeedPopup.HorizontalOffset = Math.Max(8, ContentHost.ActualWidth - 304);
        VideoSpeedPopup.VerticalOffset = 10;
        VideoSpeedPopup.IsOpen = true;
    }

    private void VideoSpeedPopup_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (VideoSpeedPopup != null) VideoSpeedPopup.IsOpen = false;
        FocusActiveContent();
    }

    // ───────────────────────────── предпросмотр ссылок ─────────────────────────────

    private void HandleLinkPreview(BrowserTab tab, JsonElement root)
    {
        if (tab.IsClosed || !ReferenceEquals(tab, _activeTab)) return;
        var url = root.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String ? (u.GetString() ?? "") : "";
        if (string.IsNullOrWhiteSpace(url) || _isContentFullscreen ||
            WorkspacePopup?.IsOpen == true || VideoSpeedPopup?.IsOpen == true ||
            ClosedTabsPopup?.IsOpen == true || MenuPopup?.IsOpen == true)
        {
            HideLinkPreview();
            return;
        }
        ShowLinkPreview(url);
    }

    private void ShowLinkPreview(string url)
    {
        if (LinkPreviewPopup == null || LinkPreviewHost == null || LinkPreviewPath == null) return;
        if (!(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            HideLinkPreview();
            return;
        }
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            HideLinkPreview();
            return;
        }
        var host = uri.Host;
        if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) host = host[4..];
        if (!uri.IsDefaultPort) host += ":" + uri.Port.ToString(CultureInfo.InvariantCulture);
        var tail = uri.PathAndQuery + uri.Fragment;
        if (tail == "/") tail = "";
        try { tail = Uri.UnescapeDataString(tail); } catch { }
        if (tail.Length > 110) tail = tail[..110] + "…";
        LinkPreviewHost.Text = host;
        LinkPreviewPath.Text = tail;
        LinkPreviewPath.Visibility = tail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        LinkPreviewPopup.HorizontalOffset = 14;
        LinkPreviewPopup.VerticalOffset = Math.Max(36, ContentHost.ActualHeight - 50);
        if (!LinkPreviewPopup.IsOpen) LinkPreviewPopup.IsOpen = true;
    }

    private void HideLinkPreview()
    {
        if (LinkPreviewPopup != null && LinkPreviewPopup.IsOpen) LinkPreviewPopup.IsOpen = false;
    }

    /// <summary>Делает всплывающую подсказку «сквозной» для мыши и не забирающей фокус.</summary>
    private void MakePopupClickThrough(FrameworkElement? child)
    {
        try
        {
            if (child == null) return;
            if (PresentationSource.FromVisual(child) is not HwndSource src || src.Handle == IntPtr.Zero) return;
            var ex = GetWindowLongPtr(src.Handle, -20).ToInt64();
            var want = ex | 0x20L /* WS_EX_TRANSPARENT */ | 0x08000000L /* WS_EX_NOACTIVATE */;
            if (want == ex) return;
            SetWindowLongPtr(src.Handle, -20, new IntPtr(want));
        }
        catch { /* подсказка не должна мешать работе */ }
    }
}
