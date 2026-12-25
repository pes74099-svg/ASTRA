using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Astra.Services;

/// <summary>
/// Перевод текста через публичные конечные точки Google Translate (без API-ключа).
/// Быстрый путь: параллельные пачки с gzip/HTTP/2, кэш и дедупликация строк, потоковая
/// отдача результатов по мере готовности пачек и две запасные конечные точки.
/// </summary>
public static class TranslationService
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly ConcurrentDictionary<string, string> Cache = new(StringComparer.Ordinal);
    private static readonly ConcurrentQueue<string> CacheOrder = new();
    private const int CacheLimit = 6000;

    // Бюджет одной пачки в символах уже закодированного URL (URL получается ~4.8 КБ).
    private const int BatchBudgetChars = 4600;
    private const int BatchMaxItems = 28;
    // Первая пачка маленькая: первый переведённый кусок приходит почти сразу.
    private const int FirstBatchBudgetChars = 650;
    private const int FirstBatchMaxItems = 6;
    private const int MaxParallel = 6;
    private const int SingleUrlBudget = 3600;
    private const int PieceMaxChars = 900;

    private sealed class Unit
    {
        public int Uid;
        public int Part;
        public string Text = "";
        public int EncodedLen;
    }

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(6),
            MaxConnectionsPerServer = 12,
            ConnectTimeout = TimeSpan.FromSeconds(5)
        };
        var c = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        c.DefaultRequestVersion = HttpVersion.Version20;
        c.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
        c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Safari/537.36");
        c.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "*/*");
        return c;
    }

    private static int _warmed;

    /// <summary>
    /// Заранее открывает соединение с сервисом перевода (как только на странице определён
    /// иностранный язык или открыт попап перевода), чтобы первая пачка не ждала TLS.
    /// </summary>
    public static void WarmUp()
    {
        if (Interlocked.Exchange(ref _warmed, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                using var resp = await Http.GetAsync("https://clients5.google.com/translate_a/t?client=dict-chrome-ex&sl=auto&tl=ru&q=ok",
                    HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            }
            catch { /* прогрев не обязателен */ }
        });
    }

    /// <summary>Совместимый вход: переводит весь массив и возвращает результат целиком.</summary>
    public static async Task<(bool ok, string[] texts, string error)> TranslateAsync(string[] texts, string target)
    {
        var input = texts ?? Array.Empty<string>();
        var result = (string[])input.Clone();
        var ok = true;
        var error = "";
        await TranslateStreamingAsync(input, target,
            items =>
            {
                foreach (var (index, text) in items)
                    if (index >= 0 && index < result.Length) result[index] = text;
                return Task.CompletedTask;
            },
            (success, err) => { ok = success; error = err; return Task.CompletedTask; },
            CancellationToken.None).ConfigureAwait(false);
        return ok ? (true, result, "") : (false, Array.Empty<string>(), error);
    }

    /// <summary>
    /// Переводит тексты и по мере готовности пачек вызывает onChunk с парами
    /// «индекс исходного текста — переведённый текст»; в конце — onDone(ok, error).
    /// Повторяющиеся строки переводятся один раз, повторы берутся из кэша.
    /// </summary>
    public static async Task TranslateStreamingAsync(
        string[] texts, string target,
        Func<(int index, string text)[], Task> onChunk,
        Func<bool, string, Task> onDone,
        CancellationToken ct = default)
    {
        var input = texts ?? Array.Empty<string>();
        var n = input.Length;
        target ??= "ru";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (n == 0) { await onDone(true, "").ConfigureAwait(false); return; }

            var leads = new string[n];
            var trails = new string[n];
            var uidOf = new int[n];
            for (var i = 0; i < n; i++) uidOf[i] = -1;
            var uniqueTexts = new List<string>();
            var uniqueMap = new Dictionary<string, int>(StringComparer.Ordinal);
            var slots = new List<List<int>>();

            for (var i = 0; i < n; i++)
            {
                var raw = input[i] ?? "";
                var leadLen = 0;
                while (leadLen < raw.Length && char.IsWhiteSpace(raw[leadLen])) leadLen++;
                var trailStart = raw.Length;
                while (trailStart > leadLen && char.IsWhiteSpace(raw[trailStart - 1])) trailStart--;
                leads[i] = raw[..leadLen];
                trails[i] = raw[trailStart..];
                var core = raw[leadLen..trailStart];
                if (core.Length == 0 || !HasLetters(core)) continue;
                if (!uniqueMap.TryGetValue(core, out var uid))
                {
                    uid = uniqueTexts.Count;
                    uniqueMap[core] = uid;
                    uniqueTexts.Add(core);
                    slots.Add(new List<int>());
                }
                uidOf[i] = uid;
                slots[uid].Add(i);
            }

            var result = new string[n];
            for (var i = 0; i < n; i++) result[i] = input[i] ?? "";

            var cachedPairs = new List<(int index, string text)>();
            var pendingUnits = new List<Unit>();
            var uidParts = new Dictionary<int, string[]>();
            for (var uid = 0; uid < uniqueTexts.Count; uid++)
            {
                var key = target + "\u0001" + uniqueTexts[uid];
                if (Cache.TryGetValue(key, out var cached))
                {
                    foreach (var idx in slots[uid])
                    {
                        result[idx] = leads[idx] + cached + trails[idx];
                        cachedPairs.Add((idx, result[idx]));
                    }
                    continue;
                }
                var pieces = SplitForRequests(uniqueTexts[uid]);
                uidParts[uid] = new string[pieces.Count];
                for (var p = 0; p < pieces.Count; p++)
                {
                    var piece = pieces[p];
                    pendingUnits.Add(new Unit
                    {
                        Uid = uid,
                        Part = p,
                        Text = piece,
                        EncodedLen = Uri.EscapeDataString(piece).Length
                    });
                }
            }

            if (cachedPairs.Count > 0) await onChunk(cachedPairs.ToArray()).ConfigureAwait(false);
            if (pendingUnits.Count == 0) { await onDone(true, "").ConfigureAwait(false); return; }

            // Пачки: первая маленькая (быстрый первый результат), остальные — по бюджету URL.
            var batches = new List<List<Unit>>();
            var cur = new List<Unit>();
            var curBudget = 0;
            var first = true;
            foreach (var u in pendingUnits)
            {
                var budget = first ? FirstBatchBudgetChars : BatchBudgetChars;
                var maxItems = first ? FirstBatchMaxItems : BatchMaxItems;
                if (cur.Count > 0 && (cur.Count >= maxItems || curBudget + u.EncodedLen + 3 > budget))
                {
                    batches.Add(cur);
                    cur = new List<Unit>();
                    curBudget = 0;
                    first = false;
                }
                cur.Add(u);
                curBudget += u.EncodedLen + 3;
            }
            if (cur.Count > 0) batches.Add(cur);

            var sync = new object();
            var uidSent = new HashSet<int>();
            var anyOk = 0;
            var anyFail = 0;
            using var gate = new SemaphoreSlim(MaxParallel);
            var tasks = new List<Task>(batches.Count);
            foreach (var batch in batches)
            {
                var captured = batch;
                tasks.Add(Task.Run(async () =>
                {
                    await gate.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        var src = captured.Select(x => x.Text).ToArray();
                        var tr = await TranslateBatchResilientAsync(src, target, ct).ConfigureAwait(false);
                        if (tr == null)
                        {
                            Interlocked.Increment(ref anyFail);
                            App.Log("TRANSLATE batch fail n=" + src.Length);
                            return;
                        }
                        Interlocked.Increment(ref anyOk);
                        var pairs = new List<(int index, string text)>();
                        lock (sync)
                        {
                            for (var k = 0; k < captured.Count; k++)
                            {
                                var u = captured[k];
                                uidParts[u.Uid][u.Part] = (tr[k] ?? "").Trim();
                            }
                            for (var k = 0; k < captured.Count; k++)
                            {
                                var u = captured[k];
                                if (uidSent.Contains(u.Uid)) continue;
                                var parts = uidParts[u.Uid];
                                var ready = true;
                                for (var p = 0; p < parts.Length; p++)
                                    if (parts[p] == null) { ready = false; break; }
                                if (!ready) continue;
                                uidSent.Add(u.Uid);
                                var assembled = string.Concat(parts).Trim();
                                if (assembled.Length == 0) assembled = uniqueTexts[u.Uid];
                                CacheSet(target + "\u0001" + uniqueTexts[u.Uid], assembled);
                                foreach (var idx in slots[u.Uid])
                                {
                                    result[idx] = leads[idx] + assembled + trails[idx];
                                    pairs.Add((idx, result[idx]));
                                }
                            }
                        }
                        if (pairs.Count > 0) await onChunk(pairs.ToArray()).ConfigureAwait(false);
                    }
                    finally { gate.Release(); }
                }, ct));
            }
            await Task.WhenAll(tasks).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            App.Log($"TRANSLATE n={n} uniq={uniqueTexts.Count} cached={cachedPairs.Count} batches={batches.Count} ok={anyOk} fail={anyFail} ms={sw.ElapsedMilliseconds}");
            if (anyOk == 0 && anyFail > 0)
            {
                await onDone(false, "Сервис перевода недоступен").ConfigureAwait(false);
                return;
            }
            await onDone(true, "").ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // отменено пользователем/переходом — молча
        }
    }

    private static void CacheSet(string key, string value)
    {
        if (value.Length == 0) return;
        if (Cache.TryAdd(key, value))
        {
            CacheOrder.Enqueue(key);
            while (CacheOrder.Count > CacheLimit && CacheOrder.TryDequeue(out var old))
                Cache.TryRemove(old, out _);
        }
        else
        {
            Cache[key] = value;
        }
    }

    private static bool HasLetters(string s)
    {
        for (var i = 0; i < s.Length; i++)
            if (char.IsLetter(s[i])) return true;
        return false;
    }

    /// <summary>Длинный текст режется по предложениям/переносам на куски, влезающие в URL.</summary>
    private static List<string> SplitForRequests(string text)
    {
        var result = new List<string>();
        if (Uri.EscapeDataString(text).Length <= SingleUrlBudget)
        {
            result.Add(text);
            return result;
        }
        var pieces = new List<string>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var cut = c == '\n' || c == '。' || c == '！' || c == '？' || c == '；' ||
                      ((c == '.' || c == '!' || c == '?' || c == ';' || c == '…') &&
                       (i + 1 == text.Length || char.IsWhiteSpace(text[i + 1])));
            if (!cut && i - start + 1 < PieceMaxChars) continue;
            int end;
            if (cut)
            {
                end = i + 1;
            }
            else
            {
                end = Math.Min(text.Length, start + PieceMaxChars);
                if (end < text.Length)
                {
                    var from = Math.Max(start + 1, end - 120);
                    var sp = text.LastIndexOf(' ', end - 1, end - from);
                    if (sp > start + PieceMaxChars / 2) end = sp + 1;
                }
            }
            if (end <= start) continue;
            pieces.Add(text[start..end]);
            start = end;
            i = end - 1;
        }
        if (start < text.Length) pieces.Add(text[start..]);
        foreach (var piece in pieces)
            result.AddRange(SplitByEncoded(piece, SingleUrlBudget - 400));
        return result;
    }

    private static IEnumerable<string> SplitByEncoded(string piece, int maxEncoded)
    {
        if (piece.Length == 0) yield break;
        var sb = new StringBuilder();
        var enc = 0;
        for (var i = 0; i < piece.Length; i++)
        {
            var c = piece[i];
            var len = c switch
            {
                >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' or '.' or '~' => 1,
                ' ' => 3,
                < (char)128 => 3,
                < (char)2048 => 6,
                _ => 9
            };
            if (enc + len > maxEncoded && sb.Length > 0)
            {
                yield return sb.ToString();
                sb.Clear();
                enc = 0;
            }
            sb.Append(c);
            enc += len;
            if (char.IsHighSurrogate(c) && i + 1 < piece.Length && char.IsLowSurrogate(piece[i + 1]))
            {
                sb.Append(piece[++i]);
                enc += 9;
            }
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    private const string PrimaryBatchUrl = "https://clients5.google.com/translate_a/t";
    private const string BackupBatchUrl = "https://translate.googleapis.com/translate_a/t";
    private const int HedgeDelayMs = 900;

    /// <summary>
    /// Пачка переводов с запасными путями: основной сервис, запасной (запускается сразу,
    /// если основной не ответил за 0,9 с, — хеджирование хвостовых задержек) и общий
    /// POST-путь через translate_a/single. Общий предел на пачку — 12 с.
    /// </summary>
    private static async Task<string[]?> TranslateBatchResilientAsync(string[] texts, string target, CancellationToken ct)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var race = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        try
        {
            var token = timeout.Token;
            var primary = TryBatchEndpointAsync(PrimaryBatchUrl, texts, target, race.Token);
            var first = await Task.WhenAny(primary, Task.Delay(HedgeDelayMs, race.Token)).ConfigureAwait(false);
            if (first == primary)
            {
                race.Cancel();
                var r = await Result(primary).ConfigureAwait(false);
                if (r != null) return r;
                var fallback = await TryBatchEndpointAsync(BackupBatchUrl, texts, target, token).ConfigureAwait(false);
                if (fallback != null) return fallback;
                return await TryJoinedSingleAsync(texts, target, token).ConfigureAwait(false);
            }

            // Основной сервис не уложился в отведённое время — запускаем запасной параллельно.
            var backup = TryBatchEndpointAsync(BackupBatchUrl, texts, target, race.Token);
            var second = await Task.WhenAny(primary, backup).ConfigureAwait(false);
            race.Cancel();
            var secondRes = await Result(second).ConfigureAwait(false);
            var other = ReferenceEquals(second, primary) ? backup : primary;
            var otherRes = await Result(other).ConfigureAwait(false);
            var winner = secondRes ?? otherRes;
            if (winner != null) return winner;
            return await TryJoinedSingleAsync(texts, target, token).ConfigureAwait(false);
        }
        finally
        {
            try { race.Cancel(); } catch { }
            race.Dispose();
            timeout.Dispose();
        }
    }

    private static async Task<string[]?> Result(Task<string[]?> task)
    {
        try { return await task.ConfigureAwait(false); }
        catch { return null; }
    }

    private static async Task<string[]?> TryBatchEndpointAsync(string baseUrl, string[] texts, string target, CancellationToken ct)
    {
        try
        {
            var sb = new StringBuilder(baseUrl);
            sb.Append("?client=dict-chrome-ex&sl=auto&tl=").Append(Uri.EscapeDataString(target));
            foreach (var t in texts) sb.Append("&q=").Append(Uri.EscapeDataString(t));
            using var resp = await Http.GetAsync(sb.ToString(), HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            var arr = doc.RootElement;
            if (arr.GetArrayLength() != texts.Length) return null;
            var output = new string[texts.Length];
            var i = 0;
            foreach (var el in arr.EnumerateArray())
            {
                if (el.ValueKind == JsonValueKind.String) output[i] = el.GetString() ?? texts[i];
                else if (el.ValueKind == JsonValueKind.Array && el.GetArrayLength() > 0 && el[0].ValueKind == JsonValueKind.String)
                    output[i] = el[0].GetString() ?? texts[i];
                else return null;
                i++;
            }
            return output;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    private static async Task<string[]?> TryJoinedSingleAsync(string[] texts, string target, CancellationToken ct)
    {
        try
        {
            foreach (var t in texts)
                if (t.IndexOf('\n') >= 0 || t.IndexOf('\r') >= 0) return null;
            var joined = string.Join("\n", texts);
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://translate.googleapis.com/translate_a/single");
            req.Content = new StringContent(
                "client=gtx&sl=auto&dt=t&tl=" + Uri.EscapeDataString(target) + "&q=" + Uri.EscapeDataString(joined),
                Encoding.UTF8, "application/x-www-form-urlencoded");
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0 || root[0].ValueKind != JsonValueKind.Array) return null;
            var sb = new StringBuilder();
            foreach (var seg in root[0].EnumerateArray())
            {
                if (seg.ValueKind == JsonValueKind.Array && seg.GetArrayLength() > 0 && seg[0].ValueKind == JsonValueKind.String)
                    sb.Append(seg[0].GetString());
            }
            var parts = sb.ToString().Split('\n');
            if (parts.Length != texts.Length) return null;
            for (var i = 0; i < parts.Length; i++) parts[i] = parts[i].TrimEnd('\r');
            return parts;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }
}
