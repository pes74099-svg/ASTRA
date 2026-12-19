using System.Diagnostics;
using System.Runtime.InteropServices;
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

    public static string LogPath =>
        System.IO.Path.Combine(Services.SettingsStore.DataDir, "logs", "astra.log");

    public static void Log(string message)
    {
        try
        {
            var dir = System.IO.Path.GetDirectoryName(LogPath)!;
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch
        {
            // лог не должен влиять на работу браузера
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

        // Один экземпляр ASTRA на пользователя: повторный запуск (ярлык, ссылка)
        // просто показывает уже открытое окно и не конфликтует за профиль WebView2.
        // ASTRA_ISOLATED=1 — отдельный изолированный экземпляр для автотестов.
        if (Environment.GetEnvironmentVariable("ASTRA_ISOLATED") != "1")
        try
        {
            _instanceMutex = new Mutex(true, InstanceMutexName, out var createdNew);
            if (!createdNew)
            {
                ActivateExistingInstance();
                Shutdown(0);
                return;
            }
        }
        catch
        {
            // если мьютекс недоступен — запускаемся как обычно
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            try { Log("FATAL: terminating=" + args.IsTerminating + " " + args.ExceptionObject); } catch { }
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            try { Log("UNOBSERVED TASK: " + args.Exception); } catch { }
            try { args.SetObserved(); } catch { }
        };
        try
        {
            Log("START v1.2 portable=" + (Services.SettingsStore.IsPortable ? "1" : "0") +
                " dataDir=" + Services.SettingsStore.DataDir);
        }
        catch { }

        try
        {
            var window = new MainWindow(e.Args);
            MainWindow = window;
            window.Show();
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
        try { _instanceMutex?.ReleaseMutex(); } catch { }
        try { _instanceMutex?.Dispose(); } catch { }
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log("UNHANDLED: " + e.Exception);
        // Не роняем браузер из-за единичного сбоя UI-потока; фатальные ошибки старта обрабатываются выше.
        e.Handled = true;
    }
}
