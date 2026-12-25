using Astra.Services;
using System.Text.Json;

namespace Astra;

public partial class MainWindow
{
    // ───────────────────────────── Где я остановился ─────────────────────────────
    // В длинных статьях страница сообщает верхний видимый абзац; храним до 200 позиций
    // в features/reading.json. При следующем открытии страницы появляется кнопка
    // «Продолжить чтение»: прокрутка к абзацу и подсветка на 2 секунды.

    private List<ReadingPosition> _reading = new();
    private const int ReadingMax = 200;

    private void InitReadingFeature()
    {
        try
        {
            _reading = FeatureStore.LoadReading()
                .Where(p => p != null && !string.IsNullOrWhiteSpace(p.Url))
                .GroupBy(p => NormalizeReadingUrl(p.Url), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderByDescending(p => p.UpdatedAt).First())
                .OrderByDescending(p => p.UpdatedAt)
                .Take(ReadingMax)
                .ToList();
        }
        catch (Exception ex)
        {
            App.Log("READING INIT: " + ex.Message);
            _reading = new();
        }
    }

    private static string NormalizeReadingUrl(string? url)
    {
        var u = (url ?? "").Trim();
        var hash = u.IndexOf('#');
        if (hash >= 0) u = u[..hash];
        return u;
    }

    private void OnNavigationCompletedReading(BrowserTab tab, bool success)
    {
        if (!_featureFlags.ContinueReading) return;
        _ = SendReadingStateForTabAsync(tab);
    }

    private async Task SendReadingStateForTabAsync(BrowserTab tab)
    {
        await Task.CompletedTask;
        if (!_featureFlags.ContinueReading || tab.IsClosed || !tab.CoreReady || tab.IsPrivate || IsEphemeralFeatureTab(tab)) return;
        if (!IsWebUrl(tab.Url)) return;
        var key = NormalizeReadingUrl(tab.Url);
        var saved = _reading.FirstOrDefault(p => string.Equals(NormalizeReadingUrl(p.Url), key, StringComparison.OrdinalIgnoreCase));
        if (saved == null)
        {
            // Для нового адреса явно снимаем кнопку/состояние от предыдущей страницы (SPA-переходы).
            SendFeatureMessage(tab, new { __astraFeat = true, type = "readingSaved", saved = false });
            return;
        }
        SendFeatureMessage(tab, new
        {
            __astraFeat = true,
            type = "readingSaved",
            saved = true,
            paragraphIndex = saved.ParagraphIndex,
            paragraphText = saved.ParagraphText,
            scrollY = saved.ScrollY,
            url = saved.Url
        });
    }

    /// <summary>При SPA-переходах (HistoryChanged) URL обновляется асинхронно — перепроверяем состояние после него.</summary>
    private async Task OnHistoryChangedReadingAsync(BrowserTab tab)
    {
        if (!_featureFlags.ContinueReading || tab.IsClosed) return;
        await Task.Delay(140);
        if (tab.IsClosed || !_featureFlags.ContinueReading) return;
        await SendReadingStateForTabAsync(tab);
    }

    private void HandleReadingMessage(BrowserTab tab, string type, JsonElement root)
    {
        if (tab.IsPrivate || IsEphemeralFeatureTab(tab) || !IsWebUrl(tab.Url)) return;
        var url = NormalizeReadingUrl(tab.Url);
        if (url.Length == 0) return;
        if (type == "readingPos")
        {
            var text = root.TryGetProperty("paragraphText", out var te) && te.ValueKind == JsonValueKind.String ? (te.GetString() ?? "").Trim() : "";
            if (text.Length == 0) return;
            if (text.Length > 240) text = text[..240];
            var idx = root.TryGetProperty("paragraphIndex", out var ie) && ie.TryGetInt32(out var i) ? Math.Max(0, i) : 0;
            var scroll = root.TryGetProperty("scrollY", out var se) && se.TryGetInt64(out var sy) ? Math.Max(0, sy) : 0;
            var title = string.IsNullOrWhiteSpace(tab.Title) ? HostOfFeatureUrl(tab.Url) : tab.Title.Trim();
            var now = NowMs();
            _reading.RemoveAll(p => string.Equals(NormalizeReadingUrl(p.Url), url, StringComparison.OrdinalIgnoreCase));
            _reading.Insert(0, new ReadingPosition
            {
                Url = url,
                Title = title,
                ParagraphIndex = idx,
                ParagraphText = text,
                ScrollY = scroll,
                UpdatedAt = now
            });
            if (_reading.Count > ReadingMax) _reading.RemoveRange(ReadingMax, _reading.Count - ReadingMax);
            FeatureStore.SaveDeferred("reading", _reading);
        }
        else if (type == "readingContinued")
        {
            var existing = _reading.FirstOrDefault(p => string.Equals(NormalizeReadingUrl(p.Url), url, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.UpdatedAt = NowMs();
                FeatureStore.SaveDeferred("reading", _reading);
            }
        }
    }
}
