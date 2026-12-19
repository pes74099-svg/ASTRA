using System.Diagnostics;
using System.IO;
using System.Text.Json;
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
}

/// <summary>Загрузки ASTRA: перехват DownloadStarting, прогресс, отмена, история в downloads.json.</summary>
public sealed class DownloadManager
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly List<DownloadItem> _items = new();
    private readonly Dictionary<string, CoreWebView2DownloadOperation> _ops = new();
    private readonly HashSet<string> _cancelRequested = new();
    private readonly Dispatcher _dispatcher;
    private readonly Action _onChanged;
    private string FilePath => Path.Combine(SettingsStore.DataDir, "downloads.json");

    public static string DownloadDir
    {
        get
        {
            var over = Environment.GetEnvironmentVariable("ASTRA_DOWNLOAD_DIR");
            if (!string.IsNullOrWhiteSpace(over)) return over;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }
    }

    public IReadOnlyList<DownloadItem> Items => _items;

    public DownloadManager(Action onChanged)
    {
        _dispatcher = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _onChanged = onChanged;
        Load();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(FilePath) && !File.Exists(FilePath + ".bak")) return;
            var loaded = AtomicFile.ReadJson(FilePath, text => JsonSerializer.Deserialize<List<DownloadItem>>(text, JsonOpts));
            if (loaded == null) return;
            foreach (var it in loaded)
            {
                if (it.State == "active" || it.State == "paused")
                {
                    it.State = "interrupted";
                    it.CanResume = false;
                    it.FinishedAt ??= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                }
                else if (it.State == "interrupted") it.CanResume = false;
                _items.Add(it);
            }
        }
        catch
        {
            // повреждённая история загрузок не критична
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsStore.DataDir);
            if (_items.Count > 300) _items.RemoveRange(300, _items.Count - 300);
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(_items, JsonOpts));
        }
        catch { /* ignore */ }
    }

    private void Notify()
    {
        try
        {
            if (_dispatcher.CheckAccess()) _onChanged();
            else _dispatcher.BeginInvoke(_onChanged);
        }
        catch { /* ignore */ }
    }

    public void Attach(CoreWebView2 core)
    {
        core.DownloadStarting += OnDownloadStarting;
    }

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        try
        {
            var op = e.DownloadOperation;
            if (op == null) return;
            if (AdblockEngine.ShouldBlockUrl(op.Uri))
            {
                e.Cancel = true;
                return;
            }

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
            var full = UniquePath(dir, name);

            e.Handled = true;
            e.Cancel = false;
            e.ResultFilePath = full;

            var item = new DownloadItem
            {
                Url = op.Uri,
                FileName = Path.GetFileName(full),
                FilePath = full,
                TotalBytes = (long)(op.TotalBytesToReceive ?? 0),
                BytesReceived = op.BytesReceived,
                State = "active",
                StartedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
            _items.Insert(0, item);
            _ops[item.Id] = op;
            op.BytesReceivedChanged += (_, _) => UpdateFromOp(item.Id, op);
            op.StateChanged += (_, _) => UpdateFromOp(item.Id, op);
            Save();
            Notify();
        }
        catch
        {
            // при сбое обработчика отдаём загрузку браузеру по умолчанию
        }
    }

    /// <summary>Регистрирует локально сохранённый файл (снимок страницы, PDF) в истории загрузок.</summary>
    public void AddLocalFile(string filePath, string url)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath)) return;
            var info = new FileInfo(filePath);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var item = new DownloadItem
            {
                Url = url ?? "",
                FileName = info.Name,
                FilePath = filePath,
                TotalBytes = info.Exists ? info.Length : 0,
                BytesReceived = info.Exists ? info.Length : 0,
                State = "completed",
                StartedAt = now,
                FinishedAt = now
            };
            _items.Insert(0, item);
            Save();
            Notify();
        }
        catch { /* ignore */ }
    }

    /// <summary>Уникальный путь в папке загрузок для файла с заданным именем.</summary>
    public static string NextFilePath(string fileName)
    {
        var dir = DownloadDir;
        Directory.CreateDirectory(dir);
        return UniquePath(dir, SanitizeFileName(fileName));
    }

    private static string SanitizeFileName(string? name)
    {
        name = (name ?? "").Trim().Trim('"');
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        if (string.IsNullOrWhiteSpace(name) || name == "." || name == "..") name = "download.bin";
        if (name.Length > 140)
        {
            var ext = Path.GetExtension(name);
            if (ext.Length > 16) ext = "";
            name = name[..(140 - ext.Length)] + ext;
        }
        return name;
    }

    private static string UniquePath(string dir, string name)
    {
        var full = Path.Combine(dir, name);
        if (!File.Exists(full)) return full;
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 1; i < 10000; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{stem} ({Guid.NewGuid():N}){ext}");
    }

    private void UpdateFromOp(string id, CoreWebView2DownloadOperation op)
    {
        try
        {
            var item = _items.FirstOrDefault(x => x.Id == id);
            if (item == null) return;
            item.BytesReceived = op.BytesReceived;
            if (op.TotalBytesToReceive > 0) item.TotalBytes = (long)(op.TotalBytesToReceive ?? 0);
            if (!string.IsNullOrWhiteSpace(op.ResultFilePath)) item.FilePath = op.ResultFilePath;
            switch (op.State)
            {
                case CoreWebView2DownloadState.Completed:
                    item.State = "completed";
                    item.CanResume = false;
                    item.FinishedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    if (item.TotalBytes > 0) item.BytesReceived = item.TotalBytes;
                    _ops.Remove(id);
                    break;
                case CoreWebView2DownloadState.Interrupted:
                    if (op.InterruptReason == CoreWebView2DownloadInterruptReason.UserPaused)
                    {
                        // Поставлена на паузу: операция остаётся живой, её можно продолжить.
                        item.State = "paused";
                        item.CanResume = op.CanResume;
                    }
                    else if (op.CanResume && !_cancelRequested.Contains(id))
                    {
                        // Сетевой сбой с возможностью возобновления — держим операцию для «Продолжить».
                        item.State = "interrupted";
                        item.CanResume = true;
                    }
                    else
                    {
                        item.State = _cancelRequested.Contains(id) ? "cancelled" : "interrupted";
                        item.CanResume = false;
                        item.FinishedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        _ops.Remove(id);
                    }
                    break;
                default:
                    item.State = "active";
                    item.CanResume = false;
                    break;
            }
            Save();
            Notify();
        }
        catch { /* ignore */ }
    }

    public void Pause(string id)
    {
        try
        {
            if (!_ops.TryGetValue(id, out var op)) return;
            var item = _items.FirstOrDefault(x => x.Id == id);
            if (item == null || item.State != "active") return;
            op.Pause();
            item.State = "paused";
            item.CanResume = true;
            Save();
            Notify();
        }
        catch { /* ignore */ }
    }

    public void Resume(string id)
    {
        try
        {
            if (!_ops.TryGetValue(id, out var op)) return;
            var item = _items.FirstOrDefault(x => x.Id == id);
            if (item == null || (item.State != "paused" && item.State != "interrupted")) return;
            if (!op.CanResume) return;
            op.Resume();
            item.State = "active";
            item.CanResume = false;
            Save();
            Notify();
        }
        catch { /* ignore */ }
    }

    public void Cancel(string id)
    {
        try
        {
            if (_ops.TryGetValue(id, out var op))
            {
                _cancelRequested.Add(id);
                op.Cancel();
            }
            else
            {
                var item = _items.FirstOrDefault(x => x.Id == id);
                if (item != null && (item.State == "active" || item.State == "paused"))
                {
                    item.State = "cancelled";
                    item.CanResume = false;
                    item.FinishedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    Save();
                    Notify();
                }
            }
        }
        catch { /* ignore */ }
    }

    public void Remove(string id)
    {
        try
        {
            var item = _items.FirstOrDefault(x => x.Id == id);
            if (item == null) return;
            if (item.State == "active" || item.State == "paused") Cancel(id);
            _items.Remove(item);
            _cancelRequested.Remove(id);
            _ops.Remove(id);
            Save();
            Notify();
        }
        catch { /* ignore */ }
    }

    public void ClearHistory()
    {
        try
        {
            _items.RemoveAll(x => x.State != "active" && x.State != "paused");
            Save();
            Notify();
        }
        catch { /* ignore */ }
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
            if (item == null || string.IsNullOrWhiteSpace(item.FilePath) || !File.Exists(item.FilePath)) return;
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
        catch { /* ignore */ }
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
        catch { /* ignore */ }
    }
}
