using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Astra.Services;

namespace Astra;

/// <summary>
/// Жесты мышью правой кнопкой: сама траектория и распознавание направления
/// живут в скрипте страницы, а хост применяет действие к вкладке-источнику.
/// </summary>
public partial class MainWindow
{
    private void InitGestures()
    {
        UpdateGesturesUi();
    }

    private void MenuGestures_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        OpenGesturesPopup();
    }

    private void OpenGesturesPopup()
    {
        if (GesturesPopup == null) return;
        if (GesturesPopup.IsOpen) { GesturesPopup.IsOpen = false; return; }
        CloseOmnibox();
        HideLinkPreview();
        UpdateGesturesUi();
        GesturesPopup.IsOpen = true;
        FocusPopupElementSoon(GesturesBorder);
    }

    private void GesturesPopup_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (GesturesPopup != null) GesturesPopup.IsOpen = false;
        FocusActiveContent();
    }

    private void GesturesToggleBtn_Click(object sender, RoutedEventArgs e) => ToggleMouseGestures();

    private void UpdateGesturesUi()
    {
        try
        {
            var on = _settings.MouseGestures;
            if (MenuGesturesHint != null) MenuGesturesHint.Text = on ? "вкл" : "выкл";
            if (GesturesToggleCheck != null) GesturesToggleCheck.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (GesturesToggleText != null) GesturesToggleText.Text = on ? "Жесты включены" : "Жесты выключены";
            if (GesturesToggleHint != null) GesturesToggleHint.Text = on ? "вкл" : "выкл";
        }
        catch { }
    }

    private string GestureAccent()
    {
        var a = _settings.Accent;
        return !string.IsNullOrEmpty(a) && HexColorRegex.IsMatch(a) ? a : "#c7a76b";
    }

    private void PushGestureSettings(BrowserTab tab)
    {
        if (tab.IsClosed || !tab.CoreReady) return;
        var enabled = _settings.MouseGestures ? "true" : "false";
        var color = JsonSerializer.Serialize(GestureAccent());
        _ = ExecuteScriptSafe(tab, $"window.__astraSetGestures && window.__astraSetGestures({enabled}, {color});");
    }

    private void PushGestureSettingsToAllTabs()
    {
        foreach (var tab in _tabs.ToList())
        {
            if (tab.IsClosed || !tab.CoreReady) continue;
            PushGestureSettings(tab);
        }
    }

    private void HandleMouseGesture(BrowserTab tab, JsonElement root)
    {
        if (tab.IsClosed || !_settings.MouseGestures) return;
        var gesture = root.TryGetProperty("gesture", out var g) && g.ValueKind == JsonValueKind.String
            ? (g.GetString() ?? "").Trim().ToLowerInvariant()
            : "";
        switch (gesture)
        {
            case "back":
                if (!tab.CoreReady) return;
                try { if (tab.Core.CanGoBack) tab.Core.GoBack(); } catch { }
                break;
            case "forward":
                if (!tab.CoreReady) return;
                try { if (tab.Core.CanGoForward) tab.Core.GoForward(); } catch { }
                break;
            case "reload":
                if (!tab.CoreReady) return;
                try { tab.Core.Reload(); } catch { }
                break;
            case "newtab":
                _ = CreateTabAsync(NewTabUrl(), activate: true);
                break;
            case "closetab":
                CloseTab(tab);
                break;
            case "scrolltop":
                _ = ExecuteScriptSafe(tab, "window.scrollTo({top:0,behavior:'smooth'});");
                break;
            case "scrollbottom":
                _ = ExecuteScriptSafe(tab, "window.scrollTo({top:Math.max(document.documentElement.scrollHeight,document.body?document.body.scrollHeight:0),behavior:'smooth'});");
                break;
        }
    }

    /// <summary>Передаёт фокус открытому попапу, чтобы работал Escape.</summary>
    private void FocusPopupElementSoon(FrameworkElement? element)
    {
        if (element == null) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try { element.Focus(); } catch { }
        }), DispatcherPriority.Input);
    }
}
