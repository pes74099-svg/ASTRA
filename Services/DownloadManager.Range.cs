using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Astra.Services;

/// <summary>Многопоточные Range-загрузки, очередь, докачка и прямое скачивание по URL.</summary>
public sealed partial class DownloadManager
{
    public const long RangeThresholdBytes = 20L * 1024 * 1024;
    private const int MaxConcurrentRange = 3;

    /// <summary>Выключатель «Многопоточные загрузки» из настроек функций.</summary>
    public bool MultiPartDownloadsEnabled { get; set; } = true;

    /// <summary>Поставщик cookie нужного профиля (URL, ContainerId) для докачки/прямых загрузок (задаёт MainWindow).</summary>
    public Func<string, string, Task<string>>? CookieHeaderProvider { get; set; }

    private sealed class RangeInfo
    {
        public string Cookie = "";
        public string Referer = "";
        public string UserAgent = "";
    }

    private sealed class RangeJob
    {
        public string Id = "";
        public RangeDownloadEngine Engine = null!;
        public CancellationTokenSource? Cts;
        public Task? Task;
        public DownloadJobState State = null!;
        public RangeInfo Info = new();
        public bool Superseded;
    }

    private readonly Dictionary<string, RangeJob> _rangeJobs = new();
    private readonly Dictionary<string, RangeInfo> _pendingRange = new();
    private readonly HashSet<string> _retryingIds = new();
    private readonly HashSet<string> _retryAborted = new();

    private static int ChooseThreads(long total) =>
        total >= 256L * 1024 * 1024 ? 8 : total >= 64L * 1024 * 1024 ? 6 : 4;

    private static long StateDownloaded(DownloadJobState state)
    {
        long sum = 0;
        foreach (var s in state.Segments)
            sum += Math.Clamp(s.Pos - s.Start, 0, Math.Max(0, s.End - s.Start + 1));
        return sum;
    }

    private static bool RangeResumable(DownloadItem it)
    {
        try
        {
            var st = DownloadJobStore.Load(it.Id);
            return st != null && st.UseRange && st.TotalBytes > 0 && !string.IsNullOrWhiteSpace(st.PartPath) &&
                   File.Exists(st.PartPath);
        }
        catch { return false; }
    }

    private static DownloadJobState CreateRangeState(DownloadItem item, string url, DownloadProbe? probe,
        string finalUrl, string referer, string userAgent, int requestedThreads, string? containerId = "")
    {
        var total = probe != null && probe.TotalBytes > 0 ? probe.TotalBytes : item.TotalBytes;
        var useRange = probe != null && probe.SupportsRange && total > 0;
        var threads = useRange ? requestedThreads : 1;
        var final = string.IsNullOrWhiteSpace(finalUrl) ? url : finalUrl;
        var sameOrigin = RangeDownloadEngine.SameOrigin(url, final);
        var state = new DownloadJobState
        {
            Id = item.Id,
            Url = final,
            OriginalUrl = url,
            Referer = sameOrigin ? (referer ?? "") : "",
            ContainerId = containerId ?? "",
            UserAgent = userAgent ?? "",
            FilePath = item.FilePath,
            PartPath = item.FilePath + ".part",
            TotalBytes = total,
            UseRange = useRange,
            Threads = threads,
            ETag = probe?.ETag,
            LastModified = probe?.LastModified,
            ContentType = probe?.ContentType
        };
        if (useRange)
        {
            var built = RangeDownloadEngine.BuildSegments(total, threads);
            state.Segments = built.Segments;
            state.Threads = built.Threads;
        }
        item.Engine = "range";
        item.Threads = state.Threads;
        return state;
    }

    private async Task HandleRangeDownloadStartingAsync(CoreWebView2 core,
        CoreWebView2DownloadOperation op, CoreWebView2DownloadStartingEventArgs e, CoreWebView2Deferral deferral,
        string referer, string containerId)
    {
        var completed = false;
        try
        {
            string url = op.Uri ?? "";
            string cookie = "";
            try { cookie = RangeDownloadEngine.BuildCookieHeader(await core.CookieManager.GetCookiesAsync(url)); } catch { }
            if (!RangeDownloadEngine.IsHttpUrl(referer)) referer = "";
            var sourcePage = referer;
            // Referer на сетевой запрос — только на тот же origin, что и URL загрузки;
            // на чужой хост (например, после 30x на CDN) не отправляем. Для карточки
            // «Открыть страницу-источник» исходный адрес страницы сохраняем отдельно.
            if (!RangeDownloadEngine.SameOrigin(sourcePage, url)) referer = "";
            string ua = "";
            try { ua = core.Settings.UserAgent ?? ""; } catch { }

            var probe = await RangeDownloadEngine.ProbeAsync(url, cookie, referer, ua);
            if (probe.Success && probe.SupportsRange && probe.TotalBytes >= RangeThresholdBytes)
            {
                var fallbackName = "";
                try { fallbackName = Path.GetFileName(!string.IsNullOrWhiteSpace(e.ResultFilePath) ? e.ResultFilePath : op.ResultFilePath); } catch { }
                if (string.IsNullOrWhiteSpace(fallbackName))
                {
                    try { fallbackName = Path.GetFileName(new Uri(url).LocalPath); } catch { }
                }
                var name = SanitizeFileName(!string.IsNullOrWhiteSpace(probe.FileName) ? probe.FileName : fallbackName);
                var dir = DownloadDir;
                Directory.CreateDirectory(dir);
                var full = Path.GetFullPath(ReservePath(dir, name));
                var now = Stopwatch.GetTimestamp();
                var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var item = new DownloadItem
                {
                    Url = url,
                    SourceUrl = sourcePage,
                    FileName = Path.GetFileName(full),
                    FilePath = full,
                    Engine = "range",
                    TotalBytes = probe.TotalBytes,
                    BytesReceived = 0,
                    State = "active",
                    StartedAt = nowMs,
                    SampleTick = now,
                    SampleBytes = 0
                };
                int threads = probe.TotalBytes >= RangeThresholdBytes && MultiPartDownloadsEnabled ? ChooseThreads(probe.TotalBytes) : 1;
                var state = CreateRangeState(item, url, probe, probe.FinalUrl, referer, ua, threads, containerId);
                _items.Insert(0, item);
                TrimHistory();
                // Отменяем нативную загрузку WebView2 и ведём файл своим движком.
                e.Cancel = true;
                e.Handled = true;
                deferral.Complete();
                completed = true;
                EnqueueRange(item, state, new RangeInfo { Cookie = cookie, Referer = referer, UserAgent = ua });
                return;
            }
            if (op.State == CoreWebView2DownloadState.InProgress)
                StartWebViewDownload(op, e, referer);
            deferral.Complete();
            completed = true;
        }
        catch (Exception ex)
        {
            App.Log("DOWNLOAD RANGE PROBE: " + ex.Message);
            try
            {
                if (!completed)
                {
                    if (op != null && op.State == CoreWebView2DownloadState.InProgress) StartWebViewDownload(op, e, referer);
                    deferral.Complete();
                    completed = true;
                }
            }
            catch { }
            try { if (!completed) deferral.Complete(); } catch { }
        }
    }

    private void EnqueueRange(DownloadItem item, DownloadJobState state, RangeInfo info)
    {
        item.Engine = "range";
        item.Threads = state.Threads;
        if (state.TotalBytes > 0) item.TotalBytes = state.TotalBytes;
        item.Error = "";
        item.CanResume = false;
        item.State = "active";
        // Новая запись уже лежит в _items — считаем только чужие активные загрузки,
        // иначе третья по счёту ошибочно уходила бы в очередь.
        var activeCount = _items.Count(x => !ReferenceEquals(x, item) && x.Engine == "range" && x.State == "active");
        if (activeCount >= MaxConcurrentRange)
        {
            item.State = "queued";
            item.SpeedBps = 0;
            item.LastProgressTick = 0;
            _pendingRange[item.Id] = info;
            // Синхронно: состояние ожидающей загрузки маленькое, а его отсутствие
            // при немедленном старте из очереди/отмене не должно быть гонкой с Task.Run.
            DownloadJobStore.Save(state);
            SaveNow();
            Notify();
            return;
        }
        StartRangeJob(item, state, info);
        SaveNow();
        Notify();
    }

    private void StartRangeJob(DownloadItem item, DownloadJobState state, RangeInfo info)
    {
        _pendingRange.Remove(item.Id);
        item.State = "active";
        item.CanResume = false;
        item.Error = "";
        item.SampleTick = Stopwatch.GetTimestamp();
        item.SampleBytes = item.BytesReceived;
        item.SpeedBps = 0;
        item.LastProgressTick = 0;
        var cts = new CancellationTokenSource();
        var engine = new RangeDownloadEngine(state, info.Cookie, info.UserAgent, bytes => OnRangeProgressBytes(item.Id, bytes));
        var job = new RangeJob { Id = item.Id, Engine = engine, Cts = cts, State = state, Info = info };
        _rangeJobs[item.Id] = job;
        job.Task = Task.Run(async () =>
        {
            RangeOutcome outcome;
            try { outcome = await engine.RunAsync(cts.Token).ConfigureAwait(false); }
            catch (Exception ex) { outcome = new RangeOutcome { Kind = RangeOutcomeKind.Failed, Error = ex.Message }; }
            try { _ = _dispatcher.BeginInvoke(new Action(() => OnRangeFinished(item.Id, job, outcome))); } catch { }
        });
    }

    private void OnRangeProgressBytes(string id, long bytes)
    {
        try
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (!_rangeJobs.ContainsKey(id)) return;
                    var item = _items.FirstOrDefault(x => x.Id == id);
                    if (item == null || item.State != "active") return;
                    TrackProgress(item, bytes, Stopwatch.GetTimestamp());
                    ScheduleSave();
                    Notify();
                }
                catch (Exception ex) { App.Log("DOWNLOAD PROGRESS: " + ex.Message); }
            }), DispatcherPriority.Background);
        }
        catch { }
    }

    private void OnRangeFinished(string id, RangeJob job, RangeOutcome outcome)
    {
        try
        {
            if (_rangeJobs.TryGetValue(id, out var current) && ReferenceEquals(current, job))
                _rangeJobs.Remove(id);
            if (job.Superseded)
            {
                TryStartQueued();
                return;
            }
            var item = _items.FirstOrDefault(x => x.Id == id);
            if (item == null)
            {
                // Запись убрали из списка, пока движок ещё работал.
                DeletePart(job.State, null);
                DownloadJobStore.Delete(id);
                if (!string.IsNullOrWhiteSpace(job.State.FilePath)) _reservedPaths.Remove(job.State.FilePath);
                TryStartQueued();
                return;
            }
            if (item.State == "paused")
            {
                TryStartQueued();
                return;
            }
            if (item.State == "cancelled")
            {
                DeletePart(job.State, item);
                DownloadJobStore.Delete(id);
                _reservedPaths.Remove(item.FilePath);
                TryStartQueued();
                return;
            }
            var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (outcome.Kind == RangeOutcomeKind.Completed)
            {
                var total = outcome.TotalBytes > 0 ? outcome.TotalBytes : (job.State.TotalBytes > 0 ? job.State.TotalBytes : item.BytesReceived);
                item.TotalBytes = total;
                item.BytesReceived = total;
                item.Threads = job.State.Threads;
                item.State = "completed";
                item.CanResume = false;
                item.FinishedAt = nowMs;
                item.SpeedBps = 0;
                item.LastProgressTick = 0;
                item.Error = "";
                DownloadJobStore.Delete(id);
                _reservedPaths.Remove(item.FilePath);
                SaveNow();
                Notify();
                RaiseCompleted(item);
                TryStartQueued();
                return;
            }
            // Ошибка/обрыв/неожиданная отмена: сохраняем .part и состояние для докачки.
            item.State = "interrupted";
            item.CanResume = job.State.UseRange && DownloadJobStore.Exists(id) && File.Exists(job.State.PartPath);
            item.Error = outcome.Kind == RangeOutcomeKind.Canceled ? "Загрузка прервана" : (string.IsNullOrWhiteSpace(outcome.Error) ? "Ошибка загрузки" : outcome.Error);
            if (outcome.TotalBytes > item.BytesReceived) item.BytesReceived = outcome.TotalBytes;
            item.SpeedBps = 0;
            item.LastProgressTick = 0;
            if (!item.CanResume)
            {
                // Без Range продолжить с места нельзя, поэтому не оставляем .part и state.
                DeletePart(job.State, item);
                DownloadJobStore.Delete(id);
                _reservedPaths.Remove(item.FilePath);
                item.FinishedAt = nowMs;
                item.BytesReceived = outcome.TotalBytes;
            }
            else
            {
                item.FinishedAt = null;
            }
            SaveNow();
            Notify();
            TryStartQueued();
        }
        catch (Exception ex)
        {
            App.Log("DOWNLOAD RANGE FINISH: " + ex.Message);
        }
    }

    private static void DeletePart(DownloadJobState? state, DownloadItem? item)
    {
        try
        {
            var path = state != null && !string.IsNullOrWhiteSpace(state.PartPath)
                ? state.PartPath
                : (!string.IsNullOrWhiteSpace(item?.FilePath) ? item!.FilePath + ".part" : "");
            if (path.Length > 0 && File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    private void PauseRange(DownloadItem item)
    {
        if (_retryingIds.Contains(item.Id) && !_rangeJobs.ContainsKey(item.Id))
        {
            // Проба перед повтором ещё не превратилась в загрузку — паузе нечего останавливать.
            _retryAborted.Add(item.Id);
            return;
        }
        if (item.State == "queued")
        {
            DownloadJobState? qs = null;
            try { qs = DownloadJobStore.Load(item.Id); } catch { }
            if (qs != null && !qs.UseRange)
            {
                // Однопоточная загрузка (сервер без Range) докачке не подлежит —
                // не обещаем «Продолжить», а останавливаем как прерванную.
                _pendingRange.Remove(item.Id);
                item.State = "interrupted";
                item.CanResume = false;
                item.SpeedBps = 0;
                item.LastProgressTick = 0;
                item.Error = "Загрузка остановлена — докачка недоступна";
                SaveNow();
                Notify();
                return;
            }
            item.State = "paused";
            item.CanResume = true;
            item.SpeedBps = 0;
            item.LastProgressTick = 0;
            SaveNow();
            Notify();
            return;
        }
        if (item.State != "active") return;
        if (_rangeJobs.TryGetValue(item.Id, out var runningJob) && !runningJob.State.UseRange)
        {
            // Сервер не поддерживает Range (идёт однопоточная загрузка): пауза
            // невозможна без потери прогресса, поэтому помечаем как прерванную
            // с возможностью «Повторить», а не «Продолжить».
            item.State = "interrupted";
            item.CanResume = false;
            item.SpeedBps = 0;
            item.LastProgressTick = 0;
            try { runningJob.Cts?.Cancel(); } catch { }
            SaveNow();
            Notify();
            return;
        }
        item.State = "paused";
        item.CanResume = true;
        item.SpeedBps = 0;
        item.LastProgressTick = 0;
        if (_rangeJobs.TryGetValue(item.Id, out var job))
        {
            // Сразу фиксируем смещения сегментов на диске, чтобы докачка пережила
            // даже аварийное завершение процесса сразу после паузы.
            try { job.Engine.PersistNow(); } catch { }
            try { job.Cts?.Cancel(); } catch { }
        }
        SaveNow();
        Notify();
    }

    private void CancelRange(DownloadItem item)
    {
        if (_retryingIds.Contains(item.Id) && !_rangeJobs.ContainsKey(item.Id)) _retryAborted.Add(item.Id);
        if (item.State != "active" && item.State != "paused" && item.State != "queued") return;
        var wasQueued = item.State == "queued";
        item.State = "cancelled";
        item.CanResume = false;
        item.SpeedBps = 0;
        item.LastProgressTick = 0;
        item.FinishedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        item.Error = "";
        _pendingRange.Remove(item.Id);
        if (_rangeJobs.TryGetValue(item.Id, out var job))
        {
            if (job.Task == null || job.Task.IsCompleted)
            {
                _rangeJobs.Remove(item.Id);
                DeletePart(job.State, item);
                DownloadJobStore.Delete(item.Id);
                _reservedPaths.Remove(item.FilePath);
            }
            else
            {
                try { job.Cts?.Cancel(); } catch { }
            }
        }
        else
        {
            DeletePart(null, item);
            DownloadJobStore.Delete(item.Id);
            _reservedPaths.Remove(item.FilePath);
        }
        SaveNow();
        Notify();
        if (wasQueued) TryStartQueued();
    }

    private void RemoveRange(DownloadItem item)
    {
        if (_retryingIds.Contains(item.Id)) _retryAborted.Add(item.Id);
        var completed = item.State == "completed";
        _pendingRange.Remove(item.Id);
        _items.Remove(item);
        if (_rangeJobs.TryGetValue(item.Id, out var job))
        {
            if (job.Task == null || job.Task.IsCompleted)
            {
                _rangeJobs.Remove(item.Id);
                if (!completed) DeletePart(job.State, item);
                DownloadJobStore.Delete(item.Id);
                _reservedPaths.Remove(job.State.FilePath);
            }
            else
            {
                job.Superseded = false;
                try { job.Cts?.Cancel(); } catch { }
            }
        }
        else
        {
            if (!completed) DeletePart(null, item);
            DownloadJobStore.Delete(item.Id);
            _reservedPaths.Remove(item.FilePath);
        }
        SaveNow();
        Notify();
        TryStartQueued();
    }

    private void ResumeRange(DownloadItem item)
    {
        if (item.State != "paused" && item.State != "interrupted") return;
        if (!DownloadJobStore.Exists(item.Id)) return;
        item.State = "active";
        item.CanResume = false;
        item.Error = "";
        item.SpeedBps = 0;
        item.LastProgressTick = 0;
        SaveNow();
        Notify();
        RangeJob? old = _rangeJobs.TryGetValue(item.Id, out var j) ? j : null;
        if (old != null && old.Task != null && !old.Task.IsCompleted)
        {
            old.Superseded = true;
            try { old.Cts?.Cancel(); } catch { }
        }
        _ = ResumeRangeAsync(item, old);
    }

    private async Task ResumeRangeAsync(DownloadItem item, RangeJob? old)
    {
        try
        {
            if (old != null && old.Task != null && !old.Task.IsCompleted)
            {
                try { await old.Task.ConfigureAwait(true); } catch { }
            }
            if (item.State != "active" || !_items.Contains(item)) return;
            var state = DownloadJobStore.Load(item.Id);
            if (state == null)
            {
                item.State = "interrupted";
                item.CanResume = false;
                item.Error = "Не найдено состояние докачки";
                SaveNow();
                Notify();
                return;
            }
            RangeInfo info;
            if (old != null) info = old.Info;
            else
            {
                var cookie = await GetCookieHeaderAsync(item.Url, state.ContainerId).ConfigureAwait(true);
                info = new RangeInfo { Cookie = cookie, Referer = state.Referer, UserAgent = state.UserAgent };
            }
            if (item.State != "active" || !_items.Contains(item)) return;
            item.TotalBytes = state.TotalBytes > 0 ? state.TotalBytes : item.TotalBytes;
            item.Threads = state.Threads;
            item.BytesReceived = StateDownloaded(state);
            item.Error = "";
            var activeOthers = _items.Count(x => x.Id != item.Id && x.Engine == "range" && x.State == "active");
            if (activeOthers >= MaxConcurrentRange)
            {
                item.State = "queued";
                _pendingRange[item.Id] = info;
                SaveNow();
                Notify();
                return;
            }
            StartRangeJob(item, state, info);
            SaveNow();
            Notify();
        }
        catch (Exception ex)
        {
            App.Log("DOWNLOAD RESUME: " + ex.Message);
            try
            {
                item.State = "interrupted";
                item.CanResume = DownloadJobStore.Exists(item.Id);
                item.Error = ex.Message;
                SaveNow();
                Notify();
            }
            catch { }
        }
    }

    private void TryStartQueued()
    {
        try
        {
            var guard = 0;
            while (guard++ < 32)
            {
                if (_items.Count(x => x.Engine == "range" && x.State == "active") >= MaxConcurrentRange) break;
                var next = _items.LastOrDefault(x => x.Engine == "range" && x.State == "queued");
                if (next == null) break;
                var state = DownloadJobStore.Load(next.Id);
                if (state == null)
                {
                    next.State = "interrupted";
                    next.CanResume = false;
                    next.Error = "Потеряно состояние загрузки";
                    next.FinishedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    _pendingRange.Remove(next.Id);
                    SaveNow();
                    Notify();
                    continue;
                }
                if (!_pendingRange.TryGetValue(next.Id, out var info))
                    info = new RangeInfo { Referer = state.Referer, UserAgent = state.UserAgent };
                _pendingRange.Remove(next.Id);
                next.State = "active";
                next.CanResume = false;
                next.Error = "";
                next.BytesReceived = StateDownloaded(state);
                StartRangeJob(next, state, info);
                SaveNow();
                Notify();
            }
        }
        catch (Exception ex) { App.Log("DOWNLOAD QUEUE: " + ex.Message); }
    }

    /// <summary>Сохраняет состояния активных Range-загрузок при закрытии окна.</summary>
    private void PersistActiveRangeStates()
    {
        foreach (var kv in _rangeJobs)
        {
            try { kv.Value.Engine.PersistNow(); } catch { }
        }
    }

    // ───────────────────────────── прямое скачивание по URL ─────────────────────────────

    public async Task<string> GetCookieHeaderAsync(string url, string? containerId = null)
    {
        try
        {
            if (CookieHeaderProvider != null)
            {
                var cookie = await CookieHeaderProvider(url, containerId ?? "").ConfigureAwait(true);
                if (!string.IsNullOrEmpty(cookie)) return cookie;
            }
        }
        catch { }
        return "";
    }

    public async Task<DownloadProbe> ProbeUrlAsync(string url, string? referer, string? cookie, string? userAgent)
    {
        return await RangeDownloadEngine.ProbeAsync(url, cookie ?? "", referer ?? "", userAgent ?? "").ConfigureAwait(true);
    }

    private static string PreferredFileName(DownloadProbe? probe, string url, string? suggested)
    {
        if (probe != null && !string.IsNullOrWhiteSpace(probe.FileName)) return probe.FileName;
        if (!string.IsNullOrWhiteSpace(suggested)) return suggested!;
        try
        {
            var u = new Uri(url);
            var n = Path.GetFileName(Uri.UnescapeDataString(u.AbsolutePath));
            if (!string.IsNullOrWhiteSpace(n)) return n;
        }
        catch { }
        return "download.bin";
    }

    /// <summary>Запускает прямое скачивание по результату ProbeUrlAsync (меню ссылок/картинок).</summary>
    public DownloadItem? StartDirectDownload(DownloadProbe probe, string originalUrl, string? referer,
        string cookie, string userAgent, string? explicitPath, string? suggestedName, string? containerId = "")
    {
        try
        {
            if (probe == null || !probe.Success) return null;
            var dir = DownloadDir;
            Directory.CreateDirectory(dir);
            string full;
            if (!string.IsNullOrWhiteSpace(explicitPath))
            {
                // Существующий файл не удаляем заранее: он будет перезаписан только
                // после успешного завершения (File.Move overwrite), а при ошибке/отмене останется цел.
                full = Path.GetFullPath(explicitPath!);
                var d = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(d)) Directory.CreateDirectory(d);
                _reservedPaths.Add(full);
            }
            else
            {
                var nm = SanitizeFileName(PreferredFileName(probe, originalUrl, suggestedName));
                full = Path.GetFullPath(ReservePath(dir, nm));
            }
            var now = Stopwatch.GetTimestamp();
            var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var item = new DownloadItem
            {
                Url = originalUrl,
                SourceUrl = referer ?? "",
                FileName = Path.GetFileName(full),
                FilePath = full,
                Engine = "range",
                TotalBytes = probe.TotalBytes > 0 ? probe.TotalBytes : -1,
                BytesReceived = 0,
                State = "active",
                StartedAt = nowMs,
                SampleTick = now,
                SampleBytes = 0
            };
            int threads = probe.SupportsRange && probe.TotalBytes >= RangeThresholdBytes && MultiPartDownloadsEnabled
                ? ChooseThreads(probe.TotalBytes) : 1;
            var state = CreateRangeState(item, originalUrl, probe, probe.FinalUrl, referer ?? "", userAgent ?? "", threads, containerId);
            _items.Insert(0, item);
            TrimHistory();
            EnqueueRange(item, state, new RangeInfo { Cookie = cookie ?? "", Referer = referer ?? "", UserAgent = userAgent ?? "" });
            return item;
        }
        catch (Exception ex)
        {
            App.Log("DOWNLOAD DIRECT START: " + ex.Message);
            return null;
        }
    }

    /// <summary>Повторить загрузку (после отмены/ошибки). Для старых записей WebView2 стартует новую загрузку.</summary>
    public void Retry(string id)
    {
        try
        {
            var item = _items.FirstOrDefault(x => x.Id == id);
            if (item == null) return;
            if (item.State == "active" || item.State == "paused" || item.State == "queued" || item.State == "completed") return;
            if (!_retryingIds.Add(item.Id)) return;
            _retryAborted.Remove(item.Id);
            if (item.Engine != "range") _ = RetryLegacyAsync(item);
            else _ = RetryRangeAsync(item);
        }
        catch (Exception ex) { App.Log("DOWNLOAD RETRY: " + ex.Message); }
    }

    private bool IsRetryAborted(DownloadItem item) => _retryAborted.Contains(item.Id) || !_items.Contains(item);

    private async Task RetryLegacyAsync(DownloadItem item)
    {
        try
        {
            if (!RangeDownloadEngine.IsHttpUrl(item.Url)) return;
            var cookie = await GetCookieHeaderAsync(item.Url).ConfigureAwait(true);
            if (IsRetryAborted(item)) return;
            var referer = item.SourceUrl ?? "";
            var probe = await ProbeUrlAsync(item.Url, referer, cookie, "").ConfigureAwait(true);
            if (IsRetryAborted(item)) return;
            if (!probe.Success) return;
            StartDirectDownload(probe, item.Url, referer, cookie, "", null, item.FileName);
        }
        catch (Exception ex) { App.Log("DOWNLOAD RETRY LEGACY: " + ex.Message); }
        finally { _retryingIds.Remove(item.Id); _retryAborted.Remove(item.Id); }
    }

    private async Task RetryRangeAsync(DownloadItem item)
    {
        try
        {
            if (!RangeDownloadEngine.IsHttpUrl(item.Url)) return;
            // Если старая попытка ещё завершается (например, после отмены), дожидаемся её,
            // чтобы её обработчик не затёр состояние новой загрузки с тем же id.
            if (_rangeJobs.TryGetValue(item.Id, out var running) && running.Task != null && !running.Task.IsCompleted)
            {
                running.Superseded = true;
                try { running.Cts?.Cancel(); } catch { }
                try { await running.Task.ConfigureAwait(true); } catch { }
                if (_rangeJobs.TryGetValue(item.Id, out var cur) && ReferenceEquals(cur, running))
                    _rangeJobs.Remove(item.Id);
            }
            if (IsRetryAborted(item)) return;
            var oldState = DownloadJobStore.Load(item.Id);
            var referer = !string.IsNullOrWhiteSpace(oldState?.Referer) ? oldState!.Referer : (item.SourceUrl ?? "");
            var ua = oldState?.UserAgent ?? "";
            var containerId = oldState?.ContainerId ?? "";
            var cookie = await GetCookieHeaderAsync(item.Url, containerId).ConfigureAwait(true);
            if (IsRetryAborted(item)) return;
            var probe = await ProbeUrlAsync(item.Url, referer, cookie, ua).ConfigureAwait(true);
            if (IsRetryAborted(item)) return;
            if (!probe.Success)
            {
                item.State = "interrupted";
                item.CanResume = DownloadJobStore.Exists(item.Id);
                item.Error = string.IsNullOrWhiteSpace(probe.Error) ? "Не удалось повторить загрузку" : probe.Error;
                SaveNow();
                Notify();
                return;
            }
            DeletePart(oldState, item);
            DownloadJobStore.Delete(item.Id);
            if (!string.IsNullOrWhiteSpace(item.FilePath) && File.Exists(item.FilePath))
            {
                var dir = DownloadDir;
                Directory.CreateDirectory(dir);
                var nm = SanitizeFileName(item.FileName);
                var full = Path.GetFullPath(ReservePath(dir, nm));
                item.FilePath = full;
                item.FileName = Path.GetFileName(full);
            }
            else if (!string.IsNullOrWhiteSpace(item.FilePath))
            {
                try { _reservedPaths.Add(Path.GetFullPath(item.FilePath)); } catch { }
            }
            item.BytesReceived = 0;
            item.Error = "";
            item.FinishedAt = null;
            item.CanResume = false;
            item.SampleTick = Stopwatch.GetTimestamp();
            item.SampleBytes = 0;
            item.SpeedBps = 0;
            item.LastProgressTick = 0;
            int threads = probe.SupportsRange && probe.TotalBytes >= RangeThresholdBytes && MultiPartDownloadsEnabled
                ? ChooseThreads(probe.TotalBytes) : 1;
            var state = CreateRangeState(item, item.Url, probe, probe.FinalUrl, referer, ua, threads, containerId);
            item.BytesReceived = 0;
            EnqueueRange(item, state, new RangeInfo { Cookie = cookie, Referer = referer, UserAgent = ua });
        }
        catch (Exception ex)
        {
            App.Log("DOWNLOAD RETRY RANGE: " + ex.Message);
        }
        finally { _retryingIds.Remove(item.Id); _retryAborted.Remove(item.Id); }
    }
}
