using System.IO;
using System.Text.Json;
using System.Windows;
using Astra.Services;

namespace Astra;

/// <summary>Снимок выделенной области страницы (Ctrl+Shift+4 или «Снимок области» в меню).</summary>
public partial class MainWindow
{
    private void MenuRegionScreenshot_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        StartRegionScreenshot();
    }

    private void StartRegionScreenshot()
    {
        var tab = _activeTab;
        if (tab == null || tab.IsClosed || !tab.CoreReady) return;
        if (MenuPopup.IsOpen) MenuPopup.IsOpen = false;
        if (QuickCommandsPopup != null && QuickCommandsPopup.IsOpen) QuickCommandsPopup.IsOpen = false;
        var accent = !string.IsNullOrEmpty(_settings.Accent) && HexColorRegex.IsMatch(_settings.Accent) ? _settings.Accent : "#c7a76b";
        var token = Guid.NewGuid().ToString("N");
        tab.RegionShotToken = token;
        try { FocusActiveContent(); } catch { }
        _ = ExecuteScriptSafe(tab, $"window.__astraRegionShot && window.__astraRegionShot({JsonSerializer.Serialize(accent)}, {JsonSerializer.Serialize(token)});");
    }

    private void HandleRegionShotMessage(BrowserTab tab, JsonElement root)
    {
        if (tab.IsClosed) return;
        if (!root.TryGetProperty("token", out var tokEl) || tokEl.ValueKind != JsonValueKind.String) return;
        var token = tokEl.GetString() ?? "";
        if (token.Length == 0 || !string.Equals(token, tab.RegionShotToken, StringComparison.Ordinal)) return;
        tab.RegionShotToken = "";
        if (!root.TryGetProperty("rect", out var rectEl) || rectEl.ValueKind != JsonValueKind.Object) return;

        static double Num(JsonElement obj, string name)
        {
            if (!obj.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Number) return double.NaN;
            return v.TryGetDouble(out var d) && double.IsFinite(d) ? d : double.NaN;
        }
        var x = Num(rectEl, "x");
        var y = Num(rectEl, "y");
        var w = Num(rectEl, "w");
        var h = Num(rectEl, "h");
        if (double.IsNaN(x) || double.IsNaN(y) || double.IsNaN(w) || double.IsNaN(h)) return;
        if (w < 4 || h < 4 || w > 8000 || h > 8000) return;
        var scrollX = Num(root, "scrollX");
        var scrollY = Num(root, "scrollY");
        var dpr = Num(root, "dpr");
        if (double.IsNaN(scrollX)) scrollX = 0;
        if (double.IsNaN(scrollY)) scrollY = 0;
        if (double.IsNaN(dpr) || dpr <= 0) dpr = 1;

        _ = CaptureRegionScreenshotAsync(tab, x, y, w, h, scrollX, scrollY, dpr);
    }

    private async Task CaptureRegionScreenshotAsync(BrowserTab tab, double x, double y, double w, double h, double scrollX, double scrollY, double dpr)
    {
        if (tab.IsClosed || !tab.CoreReady) return;
        try
        {
            // Даём странице перерисоваться без оверлея выделения (двойной rAF в скрипте + небольшой запас).
            await Task.Delay(45);
            if (tab.IsClosed || !tab.CoreReady) return;

            var scale = Math.Clamp(dpr > 0 ? Math.Min(dpr, 2) : 1, 0.5, 2);
            scale = Math.Min(scale, Math.Min(4096 / w, 4096 / h));
            if (scale < 0.25) scale = 0.25;

            var clipX = Math.Max(0, scrollX) + Math.Max(0, x);
            var clipY = Math.Max(0, scrollY) + Math.Max(0, y);
            var parameters = JsonSerializer.Serialize(new
            {
                format = "png",
                fromSurface = true,
                clip = new { x = clipX, y = clipY, width = w, height = h, scale }
            });
            var resultJson = await tab.Core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", parameters);
            if (tab.IsClosed) return;

            string? data = null;
            using (var result = JsonDocument.Parse(resultJson))
                if (result.RootElement.TryGetProperty("data", out var dataEl)) data = dataEl.GetString();
            if (string.IsNullOrEmpty(data))
            {
                if (ReferenceEquals(tab, _activeTab)) ShowPageToast(tab, "Не удалось сохранить снимок области");
                return;
            }

            var bytes = Convert.FromBase64String(data);
            var file = DownloadManager.NextFilePath(SafeFileStem(tab) + "_area.png");
            await File.WriteAllBytesAsync(file, bytes);
            _downloads.AddLocalFile(file, tab.Url, tab.IsPrivate || IsEphemeralFeatureTab(tab));
            if (!tab.IsClosed && ReferenceEquals(tab, _activeTab)) ShowPageToast(tab, "Снимок области сохранён в Загрузки");
        }
        catch (Exception ex)
        {
            App.Log("REGION SHOT: " + ex.Message);
            if (!tab.IsClosed && ReferenceEquals(tab, _activeTab)) ShowPageToast(tab, "Не удалось сохранить снимок области");
        }
    }
}
