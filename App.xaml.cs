using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace Astra;

public partial class App : Application
{
    // Мьютекс привязан к пути exe: копии в разных папках (dev/установленная) не мешают друг другу.
    private static readonly string InstanceMutexName = BuildInstanceMutexName();

    private static string BuildInstanceMutexName()
    {
        try
        {
            var path = (Environment.ProcessPath ?? "astra").ToLowerInvariant();
            var hash = System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(path));
            return "Local\\ASTRA_CSharp_Browser_SingleInstance_" + Convert.ToHexString(hash, 0, 8);
        }
        catch
        {
            return "Local\\ASTRA_CSharp_Browser_SingleInstance_v1";
        }
    }

    private Mutex? _instanceMutex;
    private CancellationTokenSource? _cmdCts;
    private static Dispatcher? _uiDispatcher;
    private static MainWindow? _uiWindow;
    private static readonly object PendingForwardLock = new();
    private static readonly List<string> PendingForward = new();

    public static string LogPath =>
        System.IO.Path.Combine(Services.SettingsStore.DataDir, "logs", "astra.log");

    // Лог пишется пакетами, а не открытием/закрытием файла на каждую строку:
    // раньше каждый Log() (включая каждый символ в омнибоксе) делал системный вызов
    // и тормозил UI-поток. Теперь строки копятся в очереди и сбрасываются на пуле
    // потоков одним AppendAllText; при простое таймер не просыпается вовсе.
    private static readonly object LogLock = new();
    private static readonly System.Collections.Generic.Queue<string> LogQueue = new();
    private static readonly object LogFileLock = new();
    private static readonly System.Text.UTF8Encoding LogEncoding = new(false);
    private static System.Threading.Timer? _logTimer;
    private static bool _logTimerArmed;

    public static void Log(string message)
    {
        try
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}";
            lock (LogLock)
            {
                LogQueue.Enqueue(line);
                if (_logTimerArmed) return;
                _logTimerArmed = true;
                _logTimer ??= new System.Threading.Timer(_ => FlushLogFromTimer(), null,
                    System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
                _logTimer.Change(450, System.Threading.Timeout.Infinite);
            }
        }
        catch
        {
            // лог не должен влиять на работу браузера
        }
    }

    private static void FlushLogFromTimer()
    {
        try
        {
            lock (LogLock) _logTimerArmed = false;
            FlushLog();
            lock (LogLock)
            {
                if (LogQueue.Count == 0 || _logTimerArmed) return;
                _logTimerArmed = true;
                _logTimer?.Change(450, System.Threading.Timeout.Infinite);
            }
        }
        catch { }
    }

    /// <summary>Сбрасывает накопленные строки лога на диск (вызывается при выходе и фатальных ошибках).</summary>
    public static void FlushLog()
    {
        try
        {
            while (true)
            {
                string? batch = null;
                lock (LogLock)
                {
                    if (LogQueue.Count == 0) break;
                    var sb = new System.Text.StringBuilder();
                    while (LogQueue.Count > 0) sb.Append(LogQueue.Dequeue()).Append(Environment.NewLine);
                    batch = sb.ToString();
                }
                lock (LogFileLock)
                {
                    try
                    {
                        var dir = System.IO.Path.GetDirectoryName(LogPath)!;
                        System.IO.Directory.CreateDirectory(dir);
                        System.IO.File.AppendAllText(LogPath, batch, LogEncoding);
                    }
                    catch
                    {
                        // лог не должен влиять на работу браузера
                    }
                }
            }
        }
        catch { }
    }

    /// <summary>
    /// Обрезает разросшийся лог под тем же замком, что и запись: сначала сбрасывает буфер,
    /// чтобы обрезка не гонялась с фоновым AppendAllText и не потеряла свежие строки.
    /// </summary>
    public static void TrimLogIfLarge(long maxBytes, int keepBytes)
    {
        try
        {
            FlushLog();
            lock (LogFileLock)
            {
                if (!System.IO.File.Exists(LogPath)) return;
                var info = new System.IO.FileInfo(LogPath);
                if (info.Length <= maxBytes) return;
                string? tail = null;
                using (var fs = new System.IO.FileStream(LogPath, System.IO.FileMode.Open, System.IO.FileAccess.Read,
                           System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete))
                {
                    if (fs.Length <= maxBytes) return;
                    var keep = (int)Math.Min(keepBytes, fs.Length);
                    fs.Seek(-keep, System.IO.SeekOrigin.End);
                    var buffer = new byte[keep];
                    var read = fs.Read(buffer, 0, keep);
                    if (read <= 0) return;
                    tail = LogEncoding.GetString(buffer, 0, read);
                    var nl = tail.IndexOf('\n');
                    if (nl >= 0 && nl < tail.Length - 1) tail = tail[(nl + 1)..];
                }
                if (tail != null) System.IO.File.WriteAllText(LogPath, tail, LogEncoding);
            }
        }
        catch
        {
            // обслуживание лога не должно влиять на работу браузера
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _uiDispatcher = Dispatcher;

        // Один экземпляр ASTRA на пользователя: повторный запуск (ярлык, ссылка)
        // просто показывает уже открытое окно и не конфликтует за профиль WebView2.
        // ASTRA_ISOLATED=1 — отдельный изолированный экземпляр для автотестов.
        if (Environment.GetEnvironmentVariable("ASTRA_ISOLATED") != "1")
        try
        {
            _instanceMutex = new Mutex(true, InstanceMutexName, out var createdNew);
            if (!createdNew)
            {
                ForwardToExistingInstance(e.Args);
                ActivateExistingInstance();
                Shutdown(0);
                return;
            }
            StartCommandServer();
        }
        catch
        {
            // если мьютекс недоступен — запускаемся как обычно
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            try { Log("FATAL: terminating=" + args.IsTerminating + " " + args.ExceptionObject); FlushLog(); } catch { }
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            try { Log("UNOBSERVED TASK: " + args.Exception); } catch { }
            try { args.SetObserved(); } catch { }
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { FlushLog(); } catch { } };
        try
        {
            var ver = typeof(App).Assembly.GetName().Version;
            var verText = ver != null ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "1.2.7";
            Log("START v" + verText + " portable=" + (Services.SettingsStore.IsPortable ? "1" : "0") +
                " dataDir=" + Services.SettingsStore.DataDir);
        }
        catch { }
        try
        {
            if (Services.DefaultBrowserService.Register()) Log("DEFAULT BROWSER REGISTERED");
        }
        catch { }

        try
        {
            var window = new MainWindow(e.Args);
            MainWindow = window;
            _uiWindow = window;
            window.Show();
            DeliverPendingForwarded();
        }
        catch (Exception ex)
        {
            Log("STARTUP ERROR: " + ex);
            MessageBox.Show("Не удалось запустить ASTRA:\n" + ex.Message, "ASTRA", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static void ActivateExistingInstance()
    {
        try
        {
            var ownPath = Environment.ProcessPath ?? "";
            Process? found = null;
            foreach (var p in Process.GetProcessesByName("ASTRA"))
            {
                try
                {
                    if (p.Id == Environment.ProcessId) continue;
                    var path = p.MainModule?.FileName ?? "";
                    if (!string.Equals(path, ownPath, StringComparison.OrdinalIgnoreCase)) continue;
                    if (p.MainWindowHandle != IntPtr.Zero) { found = p; break; }
                }
                catch
                {
                    // чужой процесс (например, старый Rust-экземпляр) не трогаем
                }
            }
            if (found == null) return;
            var hwnd = found.MainWindowHandle;
            ShowWindow(hwnd, IsIconic(hwnd) ? 9 /* SW_RESTORE */ : 5 /* SW_SHOW */);
            SetForegroundWindow(hwnd);
        }
        catch
        {
            // активация — вспомогательная функция
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _cmdCts?.Cancel(); } catch { }
        try { _cmdCts?.Dispose(); } catch { }
        _cmdCts = null;
        try { FlushLog(); } catch { }
        try { _instanceMutex?.ReleaseMutex(); } catch { }
        try { _instanceMutex?.Dispose(); } catch { }
        base.OnExit(e);
    }

    // ───────────────────────────── передача URL уже открытому окну ─────────────────────────────

    private static string BuildPipeName()
    {
        try
        {
            var path = (Environment.ProcessPath ?? "astra").ToLowerInvariant();
            var hash = System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(path));
            return "ASTRA_Cmd_" + Convert.ToHexString(hash, 0, 8);
        }
        catch
        {
            return "ASTRA_Cmd_v1";
        }
    }

    /// <summary>
    /// Первый экземпляр слушает именованную трубу: второй процесс (например, клик по ссылке
    /// при выбранном по умолчанию ASTRA) передаёт сюда свои аргументы и завершается.
    /// </summary>
    private void StartCommandServer()
    {
        try
        {
            var pipeName = BuildPipeName();
            _cmdCts = new CancellationTokenSource();
            var token = _cmdCts.Token;
            _ = Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        using var server = new NamedPipeServerStream(pipeName, PipeDirection.In, 1,
                            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                        await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                        using var reader = new StreamReader(server, Encoding.UTF8);
                        var payload = await reader.ReadToEndAsync().ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(payload)) continue;
                        var args = JsonSerializer.Deserialize<string[]>(payload);
                        if (args != null && args.Length > 0) DispatchExternalArgs(args);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        Log("CMD PIPE ERROR: " + ex.Message);
                        try { await Task.Delay(200, token).ConfigureAwait(false); } catch { break; }
                    }
                }
            });
        }
        catch (Exception ex)
        {
            Log("CMD SERVER ERROR: " + ex.Message);
        }
    }

    private static void ForwardToExistingInstance(string[] args)
    {
        if (args == null || args.Length == 0) return;
        try
        {
            var payload = JsonSerializer.Serialize(args);
            for (var attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    using var client = new NamedPipeClientStream(".", BuildPipeName(), PipeDirection.Out,
                        PipeOptions.CurrentUserOnly);
                    client.Connect(150);
                    using (var writer = new StreamWriter(client, new UTF8Encoding(false)))
                    {
                        writer.Write(payload);
                        writer.Flush();
                    }
                    return;
                }
                catch
                {
                    Thread.Sleep(80);
                }
            }
        }
        catch { }
    }

    private static void DispatchExternalArgs(string[] args)
    {
        var urls = args.Where(a => !string.IsNullOrWhiteSpace(a) && !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        if (urls.Count == 0) return;
        try
        {
            var dispatcher = _uiDispatcher;
            var win = _uiWindow;
            if (dispatcher == null || win == null || dispatcher.HasShutdownStarted)
            {
                lock (PendingForwardLock) PendingForward.AddRange(urls);
                return;
            }
            dispatcher.BeginInvoke(() =>
            {
                try { win.OpenExternalUrls(urls); }
                catch (Exception ex) { Log("FORWARD ERROR: " + ex.Message); }
            });
        }
        catch (Exception ex)
        {
            Log("FORWARD DISPATCH ERROR: " + ex.Message);
        }
    }

    private static void DeliverPendingForwarded()
    {
        List<string> urls;
        lock (PendingForwardLock)
        {
            if (PendingForward.Count == 0) return;
            urls = new List<string>(PendingForward);
            PendingForward.Clear();
        }
        DispatchExternalArgs(urls.ToArray());
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log("UNHANDLED: " + e.Exception);
        try { FlushLog(); } catch { }
        // Не роняем браузер из-за единичного сбоя UI-потока; фатальные ошибки старта обрабатываются выше.
        e.Handled = true;
    }
}
