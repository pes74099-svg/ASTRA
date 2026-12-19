using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Astra.Services;

/// <summary>Перевод текста через публичные конечные точки Google Translate (без API-ключа) с запасным вариантом.</summary>
public static class TranslationService
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Safari/537.36");
        c.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "*/*");
        return c;
    }

    public static async Task<(bool ok, string[] texts, string error)> TranslateAsync(string[] texts, string target)
    {
        var result = new string[texts.Length];
        var cores = new List<(int index, string lead, string core, string trail)>();
        for (var i = 0; i < texts.Length; i++)
        {
            var raw = texts[i] ?? "";
            if (string.IsNullOrWhiteSpace(raw)) { result[i] = raw; continue; }
            var leadLen = 0;
            while (leadLen < raw.Length && char.IsWhiteSpace(raw[leadLen])) leadLen++;
            var trailStart = raw.Length;
            while (trailStart > leadLen && char.IsWhiteSpace(raw[trailStart - 1])) trailStart--;
            cores.Add((i, raw[..leadLen], raw[leadLen..trailStart], raw[trailStart..]));
        }

        // Разбиваем на небольшие пачки: GET-запрос не должен разрастаться (кириллица в UTF-8 занимает 2 байта).
        var batches = new List<List<(int index, string lead, string core, string trail)>>();
        var current = new List<(int index, string lead, string core, string trail)>();
        var chars = 0;
        foreach (var c in cores)
        {
            if (current.Count > 0 && (current.Count >= 16 || chars + c.core.Length > 850))
            {
                batches.Add(current);
                current = new List<(int, string, string, string)>();
                chars = 0;
            }
            current.Add(c);
            chars += c.core.Length;
        }
        if (current.Count > 0) batches.Add(current);

        try
        {
            foreach (var batch in batches)
            {
                var translated = await TryBatchAsync(batch.Select(x => x.core).ToArray(), target);
                if (translated == null)
                {
                    // запасной путь: по одному тексту через translate_a/single
                    translated = new string[batch.Count];
                    for (var k = 0; k < batch.Count; k++)
                    {
                        var one = await TrySingleAsync(batch[k].core, target);
                        if (one == null) return (false, Array.Empty<string>(), "Сервис перевода недоступен");
                        translated[k] = one;
                    }
                }
                for (var k = 0; k < batch.Count; k++)
                {
                    var c = batch[k];
                    result[c.index] = c.lead + (translated[k] ?? c.core).Trim() + c.trail;
                }
                await Task.Delay(25);
            }
            return (true, result, "");
        }
        catch (Exception ex)
        {
            App.Log("TRANSLATE: " + ex.Message);
            return (false, Array.Empty<string>(), "Сервис перевода недоступен");
        }
    }

    private static async Task<string[]?> TryBatchAsync(string[] texts, string target)
    {
        try
        {
            var sb = new StringBuilder("https://clients5.google.com/translate_a/t?client=dict-chrome-ex&sl=auto&tl=");
            sb.Append(Uri.EscapeDataString(target));
            foreach (var t in texts) sb.Append("&q=").Append(Uri.EscapeDataString(t));
            using var resp = await Http.GetAsync(sb.ToString());
            if (!resp.IsSuccessStatusCode) return null;
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            var arr = doc.RootElement;
            if (arr.GetArrayLength() != texts.Length) return null;
            var output = new string[texts.Length];
            for (var i = 0; i < texts.Length; i++)
            {
                var el = arr[i];
                if (el.ValueKind == JsonValueKind.String) output[i] = el.GetString() ?? texts[i];
                else if (el.ValueKind == JsonValueKind.Array && el.GetArrayLength() > 0 && el[0].ValueKind == JsonValueKind.String)
                    output[i] = el[0].GetString() ?? texts[i];
                else return null;
            }
            return output;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> TrySingleAsync(string text, string target)
    {
        try
        {
            var url = "https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&dt=t&tl=" +
                      Uri.EscapeDataString(target) + "&q=" + Uri.EscapeDataString(text);
            using var resp = await Http.GetAsync(url);
            if (!resp.IsSuccessStatusCode) return null;
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0) return null;
            var sb = new StringBuilder();
            foreach (var seg in root[0].EnumerateArray())
            {
                if (seg.ValueKind == JsonValueKind.Array && seg.GetArrayLength() > 0 && seg[0].ValueKind == JsonValueKind.String)
                    sb.Append(seg[0].GetString());
            }
            var s = sb.ToString();
            return s.Length > 0 ? s : null;
        }
        catch
        {
            return null;
        }
    }
}
