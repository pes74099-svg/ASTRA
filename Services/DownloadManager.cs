using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Astra.Services;

public sealed class DownloadItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Url { get; set; } = "";
    public string FileName { get; set; } = "";
    public string FilePath { get; set; } = "";
    public long TotalBytes { get; set; } = -1;
    public long BytesReceived { get; set; }
    public string State { get; set; } = "active"; // active | paused | completed | cancelled | interrupted
    public bool CanResume { get; set; }
    public long StartedAt { get; set; }
    public long? FinishedAt { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string Engine { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Threads { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string Error { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string SourceUrl { get; set; } = "";

    // Приватная загрузка видна в текущем сеансе, но не пишется в downloads.json.
    [JsonIgnore] public bool IsPrivate { get; set; }

    // Скорость и время считаются только в памяти и не попадают в downloads.json.
    [JsonIgnore] public double SpeedBps { get; set; }
    [JsonIgnore] public long SampleTick { get; set; }
    [JsonIgnore] public long SampleBytes { get; set; }
    [JsonIgnore] public long LastProgressTick { get; set; }
}

/// <summary>Снимок загрузки для страницы «Загрузки»: постоянные поля + живая скорость и ETA.</summary>
public sealed class DownloadView
{
    public string Id { get; set; } = "";
    public string Url { get; set; } = "";
    public string FileName { get; set; } = "";
    public string FilePath { get; set; } = "";
    public long TotalBytes { get; set; }
    public long BytesReceived { get; set; }
    public string State { get; set; } = "";
    public bool CanResume { get; set; }
    public long StartedAt { get; set; }
    public long? FinishedAt { get; set; }
    public double SpeedBps { get; set; }
    public double? EtaSeconds { get; set; }
    public string Engine { get; set; } = "";
    public int Threads { get; set; }
    public string Error { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public string DragUrl { get; set; } = "";
}

/// <summary>Загрузки ASTRA: перехват DownloadStarting, прогресс, отмена, история в downloads.json.</summary>
public sealed partial class DownloadManager
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private const int MaxHistory = 300;
    private const int SaveDelayMs = 1500;

    private readonly List<DownloadItem> _items = new();
    private readonly Dictionary<string, CoreWebView2DownloadOperation> _ops = new();
    private readonly HashSet<string> _cancelRequested = new();
    private readonly HashSet<string> _reservedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _saveTimer;
    private readonly Action _onChanged;
    private bool _dirty;
    private string FilePath => Path.Combine(SettingsStore.DataDir, "downloads.json");

    /// <summary>Файл докачан успешно (событие приходит на UI-потоке).</summary>
    public event Action<DownloadItem>? Completed;

    public static string DownloadDir
    {
        get
        {
            var over = Environment.GetEnvironmentVariable("ASTRA_DOWNLOAD_DIR");
            if (!string.IsNullOrWhiteSpace(over))
            {
                try { return Path.GetFullPath(over); } catch { return over; }
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }
    }

    public IReadOnlyList<DownloadItem> Items => _items;

    public DownloadManager(Action onChanged)
    {
        _dispatcher = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _onChanged = onChanged;
        _saveTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TimeSpan.FromMilliseconds(SaveDelayMs) };
        _saveTimer.Tick += (_, _) => SaveNow();
        if (Load()) Save();
    }

    private bool Load()
    {
        var changed = false;
        try
        {
            if (!File.Exists(FilePath) && !File.Exists(FilePath + ".bak")) return false;
            var loaded = AtomicFile.ReadJson(FilePath, text => JsonSerializer.Deserialize<List<DownloadItem>>(text, JsonOpts));
            if (loaded == null) return false;
            foreach (var it in loaded)
            {
                if (it == null) continue;
                it.Id = string.IsNullOrWhiteSpace(it.Id) ? Guid.NewGuid().ToString("N") : it.Id;
                it.Url ??= "";
                it.FileName ??= "";
                it.FilePath ??= "";
                it.SpeedBps = 0;
                it.SampleTick = 0;
                it.SampleBytes = 0;
                it.LastProgressTick = 0;
                if (it.Engine == "range")
                {
                    // Новый движок: активная/приостановленная/в очереди загрузка после перезапуска
                    // остаётся возобновляемой, если сохранено состояние и .part на диске.
                    if (it.State == "completed" || it.State == "cancelled")
                    {
                        it.CanResume = false;
                    }
                    else if (it.State == "active" || it.State == "paused" || it.State == "queued")
                    {
                        it.State = "interrupted";
                        it.CanResume = RangeResumable(it);
                        it.FinishedAt = null;
                        changed = true;
                    }
                    else if (it.State == "interrupted")
                    {
                        it.CanResume = RangeResumable(it);
                        it.FinishedAt = null;
                    }
                    else
                    {
                        it.State = "interrupted";
                        it.CanResume = RangeResumable(it);
                        it.FinishedAt = null;
                        changed = true;
                    }
                    if (!it.CanResume && !string.IsNullOrWhiteSpace(it.FilePath))
                    {
                        // Без возможности докачки (нет Range/состояния/.part) не оставляем
                        // осиротевший .part и файл состояния после аварийного закрытия.
                        try { if (File.Exists(it.FilePath + ".part")) File.Delete(it.FilePath + ".part"); } catch { }
                        DownloadJobStore.Delete(it.Id);
                    }
                    if (!string.IsNullOrWhiteSpace(it.FilePath) && (it.State == "interrupted" || it.CanResume))
                        try { _reservedPaths.Add(Path.GetFullPath(it.FilePath)); } catch { }
                    _items.Add(it);
                    continue;
                }
                if (it.State == "active" || it.State == "paused")
                {
                    it.State = "interrupted";
                    it.CanResume = false;
                    it.FinishedAt ??= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    changed = true;
                }
                else if (it.State == "interrupted")
                {
                    it.CanResume = false;
                }
                else if (it.State != "completed" && it.State != "cancelled")
                {
                    it.State = "interrupted";
                    it.CanResume = false;
                    changed = true;
                }
                _items.Add(it);
            }
            TrimHistory();
        }
        catch (Exception ex)
        {
            App.Log("DOWNLOADS LOAD: " + ex.Message);
        }
        return changed;
    }

    /// <summary>Сериализует историю и сбрасывает отложенную запись (при закрытии окна).</summary>
    public void Flush()
    {
        try { PersistActiveRangeStates(); } catch { }
        if (_dirty) SaveNow();
    }

    private void ScheduleSave()
    {
        _dirty = true;
        if (!_saveTimer.IsEnabled) _saveTimer.Start();
    }

    private void SaveNow()
    {
        _dirty = false;
        if (_saveTimer.IsEnabled) _saveTimer.Stop();
        Save();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsStore.DataDir);
            TrimHistory();
            var persisted = _items.Where(x => !x.IsPrivate).ToList();
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(persisted, JsonOpts));
        }
        catch (Exception ex)
        {
            App.Log("DOWNLOADS SAVE: " + ex.Message);
        }
    }

    /// <summary>Ограничивает только историю; активные, приостановленные и возобновляемые загрузки не удаляются.</summary>
    private void TrimHistory()
    {
        if (_items.Count <= MaxHistory) return;
        for (var i = _items.Count - 1; i >= 0 && _items.Count > MaxHistory; i--)
        {
            var st = _items[i].State;
            if (st == "active" || st == "paused" || st == "queued" || (st == "interrupted" && _items[i].CanResume)) continue;
            _items.RemoveAt(i);
        }
    }

    private void Notify()
    {
        try
        {
            if (_dispatcher.CheckAccess()) _onChanged();
            else _dispatcher.BeginInvoke(_onChanged);
        }
        catch (Exception ex)
        {
            App.Log("DOWNLOADS NOTIFY: " + ex.Message);
        }
    }

    public void Attach(CoreWebView2 core, Func<string?>? refererProvider = null, Func<string>? containerProvider = null, Func<bool>? privateProvider = null)
    {
        core.DownloadStarting += (_, e) => OnDownloadStarting(core, e, refererProvider, containerProvider, privateProvider);
    }

    private void OnDownloadStarting(CoreWebView2 core, CoreWebView2DownloadStartingEventArgs e,
        Func<string?>? refererProvider, Func<string>? containerProvider, Func<bool>? privateProvider)
    {
        var op = e.DownloadOperation;
        if (op == null) return;
        string sourceUrl = "";
        string containerId = "";
        bool isPrivate = false;
        try
        {
            isPrivate = privateProvider?.Invoke() ?? false;
            if (!isPrivate) containerId = containerProvider?.Invoke() ?? "";
            var candidate = isPrivate ? "" : (refererProvider?.Invoke() ?? "");
            if (RangeDownloadEngine.IsHttpUrl(candidate)) sourceUrl = candidate;
        }
        catch { }
        var total = op.TotalBytesToReceive ?? 0;
        // Приватные вкладки не сохраняют страницу-источник и не пишут состояние докачки:
        // для них остаётся прежний путь WebView2.
        // Размер на старте может быть ещё неизвестен — тогда сначала уточняем его
        // дешёвым Range-запросом, а на обычную загрузку WebView2 откатываемся, если
        // файл меньше 20 МБ или сервер Range не поддерживает.
        if (!isPrivate && MultiPartDownloadsEnabled && RangeDownloadEngine.IsHttpUrl(op.Uri) && (total <= 0 || total >= RangeThresholdBytes))
        {
            CoreWebView2Deferral? deferral = null;
            try
            {
                deferral = e.GetDeferral();
                _ = HandleRangeDownloadStartingAsync(core, op, e, deferral, sourceUrl, containerId);
                return;
            }
            catch (Exception ex)
            {
                App.Log("DOWNLOAD RANGE START: " + ex.Message);
                try { deferral?.Complete(); } catch { }
            }
        }
        StartWebViewDownload(op, e, sourceUrl, isPrivate);
    }

    private void StartWebViewDownload(CoreWebView2DownloadOperation op, CoreWebView2DownloadStartingEventArgs e, string sourceUrl = "", bool isPrivate = false)
    {
        string? reserved = null;
        DownloadItem? item = null;
        try
        {
            var suggested = !string.IsNullOrWhiteSpace(e.ResultFilePath)
                ? e.ResultFilePath
                : !string.IsNullOrWhiteSpace(op.ResultFilePath) ? op.ResultFilePath : "";
            var name = "";
            try { name = Path.GetFileName(suggested); } catch { }
            if (string.IsNullOrWhiteSpace(name))
            {
                try { name = Path.GetFileName(new Uri(op.Uri).LocalPath); } catch { }
            }
            name = SanitizeFileName(name);
            var dir = DownloadDir;
            Directory.CreateDirectory(dir);
            var full = ReservePath(dir, name);
            full = Path.GetFullPath(full);
            reserved = full;

            var now = Stopwatch.GetTimestamp();
            item = new DownloadItem
            {
                Url = op.Uri ?? "",
                SourceUrl = string.IsNullOrWhiteSpace(sourceUrl) ? "" : sourceUrl,
                IsPrivate = isPrivate,
                FileName = Path.GetFileName(full),
                FilePath = full,
                TotalBytes = (op.TotalBytesToReceive ?? 0) > 0 ? (long)(op.TotalBytesToReceive ?? 0) : -1,
                BytesReceived = op.BytesReceived,
                State = "active",
                StartedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                SampleTick = now,
                SampleBytes = op.BytesReceived
            };
            _items.Insert(0, item);
            TrimHistory();
            _ops[item.Id] = op;
            var id = item.Id;
            op.BytesReceivedChanged += (_, _) => UpdateFromOp(id, op);
            op.StateChanged += (_, _) => UpdateFromOp(id, op);

            // Путь и перехват выставляем последними: если что-то выше не удалось,
            // загрузка просто уйдёт в стандартный обработчик WebView2 без «зависшей» записи.
            e.ResultFilePath = full;
            e.Handled = true;
            e.Cancel = false;
            SaveNow();
            Notify();
        }
        catch (Exception ex)
        {
            if (reserved != null) _reservedPaths.Remove(reserved);
            if (item != null)
            {
                _items.Remove(item);
                _ops.Remove(item.Id);
            }
            App.Log("DOWNLOAD START: " + ex.Message);
        }
    }

    /// <summary>Регистрирует локально сохранённый файл (снимок страницы, PDF) в истории загрузок.</summary>
    public void AddLocalFile(string filePath, string url, bool isPrivate = false)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath)) return;
            var info = new FileInfo(filePath);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var item = new DownloadItem
            {
                Url = url ?? "",
                IsPrivate = isPrivate,
                FileName = info.Name,
                FilePath = filePath,
                TotalBytes = info.Exists ? info.Length : 0,
                BytesReceived = info.Exists ? info.Length : 0,
                State = "completed",
                StartedAt = now,
                FinishedAt = now
            };
            _items.Insert(0, item);
            TrimHistory();
            SaveNow();
            Notify();
        }
        catch (Exception ex)
        {
            App.Log("DOWNLOAD ADD LOCAL: " + ex.Message);
        }
    }

    /// <summary>Уникальный путь в папке загрузок для файла с заданным именем.</summary>
    public static string NextFilePath(string fileName)
    {
        var dir = DownloadDir;
        Directory.CreateDirectory(dir);
        return UniquePath(dir, SanitizeFileName(fileName), null);
    }

    private static string SanitizeFileName(string? name)
    {
        name = (name ?? "").Trim().Trim('"');
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = name.Trim().TrimEnd('.', ' ').Trim();
        if (name.Length == 0 || name == "." || name == "..") name = "download.bin";
        // Зарезервированные имена устройств Windows (CON, NUL, COM1…): без префикса
        // запись в такой файл уходит в устройство или падает с ошибкой.
        if (IsReservedDeviceName(Path.GetFileNameWithoutExtension(name))) name = "_" + name;
        if (name.Length > 140)
        {
            var ext = Path.GetExtension(name);
            if (ext.Length > 16) ext = "";
            var maxBase = Math.Max(1, 140 - ext.Length);
            name = name[..maxBase] + ext;
        }
        name = name.Trim().TrimEnd('.', ' ');
        return name.Length == 0 || name == "." || name == ".." ? "download.bin" : name;
    }

    private static bool IsReservedDeviceName(string stem)
    {
        stem = stem.TrimEnd(' ', '.');
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)) return true;
        if (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
            stem[3] >= '1' && stem[3] <= '9') return true;
        return false;
    }

    private static string UniquePath(string dir, string name, HashSet<string>? reserved)
    {
        var full = Path.Combine(dir, name);
        if (!File.Exists(full) && !File.Exists(full + ".part") && (reserved == null || !reserved.Contains(full)))
        {
            reserved?.Add(full);
            return full;
        }
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 1; i < 10000; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate) && !File.Exists(candidate + ".part") && (reserved == null || !reserved.Contains(candidate)))
            {
                reserved?.Add(candidate);
                return candidate;
            }
        }
        return Path.Combine(dir, $"{stem} ({Guid.NewGuid():N}){ext}");
    }

    /// <summary>Резервирует уникальное имя в памяти, чтобы параллельные загрузки с одинаковым именем не перезаписали друг друга.</summary>
    private string ReservePath(string dir, string name)
    {
        var full = Path.Combine(dir, name);
        if (!File.Exists(full) && !File.Exists(full + ".part") && !_reservedPaths.Contains(full))
        {
            _reservedPaths.Add(full);
            return full;
        }
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 1; i < 10000; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate) && !File.Exists(candidate + ".part") && !_reservedPaths.Contains(candidate))
            {
                _reservedPaths.Add(candidate);
                return candidate;
            }
        }
        var fallback = Path.Combine(dir, $"{stem} ({Guid.NewGuid():N}){ext}");
        _reservedPaths.Add(fallback);
        return fallback;
    }

    /// <summary>Обновляет сглаженную скорость по приросту байтов между событиями прогресса.</summary>
    private static void TrackProgress(DownloadItem item, long bytes, long tick)
    {
        item.BytesReceived = bytes;
        if (bytes > item.SampleBytes && tick > item.SampleTick)
        {
            var dt = Stopwatch.GetElapsedTime(item.SampleTick, tick).TotalSeconds;
            if (dt >= 0.25)
            {
                var instant = (bytes - item.SampleBytes) / dt;
                var weight = Math.Clamp(dt / 0.6, 0.25, 0.85);
                item.SpeedBps = item.SpeedBps > 0 && double.IsFinite(item.SpeedBps)
                    ? item.SpeedBps * (1 - weight) + instant * weight
                    : instant;
                item.SampleBytes = bytes;
                item.SampleTick = tick;
                item.LastProgressTick = tick;
            }
        }
        else if (bytes < item.SampleBytes)
        {
            item.SampleBytes = bytes;
            item.SampleTick = tick;
            item.SpeedBps = 0;
        }
    }

    private static void ResetProgressSample(DownloadItem item, long bytes)
    {
        item.SampleTick = Stopwatch.GetTimestamp();
        item.SampleBytes = bytes;
        item.SpeedBps = 0;
        item.LastProgressTick = 0;
    }

    private static double EffectiveSpeed(DownloadItem item, long nowTick)
    {
        if (item.State != "active") return 0;
        if (item.TotalBytes > 0 && item.BytesReceived >= item.TotalBytes) return 0;
        if (item.SpeedBps <= 0 || item.LastProgressTick <= 0) return 0;
        if (Stopwatch.GetElapsedTime(item.LastProgressTick, nowTick).TotalSeconds > 3.0) return 0;
        return item.SpeedBps;
    }

    private void CleanupOperation(string id, CoreWebView2DownloadOperation op)
    {
        _ops.Remove(id);
        _cancelRequested.Remove(id);
        try
        {
            if (!string.IsNullOrEmpty(op.ResultFilePath)) _reservedPaths.Remove(op.ResultFilePath);
        }
        catch { /* операция могла быть уже освобождена */ }
        var it = _items.FirstOrDefault(x => x.Id == id);
        if (it != null && !string.IsNullOrWhiteSpace(it.FilePath)) _reservedPaths.Remove(it.FilePath);
    }

    /// <summary>
    /// WebView2 после сетевого сбоя может сам повторить загрузку нового URL-адреса, создав
    /// вторую операцию. Первая при этом иногда навсегда остаётся «active» с 0 байт.
    /// Когда повторная загрузка того же URL завершилась, такие зависшие нулевые попытки
    /// помечаем прерванными, чтобы в списке не висел вечный 0%.
    /// </summary>
    private void MarkStaleSiblings(DownloadItem completed, long nowMs)
    {
        foreach (var old in _items)
        {
            if (ReferenceEquals(old, completed) || old.State != "active" || old.BytesReceived != 0 || old.Url != completed.Url) continue;
            if (completed.StartedAt - old.StartedAt > 15000 || old.StartedAt > completed.StartedAt) continue;
            if (_ops.TryGetValue(old.Id, out var oldOp)) CleanupOperation(old.Id, oldOp);
            old.State = "interrupted";
            old.CanResume = false;
            old.SpeedBps = 0;
            old.LastProgressTick = 0;
            old.FinishedAt ??= nowMs;
            _reservedPaths.Remove(old.FilePath);
        }
    }

    private void RaiseCompleted(DownloadItem item)
    {
        try { Completed?.Invoke(item); }
        catch (Exception ex) { App.Log("DOWNLOAD COMPLETED EVENT: " + ex.Message); }
    }

    private void UpdateFromOp(string id, CoreWebView2DownloadOperation op)
    {
        try
        {
            var state = op.State;
            var item = _items.FirstOrDefault(x => x.Id == id);
            if (item == null)
            {
                // Запись убрали из списка, пока операция ещё была жива: освобождаем ресурсы,
                // когда WebView2 сообщил о её завершении.
                if (state != CoreWebView2DownloadState.InProgress) CleanupOperation(id, op);
                return;
            }
            // Completed/cancelled — терминальные состояния. WebView2 после отмены может
            // прислать ещё одно событие Interrupted с нулевыми байтами; не даём ему
            // перезаписать «отменено» на «прервано» и обнулить прогресс.
            if (item.State == "completed" || item.State == "cancelled")
            {
                if (state != CoreWebView2DownloadState.InProgress) CleanupOperation(id, op);
                return;
            }
            // «Прервано» без возможности продолжения — уже мёртвая операция; запоздавшие
            // события от неё не должны возвращать строку в active.
            if (item.State == "interrupted" && !item.CanResume && !_ops.ContainsKey(id)) return;

            var nowTick = Stopwatch.GetTimestamp();
            var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var oldState = item.State;
            var oldResume = item.CanResume;
            var oldTotal = item.TotalBytes;
            var oldBytes = item.BytesReceived;

            var newState = oldState;
            var newResume = oldResume;
            var keepOp = false;
            var finalNow = false;
            var completedNow = false;

            switch (state)
            {
                case CoreWebView2DownloadState.Completed:
                    newState = "completed";
                    newResume = false;
                    finalNow = true;
                    completedNow = oldState != "completed";
                    break;
                case CoreWebView2DownloadState.Interrupted:
                    if (op.InterruptReason == CoreWebView2DownloadInterruptReason.UserPaused)
                    {
                        // Пауза: операция остаётся живой, её можно продолжить.
                        newState = "paused";
                        newResume = true;
                        keepOp = true;
                    }
                    else if (op.CanResume && !_cancelRequested.Contains(id))
                    {
                        // Сетевой сбой с возможностью возобновления — держим операцию для «Продолжить».
                        newState = "interrupted";
                        newResume = true;
                        keepOp = true;
                    }
                    else
            {
                newState = _cancelRequested.Contains(id) ? "cancelled" : "interrupted";
                newResume = false;
                finalNow = true;
                App.Log($"DOWNLOAD STOPPED name={item.FileName} state={newState} reason={op.InterruptReason} path={item.FilePath} bytes={op.BytesReceived}/{op.TotalBytesToReceive ?? 0}");
            }
                    break;
                default: // InProgress
                    if (oldState == "paused")
                    {
                        // Запоздавшее событие прогресса после паузы не должно возвращать «активна».
                        keepOp = true;
                    }
                    else
                    {
                        newState = "active";
                        newResume = false;
                        keepOp = true;
                    }
                    break;
            }

            if ((op.TotalBytesToReceive ?? 0) > 0) item.TotalBytes = (long)(op.TotalBytesToReceive ?? 0);
            if (!string.IsNullOrWhiteSpace(op.ResultFilePath)) item.FilePath = op.ResultFilePath;

            if (newState == "active" && !(state != CoreWebView2DownloadState.InProgress && oldState == "paused"))
            {
                TrackProgress(item, op.BytesReceived, nowTick);
            }
            else
            {
                // После отмены/обрыва WebView2 может вернуть BytesReceived = 0 —
                // сохраняем уже полученный объём, чтобы прогресс не «прыгал» назад.
                item.BytesReceived = Math.Max(oldBytes, op.BytesReceived);
                item.SpeedBps = 0;
                item.LastProgressTick = 0;
            }

            item.State = newState;
            item.CanResume = newResume;

            if (newState == "completed")
            {
                if (item.TotalBytes > 0) item.BytesReceived = item.TotalBytes;
                item.FinishedAt = nowMs;
                item.SpeedBps = 0;
                item.LastProgressTick = 0;
            }
            else if (newState == "cancelled" || (newState == "interrupted" && !newResume))
            {
                item.FinishedAt ??= nowMs;
            }

            if (!keepOp && finalNow) CleanupOperation(id, op);
            if (completedNow) MarkStaleSiblings(item, nowMs);

            var structureChanged = oldState != item.State || oldResume != item.CanResume || oldTotal != item.TotalBytes;
            var progressOnly = !structureChanged && newState == "active" && oldBytes != item.BytesReceived;
            if (structureChanged || !progressOnly) SaveNow();
            else ScheduleSave();

            Notify();
            if (completedNow) RaiseCompleted(item);
        }
        catch (Exception ex)
        {
            App.Log("DOWNLOAD UPDATE: " + ex.Message);
        }
    }

    public void Pause(string id)
    {
        try
        {
            var rangeItem = _items.FirstOrDefault(x => x.Id == id);
            if (rangeItem != null && rangeItem.Engine == "range") { PauseRange(rangeItem); return; }
            if (!_ops.TryGetValue(id, out var op)) return;
            var item = _items.FirstOrDefault(x => x.Id == id);
            if (item == null || item.State != "active") return;
            op.Pause();
            item.State = "paused";
            item.CanResume = true;
            item.SpeedBps = 0;
            item.LastProgressTick = 0;
            SaveNow();
            Notify();
        }
        catch (Exception ex) { App.Log("DOWNLOAD PAUSE: " + ex.Message); }
    }

    public void Resume(string id)
    {
        try
        {
            var rangeItem = _items.FirstOrDefault(x => x.Id == id);
            if (rangeItem != null && rangeItem.Engine == "range") { ResumeRange(rangeItem); return; }
            if (!_ops.TryGetValue(id, out var op)) return;
            var item = _items.FirstOrDefault(x => x.Id == id);
            if (item == null || (item.State != "paused" && item.State != "interrupted")) return;
            if (!op.CanResume) return;
            var oldState = item.State;
            var oldResume = item.CanResume;
            item.State = "active";
            item.CanResume = false;
            ResetProgressSample(item, op.BytesReceived);
            try
            {
                op.Resume();
            }
            catch
            {
                item.State = oldState;
                item.CanResume = oldResume;
                throw;
            }
            SaveNow();
            Notify();
        }
        catch (Exception ex) { App.Log("DOWNLOAD RESUME: " + ex.Message); }
    }

    public void Cancel(string id)
    {
        try
        {
            var item = _items.FirstOrDefault(x => x.Id == id);
            if (item == null)
            {
                if (_ops.TryGetValue(id, out var dangling)) CleanupOperation(id, dangling);
                return;
            }
            if (item.Engine == "range") { CancelRange(item); return; }
            if (item.State != "active" && item.State != "paused") return;
            if (_ops.TryGetValue(id, out var op))
            {
                _cancelRequested.Add(id);
                try { op.Cancel(); }
                catch (Exception ex) { App.Log("DOWNLOAD CANCEL OP: " + ex.Message); }
                // Не ждём StateChanged: WebView2 может не прислать его для уже «зависшей»
                // операции, а пользователь должен увидеть отмену сразу.
                CleanupOperation(id, op);
            }
            item.State = "cancelled";
            item.CanResume = false;
            item.SpeedBps = 0;
            item.LastProgressTick = 0;
            item.FinishedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _reservedPaths.Remove(item.FilePath);
            SaveNow();
            Notify();
        }
        catch (Exception ex) { App.Log("DOWNLOAD CANCEL: " + ex.Message); }
    }

    public void Remove(string id)
    {
        try
        {
            var item = _items.FirstOrDefault(x => x.Id == id);
            if (item == null) return;
            if (item.Engine == "range") { RemoveRange(item); return; }
            if (_ops.TryGetValue(id, out var op))
            {
                _cancelRequested.Add(id);
                try { op.Cancel(); }
                catch (Exception ex) { App.Log("DOWNLOAD REMOVE CANCEL: " + ex.Message); }
                CleanupOperation(id, op);
            }
            _items.Remove(item);
            _cancelRequested.Remove(id);
            _reservedPaths.Remove(item.FilePath);
            SaveNow();
            Notify();
        }
        catch (Exception ex) { App.Log("DOWNLOAD REMOVE: " + ex.Message); }
    }

    /// <summary>Есть ли завершённые/отменённые записи, которые можно очистить, не трогая активные загрузки.</summary>
    public bool HasClearableHistory()
    {
        foreach (var it in _items)
        {
            if (it.State == "active" || it.State == "paused" || it.State == "queued") continue;
            if (it.State == "interrupted" && it.CanResume) continue;
            return true;
        }
        return false;
    }

    public void ClearHistory()
    {
        try
        {
            var removed = _items.Where(x => x.State != "active" && x.State != "paused" && x.State != "queued" &&
                !(x.State == "interrupted" && x.CanResume)).ToList();
            if (removed.Count == 0) return;
            foreach (var it in removed) _items.Remove(it);
            SaveNow();
            Notify();
        }
        catch (Exception ex) { App.Log("DOWNLOAD CLEAR: " + ex.Message); }
    }

    /// <summary>Снимок списка для внутренней страницы: с актуальной скоростью и ETA.</summary>
    public IReadOnlyList<DownloadView> Snapshot()
    {
        var nowTick = Stopwatch.GetTimestamp();
        var list = new List<DownloadView>(_items.Count);
        foreach (var it in _items)
        {
            var speed = EffectiveSpeed(it, nowTick);
            double? eta = null;
            if (speed > 1 && it.TotalBytes > it.BytesReceived)
                eta = (it.TotalBytes - it.BytesReceived) / speed;
            list.Add(new DownloadView
            {
                Id = it.Id,
                Url = it.Url,
                FileName = it.FileName,
                FilePath = it.FilePath,
                TotalBytes = it.TotalBytes,
                BytesReceived = it.BytesReceived,
                State = it.State,
                CanResume = it.CanResume,
                StartedAt = it.StartedAt,
                FinishedAt = it.FinishedAt,
                SpeedBps = Math.Round(speed),
                EtaSeconds = eta,
                Engine = it.Engine,
                Threads = it.Threads,
                Error = it.Error ?? "",
                SourceUrl = it.SourceUrl ?? "",
                DragUrl = it.State == "completed" && !string.IsNullOrWhiteSpace(it.FilePath) && File.Exists(it.FilePath)
                    ? "https://astra.newtab/__astra-drag-file/" + Uri.EscapeDataString(it.Id)
                    : ""
            });
        }
        return list;
    }

    private static readonly HashSet<string> RiskyDownloadExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
        ".scr", ".com", ".pif", ".lnk", ".reg", ".hta", ".cpl", ".msc", ".jar", ".iso", ".img"
    };

    public void Open(string id, System.Windows.Window? owner = null)
    {
        try
        {
            var item = _items.FirstOrDefault(x => x.Id == id);
            if (item == null || item.State != "completed" || string.IsNullOrWhiteSpace(item.FilePath) || !File.Exists(item.FilePath)) return;
            var ext = Path.GetExtension(item.FilePath);
            if (!string.IsNullOrEmpty(ext) && RiskyDownloadExtensions.Contains(ext))
            {
                // Запуск исполняемых файлов — только после явного подтверждения пользователя.
                // Диалог привязываем к окну ASTRA, чтобы он не потерялся за другими окнами.
                const string warning = "Открыть потенциально опасный файл?";
                const string caption = "ASTRA — безопасность загрузок";
                var text = warning + "\n\n" + item.FileName + "\n" + item.FilePath;
                var answer = owner != null
                    ? System.Windows.MessageBox.Show(owner, text, caption, System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning)
                    : System.Windows.MessageBox.Show(text, caption, System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning);
                if (answer != System.Windows.MessageBoxResult.Yes) return;
            }
            Process.Start(new ProcessStartInfo(item.FilePath) { UseShellExecute = true });
        }
        catch (Exception ex) { App.Log("DOWNLOAD OPEN: " + ex.Message); }
    }

    public void ShowInFolder(string id)
    {
        try
        {
            var item = _items.FirstOrDefault(x => x.Id == id);
            if (item == null || string.IsNullOrWhiteSpace(item.FilePath)) return;
            if (File.Exists(item.FilePath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.FilePath}\"") { UseShellExecute = true });
            else
            {
                var dir = Path.GetDirectoryName(item.FilePath);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            }
        }
        catch (Exception ex) { App.Log("DOWNLOAD SHOW: " + ex.Message); }
    }
}
