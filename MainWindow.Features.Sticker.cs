using System.Text.Json;
using Astra.Services;

namespace Astra;

public partial class MainWindow
{
    // ───────────────────────────── Стикеры ─────────────────────────────
    // Заметка привязана к URL страницы (без якоря #...) и хранится в
    // features/stickers.json. Страничный скрипт показывает стикер в закрытом
    // Shadow DOM и присылает текст с секретом вкладки; приватные и временные
    // вкладки ничего не сохраняют и не получают сохранённые заметки.

    private const int StickerMaxNotes = 500;
    private const int StickerMaxText = 4000;

    private List<StickerNote> _stickerNotes = new();
    private bool _stickerLoaded;

    private void InitStickerFeature()
    {
        try
        {
            _stickerNotes = FeatureStore.LoadStickers()
                .Where(n => n != null && NormalizeStickerUrl(n.Url).Length > 0 && !string.IsNullOrWhiteSpace(n.Text))
                .ToList();
        }
        catch (Exception ex)
        {
            App.Log("STICKER INIT: " + ex.Message);
            _stickerNotes = new();
        }
        _stickerLoaded = true;
    }

    private void EnsureStickerLoaded()
    {
        if (_stickerLoaded) return;
        InitStickerFeature();
    }

    private static string NormalizeStickerUrl(string? url)
    {
        try
        {
            if (!Uri.TryCreate(url ?? "", UriKind.Absolute, out var uri)) return "";
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return "";
            return uri.GetLeftPart(UriPartial.Query);
        }
        catch { return ""; }
    }

    private string StickerTextForUrl(string normalizedUrl)
    {
        EnsureStickerLoaded();
        var note = _stickerNotes.FirstOrDefault(n => string.Equals(n.Url, normalizedUrl, StringComparison.Ordinal));
        return note?.Text ?? "";
    }

    private bool StickerHasNote(BrowserTab tab)
    {
        if (tab.IsClosed || tab.IsPrivate || IsEphemeralFeatureTab(tab)) return false;
        var url = NormalizeStickerUrl(tab.Url);
        if (url.Length == 0) return false;
        return StickerTextForUrl(url).Trim().Length > 0;
    }

    private void HandleStickerSave(BrowserTab tab, JsonElement root)
    {
        if (tab.IsClosed || tab.IsPrivate || IsEphemeralFeatureTab(tab)) return;
        var url = NormalizeStickerUrl(tab.Url);
        if (url.Length == 0) return;
        EnsureStickerLoaded();
        var text = root.TryGetProperty("text", out var te) && te.ValueKind == JsonValueKind.String
            ? (te.GetString() ?? "") : "";
        if (text.Length > StickerMaxText) text = text[..StickerMaxText];
        var existing = _stickerNotes.FirstOrDefault(n => string.Equals(n.Url, url, StringComparison.Ordinal));
        if (string.IsNullOrWhiteSpace(text))
        {
            if (existing != null)
            {
                _stickerNotes.Remove(existing);
                FeatureStore.SaveDeferred("stickers", _stickerNotes);
            }
            return;
        }
        if (existing != null)
        {
            existing.Text = text;
            existing.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }
        else
        {
            if (_stickerNotes.Count >= StickerMaxNotes)
            {
                var oldest = _stickerNotes.OrderBy(n => n.UpdatedAt).FirstOrDefault();
                if (oldest != null) _stickerNotes.Remove(oldest);
            }
            _stickerNotes.Add(new StickerNote
            {
                Url = url,
                Text = text,
                UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            });
        }
        FeatureStore.SaveDeferred("stickers", _stickerNotes);
    }

    private Task SyncStickerToTabAsync(BrowserTab tab)
    {
        try
        {
            if (!_featuresReady || !_featureFlags.Sticker) return Task.CompletedTask;
            if (tab == null || tab.IsClosed || !tab.CoreReady || !IsFeatureTabWeb(tab)) return Task.CompletedTask;
            if (tab.IsPrivate || IsEphemeralFeatureTab(tab)) return Task.CompletedTask;
            var url = NormalizeStickerUrl(tab.Url);
            if (url.Length == 0) return Task.CompletedTask;
            var text = StickerTextForUrl(url);
            SendFeatureMessage(tab, new { __astraFeat = true, type = "stickerState", text });
        }
        catch (Exception ex)
        {
            App.Log("STICKER SYNC: " + ex.Message);
        }
        return Task.CompletedTask;
    }

    private void OpenStickerForTab(BrowserTab? tab)
    {
        if (!_featuresReady || !_featureFlags.Sticker) return;
        if (tab == null || tab.IsClosed || !IsFeatureTabWeb(tab)) return;
        var text = "";
        if (!tab.IsPrivate && !IsEphemeralFeatureTab(tab))
        {
            var url = NormalizeStickerUrl(tab.Url);
            if (url.Length > 0) text = StickerTextForUrl(url);
        }
        SendFeatureMessage(tab, new { __astraFeat = true, type = "stickerEdit", text });
    }
}
