using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32.SafeHandles;

namespace Astra.Services;

/// <summary>Результат предварительного запроса Range: bytes=0-0.</summary>
public sealed class DownloadProbe
{
    public bool Success { get; set; }
    public string Error { get; set; } = "";
    public string OriginalUrl { get; set; } = "";
    public string FinalUrl { get; set; } = "";
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public long TotalBytes { get; set; } = -1;
    public bool SupportsRange { get; set; }
}

public enum RangeOutcomeKind { Completed, Canceled, Failed }

public sealed class RangeOutcome
{
    public RangeOutcomeKind Kind { get; init; }
    public string Error { get; init; } = "";
    public long TotalBytes { get; init; }
}

/// <summary>
/// HTTP-загрузчик ASTRA: многопоточный Range для больших файлов и обычный однопоточный поток
/// для файлов без Range/маленьких. Пишет сразу в .part на диск (без буфера в ОЗУ), умеет
/// продолжать с сохранённых смещений, повторять оборванные соединения и сообщать прогресс 2 раза в секунду.
/// </summary>
public sealed class RangeDownloadEngine
{
    private const int BufferSize = 64 * 1024;
    private const int ProgressIntervalMs = 500;
    private const int StateSaveIntervalMs = 1000;
    private const int MaxConsecutiveFailures = 4;

    private static readonly SocketsHttpHandler Handler = new()
    {
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 10,
        AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        MaxConnectionsPerServer = 32
    };

    private static readonly HttpClient Client = new(Handler, disposeHandler: false)
    {
        Timeout = TimeSpan.FromSeconds(60)
    };

    private readonly DownloadJobState _state;
    private readonly string _cookie;
    private readonly string _userAgent;
    private readonly Action<long> _onProgress;
    private readonly object _lock = new();
    private readonly object _saveLock = new();
    private readonly object _progressLock = new();
    private long _downloaded;
    private long _lastProgressTick;
    private Exception? _firstError;
    private CancellationTokenSource? _runCts;

    public RangeDownloadEngine(DownloadJobState state, string? cookie, string? userAgent, Action<long> onProgress)
    {
        _state = state;
        _cookie = cookie ?? "";
        _userAgent = userAgent ?? "";
        _onProgress = onProgress;
        _downloaded = state.Segments.Sum(s => Math.Clamp(s.Pos - s.Start, 0, Math.Max(0, s.End - s.Start + 1)));
    }

    public static bool IsHttpUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);

    public static string BuildCookieHeader(IEnumerable<CoreWebView2Cookie> cookies)
    {
        var sb = new StringBuilder();
        foreach (var c in cookies)
        {
            if (c == null || string.IsNullOrEmpty(c.Name)) continue;
            if (sb.Length > 0) sb.Append("; ");
            sb.Append(c.Name).Append('=').Append(c.Value ?? "");
        }
        return sb.ToString();
    }

    private static HttpRequestMessage CreateRequest(string url, string cookie, string referer, string userAgent,
        long? rangeStart = null, long? rangeEnd = null, string? ifRange = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
        req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        req.Headers.TryAddWithoutValidation("Accept", "*/*");
        if (!string.IsNullOrWhiteSpace(cookie)) req.Headers.TryAddWithoutValidation("Cookie", cookie);
        if (!string.IsNullOrWhiteSpace(referer)) req.Headers.TryAddWithoutValidation("Referer", referer);
        if (!string.IsNullOrWhiteSpace(userAgent)) req.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        if (rangeStart.HasValue)
        {
            var r = rangeEnd.HasValue
                ? $"bytes={rangeStart.Value}-{rangeEnd.Value}"
                : $"bytes={rangeStart.Value}-";
            req.Headers.TryAddWithoutValidation("Range", r);
        }
        if (!string.IsNullOrWhiteSpace(ifRange)) req.Headers.TryAddWithoutValidation("If-Range", ifRange);
        return req;
    }

    /// <summary>Предварительный запрос: узнаёт размер, поддержку Range, итоговый URL и имя файла.</summary>
    public static async Task<DownloadProbe> ProbeAsync(string url, string? cookie, string? referer, string? userAgent, CancellationToken ct = default)
    {
        var probe = new DownloadProbe { OriginalUrl = url, FinalUrl = url };
        try
        {
            if (!IsHttpUrl(url))
            {
                probe.Error = "Неподдерживаемая ссылка";
                return probe;
            }
            using var req = CreateRequest(url, cookie ?? "", referer ?? "", userAgent ?? "", rangeStart: 0, rangeEnd: 0);
            using var resp = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            probe.FinalUrl = resp.RequestMessage?.RequestUri?.AbsoluteUri ?? url;
            var status = (int)resp.StatusCode;
            if (status < 200 || status >= 300)
            {
                probe.Error = status == 401 || status == 403 ? "Доступ запрещён (HTTP " + status + ")" : "HTTP " + status;
                return probe;
            }
            probe.ContentType = resp.Content.Headers.ContentType?.MediaType ?? "";
            probe.ETag = resp.Headers.ETag?.ToString();
            probe.LastModified = resp.Content.Headers.LastModified?.ToString("R");
            probe.FileName = ParseContentDisposition(resp.Content.Headers.ContentDisposition?.ToString() ?? "");
            if (resp.StatusCode == HttpStatusCode.PartialContent && resp.Content.Headers.ContentRange is { } cr && cr.Length is > 0)
            {
                probe.SupportsRange = true;
                probe.TotalBytes = cr.Length.Value;
            }
            else
            {
                probe.SupportsRange = false;
                probe.TotalBytes = resp.Content.Headers.ContentLength ?? -1;
            }
            probe.Success = true;
            return probe;
        }
        catch (OperationCanceledException)
        {
            probe.Error = "Превышено время ожидания";
            return probe;
        }
        catch (Exception ex)
        {
            probe.Error = "Сеть: " + ex.Message;
            return probe;
        }
    }

    public static string ParseContentDisposition(string? header)
    {
        if (string.IsNullOrWhiteSpace(header)) return "";
        try
        {
            var s = header!;
            var star = s.IndexOf("filename*=", StringComparison.OrdinalIgnoreCase);
            if (star >= 0)
            {
                var v = s[(star + 10)..];
                var semi = v.IndexOf(';');
                if (semi >= 0) v = v[..semi];
                v = v.Trim().Trim('"');
                var q = v.IndexOf("''", StringComparison.Ordinal);
                if (q >= 0) v = v[(q + 2)..];
                try { v = Uri.UnescapeDataString(v); } catch { }
                if (!string.IsNullOrWhiteSpace(v)) return v;
            }
            var plain = s.IndexOf("filename=", StringComparison.OrdinalIgnoreCase);
            if (plain >= 0)
            {
                var v = s[(plain + 9)..].TrimStart();
                if (v.StartsWith('"'))
                {
                    v = v[1..];
                    var end = v.IndexOf('"');
                    if (end >= 0) v = v[..end];
                }
                else
                {
                    var semi = v.IndexOf(';');
                    if (semi >= 0) v = v[..semi];
                    v = v.Trim();
                }
                return v;
            }
        }
        catch { }
        return "";
    }

    public static (List<DownloadSegment> Segments, int Threads) BuildSegments(long total, int requestedThreads)
    {
        var threads = Math.Clamp(requestedThreads, 1, 8);
        if (total <= 0)
        {
            return (new List<DownloadSegment> { new() { Start = 0, End = 0, Pos = 1 } }, 1);
        }
        if (threads == 1 || total < 1024 * 1024)
        {
            return (new List<DownloadSegment> { new() { Start = 0, End = total - 1, Pos = 0 } }, 1);
        }
        var count = (int)Math.Min(threads, Math.Max(1, total / (256 * 1024)));
        count = Math.Clamp(count, 1, 8);
        var segs = new List<DownloadSegment>(count);
        var baseLen = total / count;
        var rem = total % count;
        long pos = 0;
        for (var i = 0; i < count; i++)
        {
            var len = baseLen + (i < rem ? 1 : 0);
            if (len <= 0) continue;
            segs.Add(new DownloadSegment { Start = pos, End = pos + len - 1, Pos = pos });
            pos += len;
        }
        return (segs, segs.Count);
    }

    private void ReportProgress(bool force = false)
    {
        var now = Stopwatch.GetTimestamp();
        // Несколько потоков Range могут вызвать отчёт одновременно — прогресс
        // должен уходить в UI не чаще двух раз в секунду, без пачек событий.
        lock (_progressLock)
        {
            if (!force && Stopwatch.GetElapsedTime(_lastProgressTick, now).TotalMilliseconds < ProgressIntervalMs) return;
            _lastProgressTick = now;
        }
        long total;
        lock (_lock) total = _state.Segments.Sum(s => Math.Clamp(s.Pos - s.Start, 0, Math.Max(0, s.End - s.Start + 1)));
        if (!_state.UseRange)
        {
            var saved = _downloaded;
            total = saved;
        }
        else
        {
            _downloaded = total;
        }
        try { _onProgress(total); } catch { }
    }

    private DownloadJobState Snapshot()
    {
        lock (_lock)
        {
            return new DownloadJobState
            {
                Id = _state.Id,
                Url = _state.Url,
                OriginalUrl = _state.OriginalUrl,
                Referer = _state.Referer,
                FilePath = _state.FilePath,
                PartPath = _state.PartPath,
                TotalBytes = _state.TotalBytes,
                UseRange = _state.UseRange,
                Threads = _state.Threads,
                ETag = _state.ETag,
                LastModified = _state.LastModified,
                ContentType = _state.ContentType,
                UserAgent = _state.UserAgent,
                Segments = _state.Segments.Select(s => new DownloadSegment { Start = s.Start, End = s.End, Pos = s.Pos }).ToList(),
                UpdatedAt = _state.UpdatedAt
            };
        }
    }

    private void SaveState()
    {
        try
        {
            lock (_saveLock) DownloadJobStore.Save(Snapshot());
        }
        catch { }
    }

    /// <summary>Синхронно сохраняет текущие смещения (вызывается при закрытии окна).</summary>
    public void PersistNow() => SaveState();

    public async Task<RangeOutcome> RunAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_state.PartPath) ?? ".");
        if (!_state.UseRange || _state.TotalBytes <= 0)
            return await RunSingleStreamAsync(ct).ConfigureAwait(false);
        return await RunRangeAsync(ct).ConfigureAwait(false);
    }

    private async Task<RangeOutcome> RunSingleStreamAsync(CancellationToken ct)
    {
        Exception? lastError = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            long totalWritten = 0;
            _downloaded = 0;
            try
            {
                var handle = File.OpenHandle(_state.PartPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete,
                    FileOptions.Asynchronous);
                try
                {
                    using var req = CreateRequest(_state.Url, _cookie, _state.Referer, _userAgent);
                    using var resp = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                        throw new IOException("HTTP " + (int)resp.StatusCode);
                    await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                    try
                    {
                        while (true)
                        {
                            var n = await stream.ReadAsync(buffer.AsMemory(0, BufferSize), ct).ConfigureAwait(false);
                            if (n <= 0) break;
                            await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, n), totalWritten, ct).ConfigureAwait(false);
                            totalWritten += n;
                            _downloaded = totalWritten;
                            ReportProgress();
                        }
                    }
                    finally { ArrayPool<byte>.Shared.Return(buffer); }
                }
                finally { handle.Dispose(); }
                if (_state.TotalBytes <= 0) _state.TotalBytes = totalWritten;
                ReportProgress(force: true);
                if (!TryMoveToFinal(out var moveError))
                    return new RangeOutcome { Kind = RangeOutcomeKind.Failed, Error = moveError, TotalBytes = totalWritten };
                return new RangeOutcome { Kind = RangeOutcomeKind.Completed, TotalBytes = totalWritten };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new RangeOutcome { Kind = RangeOutcomeKind.Canceled, TotalBytes = totalWritten };
            }
            catch (Exception ex)
            {
                lastError = ex;
                if (attempt < 3)
                {
                    try { await Task.Delay(300 * attempt, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return new RangeOutcome { Kind = RangeOutcomeKind.Canceled, TotalBytes = totalWritten }; }
                }
            }
        }
        return new RangeOutcome { Kind = RangeOutcomeKind.Failed, Error = lastError?.Message ?? "Ошибка загрузки", TotalBytes = _downloaded };
    }

    private bool TryMoveToFinal(out string error)
    {
        error = "";
        try
        {
            if (!File.Exists(_state.PartPath))
            {
                error = "Не найден временный файл";
                return false;
            }
            var dir = Path.GetDirectoryName(_state.FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.Move(_state.PartPath, _state.FilePath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            error = "Не удалось сохранить файл: " + ex.Message;
            return false;
        }
    }

    private async Task<RangeOutcome> RunRangeAsync(CancellationToken ct)
    {
        // Валидируем сегменты: должны покрывать файл целиком.
        if (_state.Segments.Count == 0 || _state.Segments[^1].End != _state.TotalBytes - 1 ||
            _state.Segments.Any(s => s.Pos < s.Start || s.Pos > s.End + 1))
        {
            var built = BuildSegments(_state.TotalBytes, _state.Threads);
            _state.Segments = built.Segments;
            _state.Threads = built.Threads;
        }
        _state.Threads = Math.Clamp(_state.Segments.Count, 1, 8);
        try
        {
            using (var prep = new FileStream(_state.PartPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            {
                if (prep.Length != _state.TotalBytes) prep.SetLength(_state.TotalBytes);
            }
        }
        catch (Exception ex)
        {
            return new RangeOutcome { Kind = RangeOutcomeKind.Failed, Error = "Не удалось открыть .part: " + ex.Message };
        }

        SaveState();
        _runCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = _runCts.Token;
        SafeFileHandle handle;
        try
        {
            handle = File.OpenHandle(_state.PartPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous);
        }
        catch (Exception ex)
        {
            return new RangeOutcome { Kind = RangeOutcomeKind.Failed, Error = "Не удалось открыть .part: " + ex.Message };
        }

        using var persisterStop = new CancellationTokenSource();
        var persister = Task.Run(async () =>
        {
            try
            {
                while (!persisterStop.IsCancellationRequested && !token.IsCancellationRequested)
                {
                    await Task.Delay(StateSaveIntervalMs, persisterStop.Token).ConfigureAwait(false);
                    if (token.IsCancellationRequested) break;
                    SaveState();
                }
            }
            catch (OperationCanceledException) { }
        });

        var workers = _state.Segments.Select(s => GuardedWorkerAsync(s, handle, token)).ToArray();
        try
        {
            await Task.WhenAll(workers).ConfigureAwait(false);
        }
        catch { /* ошибки уже сохранены в _firstError */ }
        finally
        {
            try { persisterStop.Cancel(); } catch { }
            try { await persister.ConfigureAwait(false); } catch { }
            try { handle.Dispose(); } catch { }
            try { _runCts.Dispose(); } catch { }
            _runCts = null;
        }

        if (ct.IsCancellationRequested)
        {
            SaveState();
            return new RangeOutcome { Kind = RangeOutcomeKind.Canceled, TotalBytes = CurrentDownloaded() };
        }
        if (_firstError is RangeUnsupportedException)
        {
            // Сервер перестал поддерживать Range (или файл изменился) — один раз
            // переключаемся на обычную однопоточную загрузку вместо ошибки.
            _state.UseRange = false;
            _state.Threads = 1;
            _state.Segments = new List<DownloadSegment>();
            return await RunSingleStreamAsync(ct).ConfigureAwait(false);
        }
        if (_firstError != null)
        {
            SaveState();
            return new RangeOutcome { Kind = RangeOutcomeKind.Failed, Error = _firstError.Message, TotalBytes = CurrentDownloaded() };
        }
        if (_state.Segments.Any(s => !s.Done))
        {
            SaveState();
            return new RangeOutcome { Kind = RangeOutcomeKind.Failed, Error = "Загрузка прервана", TotalBytes = CurrentDownloaded() };
        }
        ReportProgress(force: true);
        if (!TryMoveToFinal(out var moveError))
        {
            SaveState();
            return new RangeOutcome { Kind = RangeOutcomeKind.Failed, Error = moveError, TotalBytes = _state.TotalBytes };
        }
        long total;
        try { total = new FileInfo(_state.FilePath).Length; }
        catch { total = _state.TotalBytes; }
        return new RangeOutcome { Kind = RangeOutcomeKind.Completed, TotalBytes = total };
    }

    private long CurrentDownloaded()
    {
        lock (_lock)
            return _state.Segments.Sum(s => Math.Clamp(s.Pos - s.Start, 0, Math.Max(0, s.End - s.Start + 1)));
    }

    private async Task GuardedWorkerAsync(DownloadSegment seg, SafeFileHandle handle, CancellationToken token)
    {
        try
        {
            await WorkerAsync(seg, handle, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // отмена паузой/отменой или другим потоком
        }
        catch (Exception ex)
        {
            Interlocked.CompareExchange(ref _firstError, ex, null);
            try { _runCts?.Cancel(); } catch { }
        }
    }

    private async Task WorkerAsync(DownloadSegment seg, SafeFileHandle handle, CancellationToken ct)
    {
        if (seg.Done) return;
        var failures = 0;
        while (!seg.Done)
        {
            ct.ThrowIfCancellationRequested();
            long pos = seg.Pos;
            try
            {
                var ifRange = !string.IsNullOrWhiteSpace(_state.ETag) ? _state.ETag : _state.LastModified;
                using var req = CreateRequest(_state.Url, _cookie, _state.Referer, _userAgent, pos, seg.End, ifRange);
                using var resp = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && seg.Done) return;
                if (resp.StatusCode == HttpStatusCode.OK)
                    throw new RangeUnsupportedException("Файл на сервере изменился или сервер не поддерживает Range");
                if (resp.StatusCode != HttpStatusCode.PartialContent)
                    throw new IOException(resp.StatusCode == HttpStatusCode.Forbidden || resp.StatusCode == HttpStatusCode.Unauthorized
                        ? "Доступ запрещён (HTTP " + (int)resp.StatusCode + ")"
                        : "HTTP " + (int)resp.StatusCode);
                if (resp.Content.Headers.ContentRange is { } cr)
                {
                    if (cr.From.HasValue && cr.From.Value != pos)
                        throw new IOException("Сервер вернул неверный диапазон");
                    if (cr.Length.HasValue && _state.TotalBytes > 0 && cr.Length.Value != _state.TotalBytes)
                        throw new RangeUnsupportedException("Файл на сервере изменился — повторите загрузку");
                }
                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                try
                {
                    while (!seg.Done)
                    {
                        var want = (int)Math.Min(buffer.Length, seg.End - pos + 1);
                        var n = await stream.ReadAsync(buffer.AsMemory(0, want), ct).ConfigureAwait(false);
                        if (n <= 0) break;
                        await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, n), pos, ct).ConfigureAwait(false);
                        pos += n;
                        lock (_lock) seg.Pos = pos;
                        ReportProgress();
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
                if (!seg.Done) throw new IOException("Соединение закрыто раньше времени");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (RangeUnsupportedException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Считаем подряд идущие неудачные попытки, даже если часть данных успела
                // прийти: иначе сервер, рвущий соединение на каждом запросе, крутил бы цикл вечно.
                failures++;
                if (failures >= MaxConsecutiveFailures)
                    throw new IOException(ex.Message, ex);
                await Task.Delay(250 * failures, ct).ConfigureAwait(false);
            }
        }
    }

    private sealed class RangeUnsupportedException : Exception
    {
        public RangeUnsupportedException(string message) : base(message) { }
    }
}
