namespace Astra.Services;

/// <summary>
/// Команды «!bang» в адресной строке и быстрых командах:
/// «!w космос» сразу открывает поиск Википедии, «!gh avalonia» — GitHub и т. д.
/// </summary>
public static class BangSearch
{
    private sealed record Bang(string Code, string Title, string BaseUrl);

    private static readonly Bang[] Bangs =
    {
        new("!w", "Википедии", "https://ru.wikipedia.org/w/index.php?search="),
        new("!wiki", "Википедии", "https://ru.wikipedia.org/w/index.php?search="),
        new("!en", "Wikipedia", "https://en.wikipedia.org/w/index.php?search="),
        new("!gh", "GitHub", "https://github.com/search?q="),
        new("!yt", "YouTube", "https://www.youtube.com/results?search_query="),
        new("!ya", "Яндексе", "https://yandex.ru/search/?text="),
        new("!g", "Google", "https://www.google.com/search?q="),
        new("!ddg", "DuckDuckGo", "https://duckduckgo.com/?q="),
        new("!kp", "Кинопоиске", "https://www.kinopoisk.ru/index.php?kp_query="),
        new("!imdb", "IMDb", "https://www.imdb.com/find/?q="),
        new("!habr", "Хабре", "https://habr.com/ru/search/?q="),
        new("!reddit", "Reddit", "https://www.reddit.com/search/?q="),
        new("!ozon", "Ozon", "https://www.ozon.ru/search/?text="),
        new("!wb", "Wildberries", "https://www.wildberries.ru/catalog/0/search.aspx?search="),
        new("!avito", "Авито", "https://www.avito.ru/all?q="),
        new("!map", "Яндекс Картах", "https://yandex.ru/maps/?text="),
        new("!maps", "Яндекс Картах", "https://yandex.ru/maps/?text="),
        new("!music", "Яндекс Музыке", "https://music.yandex.ru/search?text="),
    };

    public static bool TryResolve(string? input, out string url) =>
        TryResolve(input, out url, out _, out _);

    public static bool TryResolve(string? input, out string url, out string title, out string query)
    {
        url = "";
        title = "";
        query = "";
        var raw = (input ?? "").Trim();
        if (raw.Length < 3 || raw[0] != '!') return false;
        var sp = raw.IndexOfAny(new[] { ' ', '\t' });
        if (sp < 0) return false;
        var code = raw[..sp].ToLowerInvariant();
        var q = raw[(sp + 1)..].Trim();
        if (q.Length == 0) return false;
        foreach (var b in Bangs)
        {
            if (b.Code != code) continue;
            url = b.BaseUrl + Uri.EscapeDataString(q);
            title = b.Title;
            query = q;
            return true;
        }
        return false;
    }
}
